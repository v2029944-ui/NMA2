using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NexusMods.App.UI.Workbench;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public partial class NmaImportView : UserControl
{
    internal enum Step { Source, Pick, Confirm, Complete }
    internal Step Current { get; private set; }
    internal bool Busy => _operation != null;
    private readonly INmaImportService _service = null!;
    private readonly ModToolsSession _session = null!;
    private readonly DispatcherTimer _filterTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private CancellationTokenSource? _operation;
    private CancellationTokenSource? _coverRead;
    private NmaMod? _shown;
    private NmaPreview? _preview;
    private NmaSelection? _selection;
    private NmaImportRow[] _profiles = [];
    private NmaImportRow[] _mods = [];
    private NmaImportRow[] _visible = [];
    private Dictionary<EntityId, NmaImportRow> _byId = [];
    private ILookup<EntityId, string>? _owners;
    private NmaImportRow? _described;
    private int _limit;
    private bool _showProfiles;
    private bool _bulk;

    public NmaImportView() => InitializeComponent();

    internal NmaImportView(INmaImportService service, ModToolsSession session) : this()
    {
        _service = service;
        _session = session;
        DetachedFromVisualTree += (_, _) => DisplayCover(null);
        AttachedToVisualTree += (_, _) => { if (Current == Step.Pick) Describe(); };
        SizeChanged += (_, e) =>
        {
            Layout.Width = Math.Max(588, e.NewSize.Width - 48);
            Layout.Height = Math.Max(466, e.NewSize.Height - 38);
            Details.Width = Layout.Width > 800 ? 244 : 182;
        };
        SourceFolder.Text = service.DefaultFolder;
        SourceFolder.TextChanged += (_, _) => SetActions();
        ArchiveFolders.TextChanged += (_, _) => SetActions();
        CustomFolders.IsCheckedChanged += (_, _) =>
        {
            FolderOptions.IsVisible = CustomFolders.IsChecked == true;
            SetActions();
        };
        BrowseSource.Click += async (_, _) => await Browse(false);
        AddFolder.Click += async (_, _) => await Browse(true);
        Next.Click += async (_, _) => await Advance();
        Back.Click += (_, _) => Previous();
        Acknowledge.IsCheckedChanged += (_, _) => SetActions();
        ModsButton.Click += (_, _) => Switch(false);
        ProfilesButton.Click += (_, _) => Switch(true);
        AvailableOnly.IsCheckedChanged += (_, _) => Filter();
        SelectVisible.Click += (_, _) => ToggleVisible();
        Rows.SelectionChanged += (_, _) => Describe();
        ShowMore.Click += (_, _) =>
        {
            _limit += 32;
            Describe();
        };
        SearchBox.TextChanged += (_, _) =>
        {
            _filterTimer.Stop();
            _filterTimer.Start();
        };
        _filterTimer.Tick += (_, _) => Filter();
        ShowStep(Step.Source);
    }

    private async Task Browse(bool archives)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = archives ? UiText.NmaImportAddFolder : UiText.NmaImportFolder,
                AllowMultiple = archives,
            });
            var paths = folders.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
            if (paths.Length == 0) return;
            if (archives)
                ArchiveFolders.Text = string.Join(Environment.NewLine, Locations().Concat(paths).Distinct());
            else SourceFolder.Text = paths[0];
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private string[] Locations() => CustomFolders.IsChecked == true
        ? (ArchiveFolders.Text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        : [];

    private void ShowStep(Step step)
    {
        Current = step;
        SourcePanel.IsVisible = step == Step.Source;
        PickPanel.IsVisible = step == Step.Pick;
        ConfirmPanel.IsVisible = step == Step.Confirm;
        DonePanel.IsVisible = step == Step.Complete;
        SourceStep.Classes.Set("active", step == Step.Source);
        PickStep.Classes.Set("active", step == Step.Pick);
        ConfirmStep.Classes.Set("active", step is Step.Confirm or Step.Complete);
        Chosen.IsVisible = step == Step.Pick;
        MessagePanel.IsVisible = false;
        Acknowledge.IsChecked = false;
        DisplayCover(step == Step.Pick ? (Rows.SelectedItem as NmaImportRow)?.Mod : null);
        SetActions();
    }

    private void SetActions()
    {
        Body.IsEnabled = !Busy;
        Back.IsVisible = Busy || Current is Step.Pick or Step.Confirm;
        Back.Content = Busy ? UiText.Cancel : UiText.NmaImportBack;
        Next.IsEnabled = !Busy && Current switch
        {
            Step.Source => !string.IsNullOrWhiteSpace(SourceFolder.Text) &&
                (CustomFolders.IsChecked != true || Locations().Length > 0),
            Step.Pick => _mods.Any(r => r.Explicit) || _profiles.Any(r => r.Explicit),
            Step.Confirm => Acknowledge.IsChecked == true,
            _ => true,
        };
        Next.Content = Current switch
        {
            Step.Source => UiText.NmaImportPreview,
            Step.Pick => UiText.NmaImportReview,
            Step.Confirm => UiText.NmaImportConnect,
            _ => UiText.NmaImportNew,
        };
    }

    private void Previous()
    {
        if (Busy)
        {
            Back.IsEnabled = false;
            _operation?.Cancel();
            return;
        }
        if (Current == Step.Confirm)
        {
            ReviewRows.ItemsSource = null;
            _selection = null;
            ShowStep(Step.Pick);
        }
        else Reset();
    }

    private void Reset()
    {
        _filterTimer.Stop();
        Rows.ItemsSource = ReviewRows.ItemsSource = null;
        _mods = _profiles = _visible = [];
        _byId.Clear();
        _owners = null;
        _described = null;
        _selection = null;
        _preview = null;
        ShowStep(Step.Source);
    }

    private async Task Advance()
    {
        if (Busy || !Next.IsEnabled) return;
        if (Current == Step.Complete) { Reset(); return; }
        if (Current == Step.Pick)
        {
            _selection = new NmaSelection(_mods.Where(r => r.Explicit).Select(r => r.Id).ToArray(),
                _profiles.Where(r => r.Explicit).Select(r => r.Id).ToArray());
            var review = _preview!.Review(_selection);
            Summary.Text = string.Format(UiText.NmaImportReviewText,
                review.Mods.Count(m => m.Status == NmaStatus.Ready), review.Reused,
                review.Mods.Count(m => m.Status == NmaStatus.Repair), review.Profiles.Length);
            Collections.IsVisible = review.Profiles.Any(p => p.HasCollections);
            ReviewRows.ItemsSource = _profiles.Where(r => r.Selected).Concat(_mods.Where(r => r.Selected)).ToArray();
            ShowStep(Step.Confirm);
            return;
        }

        using var operation = new CancellationTokenSource();
        _operation = operation;
        _session.BeginImport(operation);
        SetActions();
        ShowProgress(new NmaProgress(NmaStage.Database));
        var progress = new Progress<NmaProgress>(value =>
        {
            if (_operation == operation && !operation.IsCancellationRequested) ShowProgress(value);
        });
        try
        {
            if (Current == Step.Source)
            {
                var source = new NmaSource(SourceFolder.Text!, Locations());
                var preview = await _service.PreviewAsync(source, progress, operation.Token);
                var rows = await Task.Run(() =>
                {
                    var mods = preview.Mods.Select(m => new NmaImportRow(m, OnSelection)).ToArray();
                    var profiles = preview.Profiles.Select(p => new NmaImportRow(p, OnSelection)).ToArray();
                    var owners = preview.Profiles.SelectMany(p => p.Mods, (profile, mod) => (mod, profile.Name))
                        .ToLookup(pair => pair.mod, pair => pair.Name);
                    return (mods, profiles, index: mods.ToDictionary(m => m.Id), owners);
                }, operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                (_preview, _mods, _profiles, _byId) = (preview, rows.mods, rows.profiles, rows.index);
                _owners = rows.owners;
                Counts.Text = string.Format(UiText.NmaImportCounts, _mods.Length, _profiles.Length, preview.Archives);
                Unreadable.IsVisible = preview.Unreadable != 0;
                Unreadable.Text = string.Format(UiText.NmaImportUnreadable, preview.Unreadable);
                AvailableOnly.IsChecked = false;
                ShowStep(Step.Pick);
                Switch(_mods.Length == 0 && _profiles.Length > 0);
                RefreshSelection();
            }
            else if (Current == Step.Confirm && _preview != null && _selection != null && Acknowledge.IsChecked == true)
            {
                var result = await _service.ConnectAsync(_preview, _selection, progress, operation.Token);
                ResultSummary.Text = string.Format(UiText.NmaImportResult, result.Added, result.Repaired, result.Profiles.Length);
                ResultDetail.Text = string.Format(UiText.NmaImportIntact, result.LinkedFiles);
                ResultProfiles.Text = string.Join(Environment.NewLine, result.Profiles);
                Reset();
                ShowStep(Step.Complete);
            }
        }
        catch (OperationCanceledException) { ShowMessage(UiText.NmaImportCancelled, error: false); }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            _operation = null;
            _session.EndImport(operation);
            ProgressBar.IsVisible = ProgressBar.IsIndeterminate = false;
            Back.IsEnabled = true;
            SetActions();
        }
    }

    private void Switch(bool profiles)
    {
        _showProfiles = profiles;
        ModsButton.Classes.Set("active", !profiles);
        ProfilesButton.Classes.Set("active", profiles);
        PickHint.Text = profiles ? UiText.NmaImportProfileHelp : UiText.NmaImportModHelp;
        SearchBox.Text = "";
        Filter();
    }

    private void Filter()
    {
        _filterTimer.Stop();
        if (Current != Step.Pick) return;
        var query = SearchBox.Text?.Trim() ?? "";
        _visible = (_showProfiles ? _profiles : _mods)
            .Where(r => (AvailableOnly.IsChecked != true || r.Available) && (query.Length == 0 || r.Matches(query))).ToArray();
        Rows.ItemsSource = _visible;
        Rows.SelectedIndex = _visible.Length == 0 ? -1 : 0;
        EmptyMessage.IsVisible = _visible.Length == 0;
        EmptyMessage.Text = query.Length == 0 && AvailableOnly.IsChecked != true ? UiText.NmaImportEmpty : UiText.NmaImportNoResults;
        UpdateToggle();
        Describe();
    }

    private void ToggleVisible()
    {
        var select = _visible.Any(r => r.CanSelect && !r.Selected);
        _bulk = true;
        try
        {
            foreach (var row in _visible) row.Selected = select;
        }
        finally { _bulk = false; }
        RefreshSelection();
    }

    private void OnSelection(NmaImportRow row)
    {
        if (_bulk) return;
        Rows.SelectedItem = row;
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        var needed = _profiles.Where(r => r.Selected).SelectMany(r => r.Profile!.Mods).ToHashSet();
        foreach (var row in _mods) row.Require(needed.Contains(row.Id));
        Chosen.Text = string.Format(UiText.NmaImportChosen, _mods.Count(r => r.Selected), _profiles.Count(r => r.Selected));
        UpdateToggle();
        SetActions();
        Describe();
    }

    private void UpdateToggle()
    {
        SelectVisible.IsEnabled = _visible.Any(r => r.CanSelect);
        SelectVisible.Content = _visible.Any(r => r.CanSelect && !r.Selected) ? UiText.NmaImportAllVisible : UiText.NmaImportClear;
    }

    private void Describe()
    {
        if (Rows.SelectedItem is not NmaImportRow row)
        {
            Details.IsVisible = false;
            DisplayCover(null);
            return;
        }
        Details.IsVisible = true;
        if (_described != row)
        {
            _described = row;
            _limit = 32;
            DetailScroll.ScrollToHome();
        }
        ShowMore.IsVisible = false;
        if (Current == Step.Pick) DisplayCover(row.Mod);
        DetailName.Text = row.Destination;
        DetailNote.Foreground = row.Ink;
        DetailNote.Text = row.Status switch
        {
            NmaStatus.GameRequired => UiText.NmaImportNoGameHelp,
            NmaStatus.Missing => UiText.NmaImportMissingHelp,
            NmaStatus.Incompatible => UiText.NmaImportIncompatibleHelp,
            NmaStatus.Ready when row.Mod != null && _owners?.Contains(row.Id) == true =>
                string.Format(UiText.NmaImportInProfiles, string.Join(", ", _owners[row.Id])),
            _ => "",
        };
        DetailNote.IsVisible = !string.IsNullOrEmpty(DetailNote.Text);
        if (row.Mod is { } mod)
        {
            DetailMeta.Text = string.Format(UiText.NmaImportModInfo, ArchiveRow.FormatSize((long)mod.Bytes), mod.Files);
            DetailFiles.Text = string.Join(Environment.NewLine,
                (row.Name == mod.FileName ? Array.Empty<string>() : [mod.FileName, ""]).Concat(mod.SamplePaths));
        }
        else if (row.Profile is { } profile)
        {
            DetailMeta.Text = string.Format(UiText.NmaImportProfileInfo, profile.Mods.Length, profile.Disabled, profile.Rules);
            var names = profile.Mods.Take(_limit).Select(id =>
            {
                if (!_byId.TryGetValue(id, out var entry)) return UiText.NmaImportMissing;
                var name = entry.Version.Length == 0 ? entry.Name : $"{entry.Name}  {entry.Version}";
                return profile.DisabledMods.Contains(id) ? $"{name} · {UiText.NmaImportOff}" : name;
            });
            ShowMore.IsVisible = profile.Mods.Length > _limit;
            if (ShowMore.IsVisible) ShowMore.Content = string.Format(UiText.NmaImportOtherFiles, Math.Min(32, profile.Mods.Length - _limit));
            DetailFiles.Text = string.Join(Environment.NewLine, names);
        }
    }

    private async void DisplayCover(NmaMod? mod)
    {
        if (ReferenceEquals(_shown, mod)) return;
        _shown = mod;
        _coverRead?.Cancel();
        _coverRead = null;
        CoverPanel.IsVisible = false;
        var old = Cover.Source as Bitmap;
        Cover.Source = null;
        old?.Dispose();
        if (mod?.ReadCover is not { } read) return;
        using var request = new CancellationTokenSource();
        _coverRead = request;
        var token = request.Token;
        try
        {
            // Debounce keyboard navigation. At most one selected image remains in the view.
            await Task.Delay(95, token);
            var image = await Task.Run(async () =>
            {
                var bytes = await read(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (bytes.Length == 0) return null;
                using var stream = new MemoryStream(PreviewImage.Render(bytes, thumbnail: true));
                return new Bitmap(stream);
            }, token);
            if (token.IsCancellationRequested) { image?.Dispose(); return; }
            Cover.Source = image;
            CoverPanel.IsVisible = image != null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A missing or unreadable cover never prevents selecting the mod.
        }
        finally { if (_coverRead == request) _coverRead = null; }
    }

    private void ShowProgress(NmaProgress value)
    {
        var text = value.Stage switch
        {
            NmaStage.Database => UiText.NmaImportReadDb,
            NmaStage.Archives => UiText.NmaImportReadFiles,
            NmaStage.Profiles => UiText.NmaImportReadProfiles,
            NmaStage.Verify => UiText.NmaImportVerify,
            _ => UiText.NmaImportWrite,
        };
        if (value.Total > 0) text += $"  {value.Completed} / {value.Total}";
        ShowMessage(text, error: false);
        if (value.Stage == NmaStage.Commit) Back.IsEnabled = false;
        ProgressBar.IsVisible = true;
        ProgressBar.IsIndeterminate = value.Total == 0;
        ProgressBar.Maximum = Math.Max(1, value.Total);
        ProgressBar.Value = value.Completed;
    }

    private void ShowError(Exception ex) => ShowMessage(ex switch
    {
        NmaImportException e => e.Reason switch
        {
            NmaFailure.InvalidSource => UiText.NmaImportInvalid,
            NmaFailure.InUse => UiText.NmaImportLocked,
            NmaFailure.SameLocation => UiText.NmaImportSame,
            NmaFailure.Incompatible => UiText.NmaImportSchema,
            NmaFailure.Changed or NmaFailure.InvalidSelection => UiText.NmaImportChanged,
            NmaFailure.Damaged => UiText.NmaImportDamaged,
            _ => UiText.NmaImportBusy,
        },
        UnauthorizedAccessException => UiText.NmaImportDenied,
        DirectoryNotFoundException or ArgumentException or System.Text.Json.JsonException => UiText.NmaImportInvalid,
        _ => UiText.NmaImportError,
    }, error: true);

    private void ShowMessage(string text, bool error)
    {
        MessagePanel.IsVisible = true;
        Message.Text = text;
        Message.Foreground = error ? Brush.Parse("#FFACB9") : Brush.Parse("#C2C5D8");
    }
}
