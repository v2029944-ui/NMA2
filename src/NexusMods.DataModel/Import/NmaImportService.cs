using Microsoft.Extensions.DependencyInjection;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Library;

namespace NexusMods.DataModel.Import;

internal sealed class NmaImportService(IServiceProvider services, IConnection connection, NxFileStore store)
    : INmaImportService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    // This is a suggestion. Do not touch another app's data when NMA2 starts.
    public string DefaultFolder => Path.Combine(services.GetRequiredService<IFileSystem>().GetKnownPath(
        OperatingSystem.IsLinux() ? KnownPath.XDG_DATA_HOME : KnownPath.LocalApplicationDataDirectory).GetFullPath(),
        OperatingSystem.IsMacOS() ? "NexusMods_App" : "NexusMods.App");

    public Task<NmaPreview> PreviewAsync(NmaSource source, IProgress<NmaProgress>? progress, CancellationToken token) =>
        Run(source, progress, token, scan => Task.FromResult(scan.Preview));

    public Task<NmaResult> ConnectAsync(NmaPreview preview, NmaSelection selection, IProgress<NmaProgress>? progress,
        CancellationToken token) => Run(preview.Source, progress, token, async scan =>
    {
        // No data from caller-supplied preview rows is used to construct the transaction.
        if (preview.Snapshot != scan.Preview.Snapshot) throw new NmaImportException(NmaFailure.Changed);
        var review = scan.Preview.Review(selection);
        if (review.Mods.Length == 0 && review.Profiles.Length == 0)
            throw new NmaImportException(NmaFailure.InvalidSelection);
        return await scan.ConnectAsync(review);
    });

    private Task<T> Run<T>(NmaSource source, IProgress<NmaProgress>? progress, CancellationToken token,
        Func<NmaScan, Task<T>> action) => Task.Run(async () =>
    {
        if (!await _gate.WaitAsync(0, token)) throw new NmaImportException(NmaFailure.Busy);
        try
        {
            progress?.Report(new NmaProgress(NmaStage.Database));
            using var input = new NmaSourceDatabase(services, source);
            var scan = new NmaScan(services, input, connection, store, progress, token);
            token.ThrowIfCancellationRequested();
            return await action(scan);
        }
        finally { _gate.Release(); }
    }, token);
}
