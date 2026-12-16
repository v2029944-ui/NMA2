using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Sdk;
using NexusMods.Sdk.Jobs;
using R3;

namespace NexusMods.UI.Tests;

public class NexusAccountTests(IServiceProvider services)
{
    internal sealed class TestVault : IAccountStore
    {
        internal AccountSecret? Value;
        internal bool Denied;
        public AccountSecret? Read() => Denied ? throw new IOException("test storage unavailable") : Value;
        public void Save(AccountSecret secret)
        {
            if (Denied) throw new IOException("test storage unavailable");
            Value = secret;
        }
        public void Forget() => Value = null;
    }

    internal sealed class FixtureHandler : HttpMessageHandler
    {
        internal int Calls;
        internal string Mode = "free";
        internal string? Received;
        internal int RefreshCount;
        internal int Images;
        internal int UpdateChecks;
        internal Task AllowUpdateResponse = Task.CompletedTask;
        internal Task<HttpResponseMessage>? PendingProfile;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.RequestUri?.AbsoluteUri == "https://staticdelivery.nexusmods.com/mods/nma2-fixture.png")
            {
                request.Headers.Contains("apikey").Should().BeFalse();
                request.Headers.Authorization.Should().BeNull();
                Interlocked.Increment(ref Images);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(VersionArt.FullCover(2)),
                });
            }
            Calls++;
            request.RequestUri!.Scheme.Should().Be("https");
            if (request.RequestUri.AbsolutePath == "/oauth/token")
            {
                request.RequestUri.Host.Should().Be("users.nexusmods.com");
                RefreshCount++;
                return Respond("""{"access_token":"rotated-example","refresh_token":"rotated-refresh","expires_in":3600}""");
            }
            if (request.RequestUri.AbsolutePath == "/oauth/userinfo")
            {
                request.Headers.Contains("apikey").Should().BeFalse();
                request.Headers.Authorization!.Scheme.Should().Be("Bearer");
                return Respond("""{"sub":"332","name":"Browser example","membership_roles":["lifetimepremium"]}""");
            }
            if (request.RequestUri.AbsolutePath == "/v1/games/cyberpunk2077/mods/updated.json")
            {
                Interlocked.Increment(ref UpdateChecks);
                return UpdateFeedAsync(token);
            }
            const string mod = "/v1/games/cyberpunk2077/mods/95422";
            if (request.RequestUri.AbsolutePath.StartsWith(mod, StringComparison.Ordinal))
            {
                request.Headers.GetValues("apikey").Single().Should().Be("preview-only");
                return request.RequestUri.AbsolutePath switch
                {
                    mod + ".json" => Respond("""{"domain_name":"cyberpunk2077","mod_id":95422,"game_id":3333,"name":"После дождя","updated_timestamp":1751500000,"picture_url":"https://staticdelivery.nexusmods.com/mods/nma2-fixture.png"}"""),
                    mod + "/files.json" => Respond("""
                        {"files":[
                          {"file_id":954220,"name":"После дождя","version":"2.1.0","uploaded_timestamp":1751245300,"size_in_bytes":1024,"category_name":"OLD_VERSION"},
                          {"file_id":954221,"name":"После дождя","version":"2.3.0","uploaded_timestamp":1751320000,"size_in_bytes":52000,"category_name":"MAIN"}
                        ]}
                        """),
                    mod + "/changelogs.json" => Respond("""
                        {"2.3.0":["Добавлены отражения в лужах.","Исправлено мерцание на мокром асфальте."],
                         "2.1.0":["Улучшено освещение в дождливую погоду."],"2.0.0":["Новые текстуры."]}
                        """),
                    _ => throw new InvalidOperationException("Unexpected mod API call"),
                };
            }
            request.RequestUri.AbsoluteUri.Should().Be("https://api.nexusmods.com/v1/users/validate.json");
            request.Headers.Authorization.Should().BeNull();
            Received = request.Headers.GetValues("apikey").Single();
            if (PendingProfile != null) return PendingProfile.WaitAsync(token);
            return Mode switch
            {
                "cancel" => throw new OperationCanceledException(token),
                "bad" => Respond("{}", HttpStatusCode.Unauthorized),
                "offline" => throw new HttpRequestException("simulated offline"),
                "unavailable" => Respond("{}", HttpStatusCode.ServiceUnavailable),
                "limit" => Respond("{}", HttpStatusCode.TooManyRequests),
                "redirect" => Respond("{}", HttpStatusCode.TemporaryRedirect),
                "missing" => Respond("""{"is_premium":true}"""),
                "desktop" => Respond("""{"user_id":335,"name":"Aurora","is_premium":true}"""),
                "premium" => Respond("""{"user_id":334,"name":"Aurora","is_premium":true,"is_supporter":false,"profile_url":"https://avatars.nexusmods.com/example.jpg"}"""),
                "supporter" => Respond("""{"user_id":333,"name":"Sunset","is_supporter":true}"""),
                _ => Respond("""{"user_id":331,"name":"Ночной город","is_premium":false,"profile_url":"https://invalid.example/avatar"}"""),
            };
        }

        private async Task<HttpResponseMessage> UpdateFeedAsync(CancellationToken token)
        {
            await AllowUpdateResponse.WaitAsync(token);
            return await Respond("[]");
        }

        private static Task<HttpResponseMessage> Respond(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private (NexusSession session, LoginManager manager, OAuth oauth) Create(IAccountStore store, NexusServiceClient http,
        TimeProvider? clock = null)
    {
        var oauth = new OAuth(services.GetRequiredService<IJobMonitor>(), services.GetRequiredService<ILogger<OAuth>>(),
            http, services.GetRequiredService<IIDGenerator>(), services.GetRequiredService<IOSInterop>());
        var session = new NexusSession(store, http, oauth, clock ?? TimeProvider.System);
        return (session, new LoginManager(services.GetRequiredService<IConnection>(), session, oauth,
            services.GetRequiredService<ILogger<LoginManager>>(), clock), oauth);
    }

    [Fact]
    public async Task VerifiedRoleAndIdentityFollowAccountChangesAndLogout()
    {
        var handler = new FixtureHandler();
        using var client = new NexusServiceClient(handler);
        var saved = new TestVault();
        var (session, manager, _) = Create(saved, client);
        using var login = manager;
        ILoginManager status = manager;
        List<UserRole?> changes = [];
        using var updates = status.UserInfoObservable.Subscribe(info => changes.Add(info?.UserRole));
        (await login.GetUserInfoAsync()).Should().BeNull();
        var first = await login.ConnectPersonalAsync("  example-free  ", false);
        first.Name.Should().Be("Ночной город");
        first.AvatarUrl.Should().BeNull();
        status.IsLoggedIn.Should().BeTrue();
        status.IsPremium.Should().BeFalse();
        handler.Received.Should().Be("example-free");
        saved.Value.Should().BeNull();
        handler.Mode = "supporter";
        await login.RefreshAsync();
        status.IsPremium.Should().BeFalse();
        handler.Mode = "premium";
        await login.ConnectPersonalAsync("example-paid", true);
        login.Saved.Should().BeTrue();
        login.UserInfo!.AvatarUrl!.Host.Should().Be("avatars.nexusmods.com");
        status.IsPremium.Should().BeTrue();
        using var api = await session.Create(HttpMethod.Get, new Uri("https://api.nexusmods.com/v1/games/"));
        api.Headers.GetValues("apikey").Single().Should().Be("example-paid");
        session.GetAuthenticationHeaderValue().Should().BeNull();
        var (_, second, _) = Create(saved, client);
        using (second)
        {
            (await second.GetUserInfoAsync())!.UserRole.Should().Be(UserRole.Premium);
        }
        await login.Logout();
        status.IsLoggedIn.Should().BeFalse();
        status.IsPremium.Should().BeFalse();
        (await session.IsAuthenticated()).Should().BeFalse();
        saved.Value.Should().BeNull();
        changes.Should().Equal(null, UserRole.Free, UserRole.Supporter, UserRole.Premium, null);
    }

    [Theory]
    [InlineData("bad")]
    [InlineData("missing")]
    [InlineData("redirect")]
    [InlineData("limit")]
    [InlineData("cancel")]
    [InlineData("storage")]
    public async Task FailedSwitchKeepsPreviousAccount(string mode)
    {
        var handler = new FixtureHandler();
        using var client = new NexusServiceClient(handler);
        var store = new TestVault();
        var (session, manager, _) = Create(store, client);
        using var login = manager;
        var previous = await login.ConnectPersonalAsync("fixture-A", true);
        handler.Mode = mode;
        store.Denied = mode == "storage";
        var attempt = () => login.ConnectPersonalAsync("fixture-B", true);
        await attempt.Should().ThrowAsync<Exception>();
        login.UserInfo.Should().Be(previous);
        store.Value!.Key.Should().Be("fixture-A");
        using var request = await session.Create(HttpMethod.Get, new Uri("https://api.nexusmods.com/v1/users/validate.json"));
        request.Headers.GetValues("apikey").Single().Should().Be("fixture-A");
    }

    [Fact]
    public async Task NoKeyOnAssetGraphOrUntrustedRequests()
    {
        var handler = new FixtureHandler();
        using var client = new NexusServiceClient(handler);
        var (session, manager, _) = Create(new TestVault(), client);
        using var login = manager;
        var malformed = () => login.ConnectPersonalAsync("example\r\ninjected", false);
        await malformed.Should().ThrowAsync<ArgumentException>();
        handler.Calls.Should().Be(0);
        await login.ConnectPersonalAsync("fixture", false);
        foreach (var value in new[] { "https://example.org/v1/users/", "http://api.nexusmods.com/v1/",
                     "https://users.nexusmods.com/oauth/userinfo", "https://api.nexusmods.com/v2/graphql",
                     "https://api.nexusmods.com:4433/v1/users/" })
        {
            var attempt = () => session.Create(HttpMethod.Get, new Uri(value)).AsTask();
            await attempt.Should().ThrowAsync<InvalidOperationException>();
        }
        handler.Calls.Should().Be(1);
    }

    [Fact]
    public async Task ExpiredBrowserSessionRefreshesOnceAcrossConcurrentCalls()
    {
        var handler = new FixtureHandler();
        using var client = new NexusServiceClient(handler);
        var store = new TestVault
        {
            Value = new AccountSecret
            {
                Client = "test-public-client", Access = "expired", Refresh = "example-refresh",
                Expires = DateTimeOffset.UtcNow.AddHours(-1),
            },
        };
        var (session, manager, oauth) = Create(store, client);
        using var login = manager;
        oauth.Configure("test-public-client");
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => session.IsAuthenticated().AsTask()));
        handler.RefreshCount.Should().Be(1);
        store.Value!.Refresh.Should().Be("rotated-refresh");
        session.GetAuthenticationHeaderValue()!.Parameter.Should().Be("rotated-example");
        (await login.RefreshAsync())!.UserRole.Should().Be(UserRole.Premium);
        await login.Logout();
        session.GetAuthenticationHeaderValue().Should().BeNull();
    }

    [Fact]
    public async Task SavedSignInSurvivesOfflineStartupAndUsesOneCheckWhenDue()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var handler = new FixtureHandler { Mode = "offline" };
        using var client = new NexusServiceClient(handler);
        var store = new TestVault { Value = NexusSession.Personal("test-offline") };
        using var login = Create(store, client, clock).manager;
        (await login.GetUserInfoAsync()).Should().BeNull();
        login.RestoreStatus.Should().Be(RestoreStatus.Retrying);
        login.Saved.Should().BeTrue();
        login.AccountCheckDue.Should().BeFalse();
        (await login.GetUserInfoAsync()).Should().BeNull();
        handler.Calls.Should().Be(1);
        handler.Mode = "unavailable";
        clock.Advance(TimeSpan.FromMinutes(1));
        login.AccountCheckDue.Should().BeTrue();
        (await login.GetUserInfoAsync()).Should().BeNull();
        clock.Advance(TimeSpan.FromMinutes(4));
        login.AccountCheckDue.Should().BeFalse();
        clock.Advance(TimeSpan.FromMinutes(1));
        login.AccountCheckDue.Should().BeTrue();
        handler.Mode = "free";
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => login.GetUserInfoAsync().AsTask()));
        results.Should().OnlyContain(user => user != null && user.UserRole == UserRole.Free);
        handler.Calls.Should().Be(3);
        login.RestoreStatus.Should().Be(RestoreStatus.None);
        login.AccountCheckDue.Should().BeFalse();
        store.Value!.Key.Should().Be("test-offline");
    }

    [Theory]
    [InlineData("bad", RestoreStatus.Rejected)]
    [InlineData("limit", RestoreStatus.Throttled)]
    public async Task RejectedOrThrottledSignInWaitsForAnExplicitCheck(string response, RestoreStatus expected)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var handler = new FixtureHandler { Mode = response };
        using var client = new NexusServiceClient(handler);
        var store = new TestVault { Value = NexusSession.Personal("test-saved") };
        using var login = Create(store, client, clock).manager;
        (await login.GetUserInfoAsync()).Should().BeNull();
        login.RestoreStatus.Should().Be(expected);
        clock.Advance(TimeSpan.FromHours(1));
        login.AccountCheckDue.Should().BeFalse();
        (await login.GetUserInfoAsync()).Should().BeNull();
        handler.Calls.Should().Be(1);
        handler.Mode = "free";
        (await login.RefreshAsync()).Should().NotBeNull();
        login.RestoreStatus.Should().Be(RestoreStatus.None);
        login.Saved.Should().BeTrue();
    }

    [Fact]
    public async Task FailedScheduledRefreshRetriesAtExpiryInsteadOfWaitingForTheNextHour()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var handler = new FixtureHandler();
        using var client = new NexusServiceClient(handler);
        var store = new TestVault { Value = NexusSession.Personal("test-scheduled") };
        using var login = Create(store, client, clock).manager;
        (await login.GetUserInfoAsync())!.UserRole.Should().Be(UserRole.Free);

        clock.Advance(TimeSpan.FromMinutes(55));
        handler.Mode = "offline";
        await login.RefreshIfNeeded(TimeSpan.FromMinutes(50), CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromTicks(1));
        login.AccountCheckDue.Should().BeFalse();
        (await login.GetUserInfoAsync())!.UserRole.Should().Be(UserRole.Free);
        handler.Calls.Should().Be(2);

        clock.Advance(TimeSpan.FromTicks(1));
        login.AccountCheckDue.Should().BeTrue();
        handler.Mode = "desktop";
        (await login.GetUserInfoAsync())!.UserRole.Should().Be(UserRole.Premium);
        handler.Calls.Should().Be(3);
        login.AccountCheckDue.Should().BeFalse();
    }

    [Fact]
    public async Task RateLimitWhileSignedInKeepsTheOriginalExpiryAndPausesBackgroundRequests()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var handler = new FixtureHandler();
        using var client = new NexusServiceClient(handler);
        var store = new TestVault { Value = NexusSession.Personal("test-limit") };
        using var login = Create(store, client, clock).manager;
        var original = await login.GetUserInfoAsync();
        original.Should().NotBeNull();
        clock.Advance(TimeSpan.FromMinutes(55));
        handler.Mode = "limit";
        await login.RefreshIfNeeded(TimeSpan.FromMinutes(50), CancellationToken.None);
        login.RestoreStatus.Should().Be(RestoreStatus.Throttled);
        login.UserInfo.Should().Be(original);
        await login.RefreshIfNeeded(TimeSpan.FromMinutes(10), CancellationToken.None);

        clock.Advance(TimeSpan.FromMinutes(5));
        handler.Mode = "free";
        login.AccountCheckDue.Should().BeTrue();
        (await login.GetUserInfoAsync()).Should().BeNull();
        login.AccountCheckDue.Should().BeFalse();
        clock.Advance(TimeSpan.FromHours(2));
        (await login.GetUserInfoAsync()).Should().BeNull();
        handler.Calls.Should().Be(2);
        (await login.RefreshAsync()).Should().NotBeNull();
        login.RestoreStatus.Should().Be(RestoreStatus.None);
        handler.Calls.Should().Be(3);
    }

    [Fact]
    public async Task RetryDelayStopsGrowingAndRestartsAtOneMinuteAfterRecovery()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var handler = new FixtureHandler { Mode = "offline" };
        using var client = new NexusServiceClient(handler);
        var store = new TestVault { Value = NexusSession.Personal("test-backoff") };
        using var login = Create(store, client, clock).manager;
        foreach (var minutes in new[] { 1, 5, 15, 15 })
        {
            (await login.GetUserInfoAsync()).Should().BeNull();
            var attempts = handler.Calls;
            clock.Advance(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(1));
            login.AccountCheckDue.Should().BeFalse();
            (await login.GetUserInfoAsync()).Should().BeNull();
            handler.Calls.Should().Be(attempts);
            clock.Advance(TimeSpan.FromSeconds(1));
            login.AccountCheckDue.Should().BeTrue();
        }
        handler.Mode = "free";
        (await login.GetUserInfoAsync()).Should().NotBeNull();
        handler.Calls.Should().Be(5);
        clock.Advance(TimeSpan.FromHours(1));
        handler.Mode = "unavailable";
        (await login.GetUserInfoAsync()).Should().BeNull();
        login.AccountCheckDue.Should().BeFalse();
        clock.Advance(TimeSpan.FromMinutes(1));
        login.AccountCheckDue.Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task ExpiryDuringManualCheckReusesThatCheck(HttpStatusCode response)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var handler = new FixtureHandler();
        using var client = new NexusServiceClient(handler);
        var store = new TestVault { Value = NexusSession.Personal("test-concurrent") };
        using var login = Create(store, client, clock).manager;
        (await login.GetUserInfoAsync()).Should().NotBeNull();
        clock.Advance(TimeSpan.FromMinutes(59));

        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        handler.PendingProfile = pending.Task;
        var manual = login.RefreshAsync(timeout.Token);
        manual.IsCompleted.Should().BeFalse();
        clock.Advance(TimeSpan.FromMinutes(1));
        login.AccountCheckDue.Should().BeTrue();
        var scheduled = login.GetUserInfoAsync(timeout.Token).AsTask();
        scheduled.IsCompleted.Should().BeFalse();
        pending.SetResult(new HttpResponseMessage(response)
        {
            Content = new StringContent("""{"user_id":331,"name":"Updated","is_premium":true}"""),
        });

        if (response == HttpStatusCode.OK)
        {
            (await manual)!.UserRole.Should().Be(UserRole.Premium);
            (await scheduled)!.UserRole.Should().Be(UserRole.Premium);
            login.RestoreStatus.Should().Be(RestoreStatus.None);
        }
        else
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => manual);
            (await scheduled).Should().BeNull();
            login.RestoreStatus.Should().Be(RestoreStatus.Throttled);
        }
        handler.Calls.Should().Be(2);
        login.AccountCheckDue.Should().BeFalse();

        // Both waiters have finished. A new manual check must still acquire the gate.
        handler.PendingProfile = null;
        (await login.RefreshAsync(timeout.Token))!.UserRole.Should().Be(UserRole.Free);
        login.RestoreStatus.Should().Be(RestoreStatus.None);
        handler.Calls.Should().Be(3);
    }

    [Fact]
    public async Task StoreReadCanBeRetriedAndSignOutCancelsPendingRestore()
    {
        var handler = new FixtureHandler { Mode = "offline" };
        using var client = new NexusServiceClient(handler);
        var store = new TestVault { Value = NexusSession.Personal("test-locked"), Denied = true };
        using var login = Create(store, client).manager;
        (await login.GetUserInfoAsync()).Should().BeNull();
        login.StorageError.Should().BeTrue();
        handler.Calls.Should().Be(0);
        store.Denied = false;
        (await login.GetUserInfoAsync()).Should().BeNull();
        login.StorageError.Should().BeFalse();
        login.RestoreStatus.Should().Be(RestoreStatus.Retrying);
        await login.Logout();
        login.RestoreStatus.Should().Be(RestoreStatus.None);
        login.Saved.Should().BeFalse();
        store.Value.Should().BeNull();
        (await login.GetUserInfoAsync()).Should().BeNull();
        handler.Calls.Should().Be(1);
    }

    [Fact]
    public async Task SavedCredentialsRoundTripOnlyThroughWindowsProtection()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("NMA2-проверка-ключа-");
        try
        {
            var handler = new FixtureHandler();
            using var client = new NexusServiceClient(handler);
            var sample = "not-a-real-credential-" + Guid.NewGuid().ToString("N");
            using (var first = Create(new WindowsAccountStore(folder.FullName), client).manager)
                await first.ConnectPersonalAsync(sample, remember: true);
            var file = folder.GetFiles().Single();
            File.ReadAllBytes(file.FullName).AsSpan().IndexOf(Encoding.UTF8.GetBytes(sample)).Should().Be(-1);
            handler.Received = null;
            using (var reopened = Create(new WindowsAccountStore(folder.FullName), client).manager)
            {
                (await reopened.GetUserInfoAsync()).Should().NotBeNull();
                reopened.Saved.Should().BeTrue();
                handler.Received.Should().Be(sample);
                await reopened.Logout();
            }
            using var afterLogout = Create(new WindowsAccountStore(folder.FullName), client).manager;
            (await afterLogout.GetUserInfoAsync()).Should().BeNull();
            handler.Calls.Should().Be(2);
            folder.GetFiles().Should().BeEmpty();
        }
        finally { folder.Delete(recursive: true); }
    }
}
