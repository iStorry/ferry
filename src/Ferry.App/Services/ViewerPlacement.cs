using System.Globalization;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Ferry.App.Services;

/// <summary>
/// Where the viewer's window is, remembered in the settings file's app state from one viewer to the next. It is followed
/// while the window is open, as full screen and minimized are not places to open it again at.
/// </summary>
internal sealed class ViewerPlacement
{
    private const string Key = "viewerWindow";
    private const int MinWidth = 400;
    private const int MinHeight = 300;
    private static readonly SizeInt32 DefaultSize = new(1100, 760);

    private readonly AppWindow _window;
    private readonly AppServices _app;

    // where it was last when neither maximized, minimized nor in full screen
    private RectInt32 _bounds;
    private bool _maximized;

    /// <summary>Put the window where the last one was, if that is still on a screen, and follow it from there.</summary>
    public ViewerPlacement(AppWindow window, AppServices app)
    {
        (_window, _app) = (window, app);
        if (Parse(app.State(Key)) is var (bounds, maximized) && DisplayArea.GetFromRect(bounds, DisplayAreaFallback.None) is not null)
        {
            // there first, then the size: going to a screen with another scale may change the size on the way
            window.Move(new PointInt32(bounds.X, bounds.Y));
            window.MoveAndResize(bounds);
            (_bounds, _maximized) = (bounds, maximized);
            if (maximized && window.Presenter is OverlappedPresenter presenter)
                presenter.Maximize();
        }
        else
        {
            window.Resize(DefaultSize);
            _bounds = Current();
        }
        window.Changed += OnChanged;
    }

    /// <summary>Keep it for the next viewer.</summary>
    public void Save() =>
        _app.SetState(Key, string.Join(',', new[] { _bounds.X, _bounds.Y, _bounds.Width, _bounds.Height, _maximized ? 1 : 0 }
            .Select(number => number.ToString(CultureInfo.InvariantCulture))));

    private static (RectInt32 Bounds, bool Maximized)? Parse(string? saved)
    {
        if (saved?.Split(',') is not [var x, var y, var w, var h, var maximized]
            || !int.TryParse(x, CultureInfo.InvariantCulture, out var left) || !int.TryParse(y, CultureInfo.InvariantCulture, out var top)
            || !int.TryParse(w, CultureInfo.InvariantCulture, out var width) || !int.TryParse(h, CultureInfo.InvariantCulture, out var height))
            return null;
        return (new RectInt32(left, top, Math.Max(width, MinWidth), Math.Max(height, MinHeight)), maximized == "1");
    }

    private RectInt32 Current() => new(_window.Position.X, _window.Position.Y, _window.Size.Width, _window.Size.Height);

    private void OnChanged(AppWindow sender, AppWindowChangedEventArgs e)
    {
        if (!(e.DidPositionChange || e.DidSizeChange || e.DidPresenterChange) || sender.Presenter is not OverlappedPresenter presenter)
            return;
        var now = Current();
        var screen = DisplayArea.GetFromRect(now, DisplayAreaFallback.Nearest);
        switch (presenter.State)
        {
            // on its way into or out of full screen it may still fill the screen
            case OverlappedPresenterState.Restored when now.Width < screen.OuterBounds.Width || now.Height < screen.OuterBounds.Height:
                (_bounds, _maximized) = (now, false);
                break;
            case OverlappedPresenterState.Maximized:
                _maximized = true;
                // maximized on another screen than it was on: that is the one to open on
                if (DisplayArea.GetFromRect(_bounds, DisplayAreaFallback.Nearest).DisplayId.Value != screen.DisplayId.Value)
                    _bounds = new RectInt32(screen.WorkArea.X, screen.WorkArea.Y, Math.Min(_bounds.Width, screen.WorkArea.Width),
                                            Math.Min(_bounds.Height, screen.WorkArea.Height));
                break;
        }
    }
}
