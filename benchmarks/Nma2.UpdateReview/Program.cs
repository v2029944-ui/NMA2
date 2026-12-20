using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace Nma2.UpdateReview;

/// <summary>In-process cost of one complete, read-only review. Inputs have no references to user storage.</summary>
internal static partial class Program
{
    public static int Main(string[] args)
    {
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            if (args is ["--environment"])
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    Runtime = RuntimeInformation.FrameworkDescription,
                    RuntimeInformation.ProcessArchitecture,
                    RuntimeInformation.OSArchitecture,
                    RuntimeInformation.RuntimeIdentifier,
                    Environment.ProcessorCount,
                    GCSettings.IsServerGC,
                    GCSettings.LatencyMode,
                    Stopwatch.Frequency,
                }));
                return 0;
            }
            if (args is ["--graphs"])
            {
                CompareGraphs();
                return 0;
            }
            if (args.Length != 3) throw new ArgumentException("Expected rows, links, visits.");
            var rows = int.Parse(args[0], CultureInfo.InvariantCulture);
            var links = int.Parse(args[1], CultureInfo.InvariantCulture);
            var visits = int.Parse(args[2], CultureInfo.InvariantCulture);
            if (rows is < 1 or > 100_000 || links < 0 || links >= rows || links > 512 || visits is < 3 or > 100)
                throw new ArgumentOutOfRangeException(nameof(args));
            Measure(rows, links, visits);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetProcessTimes(nint process, out long created, out long exited, out long kernel, out long user);

    private static TimeSpan Cpu(Process process)
    {
        if (!OperatingSystem.IsWindows()) return process.TotalProcessorTime;
        if (GetProcessTimes(process.Handle, out _, out _, out var kernel, out var user) == 0)
            throw new Win32Exception();
        return TimeSpan.FromTicks(checked(kernel + user));
    }

    private static ModChoice Row(int index)
    {
        var key = (ulong)index;
        var use = new ModUse(LoadoutId.From(EntityId.From(1)), default, "Main", LoadoutKind.Default, false, default,
            EntityId.From(key));
        ModRelease File(ulong id, string version, ModUse[] uses) =>
            new(LibraryItemId.From(EntityId.From(id)), "mod.zip", 1024, DateTimeOffset.UnixEpoch,
                new ModDetails($"Mod {key}", $"family-{key}", version), uses, false, null, null);
        return new ModChoice(File(key, "1.0", [use]), File(1_000_000 + key, "2.0", []), null);
    }

    // Bind once outside timing. Earlier revisions need no changes to their internal visibility.
    private sealed class ReviewApi
    {
        public readonly Func<IEnumerable<ModChoice>, IEnumerable<ModChoice>, ModRelation[], object> Run;
        private readonly PropertyInfo _choices;
        private readonly PropertyInfo _notes;

        public ReviewApi()
        {
            var catalog = typeof(ModChoice).Assembly.GetType("NexusMods.Features.Updates.VersionCatalog", throwOnError: true)!;
            var method = catalog.GetMethod("Review", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(catalog.FullName, "Review");
            Run = method.CreateDelegate<Func<IEnumerable<ModChoice>, IEnumerable<ModChoice>, ModRelation[], object>>();
            _choices = method.ReturnType.GetProperty("Choices") ?? throw new MissingMemberException("Choices");
            _notes = method.ReturnType.GetProperty("Notes") ?? throw new MissingMemberException("Notes");
        }

        public ModChoice[] Choices(object result) => (ModChoice[])_choices.GetValue(result)!;
        public IReadOnlyList<string> Notes(object result) => (IReadOnlyList<string>)_notes.GetValue(result)!;
    }

    private static string Digest(ModChoice[] plan, IReadOnlyList<string> notes)
    {
        var text = string.Join(',', plan.Select(row => $"{row.File.Key}/{row.Target?.Value}")) + "\n" + string.Join('\n', notes);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    // This differential check runs in separate processes, away from every timed sample.
    private static void CompareGraphs()
    {
        var review = new ReviewApi();
        for (var seed = 0; seed < 1024; seed++)
        {
            var random = new Random(seed);
            var count = random.Next(6, 60);
            var rows = Enumerable.Range(1, count).Select(Row).ToArray();
            for (var i = 1; i < count; ++i)
            {
                var row = rows[i];
                var use = row.File.Uses.Single() with
                {
                    Profile = LoadoutId.From(EntityId.From((ulong)random.Next(1, 4))),
                    Locked = random.Next(8) == 0,
                    Disabled = random.Next(5) == 0,
                };
                var file = row.File with { Uses = [use], Pinned = random.Next(9) == 0, Available = random.Next(10) != 0 };
                var next = random.Next(9) == 0 ? null : Row(random.Next(1, count / 2)).Next;
                rows[i] = new ModChoice(file, next, null);
            }
            var selected = rows.Take(random.Next(1, 5)).ToArray();
            random.Shuffle(rows);
            var rules = Enumerable.Range(0, random.Next(1, count * 4)).Select(i =>
            {
                var from = (ulong)random.Next(1, count + 1);
                var to = (ulong)random.Next(1, count + 2);
                return new ModRelation(new Guid(i, 0, 0, new byte[8]), from, to, $"Mod {from}", $"Mod {to}",
                    (RelationKind)random.Next(3), (FollowRule)random.Next(3), "");
            }).ToArray();

            var result = review.Run(selected, rows, rules);
            Console.WriteLine($"{seed},{Digest(review.Choices(result), review.Notes(result))}");
        }
    }

    private static void Measure(int rows, int links, int visits)
    {
        var review = new ReviewApi();
        var all = Enumerable.Range(1, rows).Select(Row).ToArray();
        ModChoice[] selected = [all[0]];
        var rules = Enumerable.Range(1, links)
            .Select(i => new ModRelation(new Guid(i, 0, 0, new byte[8]), (ulong)i, (ulong)i + 1,
                $"Mod {i}", $"Mod {i + 1}", RelationKind.Dependency, FollowRule.Wait, "")).ToArray();

        using var process = Process.GetCurrentProcess();
        _ = Cpu(process);
        Console.WriteLine("visit,elapsed_ms,cpu_ms,allocated_bytes,pause_ms,gen0,gen1,gen2,working_bytes,private_bytes,peak_working_bytes,idle_working_bytes,result_sha256");
        for (var visit = 1; visit <= visits; ++visit)
        {
            process.Refresh();
            var pause = GC.GetTotalPauseDuration();
            var gen0 = GC.CollectionCount(0);
            var gen1 = GC.CollectionCount(1);
            var gen2 = GC.CollectionCount(2);
            var allocated = GC.GetTotalAllocatedBytes(precise: true);
            var cpu = Cpu(process);
            var start = Stopwatch.GetTimestamp();
            var result = review.Run(selected, all, rules);
            var elapsed = Stopwatch.GetElapsedTime(start);
            cpu = Cpu(process) - cpu;
            var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
            gen0 = GC.CollectionCount(0) - gen0;
            gen1 = GC.CollectionCount(1) - gen1;
            gen2 = GC.CollectionCount(2) - gen2;
            var pauses = GC.GetTotalPauseDuration() - pause;
            process.Refresh();
            var working = process.WorkingSet64;
            var memory = process.PrivateMemorySize64;
            var peak = process.PeakWorkingSet64;

            var plan = review.Choices(result);
            var messages = review.Notes(result);
            if (!plan.SequenceEqual(all.Take(links + 1)) || messages.Count != links)
                throw new InvalidDataException("Unexpected choices or relation messages.");
            var digest = Digest(plan, messages);

            long? idle = null;
            if (visit == visits)
            {
                Thread.Sleep(300);
                process.Refresh();
                idle = process.WorkingSet64;
            }
            Console.WriteLine($"{visit},{elapsed.TotalMilliseconds:F4},{cpu.TotalMilliseconds:F4},{bytes},{pauses.TotalMilliseconds:F4},{gen0},{gen1},{gen2},{working},{memory},{peak},{idle},{digest}");
        }
    }
}
