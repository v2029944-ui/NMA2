using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Headless;
using Avalonia.ReactiveUI;
using Avalonia.Threading;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Controls.Filters;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Settings;
using NSubstitute;
using R3;
using Row = NexusMods.App.UI.Controls.CompositeItemModel<NexusMods.MnemonicDB.Abstractions.EntityId>;

namespace Nma2.TableQueue;

internal static class Program
{
    private sealed class Table(IServiceProvider services, SourceCache<Row, EntityId> source, int batch)
        : TreeDataGridAdapter<Row, EntityId>(services, yieldToInput: true)
    {
        public readonly List<(int Count, double Wait)> Samples = [];
        public Row[] Ordered => Roots.ToArray();
        private int _activated;

        protected override IObservable<IChangeSet<Row, EntityId>> GetRootsObservable(bool viewHierarchical) => source.Connect();
        protected override IColumn<Row>[] CreateColumns(bool viewHierarchical)
        {
            var name = ColumnCreator.Create<EntityId, SharedColumns.Name>();
            return [viewHierarchical ? ITreeDataGridItemModel<Row, EntityId>.CreateExpanderColumn(name) : name];
        }

        protected override void BeforeModelActivationHook(Row model)
        {
            if (_activated++ % batch != 0) return;
            var start = Stopwatch.GetTimestamp();
            Dispatcher.UIThread.Post(() =>
            {
                var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Samples.Add((SourceCount.Value, elapsed));
            }, DispatcherPriority.Input);
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            if (args.Length != 2 || !int.TryParse(args[0], out var count) || !int.TryParse(args[1], out var batch) ||
                count is not (150 or 1000 or 10000) || batch is < 1 || batch > count)
                throw new ArgumentException("Expected row count and batch size.");

            Exception? error = null;
            using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var completed = false;
            AppBuilder.Configure<Application>()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
                .UseReactiveUI()
                .UseR3(unhandledExceptionHandler: failure =>
                {
                    Interlocked.CompareExchange(ref error, failure, null);
                    stop.Cancel();
                })
                .SetupWithoutStarting();

            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    var settings = Substitute.For<ISettingsManager>();
                    using var services = new ServiceCollection().AddSingleton(settings).BuildServiceProvider();
                    Console.WriteLine("visit,enqueue_ms,ready_ms,first_input_ms,max_input_ms,filter_ms,cpu_ms,allocated_bytes,gc_pause_ms,idle_working_bytes,input_samples_ms");
                    for (var visit = 1; visit <= 5; visit++)
                        await VisitAsync(services, count, batch, visit);
                    if (settings.ReceivedCalls().Any()) throw new InvalidOperationException("Unexpected settings access");
                    completed = true;
                }
                catch (Exception failure)
                {
                    Interlocked.CompareExchange(ref error, failure, null);
                }
                finally
                {
                    stop.Cancel();
                }
            });
            Dispatcher.UIThread.MainLoop(stop.Token);
            if (error != null) throw new InvalidOperationException("Queue benchmark failed", error);
            if (!completed) throw new TimeoutException("The UI dispatcher did not complete all visits.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static async Task VisitAsync(IServiceProvider services, int count, int batch, int visit)
    {
        using var source = new SourceCache<Row, EntityId>(row => row.Key);
        using var table = new Table(services, source, batch);
        using var activation = table.Activate();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var rows = Enumerable.Range(1, count).Select(i =>
        {
            var row = new Row(EntityId.From((ulong)i));
            row.Add(SharedColumns.Name.NameComponentKey, new NameComponent(i % 2 == 0 ? $"visible {i}" : $"other {i}"));
            return row;
        }).ToArray();
        var batches = rows.Chunk(batch).ToArray();
        using var process = Process.GetCurrentProcess();
        var pause = GC.GetTotalPauseDuration();
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var cpu = process.TotalProcessorTime;
        var start = Stopwatch.GetTimestamp();
        foreach (var changes in batches) source.AddOrUpdate(changes);
        var enqueue = Stopwatch.GetElapsedTime(start);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var ready = Stopwatch.GetElapsedTime(start);
        cpu = process.TotalProcessorTime - cpu;
        var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        pause = GC.GetTotalPauseDuration() - pause;
        if (table.SourceCount.Value != count || !table.Ordered.SequenceEqual(rows) || rows.Any(row => !row.IsActivated) ||
            !table.Samples.Select(sample => sample.Count).SequenceEqual(Enumerable.Range(1, batches.Length).Select(n => Math.Min(n * batch, count))))
            throw new InvalidDataException("Unexpected activation, dispatch or ordering.");

        var filter = Stopwatch.GetTimestamp();
        table.Filter.Value = new Filter.TextFilter("visible");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var visible = table.Source.Value.Rows.Count;
        var filtered = Stopwatch.GetElapsedTime(filter);
        if (visible != count / 2) throw new InvalidDataException("Unexpected result count.");
        table.Filter.Value = Filter.NoFilter.Instance;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        if (table.Source.Value.Rows.Count != count) throw new InvalidDataException("Incomplete filter reset.");
        await Task.Delay(300);
        process.Refresh();
        var waits = table.Samples.Select(sample => sample.Wait).ToArray();
        var series = string.Join('|', waits.Select(value => value.ToString("F4", CultureInfo.InvariantCulture)));
        Console.WriteLine($"{visit},{enqueue.TotalMilliseconds:F4},{ready.TotalMilliseconds:F4},{waits[0]:F4},{waits.Max():F4},{filtered.TotalMilliseconds:F4},{cpu.TotalMilliseconds:F4},{bytes},{pause.TotalMilliseconds:F4},{process.WorkingSet64},{series}");
    }
}
