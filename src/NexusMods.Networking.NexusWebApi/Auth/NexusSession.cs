using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Abstractions.NexusWebApi.DTOs;
using NexusMods.Abstractions.NexusWebApi.DTOs.OAuth;
using NexusMods.Abstractions.NexusWebApi.Types;

namespace NexusMods.Networking.NexusWebApi.Auth;

public enum NexusLoginKind { None, Personal, Browser }

/// <summary>
/// Shared by the UI, V1 client and protocol handlers. An attempted sign-in is independent
/// of the current account until verification and the user's storage choice both succeed.
/// </summary>
public sealed class NexusSession : BaseHttpMessageFactory, IAuthenticatingMessageFactory
{
    private readonly IAccountStore _store;
    private readonly NexusServiceClient _transport;
    private readonly OAuth _oauth;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile AccountSecret? _active;
    private bool _loaded;
    internal bool CanPersist => _store.CanPersist;
    internal bool Saved { get; private set; }
    internal bool StorageError { get; private set; }
    internal NexusLoginKind Kind => _active is { } current
        ? current.Key == null ? NexusLoginKind.Browser : NexusLoginKind.Personal
        : NexusLoginKind.None;

    internal NexusSession(IAccountStore store, NexusServiceClient transport, OAuth oauth, TimeProvider time,
        bool environmentOnly = false)
    {
        _store = store;
        _transport = transport;
        _oauth = oauth;
        _time = time;
        if (!environmentOnly) return;
        _loaded = true;
        var developerKey = Environment.GetEnvironmentVariable(ApiKeyMessageFactory.NexusApiKeyEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(developerKey)) _active = new AccountSecret { Key = developerKey };
    }

    internal static AccountSecret Personal(string key)
    {
        key = key.Trim();
        if (key.Length is < 1 or > 4096 || key.Any(c => c is < '!' or > '~'))
            throw new ArgumentException("Invalid API key format");
        return new AccountSecret { Key = key };
    }

    internal AccountSecret Browser(JwtTokenReply reply, string client, string? previousRefresh = null)
    {
        var refresh = reply.RefreshToken ?? previousRefresh;
        if (string.IsNullOrWhiteSpace(reply.AccessToken) || string.IsNullOrWhiteSpace(refresh) ||
            string.IsNullOrWhiteSpace(client) || reply.ExpiresIn is 0 or > 315360000)
            throw new InvalidDataException("Invalid OAuth response");
        var issued = reply.CreatedAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(reply.CreatedAt) : _time.GetUtcNow();
        var expires = issued.AddSeconds(reply.ExpiresIn);
        if (expires <= _time.GetUtcNow()) throw new InvalidDataException("OAuth response has expired");
        return new AccountSecret { Client = client, Access = reply.AccessToken, Refresh = refresh, Expires = expires };
    }

    internal async Task<UserInfo> Connect(AccountSecret candidate, bool save, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var info = await ReadProfile(candidate, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // A desktop keyring may need the user to unlock it. Keep the session gate,
            // but never hold the Avalonia dispatcher during storage I/O.
            if (save) await Task.Run(() => _store.Save(candidate), token).ConfigureAwait(false);
            else await Task.Run(_store.Forget, token).ConfigureAwait(false);
            _active = candidate;
            Saved = save;
            StorageError = false;
            _loaded = true;
            return info;
        }
        finally { _gate.Release(); }
    }

