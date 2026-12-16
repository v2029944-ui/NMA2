using System.Text.Json;
using DynamicData.Kernel;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.NexusWebApi.DTOs.OAuth;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Sdk;
using NexusMods.Sdk.Jobs;
using R3;

namespace NexusMods.Networking.NexusWebApi.Auth;

/// <summary>
/// helper class to deal with OAuth2 authentication messages
/// </summary>
public class OAuth
{
    // NOTE(erri120): The backend has a list of valid redirect URLs and client IDs.
    // We can't change these on our own.
    public const string OAuthRedirectUrl = "nxm://oauth/callback";
    internal const string RegistrationFile = "NMA2.oauth-client.txt";
    // The public client identifier belongs to this independent application. It is
    // never a client secret, an API key, or the ID of the original Nexus Mods App.
    public static bool IsConfigured => DefaultClient != null;
    private static string? DefaultClient => RegisteredClient(AppContext.BaseDirectory,
        Environment.GetEnvironmentVariable("NMA2_OAUTH_CLIENT_ID"));

    internal static string? RegisteredClient(string directory, string? configured)
    {
        if (Valid(configured)) return configured;
        try { return ReadClient(Path.Combine(directory, RegistrationFile)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? ReadClient(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > 256) return null;
        var value = File.ReadAllText(path).Trim();
        return Valid(value) ? value : null;
    }

    private readonly string? _directory;
    public string? ClientId { get; private set; }
    public bool Ready => Valid(ClientId);
    private static bool Valid(string? value) => value is { Length: > 0 and <= 200 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public void Configure(string? clientId)
    {
        var value = clientId?.Trim();
        if (!string.IsNullOrWhiteSpace(value) && !Valid(value)) throw new ArgumentException("Invalid client ID");
        if (_directory != null)
        {
            var file = Path.Combine(_directory, "OAuth.client");
            if (string.IsNullOrEmpty(value))
            {
                if (Directory.Exists(_directory)) File.Delete(file);
            }
            else
            {
                Directory.CreateDirectory(_directory);
                var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(tmp, value);
                    File.Move(tmp, file, overwrite: true);
                }
                finally { File.Delete(tmp); }
            }
        }
        ClientId = string.IsNullOrWhiteSpace(value) ? DefaultClient : value;
    }

    private readonly IJobMonitor _jobMonitor;
    private readonly ILogger<OAuth> _logger;
    private readonly HttpClient _http;
    private readonly IOSInterop _os;
    private readonly IIDGenerator _idGenerator;
    private readonly Subject<NXMOAuthUrl> _nxmUrlMessages = new();

    /// <summary>
    /// constructor
    /// </summary>
    public OAuth(
        IJobMonitor jobMonitor,
        ILogger<OAuth> logger,
        HttpClient http,
        IIDGenerator idGenerator,
        IOSInterop os, string? directory = null)
    {
        _jobMonitor = jobMonitor;
        _logger = logger;
        _http = http;
        _os = os;
        _directory = directory;
        _idGenerator = idGenerator;
        ClientId = DefaultClient;
        if (directory == null) return;
        try
        {
            ClientId = ReadClient(Path.Combine(directory, "OAuth.client")) ?? ClientId;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not load OAuth registration");
        }
    }

    /// <summary>
    /// Make an authorization request
    /// </summary>
    public async Task<JwtTokenReply?> AuthorizeRequest(CancellationToken cancellationToken)
    {
        if (!Ready) throw new InvalidOperationException("OAuth client is not configured");
        cancellationToken.ThrowIfCancellationRequested();
        NexusServiceClient.RequireOfficial(ClientConfig.OAuthUrl);
        var job = OAuthJob.Create(
            jobMonitor: _jobMonitor,
            idGenerator: _idGenerator,
            os: _os,
            httpClient: _http,
            nxmUrlMessages: _nxmUrlMessages, clientId: ClientId!, token: cancellationToken
        );

        var res = await job;
        return res.ValueOrDefault();
    }
    
    /// <summary>
    /// Add a new url as a response to an OAuth request
    /// </summary>
    public void AddUrl(NXMOAuthUrl url)
    {
        _nxmUrlMessages.OnNext(url);
    }

    /// <summary>
    /// request a new access token
    /// </summary>
    /// <param name="refreshToken">the refresh token</param>
    /// <param name="cancel"></param>
    /// <returns>a new token reply</returns>
    public async Task<JwtTokenReply?> RefreshToken(string refreshToken, CancellationToken cancel)
    {
        if (!Ready) throw new InvalidOperationException("OAuth client is not configured");
        NexusServiceClient.RequireOfficial(ClientConfig.OAuthUrl);
        var request = new Dictionary<string, string>
        {
            { "grant_type", "refresh_token" },
            { "client_id", ClientId! },
            { "refresh_token", refreshToken },
        };

        using var content = new FormUrlEncodedContent(request);

        using var response = await _http.PostAsync($"{ClientConfig.OAuthUrl}/token", content, cancel);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Nexus Mods authentication failed", null, response.StatusCode);
        var responseString = await response.Content.ReadAsStringAsync(cancel);
        return JsonSerializer.Deserialize<JwtTokenReply>(responseString);
    }

    internal static async Task<JwtTokenReply?> AuthorizeToken(
        string verifier,
        string code,
        HttpClient httpClient,
        CancellationToken cancel,
        string clientId)
    {
        NexusServiceClient.RequireOfficial(ClientConfig.OAuthUrl);
        var request = new Dictionary<string, string> {
            { "grant_type", "authorization_code" },
            { "client_id", clientId },
            { "redirect_uri", OAuthRedirectUrl },
            { "code", code },
            { "code_verifier", verifier },
        };

        using var content = new FormUrlEncodedContent(request);

        using var response = await httpClient.PostAsync($"{ClientConfig.OAuthUrl}/token", content, cancel);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Nexus Mods authentication failed", null, response.StatusCode);
        var responseString = await response.Content.ReadAsStringAsync(cancel);
        return JsonSerializer.Deserialize<JwtTokenReply>(responseString);
    }

    internal static Uri GenerateAuthorizeUrl(string challenge, string state, string? clientId = null)
    {
        var request = new Dictionary<string, string?>
        {
            { "response_type", "code" },
            { "scope", "openid profile" },
            { "code_challenge_method", "S256" },
            { "client_id", clientId ?? DefaultClient ?? throw new InvalidOperationException("OAuth client is not configured") },
            { "redirect_uri",  OAuthRedirectUrl },
            { "code_challenge", challenge },
            { "state", state },
        };

        return new Uri(QueryHelpers.AddQueryString($"{ClientConfig.OAuthUrl}/authorize", request));
    }
}
