using Ferry.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace Ferry.App.Pages;

/// <summary>What the server page draws its figures with.</summary>
public sealed partial class ServerPage
{
    /// <summary>One stretch of the crossing: a speed over a line, which is in dashes that move while data does, and the files at its end.</summary>
    private sealed class Leg(TextBlock speed, TextBlock unit, Line line, Storyboard flow, TextBlock note)
    {
        private const double Size = 20;
        private const double NarrowSize = 15;

        private bool _flowing;

        public void Show(string figure, string unitText, string noteText, bool moving, ElementTheme theme)
        {
            (speed.Text, unit.Text, note.Text) = (figure, unitText, noteText);
            line.Stroke = ThemeBrushes.Get(moving ? ThemeBrushes.Primary : ThemeBrushes.Tertiary, theme);
            if (moving == _flowing)
                return;
            _flowing = moving;
            // in lengths of the line's thickness: dashes of 4 with gaps of 6
            line.StrokeDashArray = moving ? new DoubleCollection { 2, 3 } : new DoubleCollection();
            if (moving && Motion.IsOn)
                flow.Begin();
            else
                flow.Stop();
        }

        public void Stop()
        {
            _flowing = false;
            line.StrokeDashArray = new DoubleCollection();
            flow.Stop();
        }

        /// <summary>In a narrow window: a smaller figure, and no files.</summary>
        public void Fit(bool narrow)
        {
            speed.FontSize = unit.FontSize = narrow ? NarrowSize : Size;
            note.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>One figure of the server's, right now: what it is, the value how far it goes as a slim line, and what there is to say about it.</summary>
    private sealed class Gauge
    {
        private readonly Meter _meter = new() { Margin = new Thickness(0, 8, 0, 8) };
        private readonly TextBlock _value;
        private readonly TextBlock _detail = new()
        {
            Style = (Style)Application.Current.Resources["CaptionMutedStyle"],
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        /// <param name="resources">the page's, with the style for the figure</param>
        public Gauge(string title, ResourceDictionary resources)
        {
            _value = new TextBlock { Text = "…", Style = (Style)resources["GaugeFigureStyle"] };
            var words = new StackPanel { Padding = new Thickness(23, 15, 23, 15) };
            words.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["CaptionMutedStyle"] });
            words.Children.Add(_value);
            words.Children.Add(_meter);
            words.Children.Add(_detail);
            Root = new Border { Style = (Style)Application.Current.Resources["CardStyle"], Padding = default, Child = words };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, title);
        }

        public Border Root { get; }

        /// <param name="share">how far the line goes, from 0 to 1 and held there</param>
        /// <param name="warns">this much is worth a look</param>
        /// <param name="tip">more than the line has room for; the line itself if there is no more</param>
        public void Set(string value, string detail, double share = 0, bool warns = false, string? tip = null)
        {
            (_value.Text, _detail.Text, _meter.Share, _meter.Warns) = (value, detail, share, warns);
            ToolTipService.SetToolTip(_detail, tip ?? detail);
        }
    }
}