    internal async Task Disconnect()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _active = null;
            _loaded = true;
            Saved = false;
            StorageError = true;
            await Task.Run(_store.Forget).ConfigureAwait(false);
            StorageError = false;
        }
        finally { _gate.Release(); }
    }

    private bool Expiring(AccountSecret value) =>
        value.Key == null && value.Expires <= _time.GetUtcNow().AddMinutes(1);

    private async ValueTask<AccountSecret?> Current(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!_loaded)
            {
                try
                {
                    _active = await Task.Run(_store.Read, token).ConfigureAwait(false);
                    Saved = _active != null;
                    StorageError = false;
                    _loaded = true;
                }
                catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
                {
                    StorageError = true;
                    return null;
                }
            }

            var current = _active;
            if (current?.Key is not null || current == null) return current;
            if (string.IsNullOrEmpty(current.Client) || current.Client != _oauth.ClientId)
                return null;
            if (!Expiring(current)) return current;
            var reply = await _oauth.RefreshToken(current.Refresh!, token).ConfigureAwait(false)
                ?? throw new InvalidDataException("Empty OAuth response");
            var updated = Browser(reply, current.Client, current.Refresh);
            if (Saved) await Task.Run(() => _store.Save(updated), CancellationToken.None).ConfigureAwait(false);
            _active = updated;
            return updated;
        }
        finally { _gate.Release(); }
    }

    private static void Attach(HttpRequestMessage message, AccountSecret account)
    {
        var uri = message.RequestUri!;
        NexusServiceClient.RequireOfficial(uri);
        if (account.Key is { } key)
        {
            if (uri.IdnHost != "api.nexusmods.com" || !uri.AbsolutePath.StartsWith("/v1/", StringComparison.Ordinal))
                throw new InvalidOperationException("Personal keys are limited to Nexus REST requests");
            message.Headers.Add("apikey", key);
        }
        else message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Access);
    }

    public override async ValueTask<HttpRequestMessage> Create(HttpMethod method, Uri uri)
    {
        NexusServiceClient.RequireOfficial(uri);
        var current = await Current(CancellationToken.None).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException();
        var request = await base.Create(method, uri);
        Attach(request, current);
        return request;
    }

    public override AuthenticationHeaderValue? GetAuthenticationHeaderValue() =>
        _active is { Key: null, Access: not null } user && !Expiring(user) && user.Client == _oauth.ClientId
            ? new AuthenticationHeaderValue("Bearer", user.Access) : null;

    internal async ValueTask<AuthenticationHeaderValue?> BrowserHeader(CancellationToken token)
    {
        if (_active is not { Key: null }) return null;
        await Current(token).ConfigureAwait(false);
        return GetAuthenticationHeaderValue();
    }

    public override async ValueTask<bool> IsAuthenticated() => await Current(CancellationToken.None) != null;

    public ValueTask<UserInfo?> Verify(INexusApiClient unused, CancellationToken token) => Check(token);

    internal async ValueTask<UserInfo?> Check(CancellationToken token)
    {
        var current = await Current(token).ConfigureAwait(false);
        if (current == null) return null;
        var profile = await ReadProfile(current, token).ConfigureAwait(false);
        return ReferenceEquals(current, _active) ? profile : null;
    }

    private async Task<UserInfo> ReadProfile(AccountSecret account, CancellationToken token)
    {
        var url = account.Key != null
            ? new Uri($"{ClientConfig.LegacyApiEndpoint}/users/validate.json")
            : new Uri(ClientConfig.UsersUrl, "oauth/userinfo");
        using var request = await base.Create(HttpMethod.Get, url);
        Attach(request, account);
        using var response = await _transport.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new UnauthorizedAccessException();
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Nexus Mods could not verify this account", null, response.StatusCode);

        if (account.Key != null)
        {
            var info = await response.Content.ReadFromJsonAsync(ValidateInfo.GetTypeInfo(), token).ConfigureAwait(false)
                ?? throw new InvalidDataException();
            return Profile(info._UserId, info.Name, info.ProfileUrl, info.IsPremium, info.IsSupporter);
        }
        var user = await response.Content.ReadFromJsonAsync(OAuthUserInfo.GetTypeInfo(), token).ConfigureAwait(false);
        if (user == null || !ulong.TryParse(user.Sub, out var id) || user.MembershipRoles == null)
            throw new InvalidDataException();
        return Profile(id, user.Name, user.Avatar,
            user.MembershipRoles.Any(x => x is MembershipRole.Premium or MembershipRole.LifetimePremium),
            user.MembershipRoles.Contains(MembershipRole.Supporter));
    }

    private static UserInfo Profile(ulong id, string name, Uri? avatar, bool premium, bool supporter)
    {
        if (id == 0 || string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(char.IsControl))
            throw new InvalidDataException("Invalid Nexus Mods profile");
        return new UserInfo
        {
            UserId = UserId.From(id),
            Name = name,
            AvatarUrl = avatar is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 }
                && (avatar.IdnHost == "nexusmods.com" || avatar.IdnHost.EndsWith(".nexusmods.com", StringComparison.OrdinalIgnoreCase))
                    ? avatar : null,
            UserRole = premium ? UserRole.Premium : supporter ? UserRole.Supporter : UserRole.Free,
        };
    }
}
