using Avalonia.Threading;
using ArchiveSnapshotData = NexusMods.Abstractions.Games.ArchiveInspection;

namespace NexusMods.App.UI.Pages.MyGames;

/// <summary>One hidden, immutable display snapshot. Never looked up by file name or reused for actions.</summary>
internal static class ArchiveSnapshot
{
    private static readonly DispatcherTimer Expiry = CreateTimer();
    private static ArchiveSnapshotData? _recent;

    private static DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _recent = null;
        };

        return timer;
    }

    internal static void Remember(ArchiveSnapshotData report)
    {
        Dispatcher.UIThread.VerifyAccess();
        Expiry.Stop();
        _recent = report;
        Expiry.Start();
    }

    internal static ArchiveSnapshotData? Recall(Guid id)
    {
        Dispatcher.UIThread.VerifyAccess();
        return id != Guid.Empty && _recent?.Id == id ? _recent : null;
    }

    internal static void Forget(Guid id)
    {
        if (Recall(id) is null) return;
        Expiry.Stop();
        _recent = null;
    }
}
