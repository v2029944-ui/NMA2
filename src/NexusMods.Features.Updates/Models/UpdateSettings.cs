using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Paths;
using NexusMods.Sdk.IO;

namespace NexusMods.Features.Updates;

internal sealed class UpdateSettings
{
    public static UpdateSettings For(IServiceProvider services) => services.GetRequiredService<UpdateSettings>();

    private readonly AbsolutePath _path;
    private UpdatePreferences _current = new();
    internal UpdatePreferences Current => Volatile.Read(ref _current);
    internal bool ReadFailed { get; private set; }

    internal UpdateSettings(string directory) : this(FileSystem.Shared.FromUnsanitizedFullPath(directory)) { }

    internal UpdateSettings(AbsolutePath directory)
    {
        _path = directory.Combine("Updates.json");
        try
        {
            if (!_path.FileExists) return;
            using var stream = _path.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 8192) throw new InvalidDataException();
            var options = JsonSerializer.Deserialize<UpdatePreferences>(stream);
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
        LocalFiles.Replace(_path, JsonSerializer.SerializeToUtf8Bytes(value));
        Volatile.Write(ref _current, value);
        ReadFailed = false;
    }
}
