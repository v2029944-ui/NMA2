namespace NexusMods.Games.REEngine;

/// <summary>Bounded reads for small store metadata files. Handles stay open through the final identity check.</summary>
internal static class ReLocalReader
{
    public static Task<ReLocalRead> ReadAsync(string absolutePath, int maxBytes, CancellationToken cancellationToken = default) =>
        ReadAsync(absolutePath, maxBytes, null, cancellationToken);

    public static Task<ReLocalRead> ReadAsync(string absolutePath, int maxBytes, ReRootSelection? expectedRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxBytes, 16 * 1024 * 1024);
        return Task.Run(() => Read(absolutePath, maxBytes, expectedRoot, cancellationToken), cancellationToken);
    }

    public static ReDirectoryObservation InspectDirectory(string absolutePath, ReRootSelection? expectedRoot = null)
    {
        try
        {
            using var directory = ReLocalHandle.Open(absolutePath, directory: true, expectedRoot: expectedRoot);
            return new ReDirectoryObservation(ReEvidenceStatus.Observed, new ReRootSelection(directory.Path, directory.Info.Identity));
        }
        catch (IOException e)
        {
            return new ReDirectoryObservation(ReLocalException.Describe(e));
        }
        catch (UnauthorizedAccessException)
        {
            return new ReDirectoryObservation(ReEvidenceStatus.AccessDenied);
        }
    }

    private static ReLocalRead Read(string path, int limit, ReRootSelection? expectedRoot, CancellationToken token)
    {
        try
        {
            using var file = ReLocalHandle.Open(path, expectedRoot: expectedRoot);
            if (file.Info.Length > limit) return new ReLocalRead(ReEvidenceStatus.TooLarge);
            var data = new byte[(int)file.Info.Length];
            var offset = 0;
            while (offset < data.Length)
            {
                token.ThrowIfCancellationRequested();
                var count = RandomAccess.Read(file.Handle, data.AsSpan(offset, Math.Min(65536, data.Length - offset)), offset);
                if (count == 0) return new ReLocalRead(ReEvidenceStatus.Changed);
                offset += count;
            }

            token.ThrowIfCancellationRequested();
            file.Recheck();
            return new ReLocalRead(ReEvidenceStatus.Observed, data, file.Info.Identity, file.Parent);
        }
        catch (IOException e)
        {
            return new ReLocalRead(ReLocalException.Describe(e));
        }
        catch (UnauthorizedAccessException)
        {
            return new ReLocalRead(ReEvidenceStatus.AccessDenied);
        }
    }
}
