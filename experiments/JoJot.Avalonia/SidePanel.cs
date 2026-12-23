using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace JoJot.AvaloniaExperiment;

/// <summary>One scrolling body with optional controls fixed above and below it.</summary>
internal sealed class SidePanel : DockPanel
{
    internal StackPanel Body { get; }
    internal ScrollViewer Scroller { get; }

    internal SidePanel(string title, Button close, int inset, int spacing)
    {
        Margin = new Thickness(inset);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock
        {
            Text = title, FontWeight = FontWeight.SemiBold, FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        });
        SetDock(header, Dock.Top);
        Children.Add(header);

        Body = new StackPanel { Spacing = spacing, Margin = new Thickness(0, 0, 22, 0) };
        Scroller = new ScrollViewer
        {
            // Extend only the scroller into the padding, aligning its rail with the editor.
            Margin = new Thickness(0, 0, 6 - inset, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = Body,
        };
        Children.Add(Scroller);
    }

    internal void SetFixedSections(Control filters, Control footer)
    {
        SetDock(filters, Dock.Top);
        SetDock(footer, Dock.Bottom);
        Children.Insert(Children.Count - 1, filters);
        Children.Insert(Children.Count - 1, footer);
    }
}
