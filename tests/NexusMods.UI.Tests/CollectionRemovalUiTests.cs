using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Helpers;
using NexusMods.App.UI.Pages.CollectionDownload;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Sdk;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionRemovalUiTests(AvaloniaApp app)
{
    [Fact]
    public async Task RejectedRemovalKeepsTheEditorOpenAndReportsTheReason()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var connection = services.GetRequiredService<IConnection>();
        var navigation = Substitute.For<IWorkspaceController>();
        var notifications = Substitute.For<IWindowNotificationService>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Мои коллекции");
        var first = Assert.Single(CollectionGroup.All(connection.Db));
        var (file, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var items = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var installed = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, items);
        Assert.True(installed.AsCollectionGroup().IsReadOnly);
        var before = connection.Db;

        var result = await CollectionDeleteHelpers.DeleteCollectionAsync(
            first.CollectionGroupId, manager, navigation, connection, notifications);

        Assert.False(result);
        Assert.Empty(navigation.ReceivedCalls());
        notifications.Received(1).ShowToast(UiText.CollectionDeleteBlocked, ToastNotificationVariant.Failure);
        Assert.Equal(before.BasisTxId, connection.Db.BasisTxId);
        Assert.True(CollectionGroup.Load(connection.Db, first.CollectionGroupId).IsValid());

        var installedId = installed.AsCollectionGroup().CollectionGroupId;
        Assert.True(await CollectionDeleteHelpers.DeleteCollectionAsync(
            installedId, manager, navigation, connection, notifications));
        Assert.Equal(first.CollectionGroupId, Assert.Single(CollectionGroup.All(connection.Db)).CollectionGroupId);
        var original = new CollectionLoadoutPageContext { LoadoutId = profile.LoadoutId, GroupId = installedId };
        navigation.Received(1).ReplacePages(
            Arg.Is<Func<CollectionLoadoutPageContext, bool>>(matches => matches(original)),
            Arg.Is<Optional<PageData>>(replacement => replacement.HasValue &&
                replacement.Value.FactoryId == CollectionDownloadPageFactory.StaticId));
    }

    [Fact]
    public async Task OnlyTheDeletedLocalCollectionLeavesItsPage()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var connection = services.GetRequiredService<IConnection>();
        var navigation = Substitute.For<IWorkspaceController>();
        var notifications = Substitute.For<IWindowNotificationService>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Мой профиль");
        var first = Assert.Single(CollectionGroup.All(connection.Db));
        var second = await CollectionCreator.CreateNewCollectionGroup(connection, profile.LoadoutId, "Вторая");

        Assert.True(await CollectionDeleteHelpers.DeleteCollectionAsync(
            second.CollectionGroupId, manager, navigation, connection, notifications));
        Assert.Equal(first.CollectionGroupId, Assert.Single(CollectionGroup.All(connection.Db)).CollectionGroupId);
        var keep = new LoadoutPageContext { LoadoutId = profile.LoadoutId, GroupScope = first.CollectionGroupId };
        var remove = new LoadoutPageContext { LoadoutId = profile.LoadoutId, GroupScope = second.CollectionGroupId };
        navigation.Received(1).ReplacePages(Arg.Is<Func<LoadoutPageContext, bool>>(matches =>
            matches(remove) && !matches(keep)));
        Assert.False(await CollectionDeleteHelpers.DeleteCollectionAsync(
            second.CollectionGroupId, manager, navigation, connection, notifications));
        notifications.Received(1).ShowToast(UiText.CollectionDeleteBlocked, ToastNotificationVariant.Failure);
        Assert.Single(navigation.ReceivedCalls());
    }
}
