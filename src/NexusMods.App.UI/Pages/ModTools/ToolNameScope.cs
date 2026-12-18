using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;

namespace NexusMods.App.UI.Pages.ModTools;

internal static class ToolNameScope
{
    // Expose the static names of the active panel alongside the common header and dialogs.
    // Names inside item templates and flyouts belong to their individual name scopes.
    internal static void Attach(ModToolsView page, ToolPanel panel)
    {
        var shell = NameScope.GetNameScope(page)!;
        var content = NameScope.GetNameScope(panel)!;
        var combined = new NameScope();
        foreach (var element in page.GetLogicalDescendants().OfType<StyledElement>())
        {
            if (element.Name is not { Length: > 0 } name) continue;
            if (ReferenceEquals(content.Find(name), element) || ReferenceEquals(shell.Find(name), element))
                combined.Register(name, element);
        }
        combined.Complete();
        NameScope.SetNameScope(page, combined);
    }
}
