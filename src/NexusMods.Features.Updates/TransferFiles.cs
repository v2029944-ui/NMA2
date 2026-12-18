using NexusMods.App.UI.Workbench;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.HttpDownloader;
using NexusMods.Paths;

namespace NexusMods.Features.Updates;

/// <summary>Partial downloads and their validators always belong to the same queue and file system.</summary>
internal readonly struct TransferFiles(AbsolutePath directory)
{
    private AbsolutePath Part(Guid batch, ulong remote) => directory.Combine($"{batch:N}-{remote}.part");

    public AbsolutePath Prepare(PendingBatch batch, EntityId file)
    {
        if (!batch.Items.Any(x => x.Remote == file.Value)) throw new InvalidOperationException("File outside the confirmed queue");
        directory.CreateDirectory();
        return Part(batch.Id, file.Value);
    }

    public void Remove(PendingBatch batch)
    {
        foreach (var item in batch.Items)
        {
            if (item.Remote is not { } remote) continue;
            var path = Part(batch.Id, remote);
            TryRemove(HttpDownloadJob.CheckpointPath(path));
            TryRemove(path);
        }
    }

    private static void TryRemove(AbsolutePath path)
    {
        try
        {
            if (path.FileExists) path.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The batch has already committed. One locked file must not prevent cleaning up the others.
        }
    }
}
