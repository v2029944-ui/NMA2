using System.Reactive.Subjects;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.App.UI.Controls.Diagnostics;
using NexusMods.App.UI.Pages.Diagnostics;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Settings;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class DiagnosticViewportTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task OnlyVisibleCardsAreMaterializedAndTheSameResultSurvivesARetry()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            using var results = new Subject<DiagnosticCheck>();
            var manager = Substitute.For<IDiagnosticManager>();
            var id = LoadoutId.From(EntityId.From(901));
            manager.ObserveCheck(id).Returns(results);
            var settings = services.GetRequiredService<ISettingsManager>();
            var original = settings.Get<DiagnosticSettings>();
            var page = ActivatorUtilities.CreateInstance<DiagnosticListViewModel>(services, manager);
            page.LoadoutId = id;
            var view = new DiagnosticListView { DataContext = page };
            var window = new Window { Content = view, Width = 940, Height = 620 };
            async Task Settle()
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                window.UpdateLayout();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
            }

            var entries = Enumerable.Range(1, 300).Select(i => new Diagnostic
            {
                Id = new DiagnosticId("RepeatedIssue", 1),
                Title = $"Archive {i}",
                Severity = i % 2 == 0 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Critical,
                Summary = DiagnosticMessage.From($"Affected file {i}"),
                Details = DiagnosticMessage.From("Details"),
                DataReferences = [],
            }).ToArray();
            var success = new DiagnosticCheck(DiagnosticStatus.Succeeded, entries);
            bool Healthy() => view.GetVisualDescendants().OfType<Border>()
                .Single(x => x.Name == "HealthyStatus").IsEffectivelyVisible;
            void CheckCards(string expected)
            {
                var cards = view.GetVisualDescendants().OfType<DiagnosticEntryView>()
                    .Where(v => v.IsEffectivelyVisible).ToArray();
                Assert.InRange(cards.Length, 1, 32);
                Assert.Contains(cards, card => card.ViewModel?.Title == expected);
                foreach (var card in cards)
                {
                    var row = Assert.IsAssignableFrom<IDiagnosticEntryViewModel>(card.DataContext);
                    Assert.Same(row, card.ViewModel);
                    Assert.Contains(row, page.DiagnosticEntries);
                    Assert.Equal(row.Title, card.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "TitleText").Text);
                    var icon = card.GetVisualDescendants().OfType<Control>().Single(x => x.Name == "SeverityIcon");
                    var severity = Assert.Single(icon.Classes, x => x is "Warning" or "Suggestion" or "Critical");
                    Assert.Equal(row.Severity.ToString(), severity);
                }
            }

            try
            {
                settings.Set(new DiagnosticSettings { MinimumSeverity = DiagnosticSeverity.Suggestion });
                window.Show();
                await Settle();
                Assert.False(Healthy());
                results.OnNext(success);
                await Settle();
                Assert.False(Healthy());
                Assert.Equal(300, page.DiagnosticEntries.Length);
                CheckCards("Archive 1");
                var first = page.DiagnosticEntries[0];
                var scroll = view.GetVisualDescendants().OfType<ScrollViewer>()
                    .Where(x => x.IsEffectivelyVisible).MaxBy(x => x.Extent.Height)!;
                scroll.Offset = new Vector(0, scroll.Extent.Height);
                await Settle();
                CheckCards("Archive 300");
                scroll.Offset = default;
                await Settle();
                page.Filter = DiagnosticFilter.Critical;
                await Settle();
                Assert.Equal(150, page.DiagnosticEntries.Length);
                Assert.All(page.DiagnosticEntries, entry => Assert.Equal(DiagnosticSeverity.Critical, entry.Severity));
                CheckCards("Archive 1");
                page.Filter = DiagnosticFilter.Suggestions;
                await Settle();
                Assert.Empty(page.DiagnosticEntries);
                Assert.True(page.HasHiddenIssues);
                Assert.False(Healthy());
                page.Filter = DiagnosticFilter.Warnings | DiagnosticFilter.Suggestions | DiagnosticFilter.Critical;
                results.OnNext(new DiagnosticCheck(DiagnosticStatus.Running));
                await Settle();
                Assert.Empty(page.DiagnosticEntries);
                Assert.False(Healthy());
                results.OnNext(success);
                await Settle();
                Assert.Same(first, page.DiagnosticEntries[0]);
                Assert.Equal(300, page.DiagnosticEntries.Length);

                foreach (var status in new[] { DiagnosticStatus.Failed, DiagnosticStatus.Missing, DiagnosticStatus.Cancelled })
                {
                    results.OnNext(new DiagnosticCheck(status));
                    await Settle();
                    Assert.False(Healthy());
                    Assert.Empty(page.DiagnosticEntries);
                }

                results.OnNext(new DiagnosticCheck(DiagnosticStatus.Succeeded, []));
                await Settle();
                Assert.True(Healthy());
            }
            finally
            {
                window.Hide();
                window.Content = null;
                settings.Set(original);
            }

            await Settle();
            Assert.False(results.HasObservers);
        });
    }
}
