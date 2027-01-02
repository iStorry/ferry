using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ferry.App.Services;

/// <summary>A switch, which says by itself whether it is on, with words to its left only where they say more than that.</summary>
public sealed partial class LabeledSwitch : UserControl
{
    private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleSwitch _switch = new()
    {
        OnContent = "",
        OffContent = "",
        MinWidth = 0,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, -12, 0), // the gap it keeps for words it doesn't have here, or its edge is short of the buttons beside it
    };

    public LabeledSwitch()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(_label);
        row.Children.Add(_switch);
        Content = row;
        ShowLabel();
        _switch.Toggled += (_, e) => Toggled?.Invoke(this, e);
    }

    public event RoutedEventHandler? Toggled;

    public bool IsOn
    {
        get => _switch.IsOn;
        set => _switch.IsOn = value;
    }

    /// <summary>Says what the switch does, on or off.</summary>
    public string? Caption
    {
        get;
        set
        {
            field = value;
            ShowLabel();
        }
    }

    /// <summary>What a screen reader calls the switch.</summary>
    public string AccessibleName
    {
        get => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(_switch);
        set => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_switch, value);
    }

    /// <summary>The switch itself is this one's, which is what has the focus.</summary>
    public bool Holds(ToggleSwitch it) => it == _switch;

    private void ShowLabel()
    {
        _label.Text = Caption ?? "";
        _label.Visibility = Caption is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
