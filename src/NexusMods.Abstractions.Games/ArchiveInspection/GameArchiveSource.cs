namespace NexusMods.Abstractions.Games;

/// <summary>Inspect one explicitly selected local file. A new open never reuses a previous result by name.</summary>
public abstract class GameArchiveSource
{
    private readonly SharedInspection<(string Path, long Revision), ArchiveInspection> _reads;

    protected GameArchiveSource()
    {
        _reads = new SharedInspection<(string Path, long Revision), ArchiveInspection>(
            (key, token) => InspectAsync(key.Path, token));
    }

    public Task<ArchiveInspection> ReadAsync(string localPath, long installationRevision, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(localPath);
        return _reads.JoinAsync((localPath, installationRevision), cancellationToken);
    }

    protected abstract Task<ArchiveInspection> InspectAsync(string path, CancellationToken cancellationToken);
}
