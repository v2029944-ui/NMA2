using Microsoft.Extensions.Logging;

namespace NexusMods.App;

internal static partial class ApplicationLog
{
    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled UI failure")]
    internal static partial void LogDispatcherFailure(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Failed to show the crash report window")]
    internal static partial void LogDialogFailure(ILogger logger, Exception error);
}
