using System.Reactive.Subjects;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.App.UI.Pages.Diagnostics;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Settings;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

public class DiagnosticPageTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task StaleChecksCannotTurnAnotherProfileGreenAndSettingsUpdateCountsWithRows()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var first = LoadoutId.From(EntityId.From(123));
            var second = LoadoutId.From(EntityId.From(456));
            using var oldStream = new Subject<DiagnosticCheck>();
            using var newStream = new Subject<DiagnosticCheck>();
            var manager = Substitute.For<IDiagnosticManager>();
            manager.ObserveCheck(first).Returns(oldStream);
            manager.ObserveCheck(second).Returns(newStream);
            var settings = services.GetRequiredService<ISettingsManager>();
            var original = settings.Get<DiagnosticSettings>();
            var page = ActivatorUtilities.CreateInstance<DiagnosticListViewModel>(services, manager);
            page.LoadoutId = first;
            static async Task Flush() => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            try
            {
                settings.Set(new DiagnosticSettings { MinimumSeverity = DiagnosticSeverity.Suggestion });
                using var active = page.Activator.Activate();
                Assert.False(page.Check.IsHealthy);
                oldStream.OnNext(new DiagnosticCheck(DiagnosticStatus.Running));
                await Flush();
                Assert.False(page.Check.IsHealthy);
                oldStream.OnNext(new DiagnosticCheck(DiagnosticStatus.Succeeded, []));
                page.LoadoutId = second;
                Assert.False(oldStream.HasObservers);
                oldStream.OnNext(new DiagnosticCheck(DiagnosticStatus.Succeeded, []));
                await Flush();
                Assert.False(page.Check.IsHealthy);
                newStream.OnNext(new DiagnosticCheck(DiagnosticStatus.Failed));
                await Flush();
                Assert.False(page.Check.IsHealthy);
                page.Retry();
                manager.Received(1).Retry(second);

                var issue = new Diagnostic
                {
                    Id = new DiagnosticId("Test", 1),
                    Severity = DiagnosticSeverity.Warning,
                    Title = "Test",
                    Summary = DiagnosticMessage.From("Test warning"),
                    Details = DiagnosticMessage.From("Test details"),
                    DataReferences = [],
                };
                newStream.OnNext(new DiagnosticCheck(DiagnosticStatus.Succeeded, [issue]));
                await Flush();
                var row = Assert.Single(page.DiagnosticEntries);
                Assert.Equal(1, page.NumWarnings);
                newStream.OnNext(new DiagnosticCheck(DiagnosticStatus.Succeeded, [issue]));
                await Flush();
                Assert.Same(row, Assert.Single(page.DiagnosticEntries));
                settings.Set(new DiagnosticSettings { MinimumSeverity = DiagnosticSeverity.Critical });
                await Flush();
                Assert.Empty(page.DiagnosticEntries);
                Assert.Equal(0, page.NumWarnings);
                Assert.True(page.HasHiddenIssues);
                Assert.False(page.Check.IsHealthy);
                settings.Set(new DiagnosticSettings { MinimumSeverity = DiagnosticSeverity.Suggestion });
                await Flush();
                Assert.Same(row, Assert.Single(page.DiagnosticEntries));
                Assert.Equal(1, page.NumWarnings);
                page.Filter = DiagnosticFilter.Critical;
                Assert.True(page.HasHiddenIssues);
                Assert.Empty(page.DiagnosticEntries);
                Assert.Equal(1, page.NumWarnings);
                newStream.OnNext(new DiagnosticCheck(DiagnosticStatus.Succeeded, []));
                await Flush();
                Assert.True(page.Check.IsHealthy);
                Assert.False(page.HasHiddenIssues);
                Assert.Equal(0, page.NumWarnings);
            }
            finally
            {
                settings.Set(original);
            }

            Assert.False(newStream.HasObservers);
        });
    }
}
