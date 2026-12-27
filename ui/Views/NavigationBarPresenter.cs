using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Tunor.Views;

// Presentation only. Keeping this separate allows rendering without constructing
// MainWindow, whose normal startup also manages the installed autostart task.
internal static class NavigationBarPresenter
{
    internal static void Apply((RadioButton Button, string Title, string Icon)[] items, string display, double width)
    {
        display = display is "icons" or "text" ? display : "both";
        foreach (var (button, title, icon) in items)
        {
            button.ToolTip = title;
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (display != "text") content.Children.Add(new TextBlock { Text = icon,
                FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16,
                VerticalAlignment = VerticalAlignment.Center });
            if (display != "icons") content.Children.Add(new TextBlock { Text = title,
                VerticalAlignment = VerticalAlignment.Center });
            button.Content = content;
        }
        var buttons = new List<RadioButton>();
        foreach (var item in items) buttons.Add(item.Button);
        Fit(buttons, display, width);
    }

    internal static void Fit(IEnumerable<RadioButton> buttons, string display, double width)
    {
        var stacked = display == "both" && width > 0 && width < 1040;
        foreach (var button in buttons)
        {
            if (button.Content is not StackPanel content) continue;
            button.Padding = stacked ? new Thickness(8, 6, 8, 6) : new Thickness(12, 10, 12, 10);
            button.MinWidth = stacked ? 72 : 44;
            button.MinHeight = 44;
            content.Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal;
            if (display == "both" && content.Children.Count == 2 && content.Children[1] is TextBlock label)
            {
                label.FontSize = stacked ? 12 : 13.5;
                label.Margin = stacked ? new Thickness(0, 4, 0, 0) : new Thickness(8, 0, 0, 0);
                label.HorizontalAlignment = HorizontalAlignment.Center;
            }
        }
    }
}
