using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace Ferry.App.Services;

/// <summary>What fills a card from its left as far as something has come: a wash behind the card's words, which glides as it grows.</summary>
public sealed partial class Level : Grid
{
    private static readonly TimeSpan Glide = TimeSpan.FromMilliseconds(600);

    private readonly Border _fill = new();
    private bool _settled = true; // false while it changes hands
    private readonly InsetClip _rest; // what isn't filled is cut off: a clip moves without the card being laid out again

    public Level()
    {
        var visual = ElementCompositionPreview.GetElementVisual(_fill);
        visual.Clip = _rest = visual.Compositor.CreateInsetClip();
        Children.Add(_fill);
        IsHitTestVisible = false;
        Warns = false;
        SizeChanged += (_, _) => Show(glides: false);
    }

    /// <summary>How full, from 0 to 1 and held there.</summary>
    public double Share
    {
        get;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (value == field)
                return;
            field = value;
            Show(glides: true);
        }
    }

    /// <summary>What it is the level of: a row that is used again for another file is at once where that one is.</summary>
    public object? Of
    {
        get;
        set
        {
            if (Equals(field, value))
                return;
            field = value;
            _settled = false;
            Show(glides: false);
            DispatcherQueue.TryEnqueue(() => _settled = true); // its share follows before that
        }
    }

    /// <summary>In amber: this full is worth a look.</summary>
    public bool Warns
    {
        get;
        set
        {
            field = value;
            Restyle();
        }
    }

    /// <summary>It is a slim line, in a colour that shows on one.</summary>
    public bool IsLine
    {
        get;
        set
        {
            field = value;
            Restyle();
        }
    }

    // a style, so it follows the theme
    private void Restyle() => _fill.Style = (Style)Application.Current.Resources[(IsLine, Warns) switch
    {
        (false, false) => "LevelFillStyle",
        (false, true) => "LevelWarnsStyle",
        (true, false) => "LevelLineStyle",
        (true, true) => "LevelLineWarnsStyle",
    }];

    /// <summary>A colour of its own; null for the one of its style.</summary>
    public Brush? Fill
    {
        get;
        set
        {
            field = value;
            if (value is null)
                _fill.ClearValue(Border.BackgroundProperty);
            else
                _fill.Background = value;
        }
    }

    private void Show(bool glides)
    {
        var right = (float)(ActualWidth * (1 - Share));
        if (!glides || !_settled || !IsLoaded || !Motion.IsOn)
        {
            _rest.StopAnimation(nameof(InsetClip.RightInset));
            _rest.RightInset = right;
            return;
        }
        var glide = _rest.Compositor.CreateScalarKeyFrameAnimation();
        glide.InsertKeyFrame(1, right, Motion.Ease(_rest.Compositor));
        glide.Duration = Glide;
        _rest.StartAnimation(nameof(InsetClip.RightInset), glide);
    }
}
