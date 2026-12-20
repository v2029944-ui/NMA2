namespace NexusMods.Features.Updates;

/// <summary>Keep incomplete downloads separate. Publish only the three verified regular files.</summary>
internal sealed class ReleaseStaging
{
    private const string Sums = "SHA256SUMS";
    private const string Signature = "SHA256SUMS.minisig";
    private const string Download = "payload.part";
    private readonly ReleaseBundle _offer;
    private readonly string _directory;
    private readonly string _destination;

    private ReleaseStaging(ReleaseBundle offer, string destination)
    {
        _offer = offer;
        _destination = destination;
        _directory = Path.Combine(Path.GetDirectoryName(destination)!, $".nma2-{Guid.NewGuid():N}.incomplete");
        Directory.CreateDirectory(_directory);
        RequireContents();
    }

    internal string Partial => Path.Combine(_directory, Download);

    internal static ReleaseStaging Create(ReleaseBundle offer, string folder) => new(offer, CheckDestination(offer, folder));

    internal static string CheckDestination(ReleaseBundle offer, string folder)
    {
        if (!ReleaseBundle.IsDistribution(offer.Name, offer.Version) || offer.Length <= 0)
            throw new InvalidDataException("Invalid distribution.");
        if (!LocalDownloadPath.IsDirectory(folder)) throw new IOException("Missing or redirected download folder.");
        var destination = Path.Combine(Path.GetFullPath(folder), $"NMA2-{offer.Version.ToString(3)}");
        RequireAbsent(destination);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var drive = DriveInfo.GetDrives().OrderByDescending(item => item.Name.Length).FirstOrDefault(item =>
            destination.StartsWith(Path.EndsInDirectorySeparator(item.Name) ? item.Name : item.Name + Path.DirectorySeparatorChar, comparison));
        if (drive == null || drive.DriveType == DriveType.Network || drive.AvailableFreeSpace < (long)offer.Length + 1024 * 1024)
            throw new IOException("Insufficient local space for the release.");
        return destination;
    }

    // expected, manifest and proof are the in-memory result of the publisher check.
    internal async Task<string> PublishAsync(byte[] manifest, byte[] proof, byte[] expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireContents(Download);
        RequireAbsent(_destination);
        await WriteAsync(Sums, manifest, token).ConfigureAwait(false);
        RequireContents(Download, Sums);
        await WriteAsync(Signature, proof, token).ConfigureAwait(false);
        RequireContents(Download, Sums, Signature);
        token.ThrowIfCancellationRequested();
        var archive = Path.Combine(_directory, _offer.Name);
        File.Move(Partial, archive);
        RequireContents(_offer.Name, Sums, Signature);

        // Reopen by the final leaf name. The original verified stream may no longer
        // refer to what is on disk when the download or the metadata writes finish.
        var payload = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (payload.ConfigureAwait(false))
        {
            if (payload.Length != _offer.Length) throw new IOException("Changed release length.");
            await ReleaseBundle.CheckBytesAsync(payload, expected, token).ConfigureAwait(false);
        }

        RequireContents(_offer.Name, Sums, Signature);
        RequireBytes(Sums, manifest);
        RequireBytes(Signature, proof);
        RequireAbsent(_destination);
        token.ThrowIfCancellationRequested();
        Directory.Move(_directory, _destination);
        return _destination;
    }

    private async Task WriteAsync(string name, byte[] bytes, CancellationToken token)
    {
        using var output = new FileStream(Path.Combine(_directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await output.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    private void RequireBytes(string name, byte[] bytes)
    {
        using var input = new FileStream(Path.Combine(_directory, name), FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length != bytes.Length) throw new IOException("Changed release metadata length.");
        var content = new byte[bytes.Length];
        input.ReadExactly(content);
        if (!content.AsSpan().SequenceEqual(bytes)) throw new IOException("Changed release metadata.");
    }

    private void RequireContents(params string[] names)
    {
        if (!LocalDownloadPath.IsDirectory(_directory)) throw new IOException("Redirected staging directory.");
        var missing = new HashSet<string>(names, StringComparer.Ordinal);
        foreach (var entry in new DirectoryInfo(_directory).EnumerateFileSystemInfos())
        {
            if (!missing.Remove(entry.Name) || entry is not FileInfo ||
                entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.LinkTarget != null)
                throw new IOException("Unexpected entry in staging directory.");
        }

        if (missing.Count != 0) throw new IOException("Missing staged release file.");
    }

    private static void RequireAbsent(string destination)
    {
        if (Directory.Exists(destination) || File.Exists(destination) || new FileInfo(destination).LinkTarget != null)
            throw new IOException("Release folder already exists.");
    }
}
