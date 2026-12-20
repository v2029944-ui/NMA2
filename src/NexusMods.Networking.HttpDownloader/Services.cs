using System.Net;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Sdk;

namespace NexusMods.Networking.HttpDownloader;

public static class Services
{
    public static IServiceCollection AddHttpDownloader(this IServiceCollection services)
    {
        return services.AddSingleton<HttpClient>(_ =>
        {
            var client = new HttpClient(new ReadRetryHandler(new SocketsHttpHandler(), Task.Delay))
            {
                DefaultRequestVersion = HttpVersion.Version11,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
            };
            client.DefaultRequestHeaders.UserAgent.Add(ApplicationConstants.UserAgent);
            return client;
        });
    }
}

/// <summary>
/// Retry transient responses to bodyless reads. The download job separately handles
/// transport failures, including a connection lost after the response headers.
/// </summary>
internal sealed class ReadRetryHandler(HttpMessageHandler inner, Func<TimeSpan, CancellationToken, Task> wait)
    : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Content is not null || (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head))
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        request.Options.TryGetValue(DownloadBudget.Key, out var budget);
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt > 0) budget?.Begin(request);
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (attempt == 3 || response.StatusCode is not
                (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError
                or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
                return response;

            var retry = response.Headers.RetryAfter;
            var delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow) ??
                TimeSpan.FromSeconds((1 << attempt) * 3 + Random.Shared.NextDouble());
            // Do not retry earlier than the server permits or silently wait for hours.
            if (delay > TimeSpan.FromMinutes(2) || budget?.CanRetry(delay) == false) return response;
            response.Dispose();
            await wait(delay < TimeSpan.Zero ? TimeSpan.Zero : delay, cancellationToken).ConfigureAwait(false);
        }
    }
}
