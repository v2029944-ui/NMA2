using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace NexusMods.Features.Updates;

internal static class ReviewWorker
{
    // A redirected Windows pipe uses a synchronous handle. Even an async
    // write can monopolize a pool thread. Keep each pipe independent so that
    // a child that fills stdout before reading stdin cannot block both ends.
    private const TaskCreationOptions PipeOptions =
        TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach;

    internal const int ResponseLimit = 32 * 1024 * 1024;
    internal static readonly TimeSpan Deadline = TimeSpan.FromMinutes(10);

    internal static ProcessStartInfo StartInfo(string executable) => new(executable)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardInputEncoding = new UTF8Encoding(false),
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
        WorkingDirectory = AppContext.BaseDirectory,
    };

    internal static async Task<ReviewReport> RunAsync(Process process, IReadOnlyList<string> files,
        IProgress<int>? progress, TimeSpan timeout, int limit, CancellationToken caller)
    {
        caller.ThrowIfCancellationRequested();
        var request = JsonSerializer.SerializeToUtf8Bytes(new { version = ArchiveReview.Protocol, paths = files }, ArchiveReview.Json);
        var output = await ExchangeAsync(process, request, files.Count, progress, timeout, limit, caller).ConfigureAwait(false);
        return await ParseAsync(output, files.Count, caller).ConfigureAwait(false);
    }

    internal static async Task<ReadOnlyMemory<byte>> ExchangeAsync(Process process, byte[] request, int count,
        IProgress<int>? progress, TimeSpan timeout, int limit, CancellationToken caller)
    {
        caller.ThrowIfCancellationRequested();
        if (request.Length > 1024 * 1024) throw new InvalidDataException("Message exceeds the worker input limit");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(caller);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;
        if (!process.Start()) throw new IOException("Could not start nma2-engine");

        using var stop = token.Register(() => Terminate(process));
        try
        {
            using var job = OperatingSystem.IsWindows() ? ReviewJob.Attach(process) : null;
            return await Task.Factory.StartNew(ExchangePipesAsync, CancellationToken.None, PipeOptions, TaskScheduler.Default)
                .Unwrap().ConfigureAwait(false);
        }
        catch (Exception error) when (token.IsCancellationRequested)
        {
            caller.ThrowIfCancellationRequested();
            if (error is InvalidDataException) throw;
            throw new TimeoutException("Worker exceeded its time limit", error);
        }
        finally
        {
            Terminate(process);
        }

        async Task<ReadOnlyMemory<byte>> ExchangePipesAsync()
        {
            Task? diagnostics = null;
            Task? input = null;
            try
            {
                token.ThrowIfCancellationRequested();
                var stderr = process.StandardError;
                diagnostics = StartPipeAsync(() => ReadProgress(stderr, count, progress, token));
                var stdin = process.StandardInput;
                input = StartPipeAsync(() =>
                {
                    using (stdin) stdin.BaseStream.Write(request);
                });

                // This thread owns stdout. Reject an oversized response and
                // release blocked writers without waiting for a pool continuation.
                var output = ReadResponse(process.StandardOutput.BaseStream, limit, token);
                await input.WaitAsync(token).ConfigureAwait(false);
                await process.WaitForExitAsync(token).ConfigureAwait(false);
                await diagnostics.WaitAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0) throw new InvalidDataException("nma2-engine could not validate the request");
                return output;
            }
            finally
            {
                Terminate(process);
                await process.WaitForExitAsync(CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
                await DrainAfterExitAsync(input, diagnostics).ConfigureAwait(false);
            }
        }

        Task StartPipeAsync(Action work) => Task.Factory.StartNew(() =>
        {
            try { work(); }
            catch
            {
                Terminate(process);
                throw;
            }
        }, token, PipeOptions, TaskScheduler.Default);
    }

    private static async Task DrainAfterExitAsync(Task? input, Task? diagnostics)
    {
        var pipes = Task.WhenAll(input ?? Task.CompletedTask, diagnostics ?? Task.CompletedTask);
        if (pipes.IsCompletedSuccessfully) return;
        // Every pipe was awaited on the success path. A broken pipe during
        // teardown must not replace the original protocol or cancellation error.
        await pipes.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static void Terminate(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { /* Process exited while it was being stopped. */ }
        catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
    }

    internal static Task<ReadOnlyMemory<byte>> ReadAsync(Stream source, int limit, CancellationToken token) =>
        Task.Factory.StartNew(() => ReadResponse(source, limit, token), token, PipeOptions, TaskScheduler.Default);

    private static ReadOnlyMemory<byte> ReadResponse(Stream source, int limit, CancellationToken token)
    {
        var buffer = new ArrayBufferWriter<byte>(Math.Min(limit, 16384));
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (buffer.WrittenCount == limit)
            {
                if (source.ReadByte() != -1)
                    throw new InvalidDataException("nma2-engine response exceeds the limit");
                return buffer.WrittenMemory;
            }
            var span = buffer.GetSpan();
            var length = Math.Min(span.Length, limit - buffer.WrittenCount);
            var bytes = source.Read(span[..length]);
            if (bytes == 0) return buffer.WrittenMemory;
            buffer.Advance(bytes);
        }
    }

    internal static Task<ReviewReport> ParseAsync(ReadOnlyMemory<byte> data, int count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ReviewReport? report;
        try
        {
            report = JsonSerializer.Deserialize<ReviewReport>(data.Span, ArchiveReview.Json);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Invalid nma2-engine response", error);
        }
        if (report != null && report.Version != ArchiveReview.Protocol) throw new ReviewProtocolException();
        if (report == null || report.Packages.Count != count || report.Findings.Count > 4000 ||
            report.Totals is { Errors: < 0 } or { Conflicts: < 0 } or { Dependencies: < 0 } or { Duplicates: < 0 } ||
            report.Packages.Any(package => package == null || package.Files < 0 || package.Bytes < 0 ||
                package.Mods.Any(mod => mod == null)) ||
            report.Findings.Any(item => item == null || item.Sources.Count == 0 ||
                item.Sources.Any(i => i < 0 || i >= count)))
            throw new InvalidDataException("Invalid nma2-engine response");
        token.ThrowIfCancellationRequested();
        return Task.FromResult(report);
    }

    private static void ReadProgress(StreamReader reader, int count, IProgress<int>? progress, CancellationToken token)
    {
        // A malformed stderr line must not cause ReadLine to allocate without bound.
        var buffer = new char[256];
        var line = new StringBuilder(32);
        var previous = -1;
        while (!token.IsCancellationRequested && reader.Read(buffer.AsSpan()) is var length && length != 0)
        {
            for (var offset = 0; offset < length; offset++)
            {
                var c = buffer[offset];
                if (c == '\r') continue;
                if (c != '\n')
                {
                    if (line.Length <= 32) line.Append(c);
                    continue;
                }
                var value = line.ToString();
                line.Clear();
                if (value.StartsWith("progress ", StringComparison.Ordinal) &&
                    int.TryParse(value.AsSpan(9), System.Globalization.CultureInfo.InvariantCulture, out var index) && index > previous && index <= count)
                {
                    progress?.Report(index);
                    previous = index;
                }
            }
        }
    }
}
