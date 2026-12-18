using NexusMods.Abstractions.FileExtractor;
using NexusMods.Sdk.Settings;
using NexusMods.Paths;
using NexusMods.Sdk.FileExtractor;

namespace NexusMods.FileExtractor;

/// <summary>
/// Variation of <see cref="TemporaryFileManager"/> with support for injecting settings via DI.
/// </summary>
internal class TemporaryFileManagerEx : TemporaryFileManager
{
    public TemporaryFileManagerEx(IFileSystem fileSystem, ISettingsManager settingsManager)
        : base(
            fileSystem,
            // The manager deletes its entire base directory on disposal. Separate parallel
            // applications and temporary import sessions, even with the same settings.
            basePath: settingsManager.Get<FileExtractorSettings>().TempFolderLocation.ToPath(fileSystem)
                .Combine($"session-{Guid.NewGuid():N}"),
            deleteOnDispose: true
        )
    { }
}
