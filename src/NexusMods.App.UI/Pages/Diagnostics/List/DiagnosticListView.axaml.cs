using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia.ReactiveUI;
using JetBrains.Annotations;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Extensions;
using NexusMods.App.UI.Resources;
using ReactiveUI;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.Diagnostics;

[UsedImplicitly]
public partial class DiagnosticListView : ReactiveUserControl<IDiagnosticListViewModel>
{
    public DiagnosticListView()
    {
        InitializeComponent();
        var progress = new ReadIndicator(CheckMessage);

        this.WhenActivated(disposable =>
            {
                this.WhenAnyValue(view => view.ViewModel!.Check, view => view.ViewModel!.HasHiddenIssues)
                    .Subscribe(update =>
                    {
                        var (check, filtered) = update;
                        HealthyStatus.IsVisible = check.IsHealthy;
                        TabControl.IsVisible = check.Status == DiagnosticStatus.Succeeded && !check.IsHealthy;
                        RetryCheck.IsVisible = check.Status is DiagnosticStatus.Failed or DiagnosticStatus.Cancelled;
                        CheckNotice.IsVisible = check.Status != DiagnosticStatus.Succeeded || filtered;
                        progress.Update(CheckNotice.IsVisible, check.Status is DiagnosticStatus.Waiting or DiagnosticStatus.Running);
                        CheckMessage.Text = check.Status switch
                        {
                            DiagnosticStatus.Running => UiText.HealthRunning,
                            DiagnosticStatus.Cancelled => UiText.HealthCancelled,
                            DiagnosticStatus.Missing => UiText.HealthMissing,
                            DiagnosticStatus.Failed => UiText.HealthFailed,
                            DiagnosticStatus.Succeeded => UiText.HealthFiltered,
                            _ => UiText.HealthPending,
                        };
                    })
                    .DisposeWith(disposable);
                RetryCheck.Click += Retry;
                Disposable.Create(() => RetryCheck.Click -= Retry).DisposeWith(disposable);

                this.WhenAnyValue(
                        view => view.ViewModel!.NumCritical,
                        view => view.ViewModel!.NumWarnings,
                        view => view.ViewModel!.NumSuggestions
                    )
                    .Subscribe(counts =>
                        {
                            var (numCritical, numWarnings, numSuggestions) = counts;
                            var total = numCritical + numWarnings + numSuggestions;

                            // set tab headers
                            AllTab.Header = string.Format(Language.DiagnosticListView_DiagnosticListView_All, total);
                            SuggestionTab.Header = string.Format(Language.DiagnosticListView_DiagnosticListView_Suggestions, numSuggestions);
                            WarningTab.Header = string.Format(Language.DiagnosticListView_DiagnosticListView_Warnings, numWarnings);
                            CriticalTab.Header = string.Format(Language.DiagnosticListView_DiagnosticListView_Critical, numCritical);


                        }
                    )
                    .DisposeWith(disposable);

                this.OneWayBind(ViewModel, vm => vm.DiagnosticEntries, view => view.HealthCheckItemsControl.ItemsSource)
                    .DisposeWith(disposable);

                this.WhenAnyValue(view => view.TabControl.SelectedItem)
                    .Select(selectedItem =>
                    {
                        if (ReferenceEquals(selectedItem, AllTab)) return DiagnosticFilter.Suggestions | DiagnosticFilter.Warnings | DiagnosticFilter.Critical;
                        if (ReferenceEquals(selectedItem, SuggestionTab)) return DiagnosticFilter.Suggestions;
                        if (ReferenceEquals(selectedItem, WarningTab)) return DiagnosticFilter.Warnings;
                        if (ReferenceEquals(selectedItem, CriticalTab)) return DiagnosticFilter.Critical;
                        return DiagnosticFilter.Suggestions | DiagnosticFilter.Warnings | DiagnosticFilter.Critical;
                    })
                    .Subscribe(filter =>
                    {
                        ViewModel!.Filter = filter;
                    })
                    .DisposeWith(disposable);
            }
        );
    }

    private void Retry(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => ViewModel?.Retry();
}
