using System.Reactive.Subjects;
using NexusMods.Abstractions.Logging;
using NLog;
using NLog.Targets;

namespace NexusMods.App;

public class ObservableLoggingTarget : Target, IObservableExceptionSource
{
    public IObservable<LogMessage> Exceptions => _exceptions;

    private readonly Subject<LogMessage> _exceptions = new();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _exceptions.Dispose();
        base.Dispose(disposing);
    }

    protected override void Write(LogEventInfo logEvent)
    {
        if (logEvent.Level == LogLevel.Error || logEvent.Level == LogLevel.Fatal)
            _exceptions.OnNext(new LogMessage(logEvent.Exception, LogPrivacy.Redact(logEvent.FormattedMessage)));
    }
}
