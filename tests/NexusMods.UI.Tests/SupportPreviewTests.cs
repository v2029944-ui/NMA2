using System.IO.Compression;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.Abstractions.Logging;
using NexusMods.App.UI.Windows;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class SupportPreviewTests(AvaloniaApp app)
{
    private const string Secret = @"api_key=fixture-123 C:\Users\Private\Mod https://example.invalid/file?signature=fake";
    private const string Event = "00:01:02.003 [WARN] (NexusMods.Collections.Test) " + Secret + "\n";

    private static SupportReport Capture(Stream? original = null)
    {
        using var log = new MemoryStream(Encoding.UTF8.GetBytes(Event));
        using var build = new MemoryStream(Encoding.UTF8.GetBytes($"NMA2 0.5.3 win-x64\n{Secret}\n"));
        return SupportBundle.Capture(new Version(0, 5, 3), [new Version(1, 2, 3)],
            [("Skyrim", 3, 2)], new IOException(Secret), original ?? log, build);
    }

    private static Dictionary<string, string> Export(SupportReport report, SupportSections sections)
    {
        using var bytes = new MemoryStream();
        report.Write(bytes, sections);
        bytes.Position = 0;
        using var zip = new ZipArchive(bytes, ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(entry => entry.FullName, entry =>
        {
            using var reader = new StreamReader(entry.Open());
            return reader.ReadToEnd();
        });
    }

    [Fact]
    public void PreviewAndSavedFilesShareOneFilteredSnapshot()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Event));
        var report = Capture(input);
        var selection = new SupportSections();
        var preview = report.Preview(selection);
        input.Position = 0;
        input.Write("09:09:09.009 [INFO] (NexusMods.App.Test) later"u8);
        var files = Export(report, selection);
        Assert.Equal(3, files.Count);
        Assert.Equal(report.Summary(selection), files["summary.txt"]);
        Assert.Contains("00:01:02.003 [WARN] Collections", files["events.log"]);
        Assert.DoesNotContain("09:09", files["events.log"]);
        Assert.Contains("NMA2 0.5.3 win-x64", files["BUILD-DATA.txt"]);
        foreach (var (name, body) in files)
        {
            Assert.Contains(name, preview);
            Assert.Contains(body, preview);
        }
        foreach (var value in new[] { "fixture-123", "Private", "example.invalid", "signature=fake" })
            Assert.DoesNotContain(value, preview);
    }

    [Fact]
    public void DisablingOptionalDataRemovesBothTextAndArchiveEntries()
    {
        var report = Capture();
        var essential = new SupportSections(false, false, false, false, false);
        var saved = Assert.Single(Export(report, essential));
        Assert.Equal("summary.txt", saved.Key);
        Assert.StartsWith("NMA2 0.5.3", saved.Value);
        Assert.Contains(".NET", saved.Value);
        foreach (var value in new[] { "Skyrim", "profiles", "IOException", "GPU driver", "BUILD-DATA.txt", "events.log" })
        {
            Assert.DoesNotContain(value, saved.Value);
            Assert.DoesNotContain(value, report.Preview(essential));
        }
        Assert.Contains("Skyrim", report.Summary(essential with { Profiles = true }));
        Assert.Contains("GPU driver", report.Summary(essential with { Drivers = true }));
        Assert.Contains("IOException", report.Summary(essential with { Error = true }));
    }

    [Fact]
    public void LongEventPreviewsStayBoundedWithoutTruncatingTheFilteredArchive()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(Event, 200))));
        var report = Capture(input);
        var selection = new SupportSections();
        var preview = report.Preview(selection);
        Assert.Contains("…", preview);
        Assert.InRange(preview.Length, 1200, 3000);
        Assert.Equal(200, Export(report, selection)["events.log"].Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public void KnownFailuresPresentStableCodesWithoutExceptionMessages()
    {
        foreach (var (error, code, hint) in new (Exception Error, string Code, string Hint)[]
                 {
                     (new IOException(Secret), "NMA2-104", UiText.ReadFailed),
                     (new InvalidDataException(Secret), "NMA2-103", UiText.ReviewUiData),
                     (new HttpRequestException(Secret), "NMA2-102", UiText.ReviewUiNetwork),
                     (new UnauthorizedAccessException(Secret), "NMA2-101", UiText.ReviewUiDenied),
                     (new InvalidOperationException(Secret), "NMA2-100", UiText.ReviewUiRetry),
                 })
        {
            var text = SupportDialog.FailureText(error, UiText.ExportDiagnostics, UiText.DiagnosticsFailed);
            Assert.Contains(code, text);
            Assert.Contains(UiText.ExportDiagnostics, text);
            Assert.Contains(hint, text);
            Assert.DoesNotContain("fixture-123", text);
            Assert.DoesNotContain("example.invalid", text);
        }
    }

    [Fact]
    public async Task ReviewDialogFiltersWithNamedControlsAndRequiresExplicitConsent()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var report = Capture();
            foreach (var save in new[] { true, false })
            {
                var dialog = new SupportReviewWindow(report, save) { Width = 365, Height = 320 };
                var result = dialog.ShowDialog<SupportSections?>(host.Window);
                try
                {
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    dialog.UpdateLayout();
                    var controls = dialog.GetVisualDescendants().ToArray();
                    var preview = Assert.Single(controls.OfType<TextBox>(), box => box.Name == "Preview");
                    Assert.True(preview.IsReadOnly);
                    Assert.Equal(UiText.ReviewUiSample, AutomationProperties.GetName(preview));
                    var boxes = controls.OfType<CheckBox>().Where(box => box.IsEffectivelyVisible).ToArray();
                    Assert.Equal(save ? 5 : 3, boxes.Length);
                    Assert.All(boxes, box => Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(box))));
                    var profiles = Assert.Single(boxes, box => AutomationProperties.GetName(box) == UiText.ReviewUiProfiles);
                    Assert.True(profiles.Focus(NavigationMethod.Tab));
                    Assert.Contains("Skyrim", preview.Text!);
                    profiles.IsChecked = false;
                    Assert.DoesNotContain("Skyrim", preview.Text!);
                    Assert.False(result.IsCompleted);
                    var end = save ? UiText.Save : UiText.Cancel;
                    var command = Assert.Single(controls.OfType<Button>(), button => Equals(button.Content, end));
                    Assert.True(command.Focus(NavigationMethod.Tab));
                    command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var selected = await result.WaitAsync(TimeSpan.FromSeconds(5));
                    if (save) Assert.Equal(new SupportSections(Profiles: false), selected);
                    else Assert.Null(selected);
                }
                finally
                {
                    if (dialog.IsVisible) dialog.Close();
                }
            }
        });
    }
}
