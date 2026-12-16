using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;

namespace NexusMods.Abstractions.Games;

/// <summary>
///     Adds games related serialization services.
/// </summary>
public static class Services
{
    /// <summary>
    ///     Adds known Game entity related serialization services.
    /// </summary>
    public static IServiceCollection AddGames(this IServiceCollection services)
    {
        return services
            // Every game retains its own instance via Lazy<ISortOrderManager>.
            // Sharing one manager would overwrite another game's registered order varieties.
            .AddTransient<SortOrderManager>()
            .AddSingleton<SortOrderSubscriptions>()
            .AddHostedService<SortOrderSubscriptions>(s => s.GetRequiredService<SortOrderSubscriptions>())
            .AddSortOrderItemModel()
            .AddSortOrderQueriesSql()
            .AddLoadoutItemGroupPriorityModel();
    }
}
