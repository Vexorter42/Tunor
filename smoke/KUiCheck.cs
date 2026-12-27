using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tunor.Desktop;
using Tunor.Desktop.Views;
using Tunor.Services;

namespace Tunor.Smoke;

internal static class KUiCheck
{
    internal static int Run(string output)
    {
        output = Path.GetFullPath(output);
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new InvalidOperationException("Use a new output folder");
        Directory.CreateDirectory(output);
        var root = Path.GetDirectoryName(Assembly.GetEntryAssembly()!.Location)!;
        if (!root.Contains(Path.Combine("smoke", "bin")) && !File.Exists(Path.Combine(root, ".k-ui-fixture")))
            throw new InvalidOperationException("Test output only");
        var profile = root;
        if (OperatingSystem.IsLinux())
        {
            var config = Path.Combine(output, "private-config");
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", config);
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(output, "private-data"));
            profile = Path.Combine(config, "tunor");
            Directory.CreateDirectory(profile);
        }
        else if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home != Environment.GetEnvironmentVariable("TUNOR_UI_FIXTURE_HOME"))
                throw new InvalidOperationException("Launch with a private HOME and TUNOR_UI_FIXTURE_HOME");
            profile = Path.Combine(home, "Library", "Application Support", "Tunor");
            Directory.CreateDirectory(profile);
        }
        File.WriteAllText(Path.Combine(profile, "settings.json"), """
            {"accept":true,"tun":false,"proxy":false,"autoCheckUpdates":false,"autoUpdateLists":false,
             "healthNotify":false,"tutorialPassed":2147483647,"lastSeenVersion":"2.5.0","navigationDisplay":"both"}
            """);
        var count = 0;
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .AfterSetup(_ =>
            {
                var window = new MainWindow();
                try
                {
                    window.Show();
                    foreach (var mode in new[] { "both", "icons", "text" })
                    foreach (var width in new[] { 740, 860, 1024, 1440 })
                    {
                        window.ApplyNavigationDisplay(mode);
                        window.Width = width;
                        window.Height = 720;
                        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                        if (Math.Abs(window.ClientSize.Width - width) > 1) throw new Exception("Requested client width was clamped");
                        var nav = window.GetVisualDescendants().OfType<RadioButton>()
                            .Where(button => button.GroupName == "nav" && button.IsVisible).ToArray();
                        if (nav.Length != 9) throw new Exception("A stable navigation target was lost");
                        foreach (var button in nav)
                        {
                            if (button.Bounds.Width < 40 || button.Bounds.Height < 40) throw new Exception("Small navigation target");
                            if (string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(button)))
                                throw new Exception("Navigation has no accessible name");
                            var content = (StackPanel)button.Content!;
                            if (content.Children.OfType<TextBlock>().Any() != (mode != "icons") ||
                                content.Children.OfType<Avalonia.Controls.Shapes.Path>().Any() != (mode != "text"))
                                throw new Exception("Navigation display preference ignored");
                            if (mode != "text")
                            {
                                var origin = button.TranslatePoint(default, window)!.Value;
                                if (origin.X < -1 || origin.X + button.Bounds.Width > width + 1)
                                    {
                                        Console.WriteLine(JsonSerializer.Serialize(nav.Select(item => new {
                                            item.Name, bounds = item.Bounds.ToString(),
                                            origin = item.TranslatePoint(default, window).ToString(),
                                            padding = item.Padding.ToString(),
                                            orientation = ((StackPanel)item.Content!).Orientation.ToString(),
                                            fonts = ((StackPanel)item.Content!).Children.OfType<TextBlock>().Select(text => text.FontSize)
                                        })));
                                        using var failure = window.CaptureRenderedFrame();
                                        failure?.Save(Path.Combine(output, "overflow.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                                        throw new Exception($"Navigation overflow at {width} in {mode}: {button.Name}");
                                    }
                            }
                        }
                        if (mode == "both")
                        {
                            using var frame = window.CaptureRenderedFrame() ?? throw new Exception("No rendered frame");
                            frame.Save(Path.Combine(output, $"desktop-home-{width}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                        }
                        count++;
                    }
                    window.Width = 1024;
                    var home = (HomeView)window.FindControl<ContentControl>("PageHost")!.Content!;
                    window.ApplyNavigationDisplay("both");
                    var applyState = typeof(HomeView).GetMethod("ApplyActionState", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    foreach (var width in new[] { 740, 1440 })
                    foreach (var state in new[] { "stopped", "running", "elevated" })
                    {
                        window.Width = width;
                        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                        applyState.Invoke(home, new object[] { state != "stopped", state == "elevated" });
                        home.FindControl<TextBlock>("StateText")!.Text = state == "elevated" ? "Запущен — с правами администратора" : state == "running" ? "Запущен" : "Остановлен";
                        home.FindControl<Avalonia.Controls.Shapes.Ellipse>("StateDot")!.Fill = state == "stopped" ? Brushes.IndianRed : Brushes.LimeGreen;
                        window.UpdateLayout();
                        var active = home.FindControl<Button>(state == "elevated" ? "BtnStopElevated" : "BtnStart")!;
                        var card = home.FindControl<Border>("MainStatusCard")!;
                        var details = home.FindControl<Expander>("ConnectionDetails")!;
                        var origin = active.TranslatePoint(default, card)!.Value;
                        if (Math.Abs(active.Bounds.Width - 280) > 1 || Math.Abs(origin.X + 140 - card.Bounds.Width / 2) > 1)
                            throw new Exception("Home action is not centered at a consistent width");
                        if (Math.Abs(details.Bounds.Width - card.Bounds.Width) > 1) throw new Exception("Disclosure width differs from card");
                        if (state == "elevated" && home.FindControl<Button>("BtnStart")!.IsVisible) throw new Exception("Duplicate stop action");
                        using var frame = window.CaptureRenderedFrame()!;
                        frame.Save(Path.Combine(output, $"desktop-{state}-{width}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    }
                    var disclosure = home.FindControl<Expander>("ConnectionDetails")!;
                    var toggle = disclosure.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single();
                    toggle.IsChecked = true; Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                    if (!disclosure.IsExpanded || !home.FindControl<TextBlock>("RightsText")!.IsEffectivelyVisible) throw new Exception("Disclosure does not open");
                    toggle.IsChecked = false; Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                    if (disclosure.IsExpanded) throw new Exception("Disclosure does not close");
                    window.Width = 1024;
                    window.FindControl<RadioButton>("SettingsNav")!.IsChecked = true;
                    Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                    var page = (SettingsView)window.FindControl<ContentControl>("PageHost")!.Content!;
                    var combo = page.FindControl<ComboBox>("NavigationDisplay")!;
                    var canary = Path.Combine(Paths.BuildDir, "config.json");
                    Directory.CreateDirectory(Paths.BuildDir);
                    File.WriteAllText(canary, "network-config-canary");
                    var before = JsonSerializer.SerializeToNode(SettingsService.Load())!.AsObject();
                    foreach (var mode in new[] { "icons", "text", "both" })
                    {
                        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().Single(item => (string?)item.Tag == mode);
                        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                        if (SettingsService.Load().NavigationDisplay != mode) throw new Exception("Preference not persisted");
                        if (File.ReadAllText(canary) != "network-config-canary") throw new Exception("UI preference regenerated network config");
                        var after = JsonSerializer.SerializeToNode(SettingsService.Load())!.AsObject();
                        before.Remove("NavigationDisplay"); before.Remove("navigationDisplay");
                        after.Remove("NavigationDisplay"); after.Remove("navigationDisplay");
                        if (!System.Text.Json.Nodes.JsonNode.DeepEquals(before, after)) throw new Exception("Network settings changed");
                    }
                    using (var frame = window.CaptureRenderedFrame()!) frame.Save(Path.Combine(output, "desktop-settings.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    foreach (var name in new[] { "HomeNav", "RulesNav", "AppsNav", "ConnectionsNav", "SettingsNav", "TunnelsNav", "ConfigsNav", "LogsNav", "AutostartNav" })
                    {
                        var nav = window.FindControl<RadioButton>(name)!; nav.IsChecked = true;
                        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                        if (window.FindControl<ContentControl>("PageHost")!.Content == null) throw new Exception("Missing page " + name);
                    }
                    File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new {
                        passed = true, layouts = count, navigationTargets = 9, navigationModes = 3,
                        settingsPersisted = true, networkConfigUnchanged = true, backendStarted = false,
                        rendering = "Avalonia Skia headless", nativeMacTested = false
                    }, new JsonSerializerOptions { WriteIndented = true }));
                }
                finally { window.Close(); }
            }).SetupWithoutStarting();
        Console.WriteLine("k_ui_desktop=pass layouts=" + count + " no_vpn=true");
        return 0;
    }
}
