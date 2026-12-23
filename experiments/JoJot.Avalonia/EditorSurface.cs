using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;

namespace JoJot.AvaloniaExperiment;

/// <summary>Template parts shared by hit testing, scrolling, selection and find overlays.</summary>
internal sealed class EditorSurface
{
    private readonly TextBox _editor;
    private TextPresenter? _presenter;
    private ScrollViewer? _scroll;

    internal EditorSurface(TextBox editor)
    {
        _editor = editor;
        editor.TemplateApplied += (_, args) =>
        {
            _presenter = args.NameScope.Find<TextPresenter>("PART_TextPresenter");
            _scroll = args.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
        };
    }

    // The fallback also covers templates that have already been applied.
    internal TextPresenter? Presenter => _presenter ??= _editor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
    internal ScrollViewer? Scroll => _scroll ??= _editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    internal (int Start, int Length) Selection =>
        (Math.Min(_editor.SelectionStart, _editor.SelectionEnd), Math.Abs(_editor.SelectionEnd - _editor.SelectionStart));

    // Layout and translation change on edits, wrapping, zoom and scroll. Never cache either.
    internal (TextLayout Layout, Point Origin)? LayoutRelativeTo(Visual overlay) =>
        Presenter is { } presenter && presenter.TranslatePoint(default, overlay) is { } origin
            ? (presenter.TextLayout, origin) : null;

    internal static bool IsScrollBarEvent(object? source) =>
        (source as Visual)?.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null;
}
