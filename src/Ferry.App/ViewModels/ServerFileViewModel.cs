using System.ComponentModel;
using System.Globalization;
using Ferry.App.Services;
using Ferry.Core.Browse;
using Ferry.Core.Files;
using Ferry.Core.Text;
using Ferry.Plugins.Server;
using Microsoft.UI.Xaml;

namespace Ferry.App.ViewModels;

/// <summary>A row of the Server files page: a folder to open, or a file to play or bring here.</summary>
/// <param name="coming">it was asked for already, and is on its way here</param>
/// <param name="here">it came to this PC since Ferry started, and whether its SHA-256 was checked; null when it didn't</param>
public sealed class ServerFileViewModel(SftpEntry entry, bool coming, bool? here) : INotifyPropertyChanged
{
    public SftpEntry Entry { get; } = entry;

    public string Name { get; } = SealedServerFiles.Shown(entry).Name;

    public string Glyph { get; } = entry.IsFolder ? "\uE8B7" : Glyphs.ForFile(SealedFile.NameOf(entry.Name));

    /// <summary>"1.2 GB · 14/09/2026 21:05".</summary>
    public string Detail { get; } = string.Join(" · ", new[]
    {
        entry.IsFile ? Units.Size(SealedServerFiles.Shown(entry).Size) : entry.IsFolder ? null : "Not a file to open",
        entry.Modified?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
        entry.IsFile && SealedFile.IsSealed(entry.Name) ? "Encrypted on the server" : null,
    }.OfType<string>());

    /// <summary>A video or picture the viewer shows from the server, without downloading it (<see cref="MediaViewer"/>).</summary>
    public bool IsViewable { get; } = entry is { IsFile: true, Size: > 0 } && MediaSource.IsViewable(SealedFile.NameOf(entry.Name));

    public Visibility ViewButton => IsViewable ? Visibility.Visible : Visibility.Collapsed;

    public string ViewGlyph { get; } = MediaSource.KindOf(SealedFile.NameOf(entry.Name)) == FileKind.Video ? Glyphs.Resume : "\uE91B";

    public string ViewTip { get; } = MediaSource.KindOf(SealedFile.NameOf(entry.Name)) == FileKind.Video ? "Play it from the server" : "Look at it from the server";

    public Visibility DownloadButton => Entry.IsFile ? Visibility.Visible : Visibility.Collapsed;

    public Visibility FolderMark => Entry.IsFolder ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>On its way here: the button has a tick, and the list above says how far it is.</summary>
    public bool IsComing { get; private set; } = coming;

    /// <summary>It came, and is off that list: the tick stays. Whether its SHA-256 was checked; null when it didn't come.</summary>
    public bool? IsHere { get; private set; } = here;

    public string DownloadGlyph => IsComing || IsHere is not null ? "\uE73E" : "\uE896";

    public string DownloadTip => IsComing ? "On its way to this PC: the list above says how far" : IsHere switch
    {
        true => "It came to this PC, checked against the server's copy. Press to download it again",
        false => "It came to this PC, whole by its size: the server couldn't say its SHA-256. Press to download it again",
        null => "Download it to this PC",
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetComing(bool coming, bool? here)
    {
        if (coming == IsComing && here == IsHere)
            return;
        (IsComing, IsHere) = (coming, here);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadGlyph)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadTip)));
    }

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => $"{(Entry.IsFolder ? "Folder " : "")}{Name}, {Detail}";
}
