using Avalonia.Controls;

namespace NexusMods.App.UI.Controls.Spinner;

public partial class Spinner : UserControl
{
    public Spinner()
    {
        InitializeComponent();
        // A cached navigation view can leave the visual tree without losing its logical parent.
        AttachedToVisualTree += (_, _) => PseudoClasses.Set(":animating", true);
        DetachedFromVisualTree += (_, _) => PseudoClasses.Set(":animating", false);
    }
}

