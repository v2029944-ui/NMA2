using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using DynamicData.Kernel;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.HttpDownloads;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using Polly;
using Polly.Retry;
using System.ComponentModel;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;

namespace NexusMods.Networking.HttpDownloader;

/// <summary>
/// Download job.
/// </summary>
[PublicAPI]
public record HttpDownloadJob : IJobDefinitionWithStart<HttpDownloadJob, AbsolutePath>, IHttpDownloadJob
{
    private static readonly ResiliencePipeline<AbsolutePath> ResiliencePipeline = BuildResiliencePipeline();

    /// <summary>Digest of the resumable prefix, stored beside the partial download.</summary>
    public static AbsolutePath CheckpointPath(AbsolutePath destination) => destination.AppendExtension(new Extension(".resume"));

    /// <summary>
    /// Client.
    /// </summary>
    public required HttpClient Client { get; init; }

    /// <summary>
    /// Logger.
    /// </summary>
    public required ILogger Logger { get; init; }

    /// <summary>
    /// The uri of the download page.
    /// </summary>
    public required Uri Uri { get; init; }

    /// <summary>
    /// The uri of the download page.
    /// </summary>
    public required Uri DownloadPageUri { get; init; }

    /// <summary>
    /// The destination of the download.
    /// </summary>
    public required AbsolutePath Destination { get; init; }
    public bool ResumeFromDisk { get; init; }
    public long? ExpectedBytes { get; init; }
    public Md5Value? SourceMd5 { get; init; }
    public Func<bool>? AccountIsCurrent { get; init; }
    private DownloadBudget? _budget;
    private DownloadBudget Budget => _budget ??= new DownloadBudget(AccountIsCurrent, TimeProvider.System);
    public void CheckAccount() => Budget.CheckAccount();
    private bool _checkedDisk;

    /// <summary>
    /// Only exists for extension by derived classes.
    /// </summary>
    public virtual ValueTask AddMetadata(ITransaction transaction, LibraryFile.New libraryFile)
    {
        return ValueTask.CompletedTask;
    }

    private readonly HttpDownloadState _state = new();

    // UI progress is sampled by a timer. Only the writer owns the retry position.
    private long _resumeOffset;

    public bool SupportsPausing => true;
    /// <summary>
    /// Implementation for external job state data access
    /// </summary>
    public IPublicJobStateData? GetJobStateData() => _state;

    /// <summary>
    /// Constructor for the job
    /// </summary>
    public static IJobTask<HttpDownloadJob, AbsolutePath> Create(
        IServiceProvider provider,
        Uri uri,
        Uri downloadPage,
        AbsolutePath destination,
        bool resumeFromDisk = false, long? expectedBytes = null, Func<bool>? accountIsCurrent = null)
    {
        var monitor = provider.GetRequiredService<IJobMonitor>();
        var job = new HttpDownloadJob
        {
            Uri = uri,
            DownloadPageUri = downloadPage,
            Destination = destination,
            ResumeFromDisk = resumeFromDisk,
            ExpectedBytes = expectedBytes,
            AccountIsCurrent = accountIsCurrent,
            Logger = provider.GetRequiredService<ILogger<HttpDownloadJob>>(),
            Client = provider.GetRequiredService<HttpClient>(),
        };

        return monitor.Begin<HttpDownloadJob, AbsolutePath>(job);
    }

    /// <inheritdoc/>
    public async ValueTask<AbsolutePath> StartAsync(IJobContext<HttpDownloadJob> context)
    {
        _budget = new DownloadBudget(AccountIsCurrent, TimeProvider.System);
        var result = await ResiliencePipeline.ExecuteAsync(
            callback: static (tuple, _) =>
            {
                var (self, context) = tuple;
                return self.StartAsyncImpl(context);
            },
            state: (this, context),
            cancellationToken: context.CancellationToken
        );

        return result;
    }

