using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;

namespace NexusMods.App.UI.Workbench;

// This file contains only non-sensitive application preferences. The account's
// credentials and subscription are deliberately not part of the settings object.
internal sealed record UpdatePreferences(
    [property: JsonRequired] bool RemoveOld = true,
    [property: JsonRequired] bool Snapshot = false,
    [property: JsonRequired] int CheckHours = 6)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepRollback { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AskForComponents { get; init; }

    internal static readonly int[] Intervals = [0, 1, 6, 12, 24];
    internal bool IsDue(DateTimeOffset now, DateTimeOffset? previous) =>
        CheckHours > 0 && Intervals.Contains(CheckHours) &&
        (previous == null || previous > now || now - previous >= TimeSpan.FromHours(CheckHours));
}

internal sealed class UpdateSettings
{
    private static readonly ConditionalWeakTable<IConnection, UpdateSettings> Instances = new();
    public static UpdateSettings For(IServiceProvider services) => services.GetService<UpdateSettings>() ?? Instances.GetValue(
        services.GetRequiredService<IConnection>(), _ => new UpdateSettings(services.GetRequiredService<IFileSystem>()
            .GetKnownPath(NmaPaths.SelectBase(KnownPath.LocalApplicationDataDirectory)).Combine("NMA2/Account").ToString()));

    private readonly string _path;
    private UpdatePreferences _current = new();
    internal UpdatePreferences Current => Volatile.Read(ref _current);
    internal bool ReadFailed { get; private set; }

    internal UpdateSettings(string directory)
    {
        _path = Path.Combine(directory, "Updates.json");
        try
        {
            if (!File.Exists(_path)) return;
            if (new FileInfo(_path).Length > 8192) throw new InvalidDataException();
            var options = JsonSerializer.Deserialize<UpdatePreferences>(File.ReadAllBytes(_path));
            if (options == null || !UpdatePreferences.Intervals.Contains(options.CheckHours))
                throw new InvalidDataException();
            _current = options;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            // Never treat a corrupted opt-out as consent to remove files or contact a service.
            _current = new UpdatePreferences(RemoveOld: false, CheckHours: 0);
            ReadFailed = true;
        }
    }

    internal void Write(UpdatePreferences value)
    {
        if (!UpdatePreferences.Intervals.Contains(value.CheckHours)) throw new ArgumentOutOfRangeException(nameof(value));
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var staging = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(staging, JsonSerializer.SerializeToUtf8Bytes(value));
            File.Move(staging, _path, true);
            Volatile.Write(ref _current, value);
            ReadFailed = false;
        }
        finally { File.Delete(staging); }
    }
}
