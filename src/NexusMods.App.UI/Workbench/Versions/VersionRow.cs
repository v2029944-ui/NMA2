using System.ComponentModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.Features.Updates;

namespace NexusMods.App.UI.Workbench;

public sealed class VersionRow : INotifyPropertyChanged
{
    private readonly ModArtwork _art;
    private readonly CancellationToken _token;
    private Bitmap? _preview;
    private bool _started;

    internal ModChoice Choice { get; }
    public string Name => Choice.File.Info.Name;
    public string PreviewLabel => string.Format(UiText.ArtNamed, Name);
    public string File => Choice.File.FileName;
    public string Version => Choice.File.Info.Version.Length == 0 ? UiText.VUnknown : Choice.File.Info.Version;
    public string Size => ArchiveRow.FormatSize(Choice.File.Bytes);
    public string Date => Choice.File.Added.ToLocalTime().ToString("dd.MM.yyyy");
    public string DetailsLabel => string.Format(UiText.RDetailsNamed, Name);
    public string Target => Choice.NextVersion ?? "";
    public bool ShowArrow => Target.Length > 0 && (HasUpdate || Choice.CanClean);
    public double VersionWidth => ShowArrow ? 60 : 142;
    public bool HasUpdate { get; }
    public bool CanRemove => Choice.CanClean && !HasUpdate;
    public bool Protected => !Choice.File.Unused && Choice.Obsolete && !HasUpdate;
    public bool ShowFileButton => CanChooseFile && !HasUpdate;
    public bool CanChooseFile { get; }
    public bool Pinned => Choice.File.Pinned;
    public bool Installed { get; }
    public bool IsReadOnly => Choice.File.IsReadOnly;
    public bool Locked => IsReadOnly || Choice.File.IsLocked(Profile);
    public string Status { get; }
    public string Summary => $"{File}    ·    {Size}    ·    {Date}";
    public string Usage => Choice.File.Usage;
    public bool ShowUsage => Choice.File.Collection || Choice.File.Uses.Any(use => IsReadOnly || use.Profile != Profile);
    public string Description
    {
        get
        {
            var description = Usage.Length == 0 ? Summary : $"{Summary}\n{Usage}";
            return IsReadOnly ? $"{description}\n{UiText.GameChangesUnavailable}" : description;
        }
    }
    public IBrush Color { get; }
    public string Action { get; }
    public string AccessibleLabel => IsReadOnly ? $"{Name} · {Version} · {UiText.GameChangesUnavailable}" :
        HasUpdate ? $"{UpdateLabel} · {Status}" : $"{Name} · {Version} · {Status}";
    public string UpdateLabel => UiMessage.Format(UiText.VChangeNamed, Action, Name, Version, Target);
    public string RemoveLabel => UiMessage.Format(UiText.VRemoveNamed, Name, Version);
    public string? TargetDetails => Choice.Download is { } remote
        ? $"{remote.Name} · {remote.Version}" : Choice.Next?.FileName;
    internal LoadoutId? Profile { get; }

    internal VersionRow(ModChoice choice, LoadoutId? profile, ModArtwork art, bool direct, CancellationToken token)
    {
        _art = art;
        _token = token;
        Profile = profile;
        Choice = choice;
        Installed = choice.File.IsInstalled(profile);
        HasUpdate = choice.HasUpdate;
        CanChooseFile = choice.File.Available && Installed && !Pinned && !Locked && (choice.Download.HasValue ||
            (choice.File.PageId == null || choice.File.Linked != null) && choice.File.Info.Number != null && choice.File.Info.Family.Length > 0);
        Status = IsReadOnly ? UiText.ReadOnly : !choice.File.Available ? UiText.LinkedArchiveMissing : Pinned ? UiText.RPinned : Installed ? UiText.VInstalled : CanRemove ? UiText.VPrevious :
            Protected ? UiText.VKept : !choice.File.Unused ? UiText.VUsed : UiText.VStored;
        Color = Brush.Parse(IsReadOnly || !choice.File.Available ? "#FFC686" : Pinned ? "#D4BEFF" : Installed ? "#7EE1BA" : CanRemove ? "#FFC686" : "#BEC0D4");
        Action = choice.Download.HasValue && (!direct || !choice.Installations.Any())
            ? UiText.VDownload : UiText.VUpdate;
    }

    // Avalonia asks only for visible cells. Avoid decoding every cover in a large library.
    public Bitmap? Preview
    {
        get
        {
            if (!_started)
            {
                _started = true;
                _ = LoadPreviewAsync();
            }
            return _preview;
        }
    }

    private async Task LoadPreviewAsync()
    {
        try
        {
            var preview = await Task.Run(() => _art.LoadAsync(Choice.File.Info, Choice.File.PageId, _token, Choice.File), _token);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_token.IsCancellationRequested) return;
                _preview = preview;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Preview)));
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* The textual version and update actions remain usable. */ }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
