using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.Abstractions.Loadouts;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.Collections;
using NexusMods.DataModel.Undo;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.ProxyConsole;
using NexusMods.SingleProcess;
using NexusMods.StandardGameLocators.TestHelpers;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewCommandGuardTests
{
    private sealed class Versions(IServiceProvider provider, IFileStore store, TemporaryFileManager temporary)
        : StubbedFileHasherService(provider, store, temporary), IFileHashesService
    {
        bool IFileHashesService.TryGetVanityVersion(LocatorIdsWithGameStore ids, out VanityVersion version)
        {
            version = VanityVersion.From("2.1");
            return true;
        }

        bool IFileHashesService.TryGetLocatorIdsForVanityVersion(GameStore storeType, VanityVersion requested, out LocatorId[] ids)
        {
            ids = [LocatorId.From("2030021")];
            return true;
        }
    }

    private sealed class CommandServices(IServiceProvider services, IFileHashesService versions) : IServiceProvider
    {
        public object? GetService(Type type) => type == typeof(IFileHashesService) ? versions : services.GetService(type);
    }

    [Theory]
    [InlineData("Toggle")]
    [InlineData("Collection")]
    [InlineData("Undo")]
    public async Task CurrentOwnerIsCheckedForDirectCommands(string operation)
    {
        await using var lab = new PreviewActionFixture();
        var owner = await lab.Manager.CreateLoadout(lab.Game, "first");
        var second = await lab.Manager.CreateLoadout(lab.Game, "second");
        var item = await lab.Archive("shared");
        var first = await lab.Install(owner.LoadoutId, item);
        var next = await lab.Install(second.LoadoutId, item);
        var connection = lab.Connection;
        var basis = connection.Db;
        var revision = EntityId.From(basis.BasisTxId.Value);

        async Task Execute(Loadout.ReadOnly profile, LoadoutItemGroup.ReadOnly group)
        {
            switch (operation)
            {
                case "Toggle":
                    await LoadoutViewModel.HandleToggleItemEnabledState([group.AsLoadoutItem().LoadoutItemId], connection);
                    break;
                case "Collection":
                    await CollectionCreator.CreateNewCollectionGroup(connection, profile.LoadoutId, "extra");
                    break;
                case "Undo":
                    await new UndoService(connection).RevertTo(new LoadoutRevision(profile.Id, revision, DateTimeOffset.UnixEpoch));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        await Execute(owner, first);
        Assert.NotEqual(basis.BasisTxId, connection.Db.BasisTxId);
        var former = await lab.Retire(second.LoadoutId);
        var before = connection.Db;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Execute(former, next));
        Assert.Equal(before.BasisTxId, connection.Db.BasisTxId);
        Assert.False(LoadoutItem.Load(connection.Db, next.Id).IsDisabled);
        Assert.Equal(owner.LoadoutId, lab.Manager.GetCurrentlyActiveLoadout(lab.Game).Value);
    }

    [Theory]
    [InlineData("SetVersion")]
    [InlineData("DeleteItems")]
    [InlineData("Revert")]
    public async Task ActualCliRefusesFormerProfileWithoutRunningTheVerb(string command)
    {
        await using var lab = new PreviewActionFixture();
        var owner = await lab.Manager.CreateLoadout(lab.Game, "ordinary");
        var second = await lab.Manager.CreateLoadout(lab.Game, "former");
        var item = await lab.Archive("addon");
        var first = await lab.Install(owner.LoadoutId, item);
        var next = await lab.Install(second.LoadoutId, item);
        var services = lab.Services;
        var versions = ActivatorUtilities.CreateInstance<Versions>(services);
        var commandServices = new CommandServices(services, versions);

        Task<int> Run(Loadout.ReadOnly profile, LoadoutItemGroup.ReadOnly group)
        {
            string[] arguments = command switch
            {
                "SetVersion" => ["loadout", "version", "set", "-l", profile.Name, "-v", "2.1"],
                "DeleteItems" => ["loadout", "group", "items", "delete", "-l", profile.Name, "-g",
                    group.AsLoadoutItem().Name, "-f", "**/*"],
                "Revert" => ["loadout", "revert", "-l", profile.Name, "-r", "0"],
                _ => throw new ArgumentOutOfRangeException(nameof(command)),
            };
            var cli = new CommandLineConfigurator(commandServices, services.GetServices<VerbDefinition>(),
                services.GetServices<ModuleDefinition>());
            return cli.RunAsync(arguments, Substitute.For<IRenderer>(), default);
        }

        var basis = lab.Connection.Db;
        Assert.Equal(0, await Run(owner, first));
        Assert.NotEqual(basis.BasisTxId, lab.Connection.Db.BasisTxId);
        var former = await lab.Retire(second.LoadoutId);
        var before = lab.Connection.Db;
        var children = LoadoutItemGroup.Load(before, next.Id).Children.Select(child => child.Id).ToArray();
        Assert.NotEmpty(children);
        Assert.NotEqual(0, await Run(former, next));
        var parser = services.GetRequiredService<IOptionParser<Loadout.ReadOnly>>();
        Assert.False(parser.TryParse(former.Name, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal(before.BasisTxId, lab.Connection.Db.BasisTxId);
        Assert.Equal(former.GameVersion, Loadout.Load(lab.Connection.Db, former.Id).GameVersion);
        Assert.Equal(children, LoadoutItemGroup.Load(lab.Connection.Db, next.Id).Children.Select(child => child.Id));
    }
}
