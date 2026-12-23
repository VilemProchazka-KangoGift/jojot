using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using JoJot.Resources;
using JoJot.ViewModels;

namespace JoJot.AvaloniaExperiment;

internal sealed class FontSizeControl : Grid
{
    private readonly Button _decrease;
    private readonly Button _increase;
    private readonly Button _reset;
    private readonly TextBlock _value = new()
    {
        Width = 48, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = FontWeight.SemiBold,
    };
    private int _size;

    internal FontSizeControl(int size, Func<int, Task> change, IResourceDictionary resources)
    {
        Button FontButton(string glyph, string label, Func<Task> click)
        {
            var button = new Button
            {
                Classes = { "iconButton" }, Focusable = true,
                Content = new global::Avalonia.Controls.Shapes.Path
                {
                    Classes = { "noteGlyph" }, Data = (Geometry)resources[glyph]!, StrokeThickness = 1.5,
                },
            };
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
            button.Click += async (_, _) => await click();
            return button;
        }

        _decrease = FontButton("FontDecreaseGlyph", Strings.Help_FontDecrease, () => change(-1));
        _increase = FontButton("FontIncreaseGlyph", Strings.Help_FontIncrease, () => change(1));
        _reset = FontButton("FontResetGlyph", Strings.Help_FontReset, () => change(MainWindowViewModel.FontSizeDefault - _size));
        SetSize(size);
        var stepper = new Border
        {
            Classes = { "fontStepper" },
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _decrease, _value, _increase } },
        };
        ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto");
        ColumnSpacing = 6;
        Margin = new Thickness(0, 0, 0, 16);
        SetColumn(stepper, 1);
        SetColumn(_reset, 2);
        Children.Add(new TextBlock
        {
            Text = Strings.Pref_FontSize, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        });
        Children.Add(stepper);
        Children.Add(_reset);
    }

    internal void SetSize(int size)
    {
        _size = size;
        _value.Text = $"{MainWindowViewModel.FontSizePercent(size)}%";
        _decrease.IsEnabled = size > MainWindowViewModel.FontSizeMin;
        _increase.IsEnabled = size < MainWindowViewModel.FontSizeMax;
        _reset.IsEnabled = size != MainWindowViewModel.FontSizeDefault;
    }
}
