using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Settings;
using Ferry.Plugins.Server;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;

namespace Ferry.App.Pages;

/// <summary>
/// Settings, a section at a time or what a search finds in any of them, drawn from the SettingKey table so no list of settings is
/// written twice. What belongs to a plugin stays on its page. Values set in the environment are shown read-only.
/// </summary>
public sealed partial class SettingsPage : Page
{
    private const string Downloads = "Downloads";
    private const string Schedule = "Schedule";
    private const string Adding = "Adding";
    private const string Appearance = "Appearance";
    private const string Behaviour = "Behaviour";
    private const string Lock = "Lock";
    private const string Advanced = "Advanced";

    private const string ModeNotSaved = "The choice wasn't saved";
    private const double DayHours = 24;

    // as wide as this, the sections fit a line with their icons
    private const double IconsWidth = 940;

    private static readonly Dictionary<string, string> SectionIcons = new()
    {
        [Downloads] = "\uE896",
        [Schedule] = "\uE787",
        [Adding] = "\uE71B",
        [Appearance] = "\uE790",
        [Behaviour] = "\uE9E9",
        [Lock] = "\uE72E",
        [Advanced] = "\uE90F",
    };

    private static readonly SettingKey[] FastKeys = [SettingKey.FilesAtOnce, SettingKey.DownloadProfile, SettingKey.DownloadThreads, SettingKey.SpeedLimit];
    private static readonly SettingKey[] LandKeys = [SettingKey.SortByType, SettingKey.OnExisting];
    private static readonly SettingKey[] ScheduleKeys = [SettingKey.ScheduleOn, SettingKey.ScheduleStart, SettingKey.ScheduleStop];
    private static readonly SettingKey[] AddingKeys = [SettingKey.AskBeforeAdding, SettingKey.WatchClipboard];
    private static readonly SettingKey[] LookKeys = [SettingKey.Theme, SettingKey.Accent];
    private static readonly SettingKey[] BehaviourKeys =
        [SettingKey.StartWithWindows, SettingKey.CloseToTray, SettingKey.KeepAwake, SettingKey.NotifyWhenDone, SettingKey.CheckUpdates, SettingKey.MediaRoute];

    // the rows' words, where the table's help is written for the command line
    private static readonly Dictionary<string, string> RowHelp = new()
    {
        [SettingKey.FilesAtOnce.Name] = "How many files download at the same time.",
        [SettingKey.DownloadProfile.Name] = "How many connections to open to a site.",
        [SettingKey.DownloadThreads.Name] = "Overrides the profile; up to 16.",
        [SettingKey.SpeedLimit.Name] = "For all downloads together. Such as 10M or 500K; 0 for none.",
        [SettingKey.OnExisting.Name] = "For a file of the same name in the folder.",
        [SettingKey.CheckUpdates.Name] = "Once a day; you choose when to install.",
        [SettingKey.StartWithWindows.Name] = "In the notification area, without the window. With App lock on, it waits in the taskbar for the PIN.",
        [SettingKey.KeepAwake.Name] = "While files download to it or come over from the server. The screen still turns off.",
        [SettingKey.WatchClipboard.Name] = "Offers copied links when you copy them.",
        [SettingKey.Accent.Name] = "Bars, graphs and what is live. Everything else stays in ink.",
        [SettingKey.MediaRoute.Name] = "Through the server, the site sees it, as for downloads. Straight to this PC is faster. The viewer switches for one file.",
    };

    private readonly AppServices _app = App.Services;
    private readonly SettingRows _rows;
    private readonly Border _day = new() { Style = (Style)Application.Current.Resources["CardStyle"], Padding = default };
    private readonly StackPanel _swatches = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private string _section = Downloads;

