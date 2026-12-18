using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.Query;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Sdk;
using R3;
using UserInDb = NexusMods.Abstractions.NexusModsLibrary.Models.User;

namespace NexusMods.Networking.NexusWebApi;

public enum RestoreStatus { None, Retrying, Throttled, Rejected }

/// <summary>One verified identity for the native manager, workbench and NXM requests.</summary>
public sealed class LoginManager : IDisposable, ILoginManager
{
    private readonly IConnection _conn;
    private readonly NexusSession _session;
    private readonly OAuth _oauth;
    private readonly ILogger<LoginManager> _logger;
    private readonly SemaphoreSlim _changes = new(1, 1);
    private readonly BehaviorSubject<UserInfo?> _userInfo = new(initialValue: null);
    private readonly IDisposable _periodicRefresh;
    private readonly TimeProvider _clock;
    private sealed record VerifiedProfile(UserInfo? Account, DateTimeOffset CheckedAt,
        RestoreStatus Status = RestoreStatus.None, TimeSpan RetryDelay = default);
    private volatile VerifiedProfile _verified = new(null, DateTimeOffset.MinValue);
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(1);

    public LoginManager(IConnection conn, NexusSession session, OAuth oauth, ILogger<LoginManager> logger,
        TimeProvider? clock = null)
    {
        _conn = conn;
        _session = session;
        _oauth = oauth;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _periodicRefresh = Observable.Timer(TimeSpan.FromMinutes(55), TimeSpan.FromMinutes(55))
            .SubscribeAwait(async (_, token) => await RefreshIfNeeded(TimeSpan.FromMinutes(50), token), configureAwait: false);
    }

    public Observable<UserInfo?> UserInfoObservable => _userInfo;
    public UserInfo? UserInfo
    {
        get
        {
            var verified = _verified;
            return _clock.GetUtcNow() - verified.CheckedAt < MaxAge ? verified.Account : null;
        }
    }
    public NexusLoginKind ConnectionKind => _session.Kind;
    public bool CanPersist => _session.CanPersist;
    public bool Saved => _session.Saved;
    public bool StorageError => _session.StorageError;
    public RestoreStatus RestoreStatus => _verified.Status;
    public bool AccountCheckDue
    {
        get
        {
            var state = _verified;
            var age = _clock.GetUtcNow() - state.CheckedAt;
            // Expire a cached profile even when its last scheduled refresh failed.
            return state.Account != null ? age >= MaxAge
                : state.Status == RestoreStatus.Retrying && age >= state.RetryDelay;
        }
    }
    public string? ClientId => _oauth.ClientId;
    public bool BrowserReady => _oauth.Ready;

    private async Task Publish(UserInfo? user, RestoreStatus status = RestoreStatus.None)
    {
        var previous = _verified;
        var delay = status == RestoreStatus.Retrying
            ? TimeSpan.FromMinutes(previous.RetryDelay.TotalMinutes switch { 0 => 1, 1 => 5, _ => 15 })
            : TimeSpan.Zero;
        _verified = new VerifiedProfile(user, _clock.GetUtcNow(), status, delay);
        if (user == previous.Account) return;
        _userInfo.OnNext(user);
        if (user == null) return;
        try { await AddUserToDb(user); }
        catch (Exception) { _logger.LogWarning("Could not cache public account details locally"); }
    }

    public Task<UserInfo> ConnectPersonalAsync(string key, bool remember, CancellationToken token = default) =>
        Connect(NexusSession.Personal(key), remember, token);

    private async Task<UserInfo> Connect(AccountSecret secret, bool remember, CancellationToken token)
    {
        await _changes.WaitAsync(token);
        try
        {
            var user = await _session.Connect(secret, remember, token);
            await Publish(user);
            return user;
        }
        finally { _changes.Release(); }
    }

    public Task<UserInfo?> RefreshAsync(CancellationToken token = default) => VerifyAsync(minAge: null, token);

