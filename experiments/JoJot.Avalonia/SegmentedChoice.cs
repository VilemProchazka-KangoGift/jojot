using Avalonia;
using Avalonia.Controls;

namespace JoJot.AvaloniaExperiment;

internal sealed class SegmentedChoice : Grid
{
    internal SegmentedChoice((string Value, string Label)[] choices, string selected,
        Func<string, Task> save, Action<Exception> onError, bool disableSelected = false)
    {
        Margin = new Thickness(0, 0, 0, 16);
        for (var index = 0; index < choices.Length; index++)
        {
            var (value, label) = choices[index];
            var button = new Button { Content = label, Classes = { "panelButton", "segment" } };
            button.Classes.Set("first", index == 0);
            button.Classes.Set("last", index == choices.Length - 1);
            ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            SetColumn(button, index);
            Children.Add(button);
            button.Click += async (_, _) =>
            {
                try
                {
                    await save(value);
                    Select(value);
                }
                catch (Exception ex) { onError(ex); }
            };
        }
        Select(selected);

        void Select(string value)
        {
            for (var i = 0; i < choices.Length; i++)
            {
                var active = choices[i].Value == value;
                var button = (Button)Children[i];
                button.Classes.Set("active", active);
                button.IsEnabled = !disableSelected || !active;
            }
        }
    }
}
