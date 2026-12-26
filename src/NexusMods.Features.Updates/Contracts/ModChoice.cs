using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Extensions;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.HttpDownloader;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Features.Updates;

public sealed record ModChoice(ModRelease File, ModRelease? Next, NexusModsFileMetadata.ReadOnly? Download)
{
    public bool Obsolete => Next != null;
    public bool CanClean => !File.IsReadOnly && Next?.IsReadOnly != true && !File.Pinned && Obsolete && File.Unused;
    public string? NextVersion => Download?.Version ?? Next?.Info.Version;
    public EntityId? Target => Next?.Id.Value ?? Download?.Id;
    public IEnumerable<ModUse> Installations => File.Editable.Where(use =>
        Next == null || !Next.Uses.Any(n => n.Profile == use.Profile && n.Parent == use.Parent));

    // The selected profile chooses the game. Uninstalled library files can still be downloaded.
    public bool HasUpdate => !File.IsReadOnly && Next?.IsReadOnly != true && File.Available && !File.Pinned && Target.HasValue && (Installations.Any() || File.Unused && Download.HasValue);
    public bool CanReleaseAfterUpdate => File.CanReleaseAfterUpdate && Installations.Count() == File.Uses.Count;
}