    private async Task<UserInfo?> VerifyAsync(TimeSpan? minAge, CancellationToken token)
    {
        await _changes.WaitAsync(token);
        try
        {
            // Only an explicit refresh may bypass the automatic schedule.
            if (minAge is { } threshold)
            {
                var state = _verified;
                var age = _clock.GetUtcNow() - state.CheckedAt;
                if (state.Status is RestoreStatus.Throttled or RestoreStatus.Rejected)
                {
                    if (state.Account != null && age >= MaxAge) await Publish(null, state.Status);
                    return UserInfo;
                }
                if (state.Account != null && age < threshold) return state.Account;
                if (state.Status == RestoreStatus.Retrying && age < state.RetryDelay) return null;
            }
            var result = await _session.Check(token);
            await Publish(result);
            return result;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            if (ex is UnauthorizedAccessException)
                await Publish(null, Saved ? RestoreStatus.Rejected : RestoreStatus.None);
            else if (ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests })
            {
                // A rate limit must neither renew a cached profile nor trigger automatic requests.
                if (UserInfo != null) _verified = _verified with { Status = RestoreStatus.Throttled };
                else await Publish(null, RestoreStatus.Throttled);
            }
            else if (UserInfo == null)
                await Publish(null, !Saved ? RestoreStatus.None : ex switch
                {
                    HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError }
                        or OperationCanceledException or TimeoutException => RestoreStatus.Retrying,
                    _ => RestoreStatus.None,
                });
            throw;
        }
        finally { _changes.Release(); }
    }

    public async ValueTask<UserInfo?> GetUserInfoAsync(CancellationToken token = default)
    {
        if (UserInfo is { } current) return current;
        try { return await VerifyAsync(MaxAge, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            _logger.LogWarning("Could not verify Nexus Mods account");
            return null;
        }
    }

    public async Task<bool> GetIsUserLoggedInAsync(CancellationToken token = default) =>
        await GetUserInfoAsync(token) != null;

    internal async Task RefreshIfNeeded(TimeSpan minAge, CancellationToken token)
    {
        var verified = _verified;
        if (verified.Account == null || _clock.GetUtcNow() - verified.CheckedAt < minAge) return;
        try { await VerifyAsync(minAge, token); }
        catch (OperationCanceledException) { }
        catch (Exception) { _logger.LogWarning("Account refresh unavailable"); }
    }

    public IDisposable RefreshOnObservable(Observable<bool> triggerObservable) =>
        triggerObservable.DistinctUntilChanged().Where(active => active)
            .SubscribeAwait(async (_, token) => await RefreshIfNeeded(TimeSpan.FromMinutes(10), token), configureAwait: false);

    public async Task<UserInfo> ConnectBrowserAsync(bool remember, CancellationToken token = default)
    {
        var client = _oauth.ClientId;
        if (!_oauth.Ready || client == null) throw new InvalidOperationException("OAuth client not configured");
        var reply = await _oauth.AuthorizeRequest(token) ?? throw new OperationCanceledException(token);
        token.ThrowIfCancellationRequested();
        if (client != _oauth.ClientId) throw new InvalidOperationException("Client changed");
        return await Connect(_session.Browser(reply, client), remember, token);
    }

    public void ConfigureBrowser(string? client)
    {
        if (ConnectionKind == NexusLoginKind.Browser) throw new InvalidOperationException("Disconnect before changing clients");
        _oauth.Configure(client);
    }

    public async Task LoginAsync(CancellationToken token = default)
    {
        if (!BrowserReady) return;
        try { await ConnectBrowserAsync(false, token); }
        catch (OperationCanceledException) { }
        catch (Exception) { _logger.LogWarning("Unable to sign in through the browser"); }
    }

    public async Task Logout()
    {
        await _changes.WaitAsync();
        try
        {
            await Publish(null);
            await _session.Disconnect();
            // Remove legacy credentials if an earlier build wrote any. The new storage
            // path never puts a key or OAuth token into the profile history.
            var db = _conn.Db;
            var obsolete = JWTToken.All(db).Select(e => e.Id).Concat(ApiKey.All(db).Select(e => e.Id)).ToArray();
            if (obsolete.Length == 0) return;
            using var tx = _conn.BeginTransaction();
            foreach (var id in obsolete) tx.Delete(id, recursive: false);
            await tx.Commit();
            await _conn.Excise(obsolete);
        }
        finally { _changes.Release(); }
    }

    public async Task<bool> EnsureLoggedIn(string message, CancellationToken token = default)
    {
        if (await GetIsUserLoggedInAsync(token)) return true;
        await LoginAsync(token);
        return await GetIsUserLoggedInAsync(token);
    }

    private async ValueTask AddUserToDb(UserInfo userInfo)
    {
        using var tx = _conn.BeginTransaction();

        var existingDatoms = _conn.Db.Datoms(UserInDb.NexusId, userInfo.UserId.Value);
        Debug.Assert(existingDatoms.Count <= 1, "ID should be unique");

        EntityId entityId;
        if (existingDatoms.TryGetFirst(out var existingDatom))
        {
            entityId = existingDatom.E;
        }
        else
        {
            entityId = tx.TempId();
            tx.Add(entityId, UserInDb.NexusId, userInfo.UserId.Value);
        }

        tx.Add(entityId, UserInDb.Name, userInfo.Name);

        if (userInfo.AvatarUrl is not null)
            tx.Add(entityId, UserInDb.AvatarUri, userInfo.AvatarUrl);

        await tx.Commit();
    }

    public void Dispose()
    {
        _periodicRefresh.Dispose();
        _userInfo.Dispose();
    }
}
