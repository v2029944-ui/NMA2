using Avalonia.Controls;

namespace NexusMods.App.UI.Pages.ModTools;

/// <summary>A tab creates only its own controls. The workspace keeps the panel across activations.</summary>
public abstract class ToolPanel : UserControl
{
    internal ModToolsView Page { get; private set; } = null!;
    internal bool Ready => Page is not null;
    internal virtual bool CanRelease => true;

    internal void Attach(ModToolsView owner)
    {
        Page = owner;
        OnAttached();
    }

    protected static void StackColumns(Control left, Control right, double width)
    {
        var stacked = width < 830;
        Grid.SetColumnSpan(left, stacked ? 2 : 1);
        Grid.SetColumnSpan(right, stacked ? 2 : 1);
        Grid.SetColumn(right, stacked ? 0 : 1);
        Grid.SetRow(right, stacked ? 1 : 0);
    }

    internal virtual void OnAttached() { }
    internal virtual void Leave() { }
    internal virtual void UpdateState(bool idle) { }
}
