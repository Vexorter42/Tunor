using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;

internal static class Program
{
    private static readonly string[] Names = { "NavHome", "NavRules", "NavApps", "NavConnections", "NavSettings", "NavConfigs", "NavLogs", "NavAutostart" };
    private static readonly string[] Titles = { "Главная", "Правила", "Приложения", "Соединения", "Настройки", "Конфиги", "Логи", "Автозапуск" };
    private static readonly string[] Icons = { "\uE80F", "\uE8AB", "\uE71D", "\uE774", "\uE713", "\uE8B7", "\uE8A5", "\uE823" };

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("REPO OUTPUT");
        var source = Path.GetFullPath(args[0]); var output = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(output);
        var data = Path.GetDirectoryName(Assembly.GetEntryAssembly()!.Location)!;
        if (!data.Contains(Path.Combine("smoke-wpf", "bin"))) throw new InvalidOperationException("Test output only");
        File.WriteAllText(Path.Combine(data, "settings.json"), "{\"accept\":true,\"tun\":false,\"proxy\":false,\"navigationDisplay\":\"both\"}");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Tunor;component/Styles/Theme.xaml", UriKind.Relative) });
        var window = (Window)Markup(Path.Combine(source, "ui/MainWindow.xaml"));
        // Real markup and presenter, without MainWindow's task/network startup.
        var asm = typeof(Tunor.Views.SettingsPage).Assembly;
        var chrome = asm.GetTypes().Single(type => type.Name == "FrameChrome");
        chrome.GetMethod("Apply", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { window });
        var presenter = asm.GetType("Tunor.Views.NavigationBarPresenter")!.GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic)!;
        var home = (UserControl)Markup(Path.Combine(source, "ui/Views/HomePage.xaml"));
        ((Button)home.FindName("BtnStart")).Content = "Запустить";
        ((Button)home.FindName("BtnStop")).Visibility = Visibility.Collapsed;
        ((TextBlock)home.FindName("RouteSummary")).Text = "Без совпадения с правилами: напрямую";
        ((TextBlock)window.FindName("VersionLabel")).Text = "v2.5.0 · UI preview";
        var host = (ContentControl)window.FindName("PageHost"); host.Content = home;
        var items = Names.Select((name,index) => ((RadioButton)window.FindName(name), Titles[index], Icons[index])).ToArray();
        var count = 0;
        try
        {
            window.Show();
            foreach (var mode in new[] { "both", "icons", "text" })
            foreach (var width in new[] { 800, 960, 1280, 1440 })
            {
                window.Width = width; window.Height = 740;
                presenter.Invoke(null, new object[] { items, mode, (double)width });
                Pump(window);
                foreach (var (button,_,_) in items)
                {
                    if (button.ActualHeight < 40 || button.ActualWidth < 40) throw new Exception("Small target");
                    if (string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(button))) throw new Exception("Missing accessible name");
                    var panel = (StackPanel)button.Content;
                    if (panel.Children.Count != (mode == "both" ? 2 : 1)) throw new Exception("Wrong navigation content");
                    if (mode != "text")
                    {
                        var point = button.TransformToAncestor(window).Transform(new Point());
                        if (point.X < -1 || point.X + button.ActualWidth > width + 1) throw new Exception("Navigation overflow");
                    }
                    if (!button.Focus()) throw new Exception("Navigation cannot receive keyboard focus");
                }
                if (mode == "both") Save(window, Path.Combine(output, $"windows-home-{width}.png"));
                count++;
            }
            foreach (var width in new[] { 800, 1440 })
            {
                window.Width = width; presenter.Invoke(null,new object[] { items,"both",(double)width });
                ((Button)home.FindName("BtnStart")).Content = "Остановить";
                ((Button)home.FindName("BtnStop")).Visibility = Visibility.Visible;
                ((TextBlock)home.FindName("StateText")).Text = "Запущен";
                Pump(window);
                var start = (Button)home.FindName("BtnStart"); var restart = (Button)home.FindName("BtnStop");
                var a = start.TransformToAncestor(window).Transform(new Point()); var b = restart.TransformToAncestor(window).Transform(new Point());
                if (Math.Abs(start.ActualWidth - 280) > 1 || Math.Abs(start.ActualWidth-restart.ActualWidth)>1 || Math.Abs(a.X-b.X)>1)
                    throw new Exception("Home buttons are misaligned");
                Save(window,Path.Combine(output,$"windows-running-{width}.png"));
            }
            var disclosure = (Expander)home.FindName("ConnectionDetails"); disclosure.ApplyTemplate();
            var toggle = (System.Windows.Controls.Primitives.ToggleButton)disclosure.Template.FindName("HeaderButton",disclosure);
            toggle.IsChecked = true; Pump(window); if (!disclosure.IsExpanded) throw new Exception("Disclosure does not open");
            toggle.IsChecked = false; Pump(window); if (disclosure.IsExpanded) throw new Exception("Disclosure does not close");
            if (Tunor.Services.Paths.AppRoot != data) throw new Exception("Unexpected settings root");
            Directory.CreateDirectory(Tunor.Services.Paths.BuildDir);
            var config = Tunor.Services.Paths.ConfigJson; File.WriteAllText(config,"network-config-canary");
            var settings = new Tunor.Views.SettingsPage(); host.Content = settings; Pump(window);
            settings.NavigationDisplayChanged += value => presenter.Invoke(null, new object[] { items, value, window.ActualWidth });
            var combo = (ComboBox)settings.FindName("NavigationDisplay");
            var before = JsonSerializer.SerializeToNode(Tunor.Services.SettingsService.Load())!.AsObject(); before.Remove("navigationDisplay");
            foreach (var mode in new[] { "icons", "text", "both" })
            {
                combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().Single(item => (string)item.Tag == mode); Pump(window);
                if (Tunor.Services.SettingsService.Load().NavigationDisplay != mode) throw new Exception("UI choice not saved");
                var after = JsonSerializer.SerializeToNode(Tunor.Services.SettingsService.Load())!.AsObject(); after.Remove("navigationDisplay");
                if (!System.Text.Json.Nodes.JsonNode.DeepEquals(before,after) || File.ReadAllText(config) != "network-config-canary")
                    throw new Exception("UI choice changed network configuration");
            }
            Save(window,Path.Combine(output,"windows-settings.png"));
            File.WriteAllText(Path.Combine(output,"result.json"),JsonSerializer.Serialize(new {
                passed=true,layouts=count,navigationTargets=8,navigationModes=3,keyboardFocus=true,
                settingsPersisted=true,networkConfigUnchanged=true,normalMainWindowStartupInvoked=false,
                networkHandlersInvoked=false,rendering="real WPF markup and navigation presenter"
            },new JsonSerializerOptions { WriteIndented=true }));
            Console.WriteLine("k_ui_windows=pass layouts="+count+" no_main_startup=true");
        }
        finally { window.Close(); app.Shutdown(); }
        return 0;
    }

    private static object Markup(string path)
    {
        var xml = XDocument.Load(path,LoadOptions.PreserveWhitespace);
        XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var events=new[] {"Click","Checked","Unchecked","SelectionChanged","TextChanged","Loaded","Unloaded","DragEnter","DragOver","DragLeave","Drop","KeyDown"};
        foreach(var node in xml.Descendants())
        {
            node.Attribute(x+"Class")?.Remove();
            foreach(var attr in node.Attributes().ToArray())
                if(events.Contains(attr.Name.LocalName)) attr.Remove();
        }
        xml.Root!.Attribute("Icon")?.Remove();
        var text=xml.ToString(SaveOptions.DisableFormatting).Replace("clr-namespace:Tunor.Views\"","clr-namespace:Tunor.Views;assembly=Tunor\"");
        return XamlReader.Parse(text);
    }
    private static void Pump(Window window)
    {
        window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle); window.UpdateLayout();
    }
    private static void Save(Window window,string path)
    {
        Pump(window);
        var bitmap=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
        bitmap.Render(window);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(path);encoder.Save(file);
    }
}