    public SettingsPage()
    {
        InitializeComponent();
        _rows = new SettingRows(_app, (title, message) => (Problem.Title, Problem.Message, Problem.IsOpen) = (title, message, true), Build);
        Loaded += (_, _) =>
        {
            _app.SettingsChanged += OnSettingsChanged;
            Build();
        };
        Unloaded += (_, _) => _app.SettingsChanged -= OnSettingsChanged;
        ActualThemeChanged += (_, _) =>
        {
            // drawn in the theme's colours by hand; the rest follows it by itself
            ShowDay();
            ShowSwatches();
        };
    }

    /// <summary>The day says what the schedule's own rows have just changed; they stay as they are, with the focus in them.</summary>
    private void OnSettingsChanged() => ShowDay();

    private FerrySettings Settings => _app.Settings;

    /// <summary>The settings a search finds, each with the section it is in. A plugin's are found on its own page.</summary>
    public static IEnumerable<(SettingKey Key, string Section)> Find(string words) =>
        SettingKey.Standard.Where(key => key != SettingKey.DownloadDir
                && (key.Title.Contains(words, StringComparison.OrdinalIgnoreCase) || key.Help.Contains(words, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(key => key.Title.Contains(words, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Select(key => (key, SectionOf(key)));

    private static string SectionOf(SettingKey key) =>
        FastKeys.Contains(key) || LandKeys.Contains(key) ? Downloads
        : ScheduleKeys.Contains(key) ? Schedule
        : AddingKeys.Contains(key) ? Adding
        : LookKeys.Contains(key) ? Appearance
        : BehaviourKeys.Contains(key) ? Behaviour
        : Advanced;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string section)
            _section = section;
    }

    private void Build()
    {
        _rows.Building = true;
        var words = FindBox.Text.Trim();
        foreach (var item in Sections.Children.OfType<RadioButton>())
            item.IsChecked = words.Length == 0 && (string)item.Tag == _section;
        Section.Children.Clear();
        if (words.Length > 0)
            BuildFound(words);
        else
            BuildSection();
        var problems = Settings.Problems;
        if (problems.Count > 0)
        {
            Problem.Title = "Some settings couldn't be used";
            Problem.Message = string.Join(" ", problems.Select(p => p.Message));
            Problem.IsOpen = true;
        }
        _rows.Building = false;
    }

    private void BuildSection()
    {
        switch (_section)
        {
            case Schedule:
                Add(ScheduleKeys);
                Section.Children.Insert(1, _day);
                ShowDay();
                break;
            case Adding:
                Add(AddingKeys);
                break;
            case Appearance:
                Add(LookKeys);
                break;
            case Behaviour:
                Add(BehaviourKeys);
                break;
            case Lock:
                AddLockCards(Section);
                break;
            case Advanced:
                var shown = FastKeys.Concat(LandKeys).Concat(ScheduleKeys).Concat(AddingKeys).Concat(LookKeys).Concat(BehaviourKeys).Append(SettingKey.DownloadDir);
                foreach (var key in SettingKey.Standard.Except(shown))
                    Section.Children.Add(_rows.AdvancedRow(key));
                break;
            default:
                AddWhere();
                Section.Children.Add(SubHeading("How fast"));
                Add(FastKeys);
                Section.Children.Add(SubHeading("Where they land"));
                Add(LandKeys);
                break;
        }
    }

    /// <summary>What the words find in any section, each as it is there.</summary>
    private void BuildFound(string words)
    {
        foreach (var (key, section) in Find(words))
            Section.Children.Add(section == Advanced ? _rows.AdvancedRow(key) : Row(key));
        if (Section.Children.Count == 0)
            Section.Children.Add(new TextBlock { Text = "No setting matches that.", Margin = new Thickness(24, 12, 24, 0), Foreground = ThemeBrushes.Get(ThemeBrushes.Secondary, ActualTheme) });
    }

    private void Add(IEnumerable<SettingKey> keys)
    {
        foreach (var key in keys)
            Section.Children.Add(Row(key));
    }

    private Border Row(SettingKey key) => SettingRows.Card(SettingRows.IconOf(key), key.Title, Describe(key), key == SettingKey.Accent ? AccentSwatches() : _rows.Control(key));

    private void ShowDay()
    {
        var schedule = Settings.Schedule;
        _day.Child = schedule is null ? null : Day(schedule);
        _day.Visibility = schedule is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>A day from edge to edge of its card, filled over the hours downloads may run, with a line at now, and what that means in words.</summary>
    private Grid Day(Core.Queue.DownloadSchedule schedule)
    {
        var now = TimeOnly.FromDateTime(DateTime.Now);
        var marks = new Canvas();
        marks.SizeChanged += (_, e) =>
        {
            marks.Children.Clear();
            double Position(TimeOnly time) => time.ToTimeSpan().TotalHours / DayHours * e.NewSize.Width;
            void Mark(double from, double to, string brush)
            {
                var band = new Rectangle { Width = Math.Max(0, to - from), Height = e.NewSize.Height, Fill = ThemeBrushes.Get(brush, ActualTheme) };
                Canvas.SetLeft(band, from);
                marks.Children.Add(band);
            }
            var (start, stop) = (Position(schedule.Start), Position(schedule.Stop));
            if (start <= stop)
            {
                Mark(start, stop, ThemeBrushes.Wash);
            }
            else
            {
                // across midnight: from the start to the day's end, and from its start to the stop
                Mark(start, e.NewSize.Width, ThemeBrushes.Wash);
                Mark(0, stop, ThemeBrushes.Wash);
            }
            Mark(Position(now), Position(now) + 2, ThemeBrushes.Primary);
        };
        var hours = new Grid();
        string[] labels = ["00:00", "06:00", "12:00", "18:00", "24:00"];
        foreach (var (at, text) in labels.Index())
        {
            hours.ColumnDefinitions.Add(new ColumnDefinition { Width = at is 0 or 4 ? new GridLength(1, GridUnitType.Star) : new GridLength(2, GridUnitType.Star) });
            var label = new TextBlock
            {
                Text = text,
                Style = (Style)Application.Current.Resources["CaptionMutedStyle"],
                HorizontalAlignment = at == 0 ? HorizontalAlignment.Left : at == 4 ? HorizontalAlignment.Right : HorizontalAlignment.Center,
            };
            Grid.SetColumn(label, at);
            hours.Children.Add(label);
        }
        var words = new StackPanel { Padding = new Thickness(23, 15, 23, 11), Spacing = 8 };
        words.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CardTitleStyle"],
            Text = schedule.IsOpen(now)
                ? $"Now {now:HH:mm}. Files download until {schedule.Stop:HH:mm}, then pause; what they downloaded is kept."
                : $"Now {now:HH:mm}. Files wait until {schedule.Start:HH:mm} and pause at {schedule.Stop:HH:mm}; what they downloaded is kept.",
        });
        words.Children.Add(hours);
        return new Grid { Children = { marks, words } };
    }

    private StackPanel AccentSwatches()
    {
        ShowSwatches();
        (_swatches.Parent as Panel)?.Children.Remove(_swatches); // the card it was in before is gone
        return _swatches;
    }

    private void ShowSwatches()
    {
        _swatches.Children.Clear();
        var locked = Settings[SettingKey.Accent].Source == SettingSource.Environment;
        var dark = ActualTheme == ElementTheme.Dark;
        foreach (var name in SettingKey.Accent.Choices)
        {
            var chosen = Settings.Text(SettingKey.Accent) == name;
            var dot = new Button
            {
                Style = (Style)Application.Current.Resources["RoundButtonStyle"],
                IsEnabled = !locked,
                // its own, not the button's: pointed at, a button draws its background in the theme's colours
                Content = new Ellipse
                {
                    Width = 24,
                    Height = 24,
                    Fill = new SolidColorBrush(Accent.ColorOf(name, dark)),
                    Stroke = ThemeBrushes.Get(ThemeBrushes.Primary, ActualTheme),
                    StrokeThickness = chosen ? 2 : 0,
                },
            };
            var label = name == Accent.AsWindows ? "As Windows" : name;
            ToolTipService.SetToolTip(dot, label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dot, $"Accent: {label}{(chosen ? ", chosen" : "")}");
            dot.Click += (_, _) =>
            {
                Save(SettingKey.Accent, name);
                ShowSwatches();
                (_swatches.Children[SettingKey.Accent.Choices.ToList().IndexOf(name)] as Control)?.Focus(FocusState.Programmatic);
            };
            _swatches.Children.Add(dot);
        }
    }

    /// <summary>Where downloads happen, the first thing here: on this PC or the server, and the folder they end up in.</summary>
    private void AddWhere()
    {
        var server = Settings.Mode == DownloadMode.Server;
        if (Settings.ServerSupportIsOn && ServerProfile.From(Settings) is { IsSet: true } profile)
        {
            Section.Children.Add(SettingRows.Card(Glyphs.For(_app.Queue.Where), "Downloads happen on",
                server ? $"{profile.Display} downloads, also while this PC is off; finished files come here" : "This PC. Your server could, and keep going while this PC is off",
                SettingRows.ModeChoice(server, Settings[ServerKeys.Mode].Source == SettingSource.Environment, OnModeChosen)));
        }
        var change = _rows.Control(SettingKey.DownloadDir);
        change.Style = (Style)Application.Current.Resources["PillButtonStyle"];
        var folder = SettingRows.Card(SettingRows.IconOf(SettingKey.DownloadDir), "Save to", Settings.DownloadFolder, change);
        ToolTipService.SetToolTip(folder, Settings.DownloadFolder);
        Section.Children.Add(folder);
    }

    private void OnModeChosen(bool server)
    {
        if (_rows.Building || server == (Settings.Mode == DownloadMode.Server))
            return;
        _ = Dialogs.GuardAsync(XamlRoot, ModeNotSaved, () => ChooseModeAsync(server));
    }

    private async Task ChooseModeAsync(bool server)
    {
        if (await ServerSwitch.SetModeAsync(XamlRoot, _app, server) is { } problem)
            (Problem.Title, Problem.Message, Problem.IsOpen) = (ModeNotSaved, problem, true);
        Build(); // the choice as it is, also when the dialog was cancelled
    }

    private string Describe(SettingKey key)
    {
        var help = RowHelp.GetValueOrDefault(key.Name, key.Help);
        return Settings[key].Source == SettingSource.Environment ? $"{help} Set by {key.Name} in the environment, so it can't be changed here." : help;
    }

    private void Save(SettingKey key, string value)
    {
        try
        {
            _app.Change(store => store.Set(key.Name, value));
        }
        catch (SettingsException e)
        {
            (Problem.Title, Problem.Message, Problem.IsOpen) = ($"{key.Title} wasn't changed", SettingRows.Why(key, e), true);
        }
    }

    private static TextBlock SubHeading(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["SectionHeaderStyle"],
    };

    /// <summary>A section of its own: what went wrong in the last one, and what was searched for, stay behind with it.</summary>
    private void OnSection(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string section)
            return;
        _section = section;
        Problem.IsOpen = false;
        Motion.Arrive(Section);
        if (FindBox.Text.Length > 0)
            FindBox.Text = ""; // builds the section (OnFindChanged)
        else
            Build();
    }

    private void OnOpenAbout(object sender, RoutedEventArgs e) => App.Window?.ShowAbout();

    private void OnFindChanged(object sender, TextChangedEventArgs e) => Build();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        PageLayout.Padding = PageEdges.For(e.NewSize.Width);
        // where the sections don't fit a line with their icons, they have only their names
        foreach (var section in Sections.Children.OfType<RadioButton>())
            ButtonIcon.SetGlyph(section, e.NewSize.Width >= IconsWidth ? SectionIcons[(string)section.Tag] : "");
    }
}
