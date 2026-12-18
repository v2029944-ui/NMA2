using System.Globalization;
using System.Text.Json;
using NexusMods.App.UI.Settings;

namespace NexusMods.UI.Tests;

public sealed class LanguageSettingsTests
{
    [Theory]
    [InlineData("en-GB", "en")]
    [InlineData("ru-RU", "ru")]
    [InlineData("ru-KZ", "ru")]
    [InlineData("uk-UA", "uk")]
    [InlineData("fr-CA", "fr")]
    [InlineData("de-AT", "de")]
    [InlineData("tr-TR", "tr-TR")]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("pt-PT", "en")]
    [InlineData("ja-JP", "en")]
    [InlineData("", "en")]
    public void FirstRunUsesSupportedSystemLanguage(string installed, string expected)
    {
        Assert.Equal(expected, LanguageSettings.DefaultCulture(CultureInfo.GetCultureInfo(installed)).Name);
    }

    [Theory]
    [InlineData("ru-RU")]
    [InlineData("en-US")]
    [InlineData("pt-BR")]
    public void ExplicitChoiceSurvivesReload(string selected)
    {
        var saved = new LanguageSettings { UICulture = CultureInfo.GetCultureInfo(selected) };
        var roundTrip = JsonSerializer.Deserialize<LanguageSettings>(JsonSerializer.Serialize(saved));
        Assert.Equal(selected, roundTrip!.UICulture.Name);
        var firstRun = JsonSerializer.Deserialize<LanguageSettings>("{}");
        Assert.Equal(LanguageSettings.DefaultCulture(CultureInfo.InstalledUICulture), firstRun!.UICulture);
    }
}
