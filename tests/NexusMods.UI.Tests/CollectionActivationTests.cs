using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using Spinner = NexusMods.App.UI.Controls.Spinner.Spinner;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.CollectionDownload;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionActivationTests(AvaloniaApp app)
{
    [Fact]
    public async Task AnEmptyDownloadPageCanRenderAndClose()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var page = new CollectionDownloadView();
            var window = new Window { Width = 1000, Height = 700, Content = page };
            try
            {
                window.Show();
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                Assert.True(page.IsLoaded);
                Assert.Null(page.ViewModel);
            }
            finally
            {
                window.Close();
            }
            Assert.False(page.IsLoaded);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TheSelectedTabAndActivityFollowOnlyTheAttachedModel(bool attachLate, bool replace)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var provider = CollectionRepeatTests.ServicesFor(fixture);
        var profile = await provider.GetRequiredService<ILoadoutManager>()
            .CreateLoadout(NmaFixture.Game(provider), "Страница коллекции");
        var (_, revision) = await CollectionRepeatTests.Import(provider, fixture, omitLast: false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // Process any pending host batch before the target controls exist.
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);

            CollectionDownloadViewModel NewPageModel()
            {
                var model = ActivatorUtilities.CreateInstance<CollectionDownloadViewModel>(provider, revision, profile.LoadoutId);
                model.TreeDataGridAdapter.Filter.Value = CollectionDownloadsFilter.OnlyOptional;
                return model;
            }

            var first = NewPageModel();
            var current = first;
            var page = new CollectionDownloadView();
            if (!attachLate) page.ViewModel = first;
            var window = new Window { Width = 1000, Height = 700, Content = page };
            Spinner? spinner = null;
            try
            {
                window.Show();
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                Assert.True(page.IsLoaded);
                if (attachLate) page.ViewModel = first;
                window.UpdateLayout();
                Assert.Equal(CollectionDownloadsFilter.OnlyRequired, first.TreeDataGridAdapter.Filter.Value);
                spinner = page.FindControl<Spinner>("Spinner");
                Assert.NotNull(spinner);
                Assert.False(spinner.IsVisible);
                first.IsInstalling.Value = true;
                Assert.True(spinner.IsVisible);

                if (replace)
                {
                    current = NewPageModel();
                    page.ViewModel = current;
                    window.UpdateLayout();
                    Assert.Equal(CollectionDownloadsFilter.OnlyRequired, current.TreeDataGridAdapter.Filter.Value);
                    Assert.False(spinner.IsVisible);
                    first.IsInstalling.Value = false;
                    first.IsInstalling.Value = true;
                    Assert.False(spinner.IsVisible);
                }
                else
                {
                    first.IsInstalling.Value = false;
                    Assert.False(spinner.IsVisible);
                }
                current.IsInstalling.Value = true;
                Assert.True(spinner.IsVisible);
                current.IsInstalling.Value = false;
                Assert.False(spinner.IsVisible);
            }
            finally
            {
                window.Close();
            }

            Assert.False(page.IsLoaded);
            current.IsInstalling.Value = true;
            Assert.False(spinner.IsVisible);
        });
    }
}
