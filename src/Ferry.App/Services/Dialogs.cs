using Ferry.Core.AppLocking;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Ferry.App.Services;

/// <summary>What a dialog is about: its icon's glyph and colour say so before its words do.</summary>
public enum DialogTone
{
    Question,

    /// <summary>Something will stop or be lost unless the user says otherwise.</summary>
    Caution,

    /// <summary>Something can't be undone (forgetting a server, removing what was downloaded).</summary>
    Danger,

    Error,
}

/// <summary>
/// Content dialogs: their words, with an icon beside them where something can be lost or went wrong, and the safe
/// choice as the default button. One shows at a time (WinUI allows no more): a second waits for the first to close. A
/// page that is no longer shown (no XamlRoot) uses the window's.
/// </summary>
public static class Dialogs
{
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    /// <summary>Ask a question with two answers; true for <paramref name="primary"/>, false if it can't be asked.</summary>
    public static async Task<bool> ConfirmAsync(XamlRoot? root, string title, object content, string primary, string close,
                                                bool primaryIsDefault = true, DialogTone tone = DialogTone.Question)
    {
        if (Make(root, title, content, tone) is not { } dialog)
            return false;
        dialog.PrimaryButtonText = primary;
        dialog.CloseButtonText = close;
        dialog.DefaultButton = primaryIsDefault ? ContentDialogButton.Primary : ContentDialogButton.Close;
        return await ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    /// <summary>Ask for a line of text; null when cancelled (or it can't be asked).</summary>
    /// <param name="note">what answering does, above the box; the answer then can't be empty</param>
    /// <param name="longest">the most characters it takes, or 0 for any number</param>
    public static async Task<string?> AskAsync(XamlRoot? root, string title, string label, string value, string primary, string? note = null, int longest = 0)
    {
        var box = new TextBox { Header = label, Text = value, MaxLength = longest };
        box.Loaded += (_, _) => box.SelectAll();
        object content = box;
        if (note is not null)
        {
            var words = new StackPanel { Spacing = 12 };
            words.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap });
            words.Children.Add(box);
            content = words;
        }
        if (Make(root, title, content, DialogTone.Question) is not { } dialog)
            return null;
        if (note is not null)
        {
            dialog.IsPrimaryButtonEnabled = value.Trim().Length > 0;
            box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        }
        dialog.PrimaryButtonText = primary;
        dialog.CloseButtonText = "Cancel";
        dialog.DefaultButton = ContentDialogButton.Primary;
        return await ShowAsync(dialog) == ContentDialogResult.Primary ? box.Text : null;
    }

    /// <summary>
    /// Ask for PINs, a box for each label. The dialog stays open, saying what is wrong, until <paramref name="accept"/>
    /// takes them (it returns null) or the user cancels; false then, or if it can't be asked.
    /// </summary>
    public static async Task<bool> AskPinsAsync(XamlRoot? root, string title, string note, IReadOnlyList<string> labels, string primary,
                                                Func<string[], Task<string?>> accept) =>
        await AskHiddenAsync(root, title, note, [.. labels.Select(label => new PasswordBox
        {
            Header = label,
            MaxLength = AppLock.PinLength,
            InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.NumericPin) } },
        })], primary, accept);

    /// <summary>Ask for passwords, as <see cref="AskPinsAsync"/> asks for PINs.</summary>
    public static Task<bool> AskPasswordsAsync(XamlRoot? root, string title, string note, IReadOnlyList<string> labels, string primary,
                                               Func<string[], Task<string?>> accept) =>
        AskHiddenAsync(root, title, note, [.. labels.Select(label => new PasswordBox { Header = label })], primary, accept);

    private static async Task<bool> AskHiddenAsync(XamlRoot? root, string title, string note, PasswordBox[] boxes, string primary, Func<string[], Task<string?>> accept)
    {
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap });
        foreach (var box in boxes)
            content.Children.Add(box);
        content.Children.Add(problem);
        if (Make(root, title, content, DialogTone.Question) is not { } dialog)
            return false;
        problem.Foreground = ThemeBrushes.Get(ThemeBrushes.Critical, dialog.RequestedTheme);
        dialog.PrimaryButtonText = primary;
        dialog.CloseButtonText = "Cancel";
        dialog.DefaultButton = ContentDialogButton.Primary;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false; // a second press while the first is looked at
            try
            {
                if (await accept([.. boxes.Select(box => box.Password)]) is not { } wrong)
                    return;
                args.Cancel = true;
                (problem.Text, problem.Visibility) = (wrong, Visibility.Visible);
            }
            finally
            {
                dialog.IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        };
        return await ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    /// <summary>
    /// Ask for a choice between two ways to go on, with a way out; <paramref name="mayClose"/> keeps the dialog open
    /// (it shows what is wrong itself) while what was entered can't be used. <see cref="ContentDialogResult.None"/> when
    /// cancelled, or if it can't be asked.
    /// </summary>
    public static async Task<ContentDialogResult> ChooseAsync(XamlRoot? root, string title, object content, string primary, string secondary,
                                                              Func<bool> mayClose)
    {
        if (Make(root, title, content, DialogTone.Question) is not { } dialog)
            return ContentDialogResult.None;
        dialog.PrimaryButtonText = primary;
        dialog.SecondaryButtonText = secondary;
        dialog.CloseButtonText = "Cancel";
        dialog.DefaultButton = ContentDialogButton.Primary;
        dialog.PrimaryButtonClick += (_, args) => args.Cancel = !mayClose();
        dialog.SecondaryButtonClick += (_, args) => args.Cancel = !mayClose();
        return await ShowAsync(dialog);
    }

    /// <summary>
    /// A form, with no icon (its fields say what it is about), whose buttons the caller sets up; show it with
    /// <see cref="ShowFormAsync"/>. Null if it can't be shown.
    /// </summary>
    public static ContentDialog? Form(XamlRoot? root, string title, UIElement content)
    {
        root ??= App.Window?.Content?.XamlRoot;
        if (root is null)
            return null; // the window is gone
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = new TextBlock { Text = title, Style = Application.Current.Resources["HeadingStyle"] as Style, FontSize = 24, LineHeight = 32, TextWrapping = TextWrapping.Wrap },
            Content = content,
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };
        AutomationProperties.SetName(dialog, title); // a title that isn't text by itself isn't read out
        dialog.CornerRadius = new CornerRadius(24);
        dialog.Loaded += (_, _) => ShapeButtons(dialog);
        return dialog;
    }

    /// <summary>The buttons as pills. The dialog's template gives its default one a style of its own, so their shape is set on each.</summary>
    private static void ShapeButtons(ContentDialog dialog)
    {
        foreach (var button in VisualTree.Descendants<Button>(dialog).Where(button => button.Name is "PrimaryButton" or "SecondaryButton" or "CloseButton"))
        {
            (button.Height, button.CornerRadius) = (40, new CornerRadius(20));
            button.BackgroundSizing = BackgroundSizing.OuterBorderEdge;
            button.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        }
    }

    /// <summary>Show a dialog from <see cref="Form"/>, after any that is open.</summary>
    public static Task<ContentDialogResult> ShowFormAsync(ContentDialog dialog) => ShowAsync(dialog);

    /// <summary>
    /// Say what is about to happen, counting down, with a way out; true when the time ran out, false when the user
    /// stopped it (or it can't be asked).
    /// </summary>
    /// <param name="words">the line under the title, given the seconds left</param>
    public static async Task<bool> CountdownAsync(XamlRoot? root, string title, Func<int, string> words, int seconds)
    {
        var line = new TextBlock { Text = words(seconds), TextWrapping = TextWrapping.Wrap };
        if (Make(root, title, line, DialogTone.Caution) is not { } dialog)
            return false;
        dialog.CloseButtonText = "Stop";
        dialog.DefaultButton = ContentDialogButton.Close;
        var left = seconds;
        var ranOut = false;
        var timer = dialog.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) =>
        {
            line.Text = words(--left);
            if (left > 0)
                return;
            ranOut = true;
            dialog.Hide();
        };
        dialog.Opened += (_, _) => timer.Start();
        dialog.Closed += (_, _) => timer.Stop();
        await ShowAsync(dialog);
        return ranOut;
    }

    /// <summary>Tell the user how something they asked for ended.</summary>
    public static Task TellAsync(XamlRoot? root, string title, string message) => TellAsync(root, title, message, DialogTone.Question);

    /// <summary>Tell the user something went wrong.</summary>
    public static Task ShowErrorAsync(XamlRoot? root, string title, string message) => TellAsync(root, title, message, DialogTone.Error);

    private static async Task TellAsync(XamlRoot? root, string title, string message, DialogTone tone)
    {
        if (Make(root, title, message, tone) is not { } dialog)
            return;
        dialog.CloseButtonText = "OK";
        dialog.DefaultButton = ContentDialogButton.Close;
        await ShowAsync(dialog);
    }

    /// <summary>
    /// Run <paramref name="work"/> from an event handler: what it throws is logged and said to the user, under
    /// <paramref name="title"/>, instead of ending in the app's unhandled-exception handler with no word.
    /// </summary>
    public static async Task GuardAsync(XamlRoot? root, string title, Func<Task> work)
    {
        try
        {
            await work();
        }
#pragma warning disable CA1031 // what an event handler's work throws has nowhere else to go: this is the last stop before the app's own handler
        catch (Exception e)
#pragma warning restore CA1031
        {
            CrashLog.Write(title, e);
            await ShowErrorAsync(root, title, e.Message);
        }
    }

    private static ContentDialog? Make(XamlRoot? root, string title, object content, DialogTone tone)
    {
        root ??= App.Window?.Content?.XamlRoot;
        if (root is null)
            return null; // the window is gone
        var theme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default;
        var words = content is string text ? new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } : content;
        return Form(root, title, tone == DialogTone.Question ? words as UIElement ?? new ContentPresenter { Content = words } : WithIcon(tone, words, theme));
    }

    /// <summary>The dialog's words with its icon beside them, on a tile in the tone's colour.</summary>
    private static Grid WithIcon(DialogTone tone, object content, ElementTheme theme)
    {
        // where something can be lost the title says what; the colour says how much it matters
        var icon = new IconTile { Glyph = tone == DialogTone.Error ? "\uEA39" : "\uE7BA", VerticalAlignment = VerticalAlignment.Top };
        if (tone == DialogTone.Caution)
            icon.ShowWaits(theme);
        else
            icon.ShowProblem(theme);
        var words = new ContentPresenter { Content = content, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(words, 1);
        var layout = new Grid { ColumnSpacing = 16 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(icon);
        layout.Children.Add(words);
        return layout;
    }

    private static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        await OneAtATime.WaitAsync();
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            OneAtATime.Release();
        }
    }
}
