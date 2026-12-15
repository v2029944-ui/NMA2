using NexusMods.Sdk.Localization;
using System.Reactive.Disposables;
using NexusMods.Paths;
using Avalonia.Platform.Storage;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Sdk;
using NexusMods.Sdk.Settings;
using NexusMods.UI.Sdk;
using NexusMods.UI.Sdk.Settings;
using R3;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;
using ConfigurablePathsContainer = NexusMods.UI.Sdk.Settings.ConfigurablePathsContainer;
using Disposable = R3.Disposable;
using ISettingsManager = NexusMods.Sdk.Settings.ISettingsManager;
using ReactiveCommand = R3.ReactiveCommand;

namespace NexusMods.App.UI.Controls.Settings.SettingEntries.PathsList;

public class SettingPathsViewModel : AViewModel<ISettingPathsViewModel>, ISettingPathsViewModel
{
    public IPropertyValueContainer ValueContainer => ConfigurablePathsContainer;
    public ConfigurablePathsContainer ConfigurablePathsContainer { get; }
    [Reactive] public bool HasChanged { get; private set; }

    public IStorageProvider? StorageProvider { get; set; }
    public ReactiveCommand CommandChangeLocation { get; }

    public SettingPathsViewModel(ISettingsManager settings, IWindowNotificationService notifications,
        ConfigurablePathsContainer pathsContainer)
    {
        ConfigurablePathsContainer = pathsContainer;

        CommandChangeLocation = new ReactiveCommand(
            executeAsync: async (_, cancellationToken) =>
            {
                if (StorageProvider is not { } storage) return;
                try
                {
                    var paths = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
                    {
                        AllowMultiple = false,
                        Title = UiText.StoragePick,
                    });
                    if (paths.Count != 1 || paths[0].TryGetLocalPath() is not { } localPath) return;
                    var previous = pathsContainer.PreviousValue;
                    var pending = await Task.Run(() => PrepareLocation(previous, localPath), cancellationToken);
                    if (pending == null)
                    {
                        notifications.ShowToast(UiText.StorageConflict, ToastNotificationVariant.Failure);
                        return;
                    }
                    if (pending == previous) return;
                    pathsContainer.CurrentValue = pending;
                    pathsContainer.Update(settings);
                    notifications.ShowToast(UiText.StorageSaved, ToastNotificationVariant.Success);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    pathsContainer.ResetToPrevious();
                    notifications.ShowToast(UiText.SettingsFailed, ToastNotificationVariant.Failure);
                }
            }, awaitOperation: AwaitOperation.Drop, configureAwait: true, maxSequential: 1
        );

        this.WhenActivated(disposables =>
        {
            Disposable.Create(this, static vm => vm.StorageProvider = null).AddTo(disposables);

            ValueContainer.WhenAnyValue(x => x.HasChanged)
                .BindToVM(this, vm => vm.HasChanged)
                .DisposeWith(disposables);
        });
    }

    internal static ConfigurablePath[]? PrepareLocation(ConfigurablePath[] previous, string selected)
    {
        var fs = FileSystem.Shared;
        var folder = fs.FromUnsanitizedFullPath(selected);
        if (!folder.DirectoryExists()) return null;
        var known = previous.Select(p => p.ToPath(fs)).ToArray();
        var target = known.Contains(folder) ? folder : folder.Combine("NMA2-Archives");
        var index = Array.IndexOf(known, target);
        if (index == 0) return previous;
        if (index < 0)
        {
            // A store indexes and collects its .nx files. Never adopt another library.
            if (known.Any(path => path.InFolder(target) || target.InFolder(path))) return null;
            if (target.DirectoryExists() && (target.EnumerateFiles(recursive: false).Any() ||
                                             target.EnumerateDirectories(recursive: false).Any())) return null;
            if (!target.DirectoryExists()) target.CreateDirectory();
        }

        // First location receives new files. All previous archives remain readable.
        var primary = index < 0 ? new ConfigurablePath(null, target.ToString()) : previous[index];
        return [primary, .. previous.Where((_, i) => i != index)];
    }
}

[UsedImplicitly]
public class SettingPathsFactory : IInteractionControlFactory<ConfigurablePathsContainerOption>
{
    public IInteractionControl Create(
        IServiceProvider serviceProvider,
        ISettingsManager settingsManager,
        ConfigurablePathsContainerOption containerOptions,
        PropertyConfig propertyConfig)
    {
        return new SettingPathsViewModel(
             settings: settingsManager,
             notifications: serviceProvider.GetRequiredService<IWindowNotificationService>(),
             pathsContainer: new ConfigurablePathsContainer(
                 value: propertyConfig.GetValueCasted<ConfigurablePath[]>(settingsManager),
                 defaultValue: propertyConfig.GetDefaultValueCasted<ConfigurablePath[]>(settingsManager),
                 config: propertyConfig
             )
        );
    }
}

