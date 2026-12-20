using Avalonia.Controls;
using Avalonia.Interactivity;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;
using Source = NexusMods.App.UI.Pages.ModTools.NmaImportView.ExternalSource;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ExternalPreviewWindowTests(AvaloniaApp app)
{
    private sealed class OriginalDatabase : INmaImportService
    {
        public string DefaultFolder => "";
        public int Calls { get; private set; }

        public Task<NmaPreview> PreviewAsync(NmaSource source, IProgress<NmaProgress>? progress, CancellationToken token)
        {
            Calls++;
            throw new InvalidOperationException();
        }

        public Task<NmaResult> ConnectAsync(NmaPreview preview, NmaSelection selection, IProgress<NmaProgress>? progress, CancellationToken token)
        {
            Calls++;
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public async Task ExternalReviewComparesOnlyTheChosenRowAndCannotConnect()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        var root = Directory.CreateTempSubdirectory("nma2-preview-ui-");
        string Write(string relative, string text)
        {
            var file = new FileInfo(Path.Combine(root.FullName, relative));
            file.Directory!.Create();
            File.WriteAllText(file.FullName, text);
            return file.FullName;
        }
        try
        {
            Write("profiles/A/modlist.txt", "+Mod\n-Lost\n+UI_separator\n*DLC\n");
            Write("mods/Mod/meta.ini", "[General]\ngameName=skyrimse\nmodid=3\ninstallationFile=Mod.zip\n" +
                "[installedFiles]\nsize=1\n1\\modid=3\n1\\fileid=12\n");
            var source = Write("downloads/Mod.zip", "archive");
            Write("downloads/Mod.zip.meta", "[General]\ngameName=SkyrimSE\nmodID=3\nfileID=12\n");
            var equal = Write("reference.zip", "archive");
            var different = Write("other.zip", "changed");
            var vortex = Write("vortex.deployment.json", """
                {"version":1,"files":[{"source":"A","relPath":"a.ini"},{"source":"B","relPath":"b.ini","merged":["A"]}]}
                """);
            var invalid = Write("unknown.json", """{"version":99,"files":[]}""");

            await WindowHost.OnUi(async () =>
            {
                var database = new OriginalDatabase();
                var wizard = new NmaImportView(database, host.Window.ModTools);
                var panel = new Window { Width = 920, Height = 680, Content = wizard };
                Task Pick(Source kind, string path) => wizard.OpenExternalAsync(kind, () => Task.FromResult<string?>(path));
                void Back() => wizard.FindControl<Button>("Back")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                try
                {
                    panel.Show(host.Window);
                    var rows = wizard.FindControl<ListBox>("ExternalRows")!;
                    var compare = wizard.FindControl<Button>("CompareArchive")!;
                    var next = wizard.FindControl<Button>("Next")!;
                    var message = wizard.FindControl<TextBlock>("Message")!;
                    var notice = wizard.FindControl<StackPanel>("MessagePanel")!;
                    await Pick(Source.Organizer, root.FullName);
                    Assert.Equal(NmaImportView.Step.External, wizard.Current);
                    Assert.Equal(4, rows.ItemCount);
                    Assert.False(next.IsVisible);
                    Assert.False(next.IsEnabled);
                    Assert.True(compare.IsVisible);
                    rows.SelectedIndex = 1;
                    Assert.False(compare.IsEnabled);
                    var requests = 0;
                    await wizard.OpenExternalAsync(Source.Reference, () =>
                    {
                        requests++;
                        return Task.FromResult<string?>(equal);
                    });
                    Assert.Equal(0, requests);
                    rows.SelectedIndex = 0;
                    Assert.True(compare.IsEnabled);
                    await Pick(Source.Reference, equal);
                    Assert.True(notice.IsVisible);
                    Assert.Equal(UiText.GameReviewEqual, message.Text);
                    await Pick(Source.Reference, different);
                    Assert.Equal(UiText.GameReviewDifferent, message.Text);
                    await Pick(Source.Reference, source);
                    Assert.Equal(UiText.GameReviewCompareFailed, message.Text);
                    rows.SelectedIndex = 1;
                    Assert.False(notice.IsVisible);

                    rows.SelectedIndex = 0;
                    var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var operation = wizard.OpenExternalAsync(Source.Reference, () => pending.Task);
                    Assert.True(wizard.Busy);
                    Back();
                    pending.SetResult(equal);
                    await operation;
                    Assert.False(wizard.Busy);
                    Assert.False(notice.IsVisible);
                    Assert.Equal(NmaImportView.Step.External, wizard.Current);

                    Back();
                    Assert.Equal(NmaImportView.Step.Source, wizard.Current);
                    Assert.Equal(0, rows.ItemCount);
                    await Pick(Source.Vortex, invalid);
                    Assert.Equal(NmaImportView.Step.Source, wizard.Current);
                    Assert.Equal(UiText.ExternalUnsupported, message.Text);
                    await Pick(Source.Vortex, vortex);
                    Assert.Equal(NmaImportView.Step.External, wizard.Current);
                    Assert.Equal(2, rows.ItemCount);
                    Assert.False(compare.IsVisible);
                    Assert.False(next.IsEnabled);
                    Back();
                    await Pick(Source.Organizer, root.FullName);
                    Assert.Equal(4, rows.ItemCount);
                    Assert.Equal(0, database.Calls);
                }
                finally { panel.Close(); }
            });
            Assert.Equal("archive", File.ReadAllText(source));
            Assert.Equal("archive", File.ReadAllText(equal));
        }
        finally { root.Delete(recursive: true); }
    }
}
