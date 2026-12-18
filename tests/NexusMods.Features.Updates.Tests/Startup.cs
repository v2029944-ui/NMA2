using Microsoft.Extensions.DependencyInjection;

namespace NexusMods.Features.Updates.Tests;

public class Startup
{
    public void ConfigureServices(IServiceCollection services) => services.AddModUpdates();
}
