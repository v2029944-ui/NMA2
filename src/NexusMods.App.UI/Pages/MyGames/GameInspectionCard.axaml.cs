using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Controls;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.MyGames;

public sealed partial class GameInspectionCard : UserControl
{
    private readonly ReadIndicator _indicator;
    private readonly CompositeFormat _chooseFolder = CompositeFormat.Parse(UiText.PickGameFolder);
    private Visual[] _chain = [];
    private GamePreviewSession? _session;
    private IDisposable? _subscription;
    private long _activation;
    private bool _updating;
    private bool _picking;

    public GameInspectionCard()
    {
        InitializeComponent();
        _indicator = new ReadIndicator(ReadProgress, Reveal);
        AttachedToVisualTree += (_, _) =>
        {
            _chain = [this, .. this.GetVisualAncestors()];
            foreach (var visual in _chain) visual.PropertyChanged += VisibilityChanged;
            Activate();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            foreach (var visual in _chain) visual.PropertyChanged -= VisibilityChanged;
            _chain = [];
            Activate();
        };
        DataContextChanged += (_, _) => Activate();
        RefreshInspection.Click += (_, _) => Check(null);
        Locate.Click += (_, _) => UiOperation.Inspect(this, PickAsync);
        InstallationChoice.SelectionChanged += (_, _) =>
        {
            if (!_updating && InstallationChoice.SelectedItem is string path) Check(path);
        };
        CancelInspection.Click += (_, _) => _session?.Cancel();
        AddHandler(KeyDownEvent, Escape, RoutingStrategies.Tunnel);
    }

    private void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == IsVisibleProperty) Activate();
    }

    private void Activate()
    {
        var current = _chain.Length != 0 && _chain.All(v => v.IsVisible) ? DataContext as GamePreviewSession : null;
        if (ReferenceEquals(_session, current)) return;
        _subscription?.Dispose();
        _subscription = null;
        var epoch = ++_activation;
        _session = current;
        _picking = false;
        if (current is null)
        {
            Display(null);
            return;
        }

        _subscription = current.Observe(() =>
        {
            if (Dispatcher.UIThread.CheckAccess()) Update();
            else Dispatcher.UIThread.Post(Update);
        });
        UiOperation.Inspect(this, () => current.CheckAsync());
        Update();

        void Update()
        {
            if (_activation == epoch) Display(current.State);
        }
    }

    private void Check(string? path)
    {
        if (_picking || _session is not { } session || session.State.Reading) return;
        UiOperation.Inspect(this, () => session.CheckAsync(path, force: true));
    }

    private async Task PickAsync()
    {
        if (_picking || _session is not { } session || session.State.Reading ||
            TopLevel.GetTopLevel(this) is not { } top) return;
        var epoch = _activation;
        var generation = session.State.Generation;
        _picking = true;
        UpdateActions(false);
        string? path;
        try
        {
            var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = string.Format(CultureInfo.CurrentCulture, _chooseFolder, session.Card.DisplayName),
                AllowMultiple = false,
            }).ConfigureAwait(true);
            using var selected = folders.Count == 0 ? null : folders[0];
            path = selected?.TryGetLocalPath();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            if (_activation == epoch && session.State.Generation == generation)
                ResultSummary.Text = UiText.InspectFolderPickFailed;
            return;
        }
        finally
        {
            if (_activation == epoch)
            {
                _picking = false;
                UpdateActions(session.State.Reading);
            }
        }

        if (path is not null && _activation == epoch && session.State.Generation == generation)
            Check(path);
    }

    private void Escape(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || _session is not { State.Reading: true } session) return;
        args.Handled = true;
        session.Cancel();
    }

    private void Reveal(bool visible)
    {
        var restore = !visible && CancelInspection.IsFocused;
        CancelInspection.IsVisible = visible;
        RefreshInspection.Opacity = visible ? 0 : 1;
        if (restore && RefreshInspection.IsEffectivelyEnabled) RefreshInspection.Focus();
    }

    private void UpdateActions(bool reading)
    {
        var available = _session is not null && !reading && !_picking;
        RefreshInspection.IsEnabled = available;
        Locate.IsEnabled = available;
        InstallationChoice.IsEnabled = available;
        Compatibility.IsEnabled = available && _session?.State.Result is not null;
    }

    private void Display(InspectionState? state)
    {
        ArchivePanel.Bind(_session, state);
        var reading = state?.Reading == true;
        var result = state?.Result;
        var culture = CultureInfo.CurrentCulture;
        UpdateActions(reading);
        _indicator.Update(reading);
        _updating = true;
        try
        {
            InstallationChoice.ItemsSource = result?.Candidates;
            InstallationChoice.SelectedItem = result?.Selected;
            InstallationChoice.IsVisible = result is { Candidates.Length: > 1 };
        }
        finally
        {
            _updating = false;
        }

        ResultSummary.Text = result is null ? state?.Message : result.Selected is null
            ? result.Status : result.IsVersionMissing
                ? $"{result.Status}  ·  {UiText.InspectNoVersion}"
                : $"{result.Status}  ·  {UiText.Version} {result.Version}";
        SelectedRoot.Text = result?.Selected;
        SelectedRoot.IsVisible = result?.Selected is not null;
        Capabilities.ItemsSource = result?.Capabilities;
        Facts.ItemsSource = result?.Details;
        Digests.IsVisible = result is { Fingerprints.Length: > 0 };
        HashRows.ItemsSource = result?.Fingerprints;
        LastInspection.Text = result is null ? null
            : $"{UiText.InspectLast}  ·  {result.CheckedAt.ToLocalTime().ToString("G", culture)}";
        Changes.ItemsSource = state?.History.Select(change => new InspectionFact(
            $"{change.Time.ToLocalTime().ToString("g", culture)}  ·  {change.Name}",
            $"{change.Previous} → {change.Current}")).ToArray();
        EmptyHistory.IsVisible = state is { History.IsEmpty: true };
    }
}
