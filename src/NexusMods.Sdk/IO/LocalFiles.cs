using NexusMods.Paths;

namespace NexusMods.Sdk.IO;

/// <summary>Publish a complete file with a same-directory rename. Never truncate a previous good file.</summary>
public static class LocalFiles
{
    public static void Replace(AbsolutePath destination, ReadOnlySpan<byte> data)
    {
        destination.Parent.CreateDirectory();
        var staging = destination.Parent.Combine($".{destination.FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = staging.Open(FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(data);
                if (output is FileStream physical) physical.Flush(flushToDisk: true);
                else output.Flush();
            }
            destination.FileSystem.MoveFile(staging, destination, overwrite: true);
        }
        finally
        {
            if (staging.FileExists) staging.Delete();
        }
    }

    public static byte[] ReadBounded(AbsolutePath path, int maximumBytes)
    {
        using var input = path.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = input.Length;
        if (length < 1 || length > maximumBytes) throw new InvalidDataException();
        var data = new byte[checked((int)length)];
        input.ReadExactly(data);
        return data;
    }

    public static async Task ReplaceAsync(AbsolutePath destination, byte[] data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        destination.Parent.CreateDirectory();
        var staging = destination.Parent.Combine($".{destination.FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            var stream = staging.Open(FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using (stream.ConfigureAwait(false))
            {
                await stream.WriteAsync(data, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            destination.FileSystem.MoveFile(staging, destination, overwrite: true);
        }
        finally
        {
            if (staging.FileExists) staging.Delete();
        }
    }
}
