using System.Numerics;
using Ferry.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ferry.App.Pages;

/// <summary>What rises behind a page as its steps are done, with a wave on top.</summary>
public sealed partial class Water : UserControl
{
    // what the wave takes over the water: with nothing filled it is out of sight too
    private const float Wave = 24;
    private static readonly TimeSpan Rising = TimeSpan.FromMilliseconds(500);

    public Water() => InitializeComponent();

    /// <summary>How high it stands, from 0 to 1.</summary>
    public double Level
    {
        get;
        set
        {
            field = value;
            Show(rises: true);
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Show(rises: false);

    private void Show(bool rises)
    {
        Body.TranslationTransition = rises && IsLoaded && Motion.IsOn ? new Vector3Transition { Duration = Rising } : null;
        Body.Translation = new Vector3(0, ((float)ActualHeight + Wave) * (float)(1 - Level), 0);
    }
}
