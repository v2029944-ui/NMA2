using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.NexusWebApi.DTOs.OAuth;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Sdk;
using NexusMods.Sdk.Jobs;
using NSubstitute;

namespace NexusMods.Networking.NexusWebApi.Tests;

public sealed class OAuthTests(ILogger<OAuth> logger, IJobMonitor jobMonitor)
{
    private const string ClientId = "nma2-test-fixture";

    private static readonly JwtTokenReply Reply = new()
    {
        AccessToken = "access-fixture",
        RefreshToken = "refresh-fixture",
        Scope = "openid profile",
        Type = "Bearer",
        CreatedAt = 1677143380,
        ExpiresIn = 21600,
    };

    private sealed class Exchange : HttpMessageHandler
    {
        internal int Calls;
        internal string? Body;
        internal string Response = JsonSerializer.Serialize(Reply);
        internal HttpStatusCode Status = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            request.RequestUri!.AbsoluteUri.Should().Be("https://users.nexusmods.com/oauth/token");
            request.Method.Should().Be(HttpMethod.Post);
            request.Headers.Contains("apikey").Should().BeFalse();
            Calls++;
            Body = await request.Content!.ReadAsStringAsync(token);
            return new HttpResponseMessage(Status) { Content = new StringContent(Response) };
        }
    }

    private OAuth Create(IOSInterop browser, HttpClient client)
    {
        var oauth = new OAuth(jobMonitor, logger, client, new IDGenerator(), browser);
        oauth.Configure(ClientId);
        return oauth;
    }

    [Fact]
    public async Task AuthorizationUsesAppRegistrationAndAFreshPkceVerifier()
    {
        var browser = Substitute.For<IOSInterop>();
        var exchange = new Exchange();
        using var client = new HttpClient(exchange);
        var oauth = Create(browser, client);
        var challenges = new HashSet<string>();
        string? challenge = null;
        browser.When(x => x.OpenUri(Arg.Any<Uri>())).Do(call =>
        {
            var uri = call.Arg<Uri>();
            uri.GetLeftPart(UriPartial.Path).Should().Be("https://users.nexusmods.com/oauth/authorize");
            var query = HttpUtility.ParseQueryString(uri.Query);
            query["client_id"].Should().Be(ClientId);
            query["scope"].Should().Be("openid profile");
            query["response_type"].Should().Be("code");
            query["code_challenge_method"].Should().Be("S256");
            query["redirect_uri"].Should().Be("nxm://oauth/callback");
            query["state"].Should().NotBeNullOrWhiteSpace();
            challenge = query["code_challenge"];
            challenges.Add(challenge!).Should().BeTrue();
            oauth.AddUrl(NXMUrl.Parse("nxm://oauth/callback?state=unrelated&code=wrong").OAuth);
            oauth.AddUrl(NXMUrl.Parse($"nxm://oauth/callback?state={query["state"]}&code=correct").OAuth);
        });
        for (var i = 0; i < 2; i++)
        {
            var result = await oauth.AuthorizeRequest(default).WaitAsync(TimeSpan.FromSeconds(5));
            result.Should().BeEquivalentTo(Reply);
            var body = HttpUtility.ParseQueryString(exchange.Body!);
            body["code"].Should().Be("correct");
            body["grant_type"].Should().Be("authorization_code");
            body["client_id"].Should().Be(ClientId);
            body["client_secret"].Should().BeNull();
            var verifier = body["code_verifier"]!;
            verifier.Length.Should().BeInRange(43, 128);
            var hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
            Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_').Should().Be(challenge);
        }
        exchange.Calls.Should().Be(2);
    }

    [Fact]
    public async Task RefreshUsesOnlyTheRegisteredClientAndDoesNotOpenAnotherBrowser()
    {
        var browser = Substitute.For<IOSInterop>();
        var exchange = new Exchange();
        using var client = new HttpClient(exchange);
        var result = await Create(browser, client).RefreshToken("refresh-fixture", default);
        result.Should().BeEquivalentTo(Reply);
        var body = HttpUtility.ParseQueryString(exchange.Body!);
        body["client_id"].Should().Be(ClientId);
        body["grant_type"].Should().Be("refresh_token");
        body["refresh_token"].Should().Be("refresh-fixture");
        browser.DidNotReceive().OpenUri(Arg.Any<Uri>());
    }

    [Fact]
    public async Task CancellationAndDenialNeverExchangeACode()
    {
        var browser = Substitute.For<IOSInterop>();
        var exchange = new Exchange();
        using var client = new HttpClient(exchange);
        var oauth = Create(browser, client);
        using var stop = new CancellationTokenSource();
        var denied = false;
        browser.When(x => x.OpenUri(Arg.Any<Uri>())).Do(call =>
        {
            var query = HttpUtility.ParseQueryString(call.Arg<Uri>().Query);
            if (denied) oauth.AddUrl(NXMUrl.Parse($"nxm://oauth/callback?state={query["state"]}&error=access_denied").OAuth);
            else stop.Cancel();
        });
        Func<Task> attempt = () => oauth.AuthorizeRequest(stop.Token).WaitAsync(TimeSpan.FromSeconds(5));
        await attempt.Should().ThrowAsync<OperationCanceledException>();
        denied = true;
        (await oauth.AuthorizeRequest(default).WaitAsync(TimeSpan.FromSeconds(5))).Should().BeNull();
        exchange.Calls.Should().Be(0);
    }

    [Fact]
    public async Task InvalidReplyAndHttpFailureDoNotReturnCredentials()
    {
        var browser = Substitute.For<IOSInterop>();
        var exchange = new Exchange { Response = "invalid-json" };
        using var client = new HttpClient(exchange);
        var oauth = Create(browser, client);
        browser.When(x => x.OpenUri(Arg.Any<Uri>())).Do(call =>
        {
            var query = HttpUtility.ParseQueryString(call.Arg<Uri>().Query);
            oauth.AddUrl(NXMUrl.Parse($"nxm://oauth/callback?state={query["state"]}&code=fixture").OAuth);
        });
        Func<Task> attempt = () => oauth.AuthorizeRequest(default).WaitAsync(TimeSpan.FromSeconds(5));
        await attempt.Should().ThrowAsync<JsonException>();
        exchange.Status = HttpStatusCode.BadRequest;
        exchange.Response = "not-for-logs";
        var result = await attempt.Should().ThrowAsync<HttpRequestException>();
        result.Which.Message.Should().NotContain(exchange.Response);
    }

    [Fact]
    public void PackagedRegistrationIsPublicAndCanBeOverridden()
    {
        var folder = Directory.CreateTempSubdirectory("NMA2-oauth-");
        try
        {
            var file = Path.Combine(folder.FullName, OAuth.RegistrationFile);
            OAuth.RegisteredClient(folder.FullName, null).Should().BeNull();
            File.WriteAllText(file, ClientId + "\n");
            OAuth.RegisteredClient(folder.FullName, null).Should().Be(ClientId);
            OAuth.RegisteredClient(folder.FullName, "local-client").Should().Be("local-client");
            File.WriteAllText(file, "invalid client\nline two");
            OAuth.RegisteredClient(folder.FullName, null).Should().BeNull();
            File.WriteAllText(file, new string('a', 257));
            OAuth.RegisteredClient(folder.FullName, null).Should().BeNull();
            using var http = new HttpClient(new Exchange());
            OAuth Load() => new(jobMonitor, logger, http, new IDGenerator(), Substitute.For<IOSInterop>(), folder.FullName);
            Load().Configure(ClientId);
            var reopened = Load();
            reopened.ClientId.Should().Be(ClientId);
            reopened.Configure(null);
            File.Exists(Path.Combine(folder.FullName, "OAuth.client")).Should().BeFalse();
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void AmbiguousOrUnexpectedCallbacksCannotSupplyACode()
    {
        NXMUrl.Parse("nxm://oauth/callback?state=a&code=b&error=access_denied").OAuth.Code.Should().BeNull();
        NXMUrl.Parse("nxm://oauth/callback?state=a&code=b&code=c").OAuth.Code.Should().BeNull();
        NXMUrl.Parse("nxm://oauth/callback?state=a&state=b&code=c").OAuth.State.Should().BeNull();
        foreach (var url in new[] { "nxm://oauth/other", "nxm://oauth:12/callback", "nxm://oauth/callback#fragment" })
            FluentActions.Invoking(() => NXMUrl.Parse(url)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task InvalidRegistrationCannotOpenAnAuthorizationPage()
    {
        var browser = Substitute.For<IOSInterop>();
        using var client = new HttpClient(new Exchange());
        var oauth = Create(browser, client);
        Action invalid = () => oauth.Configure("bad id&redirect_uri=invalid");
        invalid.Should().Throw<ArgumentException>();
        oauth.Configure(null);
        if (oauth.Ready) return; // An explicitly registered environment client remains valid.
        Func<Task> send = () => oauth.AuthorizeRequest(default);
        await send.Should().ThrowAsync<InvalidOperationException>();
        browser.DidNotReceive().OpenUri(Arg.Any<Uri>());
    }
}
