using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.ReactiveUI;
using NexusMods.App.UI.Helpers;
using NexusMods.Sdk.Localization;
using R3;
using NexusMods.UI.Sdk;
using ReactiveUI;

namespace NexusMods.App.UI.Pages.Settings;

public partial class SettingsView : ReactiveUserControl<ISettingsPageViewModel>
{
    private CancellationTokenSource? _pending;

    public SettingsView()
    {
        InitializeComponent();

        this.WhenActivated(d =>
            {
                d.Add(System.Reactive.Disposables.Disposable.Create(() => _pending?.Cancel()));
                if (ViewModel is { } page)
                    d.Add(page.HasAnyValueChanged.Subscribe(_ => RefreshTransfer()));

                this.BindCommand(ViewModel, viewModel => viewModel.SaveCommand, view => view.SaveButton)
                    .DisposeWith(d);

                this.BindCommand(ViewModel, viewModel => viewModel.CancelCommand, view => view.CancelButton)
                    .DisposeWith(d);

                this.WhenAnyValue(
                    view => view.ViewModel!.SettingEntries,
                    view => view.ViewModel!.Sections
                ).Select(tuple =>
                {
                    var (entries, sections) = tuple;

                    var dict = sections.ToDictionary(x => x.Descriptor.Id);
                    var grouped = entries
                        .OrderBy(x => x.Config.Options.DisplayName, StringComparer.OrdinalIgnoreCase)
                        .GroupBy(x => x.Config.Options.Section)
                        .OrderByDescending(x => dict[x.Key].Descriptor.Priority);

                    var res = new List<IViewModelInterface>();

                    foreach (var group in grouped)
                    {
                        res.Add(dict[group.Key]);
                        res.AddRange(group);
                    }

                    return res;
                }).BindToView(this, view => view.SettingEntriesItemsControl.ItemsSource).DisposeWith(d);
            }
        );
    }

    private void ImportPreferences(object? sender, RoutedEventArgs args) =>
        UiOperation.Run(this, () => TransferAsync(save: false));

    private void ExportPreferences(object? sender, RoutedEventArgs args) =>
        UiOperation.Run(this, () => TransferAsync(save: true));

    private void RefreshTransfer()
    {
        var dirty = ViewModel?.HasAnyValueChanged.Value == true;
        TransferBar.IsEnabled = _pending == null && !dirty;
        if (!dirty && string.Equals(TransferStatus.Text, UiText.PreferencesReview, StringComparison.Ordinal))
            TransferStatus.IsVisible = false;
    }

    private async Task TransferAsync(bool save)
    {
        if (_pending is not null || ViewModel is not { } page || page.HasAnyValueChanged.Value ||
            TopLevel.GetTopLevel(this) is not { } host) return;

        using var pending = new CancellationTokenSource();
        _pending = pending;
        var token = pending.Token;
        RefreshTransfer();
        TransferStatus.IsVisible = false;
        try
        {
            var file = await TransferPicker.PickAsync(host.StorageProvider, PreferencesTransfer.Extension,
                NexusMods.App.UI.Resources.Language.SettingsView_Title, save).ConfigureAwait(true);
            if (file is null || token.IsCancellationRequested || page != ViewModel || page.HasAnyValueChanged.Value) return;

            if (save)
                await page.Preferences.ExportAsync(file, token).ConfigureAwait(true);
            else
                await page.Preferences.PreviewAsync(file, token).ConfigureAwait(true);
            if (token.IsCancellationRequested || page != ViewModel) return;

            TransferStatus.Text = save ? UiText.PreferencesSaved :
                page.HasAnyValueChanged.Value ? UiText.PreferencesReview : UiText.PreferencesSame;
            TransferStatus.IsVisible = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or
                                  JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            if (token.IsCancellationRequested || page != ViewModel) return;
            TransferStatus.Text = UiText.PreferencesError;
            TransferStatus.IsVisible = true;
        }
        finally
        {
            _pending = null;
            RefreshTransfer();
        }
    }
}

