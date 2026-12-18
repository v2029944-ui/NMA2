using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.App.UI.Controls.Settings.SettingEntries;
using NexusMods.App.UI.Settings;
using NexusMods.Collections;
using NexusMods.Paths;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Settings;
using NexusMods.UI.Sdk.Settings;

namespace NexusMods.App.UI.Pages.Settings;

/// <summary>Only portable, user-visible preferences. Never serialize the settings store or a whole settings object.</summary>
public sealed class PreferencesTransfer(IFileSystem files, ISettingsManager settings, IReadOnlyList<ISettingEntryViewModel> entries)
{
    internal const string Extension = "nma2settings";
    private const int Version = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        MaxDepth = 3,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };

    private sealed record Preferences(
        int Format,
        string Language,
        bool BringWindowToFront,
        int MaxParallelDownloads,
        string MinimumSeverity);

    private TControl Editor<TSettings, TControl>() where TControl : class, IPropertyValueContainer
    {
        var property = settings.Configs[typeof(TSettings)].Properties.Single();
        return (TControl)entries.Single(x => ReferenceEquals(x.Config, property)).InteractionControlViewModel.ValueContainer;
    }

    private BooleanContainer Foreground => Editor<BehaviorSettings, BooleanContainer>();
    private SingleValueMultipleChoiceContainer Language => Editor<LanguageSettings, SingleValueMultipleChoiceContainer>();
    private SingleValueMultipleChoiceContainer Downloads => Editor<DownloadSettings, SingleValueMultipleChoiceContainer>();
    private SingleValueMultipleChoiceContainer Severity => Editor<DiagnosticSettings, SingleValueMultipleChoiceContainer>();

    private void RequireCleanEditor()
    {
        if (entries.Any(x => x.InteractionControlViewModel.ValueContainer.HasChanged))
            throw new InvalidOperationException("There are pending edits.");
    }

    public Task ExportAsync(string file, CancellationToken token)
    {
        RequireCleanEditor();
        var data = new Preferences(Version, ((CultureInfo)Language.CurrentValue).Name, Foreground.CurrentValue,
            (int)Downloads.CurrentValue, ((DiagnosticSeverity)Severity.CurrentValue).ToString());
        var destination = files.FromUnsanitizedFullPath(file);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, Json);
        return Task.Run(() => LocalFiles.ReplaceAsync(destination, bytes, token), token);
    }

    public async Task PreviewAsync(string file, CancellationToken token)
    {
        RequireCleanEditor();
        var path = files.FromUnsanitizedFullPath(file);
        var data = await Task.Run(() =>
        {
            var bytes = LocalFiles.ReadBounded(path, 4096);
            return JsonSerializer.Deserialize<Preferences>(bytes, Json);
        }, token).ConfigureAwait(true);
        if (data is not { Format: Version }) throw new InvalidDataException();

        // Match actual choices on this computer, before mutating any editor or notifying observers.
        var language = Language;
        var downloads = Downloads;
        var severity = Severity;
        var foreground = Foreground;
        var culture = MatchCulture(language, data.Language);
        var limit = Match(downloads, key => (int)key == data.MaxParallelDownloads);
        var level = Match(severity, key => string.Equals(((DiagnosticSeverity)key).ToString(), data.MinimumSeverity, StringComparison.Ordinal));
        token.ThrowIfCancellationRequested();
        RequireCleanEditor();
        language.CurrentValue = culture;
        downloads.CurrentValue = limit;
        severity.CurrentValue = level;
        foreground.CurrentValue = data.BringWindowToFront;
    }

    private static object MatchCulture(SingleValueMultipleChoiceContainer language, string name)
    {
        // Older settings can contain ru-RU where the selector offers ru. Use the
        // selector's comparer, without falling back to English for unknown codes.
        if (string.IsNullOrWhiteSpace(name) || name.Length > 85) throw new InvalidDataException();
        try
        {
            var requested = CultureInfo.GetCultureInfo(name);
            return Match(language, key => language.EqualityComparer.Equals(key, requested));
        }
        catch (CultureNotFoundException ex)
        {
            throw new InvalidDataException("Unknown language.", ex);
        }
    }

    private static object Match(SingleValueMultipleChoiceContainer container, Func<object, bool> accepts)
    {
        return container.Values.FirstOrDefault(choice => accepts(choice.Key)).Key ?? throw new InvalidDataException();
    }
}
