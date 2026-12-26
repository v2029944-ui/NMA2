using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NexusMods.Games.REEngine;

/// <summary>Owns the entire chain of directory handles until the read and its checks have completed.</summary>
internal sealed class ReLocalHandle : IDisposable
{
    private readonly List<SafeFileHandle> _chain = [];
    private readonly List<RePhysicalObject> _parents = [];

    private ReLocalHandle() { }

    internal SafeFileHandle Handle => _chain[^1];
    internal ReLocalInfo Info { get; private set; } = null!;
    internal string Path { get; private set; } = string.Empty;
    internal ReRootSelection? Parent { get; private set; }

    internal static ReLocalHandle Open(string absolutePath, bool directory = false, bool metadataOnly = false,
        ReRootSelection? expectedRoot = null)
    {
        var path = ReLocalPath.Normalize(absolutePath, directory);
        var result = new ReLocalHandle();
        try
        {
            result.Walk(path, directory, metadataOnly, expectedRoot);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private void Walk(string path, bool directory, bool metadataOnly, ReRootSelection? expectedRoot)
    {
        if (!OperatingSystem.IsWindows() && !(OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64))
            throw new ReLocalException(ReEvidenceStatus.Unverified);
        var volume = System.IO.Path.GetPathRoot(path)!;
        if (OperatingSystem.IsWindows()) ReWindowsFile.RequireLocal(volume);

        var current = volume;
        var info = OpenPart(current, current, directory: true, metadataOnly: true);
        var parts = path[volume.Length..].Split(System.IO.Path.DirectorySeparatorChar);
        var rootFound = expectedRoot is null;
        for (var i = 0; i < parts.Length; i++)
        {
            _parents.Add(info.Identity);
            var final = i == parts.Length - 1;
            if (final)
            {
                if (!rootFound && !directory) throw new ReLocalException(ReEvidenceStatus.Changed);
                Parent = new ReRootSelection(ResolvedPath(current), info.Identity);
            }

            current = System.IO.Path.Combine(current, parts[i]);
            info = OpenPart(current, parts[i], !final || directory, !final || metadataOnly);
            if (!rootFound && string.Equals(expectedRoot!.Path, current, StringComparison.Ordinal))
            {
                if (expectedRoot.Identity != info.Identity) throw new ReLocalException(ReEvidenceStatus.Changed);
                rootFound = true;
            }
        }

        if (!rootFound) throw new ReLocalException(ReEvidenceStatus.Changed);
        Path = ReLocalPath.Normalize(ResolvedPath(current), directory);
        if (expectedRoot is not null && !string.Equals(Path, expectedRoot.Path, StringComparison.Ordinal) &&
            !Path.StartsWith(expectedRoot.Path + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ReLocalException(ReEvidenceStatus.Changed);
        if (!directory && !string.Equals(System.IO.Path.GetDirectoryName(Path), Parent!.Path, StringComparison.Ordinal))
            throw new ReLocalException(ReEvidenceStatus.Changed);
        Info = info;
    }

    private string ResolvedPath(string path) => OperatingSystem.IsWindows() ? ReWindowsFile.Resolve(Handle) : path;

    private ReLocalInfo OpenPart(string path, string name, bool directory, bool metadataOnly)
    {
        if (OperatingSystem.IsWindows())
        {
            var windows = ReWindowsFile.Open(path, directory, metadataOnly);
            _chain.Add(windows);
            return ReWindowsFile.Inspect(windows, directory);
        }

        var parent = _chain.Count == 0 ? null : Handle;
        var entry = ReLinuxFile.Open(parent, name, directory, metadataOnly: true);
        _chain.Add(entry);
        var info = ReLinuxFile.Inspect(entry, directory);
        if (metadataOnly || directory) return info;

        var readable = ReLinuxFile.Open(parent, name, directory: false, metadataOnly: false);
        _chain.Add(readable);
        if (info != ReLinuxFile.Inspect(readable, directory: false)) throw new ReLocalException(ReEvidenceStatus.Changed);
        return info;
    }

    internal void Recheck()
    {
        var held = OperatingSystem.IsWindows()
            ? ReWindowsFile.Inspect(Handle, directory: false)
            : ReLinuxFile.Inspect(Handle, directory: false);
        if (held != Info) throw new ReLocalException(ReEvidenceStatus.Changed);
        using var current = Open(Path, metadataOnly: true);
        if (current.Info != Info || current.Parent != Parent || !_parents.SequenceEqual(current._parents))
            throw new ReLocalException(ReEvidenceStatus.Changed);
    }

    public void Dispose()
    {
        for (var i = _chain.Count - 1; i >= 0; i--) _chain[i].Dispose();
        _chain.Clear();
    }
}
