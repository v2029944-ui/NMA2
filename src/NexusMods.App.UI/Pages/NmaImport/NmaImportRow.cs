using System.ComponentModel;
using Avalonia.Media;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed class NmaImportRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private static readonly PropertyChangedEventArgs SelectedChanged = new(nameof(Selected));
    private static readonly PropertyChangedEventArgs CanSelectChanged = new(nameof(CanSelect));
    private static readonly PropertyChangedEventArgs StateChanged = new(nameof(State));
    private readonly Action<NmaImportRow> _changed;
    internal NmaMod? Mod { get; }
    internal NmaProfile? Profile { get; }
    internal EntityId Id { get; }
    internal NmaStatus Status { get; }
    private readonly string _search;
    private bool _selected;
    private bool _required;

    internal NmaImportRow(NmaMod mod, Action<NmaImportRow> changed)
    {
        (_changed, Mod, Id, Name, Status, Version) = (changed, mod, mod.Id, mod.Name, mod.Status, mod.Version);
        if (mod.Name == mod.FileName)
        {
            var parsed = ModDetails.FromName(mod.FileName);
            if (parsed.Version.Length > 0) (Name, Version) = (parsed.Name, parsed.Version);
        }
        var game = string.IsNullOrEmpty(mod.Game) ? UiText.NmaImportNoGame : mod.Game;
        _search = SearchKey($"{Name} {mod.DisplayFileName} {Version} {game}");
    }

    internal NmaImportRow(NmaProfile profile, Action<NmaImportRow> changed)
    {
        (_changed, Profile, Id, Name, Status) = (changed, profile, profile.Id, profile.Name, profile.Status);
        _search = SearchKey($"{Name} {profile.Destination} {profile.Game}");
    }

    public string Name { get; }
    // A preview can contain thousands of entries. Format size and counts for visible rows only.
    private string? _caption;
    public string Caption => _caption ??= Mod is { } mod
        ? (string.IsNullOrEmpty(mod.Game) ? UiText.NmaImportNoGame : mod.Game) + "   ·   " + ArchiveRow.FormatSize((long)mod.Bytes)
        : $"{Profile!.Game}   ·   {UiText.Mods} {Profile.Mods.Length}";
    public string Version { get; } = "";
    public string Kind => Mod == null ? UiText.NmaImportProfile : UiText.NmaImportMod;
    public string Destination => Profile is { } p && p.Name != p.Destination ? $"{Name} → {p.Destination}" : Name;
    public bool Available => Status is NmaStatus.Ready or NmaStatus.Repair;
    public bool CanSelect => Available && !_required;
    internal bool Explicit => _selected;
    public bool Selected
    {
        get => _selected || _required;
        set
        {
            if (!CanSelect || value == _selected) return;
            _selected = value;
            PropertyChanged?.Invoke(this, SelectedChanged);
            _changed(this);
        }
    }

    internal void Require(bool value)
    {
        if (value == _required) return;
        _required = value;
        PropertyChanged?.Invoke(this, SelectedChanged);
        PropertyChanged?.Invoke(this, CanSelectChanged);
        PropertyChanged?.Invoke(this, StateChanged);
    }

    public string State => Status switch
    {
        NmaStatus.Existing => UiText.NmaImportExisting,
        NmaStatus.Repair => UiText.NmaImportRepair,
        NmaStatus.Missing => UiText.NmaImportMissing,
        NmaStatus.GameRequired => UiText.NmaImportGameRequired,
        NmaStatus.Incompatible => UiText.NmaImportIncompatible,
        _ => _required ? UiText.NmaImportRequired : UiText.NmaImportReady,
    };

    public IBrush Ink => Status switch
    {
        NmaStatus.Ready => Ready,
        NmaStatus.Existing => Neutral,
        _ => Caution,
    };

    private static readonly IBrush Ready = Brush.Parse("#88E1BB");
    private static readonly IBrush Neutral = Brush.Parse("#AAAEC2");
    private static readonly IBrush Caution = Brush.Parse("#F6C185");
    // Prepare Unicode once when building the preview. The UI then performs one
    // ordinal search per row without a culture-specific collation pass over filenames.
    internal static string SearchKey(string value)
    {
        try { return value.Normalize(); }
        catch (ArgumentException) { return value; } // An unfinished UTF-16 sequence can arrive from the text box.
    }

    internal bool Matches(string filter) => _search.Contains(filter, StringComparison.OrdinalIgnoreCase);
}
