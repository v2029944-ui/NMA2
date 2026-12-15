using NexusMods.Paths;

namespace NexusMods.Sdk.Games;

public enum GameFolderStatus { Saved, Invalid, AlreadyKnown, InUse, Forgotten }

public readonly record struct GameFolderResult(GameFolderStatus Status, string ExpectedFile = "");

/// <summary>Record a folder without adopting the game or changing any files in it.</summary>
public interface IManualGameFolders
{
    Task<GameFolderResult> RememberAsync(IGameData game, AbsolutePath folder);
    Task<GameFolderResult> ForgetAsync(GameInstallation installation);
}
