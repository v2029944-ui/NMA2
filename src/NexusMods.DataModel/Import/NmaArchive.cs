using NexusMods.Archives.Nx.FileProviders;
using NexusMods.Archives.Nx.Headers;
using NexusMods.Archives.Nx.Headers.Managed;
using NexusMods.Paths;

namespace NexusMods.DataModel.Import;

internal sealed record NmaArchive(string FileName, long Length, long Modified, string? Sha256 = null)
{
    public static NmaArchive Inspect(string path)
    {
        var info = new System.IO.FileInfo(path);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length < 4096)
            throw new InvalidDataException("Missing or invalid NX file");
        return new NmaArchive(path, info.Length, info.LastWriteTimeUtc.Ticks);
    }

    public bool MatchesStamp()
    {
        var current = Inspect(FileName);
        return current.Length == Length && current.Modified == Modified;
    }

    public FileEntry[] Read(IFileSystem fs)
    {
        using var stream = fs.FromUnsanitizedFullPath(FileName).Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> signature = stackalloc byte[4];
        stream.ReadExactly(signature);
        if (!signature.SequenceEqual("NXUS"u8)) throw new InvalidDataException("Invalid NX signature");
        stream.Position = 0;
        return HeaderParser.ParseHeader(new FromStreamProvider(stream)).Entries;
    }
}
