using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Tests.Framework;
using ReactiveUI;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionMenuLifetimeTests(AvaloniaApp app)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletePermissionIsActiveOnlyWhileAttachedAndFollowsTheCurrentGroups(bool page)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var connection = services.GetRequiredService<IConnection>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Меню коллекций");
        var group = Assert.Single(CollectionGroup.All(connection.Db));
        var other = await CollectionCreator.CreateNewCollectionGroup(connection, profile.LoadoutId, "Вторая");
        await WindowHost.OnUi(async () =>
        {
            var (owner, delete) = Create(services, host.Window.ViewModel!.WorkspaceController,
                profile.LoadoutId, group.CollectionGroupId, page);
            using (owner.Activator.Activate())
            {
                await Expect(delete, true);
            }

            await Expect(delete, false);
            await manager.RemoveCollection(other.CollectionGroupId);

            using (owner.Activator.Activate())
            {
                await Expect(delete, false);
                var added = await CollectionCreator.CreateNewCollectionGroup(connection, profile.LoadoutId, "Третья");
                await Expect(delete, true);
                await manager.RemoveCollection(added.CollectionGroupId);
                await Expect(delete, false);
            }
            Assert.Equal(group.CollectionGroupId, Assert.Single(CollectionGroup.All(connection.Db)).CollectionGroupId);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectionDoesNotKeepAClosedCollectionAlive(bool page)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var profile = await services.GetRequiredService<ILoadoutManager>()
            .CreateLoadout(NmaFixture.Game(services), "Закрытие коллекции");
        var group = Assert.Single(CollectionGroup.All(connection.Db));
        var reference = await Dispatcher.UIThread.InvokeAsync(() => AttachAndClose(services,
            host.Window.ViewModel!.WorkspaceController, profile.LoadoutId, group.CollectionGroupId, page));

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!deadline.IsCancellationRequested && reference.IsAlive)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(100);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.False(reference.IsAlive);
        Assert.Equal(group.CollectionGroupId, Assert.Single(CollectionGroup.All(connection.Db)).CollectionGroupId);
        GC.KeepAlive(connection);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AttachAndClose(IServiceProvider services, IWorkspaceController controller,
        LoadoutId loadoutId, CollectionGroupId groupId, bool page)
    {
        var (owner, _) = Create(services, controller, loadoutId, groupId, page);
        using var active = owner.Activator.Activate();
        return new WeakReference(owner);
    }

    private static (IActivatableViewModel Owner, ICommand Delete) Create(IServiceProvider services,
        IWorkspaceController controller, LoadoutId loadoutId, CollectionGroupId groupId, bool page)
    {
        if (page)
        {
            var table = new LoadoutViewModel(services.GetRequiredService<IWindowManager>(), services, loadoutId, groupId);
            return (table, table.CommandDeleteGroup);
        }

        var data = new PageData
        {
            FactoryId = LoadoutPageFactory.StaticId,
            Context = new LoadoutPageContext { LoadoutId = loadoutId, GroupScope = groupId },
        };
        var menu = new CollectionLeftMenuItemViewModel(controller, controller.ActiveWorkspace.Id, data, services, groupId);
        return (menu, Assert.Single(menu.AdditionalContextMenuItems).Command);
    }

    private static async Task Expect(ICommand command, bool expected)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        while (command.CanExecute(null) != expected && !deadline.IsCancellationRequested)
            await Task.Delay(20);

        Assert.Equal(expected, command.CanExecute(null));
    }
}
