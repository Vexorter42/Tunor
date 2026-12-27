using Tunor.Services;
using System;
using Avalonia;
using Avalonia.Media;
using Avalonia.Layout;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tunor.Desktop.Services;
using Tunor.Desktop.Views;

namespace Tunor.Desktop;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(2) };

    private string _navigationDisplay = "both";

    public MainWindow()
    {
        InitializeComponent();
        DialogHost.Attach(this, AppRoot, DialogLayers);
        PageHost.Content = new HomeView();
        VersionText.Text = "v" + UpdateService.CurrentVersionString;
        SizeChanged += (_, _) => FitNavigation();
        ApplyNavigationDisplay(SettingsService.Load().NavigationDisplay);

        // The engine can be started or stopped from outside the app, so the badge follows
        // what is actually running rather than what this window last did.
        _tick.Tick += (_, _) => RefreshBadge();
        _tick.Start();
        RefreshBadge();

        Opened += (_, _) => { if (!TryShowTutorial()) TryShowWhatsNew(); };
    }

    /// <summary>
    /// A new install starts with the terms and the tutorial, and the program is not used before
    /// they are done: closing them closes the program. Someone who used it before is not stopped;
    /// the Home page offers them the tutorial once. Returns whether the tutorial is up.
    /// </summary>
    private bool TryShowTutorial()
    {
        try
        {
            if (TutorialState.Needed(SettingsService.Load(), Course.Load().Version) != TutorialNeed.Required) return false;
        }
        catch { return false; }

        _ = RunTutorial();
        return true;
    }

    private async System.Threading.Tasks.Task RunTutorial()
    {
        TutorialState.MarkRequired();
        var tutorial = new TutorialWindow(required: true);
        await tutorial.ShowDialog(this);
        if (!tutorial.Completed) { App.Quit(); return; }

        PageHost.Content = new HomeView();       // rule lists may have been downloaded meanwhile
        TryShowWhatsNew();                       // marks this version as seen: a new install has no notes to read
    }

    private bool _whatsNewDone;

    /// <summary>The notes of the version that has just been installed, once, when the window is up.</summary>
    private async void TryShowWhatsNew()
    {
        if (_whatsNewDone || DialogHost.IsOpen) return;
        _whatsNewDone = true;
        try
        {
            var found = await WhatsNew.CheckAsync();
            if (found is not { } notes) return;
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
            {
                await new WhatsNewWindow(notes.Version, notes.Blocks).ShowDialog(this);
                WhatsNew.MarkSeen(notes.Version);
            });
        }
        catch { /* the notes are a courtesy; nothing here is worth a failure */ }
    }

    private void RefreshBadge()
    {
        var running = EngineService.IsRunning;
        StateBadge.Text = running ? "● Подключено" : "○ Остановлен";
        StateBadge.Foreground = running
            ? this.FindResource("AccentBrush") as Avalonia.Media.IBrush
            : this.FindResource("TextDimBrush") as Avalonia.Media.IBrush;
    }

    public void ApplyNavigationDisplay(string display)
    {
        _navigationDisplay = display is "icons" or "text" ? display : "both";
        display = _navigationDisplay;
        var items = new (RadioButton Button, string Title, string Icon)[]
        {
            (HomeNav, "Главная", "M 2 9 L 9 3 L 16 9 M 4 8 V 16 H 14 V 8"),
            (RulesNav, "Правила", "M 2 5 H 16 M 2 9 H 12 M 2 13 H 16"),
            (AppsNav, "Приложения", "M 2 2 H 7 V 7 H 2 Z M 11 2 H 16 V 7 H 11 Z M 2 11 H 7 V 16 H 2 Z M 11 11 H 16 V 16 H 11 Z"),
            (ConnectionsNav, "Соединения", "M 2 12 L 5 9 L 8 11 L 12 5 L 16 7"),
            (SettingsNav, "Настройки", "M 2 4 H 16 M 2 9 H 16 M 2 14 H 16 M 6 2 V 6 M 12 7 V 11 M 7 12 V 16"),
            (TunnelsNav, "Туннели", "M 3 6 H 14 M 11 3 L 14 6 L 11 9 M 15 12 H 4 M 7 9 L 4 12 L 7 15"),
            (ConfigsNav, "Конфиги", "M 4 2 H 11 L 15 6 V 16 H 4 Z M 11 2 V 6 H 15"),
            (LogsNav, "Логи", "M 4 2 H 14 V 16 H 4 Z M 6 6 H 12 M 6 9 H 12 M 6 12 H 10"),
            (AutostartNav, "Автозапуск", "M 9 2 A 7 7 0 1 1 8.9 2 M 9 4 V 9 L 12 11")
        };
        foreach (var (button, title, icon) in items)
        {
            ToolTip.SetTip(button, title);
            Avalonia.Automation.AutomationProperties.SetName(button, title);
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (display != "text") content.Children.Add(new Path
            {
                Data = Geometry.Parse(icon), Width = 18, Height = 18, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Stroke = Brushes.White, StrokeThickness = 1.4
            });
            if (display != "icons") content.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
            button.Content = content;
        }
        FitNavigation();
    }

    private void FitNavigation()
    {
        // Linux also has an Applications tab. Keep the chosen labels and
        // icons visible together instead of dropping a tab on smaller screens.
        var width = ClientSize.Width > 0 ? ClientSize.Width : Width;
        var narrow = width < 1320;
        var compact = width < 820;
        var stacked = narrow && _navigationDisplay == "both";
        foreach (var item in NavigationButtons.Children)
        {
            if (item is not RadioButton { Content: StackPanel content } button) continue;
            button.Padding = stacked ? new Thickness(compact ? 6 : 8, 6) : new Thickness(narrow ? 8 : 12, 10);
            button.MinWidth = stacked ? (compact ? 64 : 72) : 44;
            button.MinHeight = 44;
            content.Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal;
            content.Spacing = stacked ? 4 : 8;
            foreach (var child in content.Children)
                if (child is TextBlock label) label.FontSize = stacked ? (compact ? 11.5 : 12) : 13.5;
        }
    }

    private void Nav_Checked(object? sender, RoutedEventArgs e)
    {
        // IsCheckedChanged fires for the entry being left as well as the one being
        // entered; acting on both let the old page overwrite the new one.
        if (PageHost == null || sender is not RadioButton { IsChecked: true, Tag: string page }) return;
        PageHost.Content = page switch
        {
            "tunnels" => new TunnelsView(),
            "apps" => new AppsView(),
            "rules" => new RulesView(),
            "configs" => new ConfigsView(),
            "conns" => new ConnectionsView(),
            "settings" => new SettingsView(),
            "logs" => new LogsView(),
            "autostart" => new AutostartView(),
            _ => new HomeView(),
        };
    }
}
