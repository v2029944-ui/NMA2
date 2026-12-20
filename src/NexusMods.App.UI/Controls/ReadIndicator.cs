using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace NexusMods.App.UI.Controls;

/// <summary>Expose the current operation to automation immediately, but only paint slow reads.</summary>
internal sealed class ReadIndicator
{
    private readonly Control _status;
    private readonly Action<bool>? _onReveal;
    private DispatcherTimer? _timer;
    private bool _waiting;

    public ReadIndicator(Control status, Action<bool>? onReveal = null)
    {
        _status = status;
        _onReveal = onReveal;
        status.AttachedToVisualTree += (_, _) => Schedule();
        status.DetachedFromVisualTree += (_, _) =>
        {
            Stop();
            if (_waiting) Reveal(false);
        };
    }

    public void Update(bool visible, bool defer = true)
    {
        var waiting = visible && defer;
        if (_waiting == waiting && _status.IsVisible == visible) return;
        Stop();
        _waiting = waiting;
        _status.IsVisible = visible;
        Reveal(visible && !waiting);
        Schedule();
    }

    private void Schedule()
    {
        if (!_waiting || _timer is not null || !_status.IsAttachedToVisualTree()) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(190) };
        _timer.Tick += Elapsed;
        _timer.Start();
    }

    private void Elapsed(object? sender, EventArgs args)
    {
        if (!ReferenceEquals(sender, _timer)) return;
        Stop();
        Reveal(true);
    }

    private void Stop()
    {
        if (_timer is null) return;
        _timer.Stop();
        _timer.Tick -= Elapsed;
        _timer = null;
    }

    private void Reveal(bool show)
    {
        _status.Opacity = show ? 1 : 0;
        _onReveal?.Invoke(show);
    }
}
