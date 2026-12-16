using Avalonia;
using Avalonia.Controls.Primitives;
using System.Reactive.Disposables;
using Avalonia.Controls;
using Avalonia.ReactiveUI;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Serialization.Attributes;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Sdk.Icons;
using ReactiveUI;

namespace NexusMods.App.UI.Pages.ModTools;

public enum ModTool { Scan, Versions, Points, Account, About, Import }

[JsonName("NexusMods.App.UI.Pages.ModToolContext")]
public sealed record ModToolContext : IPageFactoryContext
{
    public required ModTool Tool { get; init; }
    public LoadoutId? Profile { get; init; }

    internal (string Title, IconValue Icon) Presentation() => Tool switch
    {
        ModTool.Scan => (UiText.ArchiveCheck, IconValues.ShieldHalfFull),
        ModTool.Versions => (UiText.VTitle, IconValues.Update),
        ModTool.Points => (UiText.Checkpoints, IconValues.History),
        ModTool.Account => (UiText.AccountTitle, IconValues.AccountCog),
        ModTool.About => (UiText.About, IconValues.Info),
        ModTool.Import => (UiText.NmaImportTitle, IconValues.FolderUploadOutline),
        _ => throw new ArgumentOutOfRangeException(nameof(Tool)),
    };

    internal PageData Page() => new() { FactoryId = ModToolPageFactory.StaticId, Context = this };

    internal ILeftMenuItemViewModel Menu(IWorkspaceController controller, WorkspaceId workspace)
    {
        var (title, icon) = Presentation();
        return new LeftMenuItemViewModel(controller, workspace, Page())
        {
            Text = new StringComponent(title),
            Icon = icon,
        };
    }
}

public sealed class ModToolPageFactory(IServiceProvider services)
    : APageFactory<IModToolPageViewModel, ModToolContext>(services)
{
    public static readonly PageFactoryId StaticId = PageFactoryId.From(Guid.Parse("faa92ce9-7e68-414a-b9a9-f593d8ebc577"));
    public override PageFactoryId Id => StaticId;

    public override IModToolPageViewModel CreateViewModel(ModToolContext context) =>
        new ModToolPageViewModel(WindowManager, context);
}

public interface IModToolPageViewModel : IPageViewModelInterface
{
    ModToolContext Context { get; }
}

internal sealed class ModToolPageViewModel : APageViewModel<IModToolPageViewModel>, IModToolPageViewModel
{
    public ModToolContext Context { get; }
    internal ModToolsView? Content { get; set; }
    internal Action<ModToolsView>? Pending { get; set; }

    public ModToolPageViewModel(IWindowManager windows, ModToolContext context) : base(windows)
    {
        Context = context;
        (TabTitle, TabIcon) = context.Presentation();
    }

    internal NmaImportView? Import { get; set; }
    public override bool CanClose() => Import?.Busy != true && (Content?.CanLeave ?? true);
}

// Native tabs own their navigation state. A window keeps the archive queue in memory
// between page replacements, never in the serialized workspace or navigation history.
public sealed class ModToolPageView : ReactiveUserControl<IModToolPageViewModel>
{
    public ModToolPageView()
    {
        this.WhenActivated(disposables =>
        {
            var active = new SerialDisposable().DisposeWith(disposables);
            this.WhenAnyValue(view => view.ViewModel).Subscribe(model =>
            {
                active.Disposable = null;
                if (model is not ModToolPageViewModel page || TopLevel.GetTopLevel(this) is not MainWindow window) return;
                if (page.Context.Tool == ModTool.Import)
                {
                    page.Import ??= new NmaImportView(window.ViewModel!.Services.GetRequiredService<INmaImportService>(), window.ModTools);
                    Content = page.Import;
                    active.Disposable = Disposable.Create(() => Content = null);
                    return;
                }
                var session = window.ModTools;
                var content = session.Acquire(page);
                page.Content = content;
                // A split panel can be smaller than the minimum single-window workspace.
                // Keep the actions reachable without scaling down text or thumbnails.
                var scroll = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = content,
                };
                Content = scroll;
                var dimensions = this.GetObservable(BoundsProperty).Subscribe(bounds =>
                {
                    content.Width = Math.Max(620, bounds.Width);
                    content.Height = Math.Max(514, bounds.Height);
                });
                active.Disposable = Disposable.Create(() =>
                {
                    dimensions.Dispose();
                    content.Leave();
                    scroll.Content = null;
                    Content = null;
                    session.Release(content);
                });
                content.Enter(page.Context, page.Pending ?? session.TakeRequest(page.Context));
                page.Pending = null;
            }).DisposeWith(disposables);
        });
    }
}
