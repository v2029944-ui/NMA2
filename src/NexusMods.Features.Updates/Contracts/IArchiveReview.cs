using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.App.UI.Workbench;
using NexusMods.Networking.ModUpdates;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

public interface IArchiveReview
{
    Task<ReviewReport> ScanAsync(IReadOnlyList<string> files, CancellationToken token, IProgress<int>? progress = null);
    Task<IDisposable> LockVerifiedAsync(IReadOnlyList<string> files, ReviewReport report, CancellationToken token);
}
