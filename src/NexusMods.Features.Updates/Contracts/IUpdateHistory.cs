using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.App.UI.Workbench;
using NexusMods.Networking.ModUpdates;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

public interface IUpdateHistory
{
    UpdateHistory[] History();
    bool CanUndo(UpdateHistory receipt);
    Task UndoAsync(Guid batch, CancellationToken token);
    Task<int> PurgeExpiredAsync(DateTimeOffset now, CancellationToken token);
}
