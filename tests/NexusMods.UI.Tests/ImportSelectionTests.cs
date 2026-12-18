using Avalonia.Controls;
using Avalonia.Interactivity;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

public sealed class ImportSelectionTests(AvaloniaApp app)
{
    private sealed class Catalog : INmaImportService
    {
        public string DefaultFolder => @"D:\Example";
        public int Writes { get; private set; }
        public int Starts { get; private set; }

        public async Task<NmaPreview> PreviewAsync(NmaSource source, IProgress<NmaProgress>? progress, CancellationToken token)
        {
            if (++Starts > 1) await Task.Delay(Timeout.Infinite, token);
            var required = new NmaMod(EntityId.From(1), "Needed", "needed.zip", "1", "Example", 100, 1, NmaStatus.Ready, []);
            var missing = new NmaMod(EntityId.From(2), "Unavailable", "absent.zip", "2", "Example", 100, 1, NmaStatus.Missing, []);
            var profile = new NmaProfile(EntityId.From(3), "Night", "Night", "Example", NmaStatus.Ready,
                [required.Id], new HashSet<EntityId>(), 0, false);
            return new NmaPreview(source, "test", [required, missing], [profile], 2, 1);
        }

        public Task<NmaResult> ConnectAsync(NmaPreview preview, NmaSelection selection, IProgress<NmaProgress>? progress, CancellationToken token)
        {
            Writes++;
            throw new InvalidOperationException("Unexpected write before consent");
        }
    }

    [Fact]
    public async Task FilteringAndReturningFromReviewCannotDropRequiredModsOrAuthorizeConnection()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var service = new Catalog();
            var view = new NmaImportView(service, host.Window.ModTools);
            var window = new Window { Width = 900, Height = 640, Content = view };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            Button ButtonFor(string name) => view.FindControl<Button>(name)!;
            void Click(string name) => ButtonFor(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            async Task Finish()
            {
                while (view.Busy) await Task.Delay(10, timeout.Token);
            }

            try
            {
                window.Show(host.Window);
                Click("Next");
                await Finish();
                var rows = view.FindControl<ListBox>("Rows")!;
                var search = view.FindControl<TextBox>("SearchBox")!;
                search.Text = "nothing found";
                Click("SelectVisible");
                Assert.Equal(0, rows.ItemCount);
                Assert.False(ButtonFor("Next").IsEnabled);
                search.Text = "Unavailable";
                Click("SelectVisible");
                Assert.False(Assert.Single(rows.Items.OfType<NmaImportRow>()).Selected);
                Assert.False(ButtonFor("Next").IsEnabled);
                Click("ProfilesButton");
                Click("SelectVisible");
                Click("ModsButton");
                var needed = rows.Items.OfType<NmaImportRow>().Single(row => row.Name == "Needed");
                Assert.True(needed.Selected);
                Assert.False(needed.CanSelect);
                Click("SelectVisible");
                Assert.True(needed.Selected);
                Click("Next");
                Assert.Equal(2, view.FindControl<ListBox>("ReviewRows")!.ItemCount);
                Assert.False(ButtonFor("Next").IsEnabled);
                view.FindControl<CheckBox>("Acknowledge")!.IsChecked = true;
                Click("Back");
                Click("Next");
                Assert.False(ButtonFor("Next").IsEnabled);
                Click("Back");
                Click("Back");
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    Click("Next");
                    Assert.True(view.Busy);
                    Click("Back");
                    await Finish();
                    Assert.True(ButtonFor("Next").IsEnabled);
                }
                Assert.Equal(3, service.Starts);
                Assert.Equal(0, service.Writes);
            }
            finally { window.Close(); }
        });
    }
}
