using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.App.UI.Pages.Settings;
using NexusMods.App.UI.Settings;
using NexusMods.Collections;
using NexusMods.Sdk.Settings;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreferencesTransferTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task FileContainsOnlyPortableChoicesAndPreviewIsReversible()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            ISettingsPageViewModel page = ActivatorUtilities.CreateInstance<SettingsPageViewModel>(services);
            var view = new SettingsView { DataContext = page };
            var window = new Window { Width = 638, Height = 560, Content = view };
            var settings = services.GetRequiredService<ISettingsManager>();
            var directory = Directory.CreateTempSubdirectory();
            try
            {
                window.Show();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                var transfer = view.FindControl<WrapPanel>("TransferBar")!;
                Assert.True(transfer.IsEnabled);
                Assert.True(transfer.Bounds.Width > 0);

                var file = Path.Combine(directory.FullName, "тест.nma2settings");
                await page.Preferences.ExportAsync(file, CancellationToken.None);
                var original = File.ReadAllBytes(file);
                var data = JsonNode.Parse(original)!.AsObject();
                Assert.Equal(5, data.Count);
                Assert.Equal(1, (int)data["Format"]!);
                Assert.Equal(settings.Get<LanguageSettings>().UICulture.Name, (string?)data["Language"]);
                Assert.Equal(settings.Get<BehaviorSettings>().BringWindowToFront, (bool)data["BringWindowToFront"]!);
                Assert.Equal(settings.Get<DownloadSettings>().MaxParallelDownloads, (int)data["MaxParallelDownloads"]!);
                Assert.Equal(settings.Get<DiagnosticSettings>().MinimumSeverity.ToString(), (string?)data["MinimumSeverity"]);
                await page.Preferences.PreviewAsync(file, CancellationToken.None);
                Assert.False(page.HasAnyValueChanged.Value);

                var language = (string?)data["Language"] == "de" ? "en" : "de";
                var downloads = (int)data["MaxParallelDownloads"]! == 3 ? 4 : 3;
                var foreground = !(bool)data["BringWindowToFront"]!;
                var severity = (string?)data["MinimumSeverity"] == "Critical" ? DiagnosticSeverity.Warning : DiagnosticSeverity.Critical;
                data["Language"] = language;
                data["MaxParallelDownloads"] = downloads;
                data["BringWindowToFront"] = foreground;
                data["MinimumSeverity"] = severity.ToString();
                File.WriteAllText(file, data.ToJsonString());
                await page.Preferences.PreviewAsync(file, CancellationToken.None);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(page.HasAnyValueChanged.Value);
                Assert.False(transfer.IsEnabled);
                var changed = page.SettingEntries.Select(x => x.InteractionControlViewModel.ValueContainer)
                    .Where(x => x.HasChanged).Select(x => x.CurrentValue).ToArray();
                Assert.Equal(4, changed.Length);
                Assert.Contains(CultureInfo.GetCultureInfo(language), changed);
                Assert.Contains(downloads, changed);
                Assert.Contains(foreground, changed);
                Assert.Contains(severity, changed);
                Assert.NotEqual(language, settings.Get<LanguageSettings>().UICulture.Name);
                Assert.NotEqual(downloads, settings.Get<DownloadSettings>().MaxParallelDownloads);
                Assert.NotEqual(foreground, settings.Get<BehaviorSettings>().BringWindowToFront);
                Assert.NotEqual(severity, settings.Get<DiagnosticSettings>().MinimumSeverity);
                await Assert.ThrowsAsync<InvalidOperationException>(() => page.Preferences.PreviewAsync(file, CancellationToken.None));
                await Assert.ThrowsAsync<InvalidOperationException>(() => page.Preferences.ExportAsync(file, CancellationToken.None));
                page.CancelCommand.Execute(default);
                Assert.False(page.HasAnyValueChanged.Value);
                Assert.True(transfer.IsEnabled);
                await page.Preferences.ExportAsync(file, CancellationToken.None);
                Assert.Equal(original, File.ReadAllBytes(file));
            }
            finally
            {
                window.Hide();
                window.Content = null;
                directory.Delete(recursive: true);
            }
        });
    }

    [Fact]
    public async Task MalformedUnsupportedAndCancelledReadsCannotPartiallyEditPreferences()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            ISettingsPageViewModel page = ActivatorUtilities.CreateInstance<SettingsPageViewModel>(services);
            var directory = Directory.CreateTempSubdirectory();
            try
            {
                var file = Path.Combine(directory.FullName, "test.nma2settings");
                var transfer = page.Preferences;
                const string valid = """{"Format":1,"Language":"pl","BringWindowToFront":false,"MaxParallelDownloads":1,"MinimumSeverity":"Critical"}""";
                Task Read() => transfer.PreviewAsync(file, CancellationToken.None);
                foreach (var json in new[]
                {
                    valid.Replace("Critical", "Hidden"), valid.Replace("pl", "xx"), valid.Replace(":1,", ":2,"),
                    valid.Replace(":1,\"Minimum", ":0,\"Minimum"), "null", new string(' ', 4097),
                })
                {
                    File.WriteAllText(file, json);
                    await Assert.ThrowsAsync<InvalidDataException>(Read);
                    Assert.All(page.SettingEntries, x => Assert.False(x.InteractionControlViewModel.ValueContainer.HasChanged));
                }
                foreach (var json in new[]
                {
                    valid.Replace("\"BringWindowToFront\":false,", ""), valid.Replace("{", "{\"Format\":1,"),
                    valid.Replace("{", "{\"Directory\":\"/\","), valid[..^1],
                })
                {
                    File.WriteAllText(file, json);
                    await Assert.ThrowsAsync<JsonException>(Read);
                }
                File.WriteAllText(file, valid);
                using var cancelled = new CancellationTokenSource();
                cancelled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transfer.PreviewAsync(file, cancelled.Token));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transfer.ExportAsync(file, cancelled.Token));
                Assert.All(page.SettingEntries, x => Assert.False(x.InteractionControlViewModel.ValueContainer.HasChanged));
                Assert.Equal(valid, File.ReadAllText(file));
                Assert.Single(directory.GetFiles());
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });
    }
}
