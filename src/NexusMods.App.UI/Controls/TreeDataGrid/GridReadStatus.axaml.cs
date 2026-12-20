using Avalonia.Controls;

namespace NexusMods.App.UI.Controls;

public partial class GridReadStatus : UserControl
{
    public GridReadStatus() => InitializeComponent();

    internal void Update((bool Ready, bool Failed) state, Control table, params ReadOnlySpan<Control> counts)
    {
        table.IsVisible = state.Ready;
        foreach (var count in counts) count.IsVisible = state.Ready;
        Progress.IsVisible = !state.Ready && !state.Failed;
        Failure.IsVisible = state.Failed;
        IsVisible = !state.Ready;
    }
}
