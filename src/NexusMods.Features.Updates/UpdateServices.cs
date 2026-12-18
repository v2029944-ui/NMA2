using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexusMods.App.UI.Workbench;
using NexusMods.Paths;
using NexusMods.Sdk;

namespace NexusMods.Features.Updates;

public static class UpdateServices
{
    public static IServiceCollection AddModUpdates(this IServiceCollection services)
    {
        services.TryAddSingleton<IArchiveReview, ArchiveReviewer>();
        // A page or a gallery may be the first reader. Never capture its shorter-lived
        // provider in a catalog that remains active for the rest of the application.
        services.TryAddSingleton(static root => new VersionCatalog(root));
        services.TryAddSingleton(static root => new UpdateSettings(root.GetRequiredService<IFileSystem>()
            .GetKnownPath(NmaPaths.SelectBase(KnownPath.LocalApplicationDataDirectory)).Combine("NMA2/Account")));
        services.TryAddSingleton<IUpdateCatalog>(VersionCatalog.For);
        services.TryAddSingleton<IUpdatePlanner>(s => s.GetRequiredService<IUpdateCatalog>());
        services.TryAddSingleton<IUpdateQueue>(s => s.GetRequiredService<IUpdateCatalog>());
        services.TryAddSingleton<IUpdateHistory>(s => s.GetRequiredService<IUpdateCatalog>());
        return services;
    }
}
