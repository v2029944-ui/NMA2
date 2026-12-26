using Microsoft.Extensions.DependencyInjection;

namespace NexusMods.Games.REEngine.Tests;

public class Startup
{
    public void ConfigureServices(IServiceCollection services) => services.AddSingleton(TimeProvider.System);
}
