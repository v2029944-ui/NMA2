using NexusMods.Sdk;

namespace NexusMods.Networking.NexusWebApi.Auth;

/// <summary>Account requests never share default headers, redirects or cookies with downloads.</summary>
internal sealed class NexusServiceClient : HttpClient
{
    public NexusServiceClient() : this(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(12),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    }) { }

    internal NexusServiceClient(HttpMessageHandler handler) : base(handler)
    {
        Timeout = TimeSpan.FromSeconds(30);
        MaxResponseContentBufferSize = 16 * 1024 * 1024;
        DefaultRequestHeaders.UserAgent.Add(ApplicationConstants.UserAgent);
    }

    public static void RequireOfficial(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.IdnHost is not ("api.nexusmods.com" or "users.nexusmods.com"))
            throw new InvalidOperationException("Invalid Nexus Mods service address");
    }
}
