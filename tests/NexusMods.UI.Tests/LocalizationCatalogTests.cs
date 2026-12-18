using System.Globalization;
using NexusMods.App.UI.Resources;
using NexusMods.Sdk.Localization;

namespace NexusMods.UI.Tests;

public sealed class LocalizationCatalogTests
{
    [Theory]
    [InlineData("de", "de-AT")]
    [InlineData("fr", "fr-CA")]
    [InlineData("it", "it-IT")]
    [InlineData("pl", "pl-PL")]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("ru", "ru-RU")]
    [InlineData("tr-TR", "tr-TR")]
    [InlineData("uk", "uk-UA")]
    public void OriginalScreensAndNewDialogsUseTheSameLocalizedResources(string catalog, string region)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(catalog);
            var resources = UiText.ResourceManager.GetResourceSet(culture, createIfNotExists: true, tryParents: false);
            Assert.NotNull(resources);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(region);

            Assert.Same(UiText.ResourceManager, Language.ResourceManager);
            Assert.Equal(resources.GetString("DiagnosticListView.Page_Title"), UiText.DiagnosticListViewPageTitle);
            Assert.Equal(UiText.DiagnosticListViewPageTitle, Language.DiagnosticListView_Page_Title);
            Assert.Equal(resources.GetString("ApplyControlView_Apply_ToolTip"), UiText.ApplyControlViewApplyToolTip);
            Assert.Equal(UiText.ApplyControlViewApplyToolTip, Language.ApplyControlView_Apply_ToolTip);
            Assert.Equal(resources.GetString(nameof(UiText.ImportInfo)), UiText.ImportInfo);
            Assert.NotEqual(UiText.ResourceManager.GetString(nameof(UiText.ImportInfo), CultureInfo.InvariantCulture), UiText.ImportInfo);
            var preview = string.Format(culture, UiText.ImportInfo, 17, "My profile");
            Assert.Contains("17", preview, StringComparison.Ordinal);
            Assert.Contains("My profile", preview, StringComparison.Ordinal);
            Assert.Contains("https://smapi.io/mods", UiText.DxStardewValleyModCompatabilityAssumeBrokenTemplateDetails, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
