using NexusMods.Sdk.Localization;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.CLI.Types;
using NexusMods.Sdk;
using NexusMods.Sdk.ProxyConsole;

namespace NexusMods.CLI;

/// <summary>
/// CLI verbs for the protocols
/// </summary>
public static class ProtocolVerbs
{
    /// <summary>
    /// Adds the protocol verbs to the <see cref="IServiceCollection"/>
    /// </summary>
    /// <param name="services"></param>
    /// <returns></returns>
    public static IServiceCollection AddProtocolVerbs(this IServiceCollection services) =>
        services.AddVerb(() => AssociateNxm)
            .AddVerb(() => ProtocolInvoke);


    [Verb("associate-nxm", nameof(UiText.CliVerbAssociateNxm))]
    private static async Task<int> AssociateNxm([Injected] IOSInterop osInterop)
    {
        await osInterop.RegisterUriSchemeHandler("nxm");
        return 0;
    }
    
    [Verb("protocol-invoke", nameof(UiText.CliVerbProtocolInvoke))]
    private static async Task<int> ProtocolInvoke([Injected] IRenderer renderer,
        [Option("u", "url", nameof(UiText.CliOptionUrl))] Uri uri,
        [Injected] IEnumerable<IIpcProtocolHandler> handlers,
        [Injected] CancellationToken token)
    {
        var handler = handlers.FirstOrDefault(iter => iter.Protocol == uri.Scheme);
        if (handler == null)
            throw new Exception($"Unsupported protocol \"{uri.Scheme}\"");

        await handler.Handle(uri.ToString(), token);

        return 0;
    }

}
