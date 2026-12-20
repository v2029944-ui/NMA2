using NexusMods.Sdk.Localization;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.App.UI.Windows;
using Avalonia.ReactiveUI;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Resources;
using NexusMods.UI.Sdk.Icons;
using NexusMods.MnemonicDB.Abstractions;
using R3;
using ReactiveUI;
using Humanizer;
using ReactiveCommand = R3.ReactiveCommand;

namespace NexusMods.App.UI.Pages.CollectionDownload;

public partial class CollectionDownloadView : ReactiveUserControl<ICollectionDownloadViewModel>
{
    public CollectionDownloadView()
    {
        InitializeComponent();

        TreeDataGridViewHelper.SetupTreeDataGridAdapter<CollectionDownloadView, ICollectionDownloadViewModel, CompositeItemModel<EntityId>, EntityId>(this, DownloadsTree, vm => vm.TreeDataGridAdapter
        );

        this.WhenActivated(d =>
            {
                this.BindCommand(ViewModel, vm => vm.CommandViewOnNexusMods, view => view.MenuItemViewOnNexusMods)
                    .DisposeWith(d);

                this.BindCommand(ViewModel, vm => vm.CommandOpenJsonFile, view => view.MenuItemOpenJsonFile)
                    .DisposeWith(d);

                this.BindCommand(ViewModel, vm => vm.CommandDeleteCollectionRevision, view => view.MenuItemDeleteCollectionRevision)
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.CollectionStatusText, view => view.TextCollectionStatus.Text)
                    .DisposeWith(d);

                this.BindCommand(ViewModel, vm => vm.CommandViewCollection, view => view.ButtonViewCollection)
                    .DisposeWith(d);

                this.BindCommand(ViewModel, vm => vm.CommandDownloadRequiredItems, view => view.ButtonDownloadRequiredItems)
                    .DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.CommandInstallRequiredItems, view => view.ButtonInstallRequiredItems)
                    .DisposeWith(d);

                this.BindCommand(ViewModel, vm => vm.CommandDownloadOptionalItems, view => view.ButtonDownloadOptionalItems)
                    .DisposeWith(d);
                this.BindCommand(ViewModel, vm => vm.CommandInstallOptionalItems, view => view.ButtonInstallOptionalItems)
                    .DisposeWith(d);

                this.BindCommand(ViewModel, vm => vm.CommandUpdateCollection, view => view.ButtonUpdateCollection)
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.TreeDataGridAdapter.Source.Value, view => view.DownloadsTree.Source)
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.BackgroundImage)
                    .WhereNotNull()
                    .SubscribeWithErrorLogging(image => HeaderBorderBackground.Background = new ImageBrush { Source = image, Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top })
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.TileImage)
                    .WhereNotNull()
                    .SubscribeWithErrorLogging(image => CollectionImage.Source = image)
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.Name, view => view.CollectionName.Text)
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.AuthorName, view => view.AuthorName.Text)
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.AuthorAvatar, view => view.AuthorAvatar.Source)
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.ModCount, view => view.NumDownloads.Text,
                        v => string.Format(UiText.ModCount, v)
                    )
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.EndorsementCount, view => view.Endorsements.Text,
                        v => Convert.ToInt32(v).ToMetric(null, 1)
                    )
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.TotalDownloads, view => view.TotalDownloads.Text,
                        v => Convert.ToInt32(v).ToMetric(null, 1)
                    )
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.TotalSize, view => view.TotalSize.Text)
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.OverallRating, view => view.OverallRating.Text, p => p.Value.ToString("P0"))
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.RequiredModCount, view => view.RequiredDownloadsCount.Text,
                        v => v.ToString("N0")
                    )
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.OptionalModCount, view => view.OptionalDownloadsCount.Text,
                        v => v.ToString("N0")
                    )
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.RevisionNumber, view => view.Revision.Text,
                        revision => UiMessage.Format(UiText.Revision, revision)
                    )
                    .DisposeWith(d);

                var current = new System.Reactive.Disposables.SerialDisposable().DisposeWith(d);
                this.WhenAnyValue(view => view.ViewModel)
                    .Subscribe(model =>
                    {
                        var bindings = new System.Reactive.Disposables.CompositeDisposable();
                        current.Disposable = bindings;
                        BindDownloadState(model, bindings);
                    }).DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.OverallRating)
                    .Select(rating =>
                    {
                        return rating.Value switch
                        {
                            >= 0.75 => "HighRating",
                            >= 0.5 => "MidRating",
                            >= 0.01 => "LowRating",
                            _ => "NoRating",
                        };
                    })
                    .Subscribe(className =>
                        {
                            OverallRatingPanel.Classes.Add(className);
                            OverallRating.Text = className == "NoRating" ? "--" : ViewModel!.OverallRating.Value.ToString("P0");
                        }
                    )
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.CanDownloadAutomatically)
                    .Subscribe(canDownloadAutomatically =>
                    {
                        ButtonDownloadRequiredItems.RequiresPremium = !canDownloadAutomatically;
                        ButtonDownloadOptionalItems.RequiresPremium = !canDownloadAutomatically;

                    }).DisposeWith(d);
            }
        );

        ButtonViewOptionalMods.Command = new ReactiveCommand(_ => TabControl.SelectedItem = OptionalTab);
    }

    private void BindDownloadState(ICollectionDownloadViewModel? model, System.Reactive.Disposables.CompositeDisposable bindings)
    {
        ReviewRevisions.IsVisible = model is CollectionDownloadViewModel;
        if (model is CollectionDownloadViewModel current) bindings.Add(BindReview(current));
        if (model?.TreeDataGridAdapter is not { } adapter)
        {
            DownloadsTree.Source = null;
            Spinner.IsVisible = false;
            ButtonUpdateCollection.IsVisible = false;
            ArrowRight.IsVisible = false;
            NewestRevision.IsVisible = false;
            ButtonViewCollection.IsVisible = false;
            ButtonDownloadRequiredItems.IsVisible = false;
            ButtonInstallRequiredItems.IsVisible = false;
            ButtonDownloadOptionalItems.IsVisible = false;
            ButtonInstallOptionalItems.IsVisible = false;
            return;
        }

        BindUpdateStatus(model, bindings);
        BindInstructions(model, bindings);
        BindDownloadActions(model, adapter, bindings);
    }

    private IDisposable BindReview(CollectionDownloadViewModel current)
    {
        Func<CollectionRevisionMetadata.ReadOnly, CancellationToken, Task<bool>> callback =
            (revision, token) => ShowReviewAsync(current, revision, token);
        current.ReviewUpdate = callback;
        return System.Reactive.Disposables.Disposable.Create(() =>
        {
            if (ReferenceEquals(current.ReviewUpdate, callback)) current.ReviewUpdate = null;
        });
    }

    private void ReviewSaved(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (ViewModel is CollectionDownloadViewModel current)
            await ShowReviewAsync(current, null, CancellationToken.None).ConfigureAwait(true);
    });

    private async Task<bool> ShowReviewAsync(CollectionDownloadViewModel model, CollectionRevisionMetadata.ReadOnly? incoming,
        CancellationToken token)
    {
        if (!ReviewRevisions.IsEnabled || TopLevel.GetTopLevel(this) is not Window owner) return false;
        ReviewRevisions.IsEnabled = false;
        try
        {
            var plan = await Task.Run(() => model.Review.Prepare(incoming, token), token).ConfigureAwait(true);
            if (!owner.IsVisible || !ReferenceEquals(model, ViewModel) || token.IsCancellationRequested) return false;
            var dialog = new CollectionReviewWindow(model.Name, plan.Choices.Select(item => item.Label).ToArray(),
                plan.Target.Label, incoming.HasValue, (selected, ct) => model.Review.ReadAsync(plan, selected, ct));
            using var registration = token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible) dialog.Close(false);
            }));
            var open = await dialog.ShowDialog<bool>(owner).ConfigureAwait(true);
            if (!open || !incoming.HasValue || token.IsCancellationRequested || !ReferenceEquals(model, ViewModel)) return false;
            model.Review.Revalidate(plan, 0);
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception error) when (SupportDialog.CanReport(error))
        {
            if (ReferenceEquals(model, ViewModel)) TextCollectionStatus.Text = UiText.VChanged;
            return false;
        }
        finally
        {
            ReviewRevisions.IsEnabled = true;
            if (owner.IsActive && ReferenceEquals(model, ViewModel)) ReviewRevisions.Focus(NavigationMethod.Tab);
        }
    }

    private void BindUpdateStatus(ICollectionDownloadViewModel model, System.Reactive.Disposables.CompositeDisposable bindings)
    {
        model.WhenAnyValue(
                vm => vm.IsUpdateAvailable.Value,
                vm => vm.NewestRevisionNumber.Value
            )
            .Subscribe(tuple =>
                {
                    var (isUpdateAvailable, optional) = tuple;

                    ButtonUpdateCollection.IsVisible = isUpdateAvailable;
                    ArrowRight.IsVisible = isUpdateAvailable;
                    NewestRevision.IsVisible = isUpdateAvailable;

                    if (optional.HasValue)
                    {
                        ButtonUpdateCollection.Text = UiMessage.Format(UiText.ReviewUiReviewTarget, optional.Value);
                        NewestRevision.Text = UiMessage.Format(UiText.Revision, optional.Value);
                    }
                }
            ).DisposeWith(bindings);

        model.WhenAnyValue(
                vm => vm.IsDownloading.Value,
                vm => vm.IsInstalling.Value,
                static (downloading, installing) => downloading || installing
            )
            .Subscribe(active => Spinner.IsVisible = active)
            .DisposeWith(bindings);
    }

    private void BindInstructions(ICollectionDownloadViewModel model, System.Reactive.Disposables.CompositeDisposable bindings)
    {
        model.WhenAnyValue(
                vm => vm.RequiredModCount,
                vm => vm.OptionalModCount,
                vm => vm.InstructionsRenderer,
                vm => vm.RequiredModsInstructions,
                vm => vm.OptionalModsInstructions)
            .Subscribe(tuple =>
            {
                var (required, optional, renderer, requiredNotes, optionalNotes) = tuple;
                var hasInstructions = renderer is not null || requiredNotes.Length > 0 || optionalNotes.Length > 0;
                var hasOptional = optional > 0;

                if ((!hasOptional && ReferenceEquals(TabControl.SelectedItem, OptionalTab)) ||
                    (!hasInstructions && ReferenceEquals(TabControl.SelectedItem, InstructionsTab)))
                    TabControl.SelectedItem = RequiredTab;

                TabControl.Classes.Set("SingleTab", !hasOptional && !hasInstructions);
                OptionalTab.IsVisible = hasOptional;
                InstructionsTab.IsVisible = hasInstructions;
                RequiredModsEmptyState.IsActive = required == 0;
                RequiredTab.Content = required == 0 ? RequiredModsEmptyState : TabItemContent;
                ButtonViewOptionalMods.IsVisible = hasOptional;
                ButtonViewOptionalMods.Text = UiMessage.Format(UiText.ViewOptional, optional);

                CollectionInstructionsExpander.IsVisible = renderer is not null;
                CollectionInstructionsRendererHost.ViewModel = renderer;
                RequiredModsInstructionsExpander.IsVisible = requiredNotes.Length > 0;
                RequiredModsInstructions.ItemsSource = requiredNotes;
                OptionalModsInstructionsExpander.IsVisible = optionalNotes.Length > 0;
                OptionalModsInstructions.ItemsSource = optionalNotes;
            }).DisposeWith(bindings);
    }

    private void BindDownloadActions(ICollectionDownloadViewModel model, CollectionDownloadTreeDataGridAdapter adapter,
        System.Reactive.Disposables.CompositeDisposable bindings)
    {
        this.WhenAnyValue(view => view.TabControl.SelectedItem)
            .Subscribe(selectedItem =>
            {
                if (ReferenceEquals(selectedItem, RequiredTab))
                    adapter.Filter.Value = CollectionDownloadsFilter.OnlyRequired;
                else if (ReferenceEquals(selectedItem, OptionalTab))
                    adapter.Filter.Value = CollectionDownloadsFilter.OnlyOptional;
            }).DisposeWith(bindings);

        model.WhenAnyValue(
            vm => vm.CountDownloadedRequiredItems,
            vm => vm.CountDownloadedOptionalItems,
            vm => vm.IsInstalled.Value,
            vm => vm.HasInstalledAllOptionalItems.Value,
            vm => vm.CanDownloadAutomatically
            )
            .CombineLatest(adapter.Filter.AsSystemObservable(), static (a, b) => (a.Item1, a.Item2, a.Item3, a.Item4, a.Item5, b))
            .Subscribe(tuple =>
            {
                var (countDownloadedRequiredItems, countDownloadedOptionalItems, isInstalled, hasInstalledAllOptionals, automatic, filter) = tuple;
                var hasDownloadedAllRequiredItems = countDownloadedRequiredItems == model.RequiredDownloadsCount;
                var hasDownloadedAllOptionalItems = countDownloadedOptionalItems == model.OptionalDownloadsCount;

                ButtonViewCollection.IsVisible = isInstalled;

                ButtonDownloadRequiredItems.IsVisible = !hasDownloadedAllRequiredItems;
                ButtonInstallRequiredItems.IsVisible = !isInstalled && (hasDownloadedAllRequiredItems || automatic);
                ButtonInstallRequiredItems.Text = hasDownloadedAllRequiredItems
                    ? Language.CollectionDownloadViewModel_InstallCollection
                    : UiText.CollectionFetchAndInstall;

                ButtonDownloadOptionalItems.IsVisible = filter == CollectionDownloadsFilter.OnlyOptional && !hasDownloadedAllOptionalItems;
                ButtonInstallOptionalItems.IsVisible = filter == CollectionDownloadsFilter.OnlyOptional && hasDownloadedAllOptionalItems && !hasInstalledAllOptionals;
            }).DisposeWith(bindings);
    }
}
