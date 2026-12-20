using System.Text.Json;
using NexusMods.Paths;
using NexusMods.Sdk.Library;

namespace NexusMods.DataModel.Import;

/// <summary>Resolve paths and validate the small RocksDB marker files before opening the native store.</summary>
internal sealed class NmaSourceLayout(IFileSystem fs, Action<AbsolutePath> validateDirectory)
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public NmaSource Resolve(NmaSource request, DataModelSettings target)
    {
        var root = Folder(request.Folder);
        var db = root;
        string[] folders = [];
        if (!root.Combine("CURRENT").FileExists)
        {
            var configs = root.Combine("Configs");
            var config = configs.Combine("NexusMods.DataModel.DataModelSettings.json");
            if (config.FileExists)
            {
                validateDirectory(configs);
                var settings = JsonSerializer.Deserialize<DataModelSettings>(ReadSmall(config, 1024 * 1024), Options);
                if (settings?.ArchiveLocations == null || string.IsNullOrWhiteSpace(settings.MnemonicDBPath.File))
                    throw new NmaImportException(NmaFailure.InvalidSource);
                db = settings.MnemonicDBPath.ToPath(fs);
                folders = settings.ArchiveLocations.Select(a => a.ToPath(fs).GetFullPath()).ToArray();
            }
            else
            {
                var model = root.Combine("DataModel");
                db = (model.DirectoryExists() ? model : root).Combine("MnemonicDB.rocksdb");
            }
        }
        db = Folder(db.GetFullPath());
        if (request.Archives.Length > 0) folders = request.Archives;
        if (folders.Length == 0) folders = [db.Parent.Combine("Archives").GetFullPath()];
        folders = folders.Select(p => Folder(p).GetFullPath()).Distinct(Paths).ToArray();

        var owned = target.ArchiveLocations.Select(a => a.ToPath(fs).GetFullPath()).Append(target.MnemonicDBPath.ToPath(fs).GetFullPath());
        foreach (var own in owned)
        {
            if (folders.Append(db.GetFullPath()).Any(p => Overlap(own, p)))
                throw new NmaImportException(NmaFailure.SameLocation);
        }
        return new NmaSource(db.GetFullPath(), folders);
    }

    public static Stream OpenGuard(AbsolutePath path)
    {
        var marker = path.Combine("LOCK");
        if (!marker.FileExists) throw new NmaImportException(NmaFailure.InvalidSource);
        Stream? guard = null;
        try
        {
            // Never create a missing LOCK. Windows file sharing blocks writers.
            // On Linux RocksDB takes a POSIX record lock, independent of flock.
            guard = marker.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            if (OperatingSystem.IsLinux() && guard is FileStream physical) physical.Lock(0, 1);
            return guard;
        }
        catch (IOException e)
        {
            guard?.Dispose();
            throw new NmaImportException(NmaFailure.InUse, e);
        }
        catch
        {
            guard?.Dispose();
            throw;
        }
    }

    public static string ReadIdentity(AbsolutePath path)
    {
        var manifest = ReadSmall(path.Combine("CURRENT"), 256).Trim();
        if (!manifest.StartsWith("MANIFEST-", StringComparison.Ordinal) || manifest.Length <= 9 ||
            !manifest[9..].All(char.IsAsciiDigit) || !path.Combine(manifest).FileExists)
            throw new NmaImportException(NmaFailure.InvalidSource);
        var identity = ReadSmall(path.Combine("IDENTITY"), 256).Trim();
        if (!Guid.TryParse(identity, out _)) throw new NmaImportException(NmaFailure.InvalidSource);
        return identity;
    }

    private static string ReadSmall(AbsolutePath path, int limit)
    {
        if (!path.FileExists) throw new NmaImportException(NmaFailure.InvalidSource);
        using var stream = path.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > limit) throw new NmaImportException(NmaFailure.InvalidSource);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static bool Overlap(string first, string second)
    {
        static bool Inside(string parent, string child)
        {
            var relative = Path.GetRelativePath(parent, child);
            return !Path.IsPathRooted(relative) && !string.Equals(relative, "..", StringComparison.Ordinal) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        return Inside(first, second) || Inside(second, first);
    }

    private AbsolutePath Folder(string value)
    {
        value = value.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(value)) throw new NmaImportException(NmaFailure.InvalidSource);
        var folder = fs.FromUnsanitizedFullPath(Path.GetFullPath(value));
        if (!folder.DirectoryExists()) throw new NmaImportException(NmaFailure.InvalidSource);
        validateDirectory(folder);
        return folder;
    }
}
