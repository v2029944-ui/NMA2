using System.Globalization;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.NexusModsApi;
using NuGet.Versioning;

namespace NexusMods.App.UI.Workbench;

public sealed record PageFile(EntityId Id, string Name, string Version, long? Bytes, uint Number)
{
    public override string ToString() => $"{Name}   ·   {Version}   ·   #{Number}" +
        (Bytes.HasValue ? $"   ·   {ArchiveSize.Format(Bytes.Value)}" : "");
}
