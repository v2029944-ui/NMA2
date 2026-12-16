using NexusMods.Paths;

namespace NexusMods.Abstractions.Library.Installers;

/// <summary>Exposes the non-archive formats accepted by the library's file picker.</summary>
public interface IStandaloneFileInstaller : ILibraryFileInstaller
{
    IReadOnlyList<Extension> Extensions { get; }
}
