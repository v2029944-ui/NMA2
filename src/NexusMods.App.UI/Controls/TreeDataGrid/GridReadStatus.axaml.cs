using Avalonia.Controls;

namespace NexusMods.App.UI.Controls;

public partial class GridReadStatus : UserControl
{
    private readonly ReadIndicator _progress;

    public GridReadStatus()
    {
        InitializeComponent();
        _progress = new ReadIndicator(Progress);
    }

    internal void Update((bool Ready, bool Failed) state, Control table, params ReadOnlySpan<Control> counts)
    {
        table.IsVisible = state.Ready;
        foreach (var count in counts) count.IsVisible = state.Ready;
        _progress.Update(!state.Ready && !state.Failed);
        Failure.IsVisible = state.Failed;
        IsVisible = !state.Ready;
    }
}
