using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Backend;
using NexusMods.CrossPlatform;
using NexusMods.Games.Generic;
using NexusMods.Games.RedEngine;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Games.TestFramework;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;

namespace Nma2.ProfileApply;

internal static partial class Program
{
    private sealed class Output : ITestOutputHelper
    {
        public void WriteLine(string message) { }
        public void WriteLine(string format, params object[] args) { }
    }

    public static async Task<int> Main(string[] args)
    {
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows I/O counters required.");
            if (args.Length != 1 || !int.TryParse(args[0], out var count) || count is not (150 or 1000 or 10000))
                throw new ArgumentException("Use 150, 1000 or 10000 files.");
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
            if (Environment.GetEnvironmentVariable("NMA2_PORTABLE") != "1" ||
                !string.Equals(folder, Environment.GetEnvironmentVariable("NMA2_PROBE_ROOT"), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.Combine(folder, "tmp"), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                    StringComparison.OrdinalIgnoreCase) ||
                Directory.Exists(Path.Combine(folder, "NMA2")) || new DirectoryInfo(folder).LinkTarget != null)
                throw new InvalidOperationException("Use run.py with a fresh standalone build.");

            Environment.SetEnvironmentVariable("NEXUS_API_KEY", null);
            Environment.SetEnvironmentVariable("NMA2_OAUTH_CLIENT_ID", null);
            var fixture = new Fixture();
            try
            {
                await fixture.InitializeAsync();
                await fixture.RunAsync(folder, count);
            }
            finally
            {
                await fixture.DisposeAsync();
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Counters
    {
        public ulong ReadOps, WriteOps, OtherOps;
        public ulong ReadBytes, WriteBytes, OtherBytes;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetProcessIoCounters(nint handle, out Counters counters);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetProcessTimes(nint process, out long created, out long exited, out long kernel, out long user);

    private static TimeSpan Cpu(Process process)
    {
        if (GetProcessTimes(process.Handle, out _, out _, out var kernel, out var user) == 0)
            throw new Win32Exception();
        return TimeSpan.FromTicks(checked(kernel + user));
    }

    private static Counters ReadCounters(Process process) =>
        GetProcessIoCounters(process.Handle, out var result) != 0 ? result : throw new Win32Exception();

    private sealed class Fixture() : AIsolatedGameTest<Fixture, Cyberpunk2077Game>(new Output())
    {
        private const string Original = "mods/probe/common-00000.txt";
        private const string Contents = "untouched original";

        protected override IServiceCollection AddServices(IServiceCollection services) =>
            base.AddServices(services)
                .AddOSInterop()
                .AddRuntimeDependencies()
                .AddGenericGameSupport()
                .AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.61"), stores: [GameStore.ManuallyAdded])
                .AddRedEngineGames();

        private async Task<RelativePath[]> SeedAsync(Loadout.ReadOnly profile, string name, int count)
        {
            var paths = Enumerable.Range(0, count)
                .Select(index => (RelativePath)$"mods/probe/{(index < count * 4 / 5 ? "common" : name)}-{index:D5}.txt")
                .ToArray();
            using var tx = Connection.BeginTransaction();
            await AddModAsync(tx, paths, profile.LoadoutId, name);
            await tx.Commit();
            return paths;
        }

        public async Task RunAsync(string folder, int count)
        {
            var game = GameInstallation.Locations[LocationId.Game].Path;
            var gamePath = Path.GetFullPath(game.GetFullPath());
            if (GameInstallation.LocatorResult.Locator is not UniversalStubbedGameLocator<Cyberpunk2077Game> ||
                !gamePath.StartsWith(Path.Combine(folder, "NexusMods.Games.TestFramework-"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Game is outside the isolated fixture.");

            var original = game.Combine(Original);
            original.Parent.CreateDirectory();
            await original.WriteAllTextAsync(Contents);
            var first = await CreateLoadout();
            var second = await CreateLoadout();
            var a = await SeedAsync(first, "first", count);
            var b = await SeedAsync(second, "second", count);

            Console.WriteLine("step,elapsed_ms,cpu_ms,allocated_bytes,gc_pause_ms,gen0,gen1,gen2,read_ops,write_ops,read_bytes,write_bytes,working_bytes,private_bytes,peak_working_bytes,idle_working_bytes");
            await MeasureAsync(gamePath, "apply", first.LoadoutId, a);
            await MeasureAsync(gamePath, "unchanged", first.LoadoutId, a);
            await MeasureAsync(gamePath, "switch", second.LoadoutId, b);
            await MeasureAsync(gamePath, "return", first.LoadoutId, a);

            await LoadoutManager.DeactivateCurrentLoadout(GameInstallation);
            if (await original.ReadAllTextAsync() != Contents ||
                Directory.EnumerateFiles(original.Parent.GetFullPath(), "*", SearchOption.AllDirectories).Count() != 1)
                throw new InvalidDataException("Failed to restore the original.");
        }

        private async Task MeasureAsync(string gamePath, string step, LoadoutId profile, RelativePath[] expected)
        {
            using var process = Process.GetCurrentProcess();
            var counters = ReadCounters(process);
            var pause = GC.GetTotalPauseDuration();
            var gen0 = GC.CollectionCount(0);
            var gen1 = GC.CollectionCount(1);
            var gen2 = GC.CollectionCount(2);
            var allocated = GC.GetTotalAllocatedBytes(precise: true);
            var cpu = Cpu(process);
            var start = Stopwatch.GetTimestamp();
            await SynchronizerService.Synchronize(profile);
            var elapsed = Stopwatch.GetElapsedTime(start);
            cpu = Cpu(process) - cpu;
            var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
            gen0 = GC.CollectionCount(0) - gen0;
            gen1 = GC.CollectionCount(1) - gen1;
            gen2 = GC.CollectionCount(2) - gen2;
            var pauses = GC.GetTotalPauseDuration() - pause;
            process.Refresh();
            var end = ReadCounters(process);
            var working = process.WorkingSet64;
            var memory = process.PrivateMemorySize64;
            var peak = process.PeakWorkingSet64;
            var active = LoadoutManager.GetCurrentlyActiveLoadout(GameInstallation);
            if (!active.HasValue || active.Value != profile ||
                Directory.EnumerateFiles(Path.Combine(gamePath, "mods", "probe"), "*", SearchOption.AllDirectories).Count() != expected.Length)
                throw new InvalidDataException($"Unexpected active profile or file count after {step}.");
            foreach (var item in expected)
            {
                if (File.ReadAllText(Path.Combine(gamePath, item.Path)) != item.Path)
                    throw new InvalidDataException($"Incorrect file contents after {step}.");
            }
            await Task.Delay(300);
            process.Refresh();
            var idle = process.WorkingSet64;

            Console.WriteLine($"{step},{elapsed.TotalMilliseconds:F4},{cpu.TotalMilliseconds:F4},{bytes},{pauses.TotalMilliseconds:F4},{gen0},{gen1},{gen2},{end.ReadOps - counters.ReadOps},{end.WriteOps - counters.WriteOps},{end.ReadBytes - counters.ReadBytes},{end.WriteBytes - counters.WriteBytes},{working},{memory},{peak},{idle}");
        }
    }
}
