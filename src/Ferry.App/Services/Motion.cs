using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace Ferry.App.Services;

/// <summary>The little that moves: what is pressed gives way, and what comes rises into place. None of it with Windows' "animation effects" off.</summary>
public static class Motion
{
    // a press takes this much off each side, whatever the size: a share of it would be a lot on a wide card
    private const float PressedBy = 1.5f;
    private const float RiseFrom = 10;
    private static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan Calm = TimeSpan.FromMilliseconds(260);

    private static readonly UISettings Windows = new();
    private static readonly PointerEventHandler Pressed = (sender, _) => Press((UIElement)sender, down: true);
    private static readonly PointerEventHandler Released = (sender, _) => Press((UIElement)sender, down: false);

    /// <summary>It gives way a little while it is pressed.</summary>
    public static readonly DependencyProperty PressesProperty =
        DependencyProperty.RegisterAttached("Presses", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnPressesChanged));

    /// <summary>It rises into place each time it is shown.</summary>
    public static readonly DependencyProperty ArrivesProperty =
        DependencyProperty.RegisterAttached("Arrives", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnArrivesChanged));

    /// <summary>It fades each time it is hidden.</summary>
    public static readonly DependencyProperty LeavesProperty =
        DependencyProperty.RegisterAttached("Leaves", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnLeavesChanged));

    public static bool IsOn => Windows.AnimationsEnabled;

    public static bool GetPresses(DependencyObject element) => (bool)element.GetValue(PressesProperty);

    public static void SetPresses(DependencyObject element, bool value) => element.SetValue(PressesProperty, value);

    public static bool GetArrives(DependencyObject element) => (bool)element.GetValue(ArrivesProperty);

    public static void SetArrives(DependencyObject element, bool value) => element.SetValue(ArrivesProperty, value);

    public static bool GetLeaves(DependencyObject element) => (bool)element.GetValue(LeavesProperty);

    public static void SetLeaves(DependencyObject element, bool value) => element.SetValue(LeavesProperty, value);

    /// <summary>A part that both have moves from where it is in one to where it is in the other.</summary>
    /// <param name="part">its name in their template</param>
    public static void Slide(FrameworkElement from, FrameworkElement to, string part)
    {
        if (!IsOn || !from.IsLoaded || !to.IsLoaded || from.ActualHeight <= 0 || to.ActualHeight <= 0)
            return;
        if (VisualTree.Descendants<FrameworkElement>(to).FirstOrDefault(element => element.Name == part) is not { } moved)
            return;
        var away = from.TransformToVisual(to).TransformPoint(default);
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Target = nameof(UIElement.Translation);
        slide.InsertKeyFrame(0, new Vector3((float)away.X, (float)away.Y, 0));
        slide.InsertKeyFrame(1, Vector3.Zero, Ease(compositor));
        slide.Duration = Calm;
        moved.StartAnimation(slide);
    }

    /// <summary>It fades in and rises the last bit to where it is.</summary>
    public static void Arrive(UIElement element)
    {
        if (!IsOn)
            return;
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Target = nameof(UIElement.Opacity);
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, (float)element.Opacity);
        fade.Duration = Calm;
        element.StartAnimation(fade);
        var rise = compositor.CreateVector3KeyFrameAnimation();
        rise.Target = nameof(UIElement.Translation);
        rise.InsertKeyFrame(0, element.Translation + new Vector3(0, RiseFrom, 0));
        rise.InsertKeyFrame(1, element.Translation, Ease(compositor));
        rise.Duration = Calm;
        element.StartAnimation(rise);
    }

    /// <summary>Fast, then settling.</summary>
    public static CompositionEasingFunction Ease(Compositor compositor) => compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1));

    private static void OnPressesChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not UIElement element)
            return;
        if (e.NewValue is true)
        {
            // also those a button has dealt with
            element.AddHandler(UIElement.PointerPressedEvent, Pressed, handledEventsToo: true);
            element.AddHandler(UIElement.PointerReleasedEvent, Released, handledEventsToo: true);
            element.AddHandler(UIElement.PointerCaptureLostEvent, Released, handledEventsToo: true);
            element.AddHandler(UIElement.PointerCanceledEvent, Released, handledEventsToo: true);
        }
        else
        {
            element.RemoveHandler(UIElement.PointerPressedEvent, Pressed);
            element.RemoveHandler(UIElement.PointerReleasedEvent, Released);
            element.RemoveHandler(UIElement.PointerCaptureLostEvent, Released);
            element.RemoveHandler(UIElement.PointerCanceledEvent, Released);
        }
    }

    private static void Press(UIElement element, bool down)
    {
        var size = element.ActualSize;
        if (!IsOn || size.X <= 0 || size.Y <= 0)
            return;
        element.CenterPoint = new Vector3(size / 2, 0);
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.Target = nameof(UIElement.Scale);
        var by = down ? 1 - 2 * PressedBy / Math.Max(size.X, size.Y) : 1;
        scale.InsertKeyFrame(1, new Vector3(by, by, 1), Ease(compositor));
        scale.Duration = down ? Quick : Calm;
        element.StartAnimation(scale);
    }

    private static void OnLeavesChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not UIElement element)
            return;
        if (e.NewValue is not true || !IsOn)
        {
            ElementCompositionPreview.SetImplicitHideAnimation(element, null);
            return;
        }
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        fade.InsertKeyFrame(1, 0);
        fade.Duration = Quick;
        ElementCompositionPreview.SetImplicitHideAnimation(element, fade);
    }

    private static void OnArrivesChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is UIElement element)
            element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
            {
                if (element.Visibility == Visibility.Visible)
                    Arrive(element);
            });
    }
}
