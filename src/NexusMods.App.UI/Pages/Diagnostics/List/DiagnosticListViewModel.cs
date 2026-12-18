using System.Reactive.Disposables;
using System.Reactive.Linq;
using JetBrains.Annotations;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.App.UI.Controls.Diagnostics;
using NexusMods.App.UI.Controls.Navigation;
using NexusMods.App.UI.Resources;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Settings;
using NexusMods.UI.Sdk.Icons;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;
using ObservableExtensions = R3.ObservableExtensions;

namespace NexusMods.App.UI.Pages.Diagnostics;

[UsedImplicitly]
internal class DiagnosticListViewModel : APageViewModel<IDiagnosticListViewModel>, IDiagnosticListViewModel
{
    private const DiagnosticFilter AllFilter = DiagnosticFilter.Critical | DiagnosticFilter.Warnings | DiagnosticFilter.Suggestions;
    private readonly IDiagnosticManager _manager;
    [Reactive] public DiagnosticCheck Check { get; private set; } = new(DiagnosticStatus.Waiting);
    [Reactive] public IDiagnosticEntryViewModel[] DiagnosticEntries { get; private set; } = [];
    [Reactive] public LoadoutId LoadoutId { get; set; }
    [Reactive] public int NumCritical { get; private set; }
    [Reactive] public int NumWarnings { get; private set; }
    [Reactive] public int NumSuggestions { get; private set; }
    [Reactive] public bool HasHiddenIssues { get; private set; }
    [Reactive] public DiagnosticFilter Filter { get; set; } = AllFilter;

    public DiagnosticListViewModel(
        IWindowManager windowManager,
        IDiagnosticManager diagnosticManager,
        IDiagnosticWriter diagnosticWriter,
        ISettingsManager settingsManager) : base(windowManager)
    {
        _manager = diagnosticManager;
        TabIcon = IconValues.Cardiology;
        TabTitle = Language.DiagnosticListViewModel_DiagnosticListViewModel_Diagnostics;

        this.WhenActivated(disposable =>
        {
            var details = new SerialDisposable().DisposeWith(disposable);
            var minimum = settingsManager.Get<DiagnosticSettings>().MinimumSeverity;
            IDiagnosticEntryViewModel[] rows = [];
            var profile = LoadoutId;

            void OpenDetails((Diagnostic issue, NavigationInformation navigation) request)
            {
                if (Check.Status != DiagnosticStatus.Succeeded || profile != LoadoutId ||
                    !DiagnosticEntries.Any(row => ReferenceEquals(row.Diagnostic, request.issue))) return;

                var controller = GetWorkspaceController();
                var page = new PageData
                {
                    FactoryId = DiagnosticDetailsPageFactory.StaticId,
                    Context = new DiagnosticDetailsPageContext { Diagnostic = request.issue, LoadoutId = profile },
                };
                controller.OpenPage(WorkspaceId, page, controller.GetOpenPageBehavior(page, request.navigation));
            }

            void Refresh()
            {
                (NumSuggestions, NumWarnings, NumCritical) = Check.Counts(minimum);
                if (Check.Status != DiagnosticStatus.Succeeded)
                {
                    HasHiddenIssues = false;
                    if (DiagnosticEntries.Length != 0) DiagnosticEntries = [];
                    return;
                }

                var visible = Filter == AllFilter && minimum == DiagnosticSeverity.Suggestion
                    ? rows
                    : rows.Where(row => row.Severity >= minimum && (Filter & SeverityToFilter(row.Severity)) != DiagnosticFilter.None).ToArray();
                HasHiddenIssues = visible.Length < rows.Length;
                if (!DiagnosticEntries.SequenceEqual(visible)) DiagnosticEntries = visible;
            }

            this.WhenAnyValue(vm => vm.LoadoutId)
                .Select(id => _manager.ObserveCheck(id)
                    .OnUI()
                    .StartWith(new DiagnosticCheck(DiagnosticStatus.Waiting)))
                .Switch()
                .SubscribeWithErrorLogging(check =>
                {
                    Check = check;
                    if (profile != LoadoutId || check.Status is DiagnosticStatus.Failed or DiagnosticStatus.Cancelled or DiagnosticStatus.Missing)
                    {
                        details.Disposable = null;
                        profile = LoadoutId;
                        rows = [];
                    }

                    // Hide the old result immediately while work is pending. Identical results
                    // for this profile can reuse the row models and the existing commands.
                    if (check.Status == DiagnosticStatus.Succeeded &&
                        (rows.Length != check.Diagnostics.Count || !rows.Select(static row => row.Diagnostic).SequenceEqual(check.Diagnostics)))
                    {
                        var subscriptions = new CompositeDisposable();
                        details.Disposable = subscriptions;
                        rows = check.Diagnostics.Select(diagnostic => (IDiagnosticEntryViewModel)
                            new DiagnosticEntryViewModel(diagnostic, diagnosticWriter, OpenDetails, subscriptions)).ToArray();
                    }
                    Refresh();
                })
                .DisposeWith(disposable);

            ObservableExtensions.AsSystemObservable(settingsManager.GetChanges<DiagnosticSettings>(prependCurrent: true))
                .Select(settings => settings.MinimumSeverity)
                .DistinctUntilChanged()
                .OnUI()
                .SubscribeWithErrorLogging(value =>
                {
                    minimum = value;
                    Refresh();
                })
                .DisposeWith(disposable);
            this.WhenAnyValue(vm => vm.Filter).SubscribeWithErrorLogging(_ => Refresh()).DisposeWith(disposable);
            Disposable.Create(() =>
            {
                Check = new DiagnosticCheck(DiagnosticStatus.Waiting);
                rows = [];
                Refresh();
            }).DisposeWith(disposable);
        });
    }

    public void Retry() => _manager.Retry(LoadoutId);

    private static DiagnosticFilter SeverityToFilter(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Critical => DiagnosticFilter.Critical,
        DiagnosticSeverity.Warning => DiagnosticFilter.Warnings,
        DiagnosticSeverity.Suggestion => DiagnosticFilter.Suggestions,
        _ => DiagnosticFilter.None,
    };
}
