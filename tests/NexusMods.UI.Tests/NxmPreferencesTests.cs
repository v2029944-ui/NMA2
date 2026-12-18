using NexusMods.App.UI.Settings;
using NexusMods.Sdk;
using NexusMods.Sdk.Settings;
using NSubstitute;

namespace NexusMods.UI.Tests;

public class NxmPreferencesTests
{
    [Fact]
    public async Task ChangingTheHandlerElsewherePreventsUndoAndKeepsTheBackup()
    {
        var settings = Settings();
        var association = Substitute.For<INxmAssociation>();
        var os = Substitute.For<IOSInterop>();
        var links = new NxmPreferences(os, association, settings);
        association.GetNxmRegistrationAsync(Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(new NxmRegistration(false, false, "another.desktop")));

        Assert.True(links.CanUndo(new NxmRegistration(true, false, "nma2.desktop")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => links.ChangeAsync(true, CancellationToken.None));
        await association.DidNotReceive().UndoNxmRegistrationAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await os.DidNotReceive().RegisterUriSchemeHandler(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        Assert.Equal("original.desktop", settings.Get<WelcomeSettings>().PreviousNxmDesktop);
    }

    [Fact]
    public async Task RestorationForgetsTheBackupOnlyAfterSuccess()
    {
        var settings = Settings();
        var association = Substitute.For<INxmAssociation>();
        var links = new NxmPreferences(Substitute.For<IOSInterop>(), association, settings);
        association.GetNxmRegistrationAsync(Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(new NxmRegistration(true, false, "nma2.desktop")));
        association.UndoNxmRegistrationAsync("original.desktop", Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromException(new IOException()), ValueTask.CompletedTask);

        await Assert.ThrowsAsync<IOException>(() => links.ChangeAsync(true, CancellationToken.None));
        Assert.Equal("original.desktop", settings.Get<WelcomeSettings>().PreviousNxmDesktop);
        await links.ChangeAsync(true, CancellationToken.None);
        await association.Received(2).UndoNxmRegistrationAsync("original.desktop", Arg.Any<CancellationToken>());
        Assert.Null(settings.Get<WelcomeSettings>().PreviousNxmDesktop);
    }

    private static ISettingsManager Settings()
    {
        var current = new WelcomeSettings { PreviousNxmDesktop = "original.desktop" };
        var settings = Substitute.For<ISettingsManager>();
        settings.Get<WelcomeSettings>().Returns(_ => current);
        settings.Update(Arg.Any<Func<WelcomeSettings, WelcomeSettings>>())
            .Returns(call => current = call.Arg<Func<WelcomeSettings, WelcomeSettings>>()(current));
        return settings;
    }
}