    internal async ValueTask<AbsolutePath> StartAsyncImpl(IJobContext<HttpDownloadJob> context)
    {
        await context.YieldAsync();
        await FetchMetadata(context);
        await context.YieldAsync();
        Budget.CheckAccount();
        var file = await OpenDestinationAsync(context.CancellationToken).ConfigureAwait(false);
        await using var closeDestination = file.ConfigureAwait(false);
        if (ResumeFromDisk && !_checkedDisk)
        {
            _resumeOffset = await DownloadCheckpoint.Resume(Destination, file, _state, context.CancellationToken);
            _checkedDisk = true;
        }
        if (SourceMd5.HasValue || !_state.AcceptRanges.Value || file.Length != _resumeOffset ||
            (_state.ContentLength.HasValue && (ulong)_resumeOffset >= _state.ContentLength.Value.Value))
            _resumeOffset = 0;

        // A metadata response does not authorize truncation. Validate GET first.
        _state.TotalBytesDownloaded = Size.FromLong(_resumeOffset);

        using var request = PrepareRequest();
        Budget.Begin(request);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.CancellationToken);
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength;
        var expected = _state.ContentLength.HasValue ? (long?)_state.ContentLength.Value.Value : null;

        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = response.Content.Headers.ContentRange;
            expected ??= range?.Length;
            if (request.Headers.Range is null || range?.From != _resumeOffset ||
                !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                expected is null || range.To != expected - 1 ||
                (range.Length.HasValue && range.Length != expected) ||
                (length.HasValue && length != expected - _resumeOffset) ||
                (_state.ETag.HasValue && response.Headers.ETag is { } etag && !etag.Equals(_state.ETag.Value)))
            {
                _resumeOffset = 0;
                _state.TotalBytesDownloaded = Size.Zero;
                throw new HttpIOException(HttpRequestError.InvalidResponse, "Unexpected download range");
            }
        }
        else if (response.StatusCode == HttpStatusCode.OK)
        {
            // A server may ignore Range or return an updated object after If-Range.
            var wasResuming = _resumeOffset > 0;
            _resumeOffset = 0;
            _state.TotalBytesDownloaded = Size.Zero;
            if (wasResuming)
            {
                _state.ETag = response.Headers.ETag;
                _state.LastModified = response.Content.Headers.LastModified;
                expected = length;
            }
            else if (_state.ETag.HasValue && response.Headers.ETag is { } actual && !actual.Equals(_state.ETag.Value))
            {
                // A server that ignored If-Match must not label new bytes with the previous validator.
                throw new HttpIOException(HttpRequestError.InvalidResponse, "Download changed after metadata lookup");
            }
            if (length.HasValue && expected.HasValue && length != expected)
                throw new HttpIOException(HttpRequestError.InvalidResponse, "Inconsistent download size");
            expected ??= length;
        }
        else
        {
            throw new HttpIOException(HttpRequestError.InvalidResponse, "Unexpected download status");
        }

        if (ExpectedBytes.HasValue && expected.HasValue && ExpectedBytes.Value != expected.Value)
            throw new InvalidDataException("Download length does not match the source metadata.");
        expected ??= ExpectedBytes;
        Budget.CheckAccount();
        _state.ContentLength = expected.HasValue ? Size.FromLong(expected.Value) : Optional<Size>.None;
        if (SourceMd5 is null && (file.Length == 0 || _resumeOffset > 0))
        {
            // Only append to a known prefix. An empty destination can retain a
            // partial download so a retry can resume it.
            file.Position = _resumeOffset;
            file.SetLength(_resumeOffset);
            await ReceiveAsync(context, response, file, expected, checkpoint: ResumeFromDisk).ConfigureAwait(false);
        }
        else
        {
            await ReplaceAsync(context, response, file, expected).ConfigureAwait(false);
        }

        var size = _resumeOffset > 0 ? Size.FromLong(_resumeOffset) : Size.One;
        context.SetPercent(size, size);
        return Destination;
    }

    private async Task<Stream> OpenDestinationAsync(CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return Destination.Open(FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            }
            catch (IOException ex) when (SharingViolation(ex, attempt))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(125 << attempt), token).ConfigureAwait(false);
            }
        }
    }

    private static bool SharingViolation(IOException error, int attempt) =>
        OperatingSystem.IsWindows() && attempt < 3 && (error.HResult & 0xffff) is 32 or 33;

    private async Task PublishAsync(AbsolutePath staging, byte[] before, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                // A lock may outlive the transfer. Retry only the local operation,
                // checking that nobody changed the target during the wait.
                using (var current = Destination.Open(FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var after = await SHA256.HashDataAsync(current, token).ConfigureAwait(false);
                    if (!before.AsSpan().SequenceEqual(after))
                        throw new IOException("The download destination changed during the transfer.");
                }
                token.ThrowIfCancellationRequested();
                Budget.CheckAccount();
                Destination.FileSystem.MoveFile(staging, Destination, overwrite: true);
                return;
            }
            catch (IOException ex) when (SharingViolation(ex, attempt))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(125 << attempt), token).ConfigureAwait(false);
            }
        }
    }

    private async Task ReplaceAsync(IJobContext<HttpDownloadJob> context, HttpResponseMessage response, Stream original, long? expected)
    {
        var token = context.CancellationToken;
        original.Position = 0;
        var before = await SHA256.HashDataAsync(original, token).ConfigureAwait(false);
        var staging = Destination.Parent.Combine($".nma2-{Guid.NewGuid():N}.part");
        var replacement = staging.Open(FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            await using (replacement.ConfigureAwait(false))
            {
                await ReceiveAsync(context, response, replacement, expected, checkpoint: false).ConfigureAwait(false);
            }
            await original.DisposeAsync().ConfigureAwait(false);
            await PublishAsync(staging, before, token).ConfigureAwait(false);
        }
        catch
        {
            // The retry position describes the discarded staging file, never the original.
            _resumeOffset = 0;
            _state.TotalBytesDownloaded = Size.Zero;
            _checkedDisk = false;
            if (staging.FileExists) staging.Delete();
            throw;
        }
    }

    private async Task ReceiveAsync(IJobContext<HttpDownloadJob> context, HttpResponseMessage response, Stream file,
        long? expected, bool checkpoint)
    {
        var output = new StreamProgressWrapper<IJobContext<HttpDownloadJob>>(file, context, (state, progress) =>
        {
            var (written, speed) = progress;
            _state.TotalBytesDownloaded = written;
            if (expected is > 0) state.SetPercent(written, Size.FromLong(expected.Value));
            state.SetRateOfProgress(speed);
        });

        try
        {
            await response.Content.CopyToAsync(output, context.CancellationToken);
            if (expected.HasValue && output.Position != expected.Value)
            {
                if (output.Position > expected.Value)
                {
                    output.Position = _resumeOffset;
                    output.SetLength(_resumeOffset);
                }
                throw new HttpIOException(HttpRequestError.ResponseEnded, "Incomplete download");
            }
            await file.FlushAsync(context.CancellationToken).ConfigureAwait(false);
            if (SourceMd5 is { } digest)
            {
                // Compare provider metadata for compatibility before publishing.
                // This is not an authenticity check.
                file.Position = 0;
                var actual = await Md5Hasher.HashAsync(file, cancellationToken: context.CancellationToken).ConfigureAwait(false);
                if (actual != digest) throw new InvalidDataException("Download checksum does not match the source metadata.");
            }
            Budget.CheckAccount();
        }
        catch
        {
            if (checkpoint && file.Length == output.Position)
                await DownloadCheckpoint.Save(Destination, file, _state);
            throw;
        }
        finally
        {
            _resumeOffset = output.Position;
            // Wait for any pending progress notification before publishing the exact final position.
            await output.DisposeAsync();
            _state.TotalBytesDownloaded = Size.FromLong(_resumeOffset);
        }
    }

    private HttpRequestMessage PrepareRequest()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Uri);
        if (_resumeOffset == 0)
        {
            if (_state.ETag.HasValue && !_state.ETag.Value.IsWeak) request.Headers.IfMatch.Add(_state.ETag.Value);
            return request;
        }

        if (_state.ETag.HasValue && !_state.ETag.Value.IsWeak)
            request.Headers.IfRange = new RangeConditionHeaderValue(_state.ETag.Value);
        else if (_state.LastModified is { } lastModified)
            request.Headers.IfRange = new RangeConditionHeaderValue(lastModified);

        // The last byte position is inclusive.
        var end = _state.ContentLength.HasValue ? (long?)_state.ContentLength.Value.Value - 1 : null;
        request.Headers.Range = new RangeHeaderValue(_resumeOffset, end);
        return request;
    }

    private async ValueTask FetchMetadata(IJobContext context)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, Uri);
        Budget.Begin(request);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.CancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
        {
            _state.AcceptRanges = false;
            _state.ETag = Optional<EntityTagHeaderValue>.None;
            _state.LastModified = null;
            _state.ContentLength = Optional<Size>.None;
            return;
        }
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength;
        var tag = response.Headers.ETag;
        var modified = response.Content.Headers.LastModified;
        if (_resumeOffset != 0)
        {
            var sameEntity = _state.ETag.HasValue && !_state.ETag.Value.IsWeak
                ? _state.ETag.Value.Equals(tag)
                : _state.LastModified.HasValue && _state.LastModified == modified;
            if (!sameEntity || (length.HasValue && _state.ContentLength.HasValue && (ulong)length.Value != _state.ContentLength.Value.Value))
                _resumeOffset = 0;
        }
        _state.AcceptRanges = response.Headers.AcceptRanges.Contains("bytes");
        _state.ETag = tag;
        _state.LastModified = modified;
        _state.ContentLength = length.HasValue ? Size.FromLong(length.Value) : Optional<Size>.None;
    }

    private static ResiliencePipeline<AbsolutePath> BuildResiliencePipeline()
    {
        var pipeline = new ResiliencePipelineBuilder<AbsolutePath>()
            .AddRetry(new RetryStrategyOptions<AbsolutePath>
            {
                ShouldHandle = args => ValueTask.FromResult(args.Outcome.Exception is
                    HttpIOException or SocketException or HttpRequestException { StatusCode: null }),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromSeconds(3),
            })
            .Build();

        return pipeline;
    }
}

/// <summary>
/// Public interface for external access to download information
/// </summary>
[PublicAPI]
public interface IHttpDownloadState : IPublicJobStateData, INotifyPropertyChanged
{
    /// <summary>
    /// Content length from HTTP headers
    /// </summary>
    Optional<Size> ContentLength { get; }

    /// <summary>
    /// Total bytes downloaded so far
    /// </summary>
    Size TotalBytesDownloaded { get; }
}

/// <summary>
/// Internal mutable state that persists across pause/resume cycles
/// </summary>
internal sealed class HttpDownloadState : ReactiveObject, IHttpDownloadState
{
    [Reactive] public Optional<Size> ContentLength { get; set; }
    [Reactive] public Size TotalBytesDownloaded { get; set; }
    public Optional<EntityTagHeaderValue> ETag { get; set; }
    public DateTimeOffset? LastModified { get; set; }
    public Optional<bool> AcceptRanges { get; set; }
}
