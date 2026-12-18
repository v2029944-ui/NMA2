using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace NexusMods.App.UI.Controls.ProgressRing;

public partial class ProgressRing : UserControl
{
    public ProgressRing()
    {
        InitializeComponent();
        // A cached navigation view can leave the visual tree without losing its logical parent.
        AttachedToVisualTree += (_, _) => PseudoClasses.Set(":animating", true);
        DetachedFromVisualTree += (_, _) => PseudoClasses.Set(":animating", false);
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}

