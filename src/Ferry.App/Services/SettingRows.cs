using System.Globalization;
using Ferry.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace Ferry.App.Services;

/// <summary>
/// A setting as a card, with the control its type calls for, saved as it changes: what Settings and a plugin's page both draw.
/// A value set in the environment is shown read-only.
/// </summary>
/// <param name="report">told what wasn't saved and why: a title and a message</param>
/// <param name="rebuild">a change needs the page drawn again</param>
public sealed class SettingRows(AppServices app, Action<string, string> report, Action rebuild)
{
    private static readonly Dictionary<string, string> ChoiceLabels = new()
    {
        ["conservative"] = "Conservative, 2",
        ["balanced"] = "Balanced, 4",
        ["aggressive"] = "Aggressive, 8",
        ["rename"] = "Keep both",
        ["skip"] = "Skip it",
        ["overwrite"] = "Replace it",
        ["System"] = "As Windows",
        ["server"] = "Through the server",
        ["pc"] = "Straight to this PC",
    };

    /// <summary>The page is drawing its controls: what they say as they are set isn't a change.</summary>
    public bool Building { get; set; }

    /// <summary>One thing with its words and its control, as a card.</summary>
    public static Border Card(object title, string description, FrameworkElement? control = null)
    {
        var resources = Application.Current.Resources;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title as FrameworkElement ?? new TextBlock { Text = (string)title, TextWrapping = TextWrapping.Wrap, Style = (Style)resources["CardTitleStyle"] });
        if (description.Length > 0)
            text.Children.Add(new TextBlock { Text = description, Style = (Style)resources["CaptionMutedStyle"] });
        var row = new CardRow();
        row.Children.Add(text);
        if (control is not null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            // what a button says is its name already; an input has only the card's title to go by
            if (title is string name && control is not (Button or Panel) && Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(control).Length == 0)
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, name); // what a screen reader says for it
            row.Children.Add(control);
        }
        var card = new Border { Style = (Style)resources["CardStyle"] };
        if (StepperIn(control) is not { Share: { } share } stepper)
        {
            card.Child = row;
        }
        else
        {
            // filled as far as the number goes, behind the words and out to the card's edges
            var level = new Level { Share = share };
            stepper.Changed += _ => level.Share = stepper.Share ?? 0;
            row.Margin = card.Padding;
            card.Padding = default;
            card.Child = new Grid { Children = { level, row } };
        }
        return card;
    }

    private static Stepper? StepperIn(FrameworkElement? control) =>
        control as Stepper ?? (control as Panel)?.Children.OfType<Stepper>().FirstOrDefault();

    /// <summary>One of a few, each as a pill, with the one chosen in ink.</summary>
    /// <param name="chosen">told the value of the one the user picks</param>
    /// <param name="name">what it is a choice of, for a screen reader</param>
    public static WrapRow Options<T>(IReadOnlyList<(string Words, T Value)> options, T current, bool locked, string name, Action<T> chosen)
    {
        var group = $"Options{Guid.NewGuid():N}";
        var row = new WrapRow { Spacing = 2 };
        foreach (var (words, value) in options)
        {
            var item = new RadioButton
            {
                Style = (Style)Application.Current.Resources["OptionItemStyle"],
                GroupName = group,
                Content = words,
                IsChecked = EqualityComparer<T>.Default.Equals(value, current),
                IsEnabled = !locked,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, $"{name}: {words}");
            item.Click += (_, _) => chosen(value);
            row.Children.Add(item);
        }
        return row;
    }

    /// <summary>This PC or your server.</summary>
    /// <param name="chosen">told whether the server was chosen</param>
    public static WrapRow ModeChoice(bool server, bool locked, Action<bool> chosen) =>
        Options([("This PC", false), ("Your server", true)], server, locked, "Where downloads run", chosen);

    public Border AdvancedRow(SettingKey key)
    {
        var control = Control(key);
        control.VerticalAlignment = VerticalAlignment.Center;
        if (control is not Panel)
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, key.Title);
        if (control is TextBox box)
            box.Width = 200;
        var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        end.Children.Add(control);
        if (app.Settings[key].Source == SettingSource.File)
        {
            var reset = new Button { Content = "Reset", Style = (Style)Application.Current.Resources["PillButtonStyle"], VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(reset, $"Reset {key.Title}");
            reset.Click += (_, _) =>
            {
                Unset(key);
                rebuild();
            };
            end.Children.Add(reset);
        }
        var card = Card(key.Title, app.Settings[key].Source == SettingSource.Environment ? $"{key.Name}, set in the environment" : key.Name, end);
        ToolTipService.SetToolTip(card, key.Help);
        return card;
    }

    public FrameworkElement Control(SettingKey key)
    {
        var value = app.Settings[key];
        var locked = value.Source == SettingSource.Environment;
        FrameworkElement control = key.Type switch
        {
            SettingType.Choice => Choice(key, value.Text, locked),
            SettingType.Boolean => Toggle(key, value.Text),
            SettingType.WholeNumber when key == SettingKey.DownloadThreads => Threads(value.Text),
            SettingType.WholeNumber => Number(key, value.Text, locked),
            SettingType.Folder => Folder(key),
            _ => Text(key, value.Text),
        };
        if (locked && control is Control input)
            input.IsEnabled = false;
        return control;
    }

    private WrapRow Choice(SettingKey key, string current, bool locked) =>
        Options([.. key.Choices.Select(choice => (ChoiceLabels.GetValueOrDefault(choice, choice), choice))], current, locked, key.Title, choice => Set(key, choice));

    private ComboBox Threads(string current)
    {
        var profile = DownloadOptions(app.Settings.Profile);
        var box = new ComboBox { MinWidth = 200 };
        int[] values = [0, 1, 2, 4, 6, 8, 12, 16];
        foreach (var n in values)
            box.Items.Add(new ComboBoxItem { Content = n == 0 ? $"From the profile ({profile})" : n.ToString(CultureInfo.InvariantCulture), Tag = n });
        box.SelectedIndex = Math.Max(0, Array.IndexOf(values, int.Parse(current, CultureInfo.InvariantCulture)));
        box.SelectionChanged += (_, _) =>
        {
            if (!Building && box.SelectedItem is ComboBoxItem { Tag: int n })
                Set(SettingKey.DownloadThreads, n.ToString(CultureInfo.InvariantCulture));
        };
        return box;
    }

    private static int DownloadOptions(Core.Download.DownloadProfile profile) =>
        Core.Download.DownloadOptions.For(profile).Connections;

    private LabeledSwitch Toggle(SettingKey key, string current)
    {
        var toggle = new LabeledSwitch { IsOn = current == "true", AccessibleName = key.Title };
        toggle.Toggled += (_, _) =>
        {
            if (!Building)
                Set(key, toggle.IsOn ? "true" : "false");
        };
        return toggle;
    }

    private Stepper Number(SettingKey key, string current, bool locked)
    {
        var box = new Stepper(key.Title, (long)double.Parse(current, CultureInfo.InvariantCulture), key.Min, Math.Min(key.Max, int.MaxValue)) { IsEnabled = !locked };
        box.Changed += value =>
        {
            if (!Building)
                Set(key, value.ToString(CultureInfo.InvariantCulture));
        };
        return box;
    }

    private TextBox Text(SettingKey key, string current)
    {
        var box = new TextBox { Text = current, MinWidth = 160 };
        void Commit()
        {
            if (!Building && box.Text != app.Settings[key].Text && !Set(key, box.Text))
                box.Text = app.Settings[key].Text;
        }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
                Commit();
        };
        return box;
    }

    private Button Folder(SettingKey key)
    {
        var button = new Button { Content = "Change…" };
        button.Click += async (_, _) =>
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.Window!.Handle);
            if (await picker.PickSingleFolderAsync() is { } folder && Set(key, folder.Path))
                rebuild();
        };
        return button;
    }

    /// <summary>Save a setting; a value it can't take is shown, and false returned.</summary>
    private bool Set(SettingKey key, string value)
    {
        try
        {
            app.Change(store => store.Set(key.Name, value));
            return true;
        }
        catch (SettingsException e)
        {
            report($"{key.Title} wasn't changed", Why(key, e));
            return false;
        }
    }

    /// <summary>Why a value was refused, without the setting's name in the environment, which the page has no use for.</summary>
    public static string Why(SettingKey key, SettingsException e) => e.Message.Replace($"{key.Name}: ", "", StringComparison.Ordinal);

    private void Unset(SettingKey key)
    {
        try
        {
            app.Change(store => store.Unset(key.Name));
        }
        catch (SettingsException e)
        {
            report($"{key.Title} wasn't reset", e.Message);
        }
    }
}
