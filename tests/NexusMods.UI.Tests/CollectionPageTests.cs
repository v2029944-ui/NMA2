using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Pages.CollectionDownload;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.UI.Sdk;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionPageTests(AvaloniaApp app)
{
    [Fact]
    public async Task ALocalCollectionInstallsInOneActionAndCanFinishAfterTheLastChildWasCommitted()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var provider = CollectionRepeatTests.ServicesFor(fixture);
        var db = provider.GetRequiredService<IConnection>();
        var profile = await provider.GetRequiredService<ILoadoutManager>()
            .CreateLoadout(NmaFixture.Game(provider), "Один клик");
        var (_, revision) = await CollectionRepeatTests.Import(provider, fixture, omitLast: false);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var notifications = provider.GetRequiredService<IWindowNotificationService>();

        await WindowHost.OnUi(async () =>
        {
            var page = ActivatorUtilities.CreateInstance<CollectionDownloadViewModel>(provider, revision, profile.LoadoutId);
            using var active = page.Activator.Activate();
            ICommand action = page.CommandInstallRequiredItems;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            async Task Until(Func<bool> condition)
            {
                while (!condition()) await Task.Delay(20, timeout.Token);
            }
            int SuccessCount() => notifications.ReceivedCalls()
                .Count(call => call.GetMethodInfo().Name == nameof(IWindowNotificationService.ShowToast) &&
                               call.GetArguments()[1] is ToastNotificationVariant.Success);

            await Until(() => action.CanExecute(null));
            Assert.False(page.IsInstalled.Value);
            Assert.Empty(NexusCollectionLoadoutGroup.All(db.Db));
            action.Execute(null);
            await Until(() => page.IsInstalled.Value && SuccessCount() == 1 && !page.IsInstalling.Value);
            Assert.False(action.CanExecute(null));
            var group = Assert.Single(NexusCollectionLoadoutGroup.All(db.Db));
            Assert.False(group.IsSetupPending);
            Assert.False(LoadoutItem.Load(db.Db, group.Id).IsDisabled);
            var ids = NexusCollectionItemLoadoutGroup.All(db.Db).Select(x => x.Id).Order().ToArray();
            Assert.Equal(20, ids.Length);

            // Simulate a process stopping between the last child write and finishing setup.
            using (var tx = db.BeginTransaction())
            {
                tx.Add(group.Id, LoadoutItem.Disabled, Null.Instance);
                tx.Add(group.Id, NexusCollectionLoadoutGroup.SetupPending, Null.Instance);
                await tx.Commit();
            }
            Assert.False(CollectionDownloader.IsFullyInstalled(required, group.AsCollectionGroup(), db.Db));
            await Until(() => !page.IsInstalled.Value && action.CanExecute(null));
            action.Execute(null);
            await Until(() => page.IsInstalled.Value && SuccessCount() == 2 && !page.IsInstalling.Value);
            Assert.False(action.CanExecute(null));
            var resumed = Assert.Single(NexusCollectionLoadoutGroup.All(db.Db));
            Assert.Equal(group.Id, resumed.Id);
            Assert.False(resumed.IsSetupPending);
            Assert.False(LoadoutItem.Load(db.Db, group.Id).IsDisabled);
            Assert.True(CollectionDownloader.IsFullyInstalled(required, resumed.AsCollectionGroup(), db.Db));
            Assert.Equal(ids, NexusCollectionItemLoadoutGroup.All(db.Db).Select(x => x.Id).Order());
        });
    }
}
