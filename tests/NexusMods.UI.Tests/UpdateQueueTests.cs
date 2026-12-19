using FluentAssertions;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Features.Updates;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.UI.Tests;

public class UpdateQueueTests
{
    private static readonly UserId Account = UserId.From(700);
    private static readonly NexusDownloadQueue.Request Requested = new("cyberpunk2077", ModId.From(40), FileId.From(92), Account);

    private static NXMModUrl Link(string game = "cyberpunk2077", int mod = 40, int file = 92, string user = "700",
        string signature = "fixture", string? expires = null)
    {
        expires ??= DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeSeconds().ToString();
        return NXMUrl.Parse($"nxm://{game}/mods/{mod}/files/{file}?key={signature}&expires={expires}&user_id={user}").Mod;
    }

    [Fact]
    public async Task MatchingLinkResumesOnlyItsOwnFileOnce()
    {
        var queue = new NexusDownloadQueue();
        var exact = Link();
        var job = queue.WaitAsync(Requested, () =>
        {
            queue.TryAccept(Link(game: "skyrimspecialedition"), Account).Should().BeFalse();
            queue.TryAccept(Link(mod: 44), Account).Should().BeFalse();
            queue.TryAccept(Link(file: 93), Account).Should().BeFalse();
            queue.TryAccept(exact, Account).Should().BeTrue();
            queue.TryAccept(Link(), Account).Should().BeTrue();
        }, default, TimeSpan.FromSeconds(2));
        var source = await job;
        source.Link.Should().BeSameAs(exact);
        source.Archive.Should().BeNull();
        queue.TryAccept(exact, Account).Should().BeFalse();
    }

    [Theory]
    [InlineData("wrong-user")]
    [InlineData("other-login")]
    [InlineData("expired")]
    [InlineData("malformed")]
    [InlineData("no-key")]
    [InlineData("overflow")]
    public async Task InvalidApprovalCannotStartADownload(string reason)
    {
        var queue = new NexusDownloadQueue();
        var link = reason switch
        {
            "wrong-user" => Link(user: "701"),
            "expired" => Link(expires: "1"),
            "malformed" => Link(user: "not-a-number"),
            "no-key" => Link(signature: ""),
            "overflow" => Link(expires: "18446744073709551615"),
            _ => Link(),
        };
        var job = queue.WaitAsync(Requested, () => { }, default, TimeSpan.FromSeconds(2));
        queue.TryAccept(link, reason == "other-login" ? UserId.From(701) : Account).Should().BeTrue();
        Func<Task> resume = () => job;
        var error = await resume.Should().ThrowAsync<InvalidBrowserLinkException>();
        error.Which.ToString().Should().NotContain("fixture");
        queue.TryAccept(Link(), Account).Should().BeFalse();
    }

    [Fact]
    public async Task CancellationTimeoutAndFailedBrowserReleaseTheSlotAndCannotInstallALateFile()
    {
        var queue = new NexusDownloadQueue();
        using var cancel = new CancellationTokenSource();
        var job = queue.WaitAsync(Requested, () => { }, cancel.Token);
        Func<Task> duplicate = () => queue.WaitAsync(Requested, () => { }, default);
        await duplicate.Should().ThrowAsync<InvalidOperationException>();
        await cancel.CancelAsync();
        Func<Task> resume = () => job;
        await resume.Should().ThrowAsync<OperationCanceledException>();
        queue.TryAccept(Link(), Account).Should().BeFalse();
        Func<Task> timeout = () => queue.WaitAsync(Requested, () => { }, default, TimeSpan.Zero);
        await timeout.Should().ThrowAsync<TimeoutException>();
        Func<Task> fail = () => queue.WaitAsync(Requested, () => throw new IOException(), default);
        await fail.Should().ThrowAsync<IOException>();
        queue.TryAccept(Link(), Account).Should().BeFalse();
        var offline = Requested with { Account = null };
        var local = queue.WaitAsync(offline, () => { }, default, TimeSpan.FromSeconds(2));
        queue.TryAccept(Link(), Account).Should().BeFalse();
        queue.SelectArchive(Requested, "wrong.zip").Should().BeFalse();
        queue.SelectArchive(offline, "chosen.zip").Should().BeTrue();
        (await local).Archive.Should().Be("chosen.zip");
    }

    [Fact]
    public void ChecksStartAutomaticallyAndRespectTheSelectedInterval()
    {
        var now = DateTimeOffset.UtcNow;
        var options = new UpdatePreferences();
        options.RemoveOld.Should().BeTrue();
        options.Snapshot.Should().BeFalse();
        options.CheckHours.Should().Be(6);
        options.IsDue(now, null).Should().BeTrue();
        (options with { CheckHours = 0 }).IsDue(now, null).Should().BeFalse();
        foreach (var interval in new[] { 1, 6, 12, 24 })
        {
            var scheduled = options with { CheckHours = interval };
            scheduled.IsDue(now, null).Should().BeTrue();
            scheduled.IsDue(now, now.AddHours(-interval).AddSeconds(1)).Should().BeFalse();
            scheduled.IsDue(now, now.AddHours(-interval)).Should().BeTrue();
            scheduled.IsDue(now, now.AddHours(1)).Should().BeTrue();
        }
        (options with { CheckHours = 5 }).IsDue(now, null).Should().BeFalse();
    }

    [Fact]
    public void SettingsContainNoCredentialsAndInvalidDataDisablesAutomaticActions()
    {
        var dir = Directory.CreateTempSubdirectory("NMA2-prefs-");
        try
        {
            var settings = new UpdateSettings(dir.FullName);
            var stored = new UpdatePreferences(false, true, 12);
            settings.Write(stored);
            var file = dir.GetFiles().Single();
            File.ReadAllText(file.FullName).Should().Be("""{"RemoveOld":false,"Snapshot":true,"CheckHours":12}""");
            new UpdateSettings(dir.FullName).Current.Should().Be(stored);
            foreach (var data in new[] { "invalid", "{}", """{"CheckHours":1}""",
                """{"RemoveOld":true,"Snapshot":false,"CheckHours":8}""", new string('x', 9000) })
            {
                File.WriteAllText(file.FullName, data);
                var broken = new UpdateSettings(dir.FullName);
                broken.ReadFailed.Should().BeTrue();
                broken.Current.RemoveOld.Should().BeFalse();
                broken.Current.CheckHours.Should().Be(0);
                broken.Write(stored);
                broken.ReadFailed.Should().BeFalse();
            }
        }
        finally { dir.Delete(recursive: true); }
    }
}
