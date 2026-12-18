using NexusMods.Sdk.Localization;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Humanizer;
using NexusMods.Sdk.Settings;

namespace NexusMods.App.UI.Settings;

public record LanguageSettings : ISettings
{
    [JsonConverter(typeof(CultureInfoConverter))]
    public CultureInfo UICulture { get; set; } = DefaultCulture(CultureInfo.InstalledUICulture);

    private static readonly CultureInfo[] SupportedLanguages;

    static LanguageSettings()
    {
        CultureInfo[] supportedLanguages =
        [
            new("en"),      // English
            new("pl"),      // Polish
            new("de"),      // German
            new("fr"),      // French
            new("it"),      // Italian
            new("pt-br"),   // Portuguese (Brazil)
            new("uk"),      // Ukrainian
            new("ru"),      // Russian
            new("tr-TR"),   // Turkey
        ];

        Array.Sort(supportedLanguages, (a, b) => string.Compare(a.NativeName, b.NativeName, StringComparison.InvariantCulture));
        SupportedLanguages = supportedLanguages;
    }

    internal static CultureInfo DefaultCulture(CultureInfo system)
    {
        // Persisted settings replace this initializer. Only use a regional translation for
        // its own locale (pt-BR, for example, is not a neutral Portuguese translation).
        for (var culture = system; culture.Name.Length != 0; culture = culture.Parent)
        {
            var match = SupportedLanguages.FirstOrDefault(candidate => candidate.Equals(culture));
            if (match != null) return match;
        }
        return CultureInfo.GetCultureInfo("en");
    }

    public static ISettingsBuilder Configure(ISettingsBuilder settingsBuilder)
    {
        return settingsBuilder.ConfigureBackend(StorageBackendOptions.Use(StorageBackends.Json)).ConfigureProperty(
            x => x.UICulture,
            new PropertyOptions<LanguageSettings, CultureInfo>
            {
                Section = Sections.General,
                DisplayNameFactory = static () => UiText.Language,
                DescriptionFactory = _ => UiText.LanguageHelp,
                RequiresRestart = true,
            },
            SingleValueMultipleChoiceContainerOptions.Create(
                valueComparer: CultureInfoComparer.Instance,
                allowedValues: SupportedLanguages,
                valueToDisplayString: static cultureInfo => To.TitleCase.Transform(cultureInfo.NativeName, culture: CultureInfo.InvariantCulture)
            )
        );
    }

    private class CultureInfoComparer : IEqualityComparer<CultureInfo>
    {
        public static readonly IEqualityComparer<CultureInfo> Instance = new CultureInfoComparer();

        public bool Equals(CultureInfo? x, CultureInfo? y)
        {
            if (x is null && y is null) return true;
            if (x is null || y is null) return false;

            if (x.Equals(y)) return true;

            // en_US should equal en
            if (x.Parent.Equals(y)) return true;
            if (y.Parent.Equals(x)) return true;

            return false;
        }

        public int GetHashCode(CultureInfo obj) => StringComparer.OrdinalIgnoreCase.GetHashCode(obj.TwoLetterISOLanguageName);
    }
}

public class CultureInfoConverter : JsonConverter<CultureInfo>
{
    public override CultureInfo? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var name = reader.GetString();
        if (name is null) return null;

        var res = CultureInfo.GetCultureInfo(name);
        return res;
    }

    public override void Write(Utf8JsonWriter writer, CultureInfo value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.Name);
    }
}
