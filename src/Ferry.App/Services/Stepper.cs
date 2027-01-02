using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Ferry.App.Services;

/// <summary>A whole number between a button for one less and one for one more; it can be typed over too.</summary>
public sealed partial class Stepper : UserControl
{
    private const long MostShown = 16;

    private readonly long _least;
    private readonly long _most;
    private readonly TextBox _box;
    private readonly Button _less;
    private readonly Button _more;
    private long _value;

    /// <param name="name">what it is a number of, for a screen reader</param>
    public Stepper(string name, long value, long least, long most)
    {
        (_least, _most, _value) = (least, most, value);
        _less = Step("\uE738", $"{name}: less", -1);
        _more = Step("\uE710", $"{name}: more", 1);
        _box = new TextBox
        {
            TextAlignment = TextAlignment.Center,
            MinWidth = 64,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Text = Words(value),
        };
        AutomationProperties.SetName(_box, name);
        _box.LostFocus += (_, _) => Take(_box.Text);
        _box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
                Take(_box.Text);
            else if (e.Key is VirtualKey.Up or VirtualKey.Down)
                Set(_value + (e.Key == VirtualKey.Up ? 1 : -1));
            else
                return;
            e.Handled = true;
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        row.Children.Add(_less);
        row.Children.Add(_box);
        row.Children.Add(_more);
        Content = row;
        ShowEnds();
    }

    /// <summary>The user gave another number.</summary>
    public event Action<long>? Changed;

    /// <summary>How far along it is, for a card to be filled as far; null when there is no end to it worth showing.</summary>
    public double? Share => _most <= MostShown ? (double)_value / _most : null;

    private static string Words(long value) => value.ToString(CultureInfo.InvariantCulture);

    private Button Step(string glyph, string name, int by)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["RoundButtonStyle"],
            Content = new FontIcon { Glyph = glyph, FontSize = 13 },
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => Set(_value + by);
        return button;
    }

    private void Take(string text)
    {
        if (long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            Set(value);
        else
            _box.Text = Words(_value); // not a number: as it was
    }

    private void Set(long value)
    {
        value = Math.Clamp(value, _least, _most);
        _box.Text = Words(value);
        if (value == _value)
            return;
        _value = value;
        ShowEnds();
        Changed?.Invoke(value);
    }

    private void ShowEnds() => (_less.IsEnabled, _more.IsEnabled) = (_value > _least, _value < _most);
}
