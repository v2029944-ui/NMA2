using System.Collections;
using System.Globalization;
using System.Reflection;
using NexusMods.App.UI.Resources;
using NexusMods.Sdk.Localization;

namespace NexusMods.UI.Tests;

public sealed class ResourceAccessorTests
{
    [Theory]
    [InlineData("")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("it")]
    [InlineData("pl")]
    [InlineData("pt-BR")]
    [InlineData("ru")]
    [InlineData("tr-TR")]
    [InlineData("uk")]
    public void EveryPublicGetterReadsTheExactCatalog(string locale)
    {
        var culture = CultureInfo.GetCultureInfo(locale);
        var catalog = UiText.ResourceManager.GetResourceSet(culture, createIfNotExists: true, tryParents: false);
        Assert.NotNull(catalog);

        // StronglyTypedResourceBuilder substitutes underscores for dots in legacy property names.
        var entries = catalog.Cast<DictionaryEntry>().ToDictionary(
            entry => ((string)entry.Key).Replace('.', '_'),
            entry => (string)entry.Value!,
            StringComparer.Ordinal);

        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = culture;
            foreach (var type in new[] { typeof(UiText), typeof(Language) })
            {
                var getters = type.GetProperties(BindingFlags.Static | BindingFlags.Public)
                    .Where(property => property.PropertyType == typeof(string))
                    .ToArray();
                Assert.NotEmpty(getters);
                foreach (var getter in getters)
                {
                    Assert.Contains(getter.Name, entries);
                    Assert.Equal(entries[getter.Name], getter.GetValue(null));
                }
            }

            Assert.Contains("Mod Manager Download", UiText.DialogReplaceNotSupportedText, StringComparison.Ordinal);
            Assert.Contains("NMA2", UiText.DialogReplaceNotSupportedText, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
