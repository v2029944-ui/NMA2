using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Workbench;
using NexusMods.App.UI.Windows;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ProfileTransferWindowTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task ConfirmationCanBeCancelledAndMustBeRepeatedForAChangedFile()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        var temp = Directory.CreateTempSubdirectory("profile-preview-");
        var manager = services.GetRequiredService<ILoadoutManager>();
        var db = services.GetRequiredService<IConnection>();
        var source = await manager.CreateLoadout(NmaFixture.Game(services), "Пробный профиль");
        LoadoutId? copy = null;
        try
        {
            var name = Path.Combine(temp.FullName, "NMA2.nma2profile");
            var file = services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(name);
            await WindowHost.OnUi(async () =>
            {
                var window = host.Window;
                window.Width = 1060;
                window.Height = 690;
                window.OpenTool(ModTool.Points);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                var tool = Assert.IsType<ModToolsView>(window.ActiveTool);
                var panel = Assert.Single(tool.GetVisualDescendants().OfType<CheckpointPanel>());
                T View<T>(string id) where T : Control => tool.FindControl<T>(id)!;
                void Click(string id)
                {
                    var button = View<Button>(id);
                    Assert.True(button.IsEffectivelyEnabled);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                async Task WaitForNoticeAsync()
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    while (tool.Busy != Operation.None) await Task.Delay(10, timeout.Token);
                    Assert.True(View<Border>("NoticePanel").IsVisible);
                }

                var picker = View<ComboBox>("ProfilePicker");
                var selected = picker.Items.OfType<ProfileOption>().Single(x => x.Id == source.LoadoutId);
                picker.SelectedItem = selected;
                window.UpdateLayout();
                var count = Loadout.All(db.Db).Count();
                Assert.True(View<Button>("ExportProfileButton").IsEffectivelyVisible);
                Assert.True(View<Button>("ImportProfileButton").IsEffectivelyVisible);
                await panel.ProcessProfileAsync(selected, file, true, default);
                Assert.True(file.FileExists);
                var bytes = File.ReadAllBytes(name);
                await panel.ProcessProfileAsync(selected, file, false, default);
                Assert.True(View<Border>("ConfirmPanel").IsVisible);
                Assert.Equal(UiText.ImportLayout, View<TextBlock>("ConfirmTitle").Text);
                Assert.Contains(source.Name, View<TextBlock>("ConfirmInfo").Text);
                Assert.Equal(count, Loadout.All(db.Db).Count());
                Click("ConfirmCancel");
                Assert.False(View<Border>("ConfirmPanel").IsVisible);
                Assert.Equal(count, Loadout.All(db.Db).Count());

                await panel.ProcessProfileAsync(selected, file, false, default);
                File.AppendAllText(name, " ");
                Click("ConfirmButton");
                await WaitForNoticeAsync();
                Assert.Equal(UiText.LayoutMismatch, View<TextBlock>("Notice").Text);
                Assert.Equal(count, Loadout.All(db.Db).Count());

                File.WriteAllBytes(name, bytes);
                await panel.ProcessProfileAsync(selected, file, false, default);
                View<TextBox>("ConfirmName").Text = "Сохранённая копия";
                Click("ConfirmButton");
                await WaitForNoticeAsync();
                var created = Assert.IsType<ProfileOption>(picker.SelectedItem);
                Assert.Equal("Сохранённая копия", created.Name);
                Assert.NotEqual(source.LoadoutId, created.Id);
                copy = created.Id;
                Assert.Equal(count + 1, Loadout.All(db.Db).Count());
                Assert.Equal(source.Name, Loadout.Load(db.Db, source.Id).Name);
                Assert.Equal(bytes, File.ReadAllBytes(name));
            });
        }
        finally
        {
            if (copy.HasValue) await manager.DeleteLoadout(copy.Value);
            await manager.DeleteLoadout(source.LoadoutId);
            temp.Delete(recursive: true);
        }
    }
}
