using NexusMods.Abstractions.Logging;
using NLog;
using NLog.Config;
using NLog.Targets;

namespace NexusMods.UI.Tests;

internal sealed class ArchiveCheckTestLog : IDisposable
{
    private readonly LogFactory _factory = new();
    private readonly MemoryTarget _memory = new("archive-test")
    {
        Layout = LogPrivacy.LayoutFor("00:07:08.123 [${level:uppercase=true}] (${logger}) ${message:withexception=true}"),
    };

    internal ArchiveCheckTestLog()
    {
        var config = new LoggingConfiguration(_factory);
        config.AddRuleForAllLevels(_memory);
        _factory.Configuration = config;
        Diagnostics = new ArchiveCheckDiagnostics(_factory.GetLogger(ArchiveCheckDiagnostics.LoggerName));
        Warnings = _factory.GetLogger("NexusMods.App.UI.Windows.SupportActions");
    }

    internal ArchiveCheckDiagnostics Diagnostics { get; }
    internal Logger Warnings { get; }
    internal string[] Lines => _memory.Logs.ToArray();

    public void Dispose() => _factory.Dispose();
}
