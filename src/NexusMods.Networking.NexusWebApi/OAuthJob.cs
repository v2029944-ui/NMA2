using System.Security.Cryptography;
using System.Text;
using DynamicData.Kernel;
using Microsoft.AspNetCore.WebUtilities;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Abstractions.NexusWebApi.DTOs.OAuth;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Sdk;
using NexusMods.Sdk.Jobs;
using R3;

namespace NexusMods.Networking.NexusWebApi;

internal sealed class OAuthJob : IOAuthJob, IJobDefinitionWithStart<OAuthJob, Optional<JwtTokenReply>>
{
    private readonly string _clientId;
    private readonly CancellationToken _token;
    private readonly IIDGenerator _idGenerator;
    private readonly IOSInterop _os;
    private readonly HttpClient _httpClient;
    private readonly Observable<NXMOAuthUrl> _nxmUrlMessages;

    public BehaviorSubject<Uri?> LoginUriSubject { get; } = new(initialValue: null);

    private OAuthJob(
        IIDGenerator idGenerator,
        IOSInterop os,
        HttpClient httpClient,
        Observable<NXMOAuthUrl> nxmUrlMessages, string clientId, CancellationToken token)
    {
        _idGenerator = idGenerator;
        _clientId = clientId;
        _token = token;
        _os = os;
        _httpClient = httpClient;
        _nxmUrlMessages = nxmUrlMessages;
    }

    public static IJobTask<OAuthJob, Optional<JwtTokenReply>> Create(
        IJobMonitor jobMonitor,
        IIDGenerator idGenerator,
        IOSInterop os,
        HttpClient httpClient,
        Observable<NXMOAuthUrl> nxmUrlMessages, string clientId, CancellationToken token)
    {
        var job = new OAuthJob(idGenerator, os, httpClient, nxmUrlMessages, clientId, token);
        return jobMonitor.Begin<OAuthJob, Optional<JwtTokenReply>>(job);
    }

    public async ValueTask<Optional<JwtTokenReply>> StartAsync(IJobContext<OAuthJob> context)
    {
        // see https://www.rfc-editor.org/rfc/rfc7636#section-4.1
        var codeVerifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

        // see https://www.rfc-editor.org/rfc/rfc7636#section-4.2
        var codeChallengeBytes = SHA256.HashData(Encoding.UTF8.GetBytes(codeVerifier));
        var codeChallenge = WebEncoders.Base64UrlEncode(codeChallengeBytes);

        var state = _idGenerator.UUIDv4();
        var uri = OAuth.GenerateAuthorizeUrl(codeChallenge, state, _clientId);
        LoginUriSubject.OnNext(uri);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, _token);
        cts.Token.ThrowIfCancellationRequested();

        // Start listening first, otherwise we might miss the message
        var codeTask = _nxmUrlMessages
            .Where(state, static (oauth, state) => oauth.State == state)
            .Select(url => url.Code)
            .FirstAsync(cts.Token);

        // see https://www.rfc-editor.org/rfc/rfc7636#section-4.3
        try
        {
            cts.CancelAfter(TimeSpan.FromMinutes(3));
            _os.OpenUri(uri);
            var code = await codeTask;
            if (string.IsNullOrWhiteSpace(code)) return Optional<JwtTokenReply>.None;
            var token = await OAuth.AuthorizeToken(codeVerifier, code, _httpClient, cts.Token, _clientId);
            return token;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested &&
            !_token.IsCancellationRequested && !context.CancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("OAuth sign-in timed out");
        }
        finally { await cts.CancelAsync(); }
    }

    public void Dispose()
    {
        LoginUriSubject.Dispose();
    }
}
