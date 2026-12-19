using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Vectorier.Models.Scene;

/// <summary>
/// Editor-only annotation. It is not game data: it is saved as an XML comment
/// (&lt;!--Vectorier.Comment ...--&gt;) inside its parent's Content, which the game ignores.
/// </summary>
public sealed partial class CommentElement : SceneElement
{
    public const double DefaultTextSize = 1;

    public override ElementType Type => ElementType.Comment;
    public override bool LayerEditable => false;
    public override bool SupportsDynamics => false;

    [ObservableProperty] private double _textSize = DefaultTextSize;
    [ObservableProperty] private bool _bold;
    [ObservableProperty] private Color _textColor = Colors.Black;

    protected override SceneElement CreateEmpty() => new CommentElement();

    protected override void CopyTo(SceneElement target)
    {
        base.CopyTo(target);
        var t = (CommentElement)target;
        t.TextSize = TextSize;
        t.Bold = Bold;
        t.TextColor = TextColor;
    }
}
