using System.Reactive.Disposables;
using System.Reactive.Linq;
using NexusMods.App.UI.Controls.MarkdownRenderer;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Settings;
using NexusMods.UI.Sdk;
using NexusMods.UI.Sdk.Settings;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;

namespace NexusMods.App.UI.Controls.Settings.SettingEntries;

public class SettingEntryViewModel : AViewModel<ISettingEntryViewModel>, ISettingEntryViewModel
{
    public PropertyConfig Config { get; }

    public IInteractionControl InteractionControlViewModel { get; }

    public IMarkdownRendererViewModel? LinkRenderer { get; }
    [Reactive] public string Description { get; private set; } = string.Empty;
    private readonly Lazy<IMarkdownRendererViewModel> _descriptionRenderer;
    public IMarkdownRendererViewModel DescriptionMarkdownRenderer => _descriptionRenderer.Value;

    public SettingEntryViewModel(
        PropertyConfig propertyConfig,
        IInteractionControl interactionControlViewModel,
        Func<IMarkdownRendererViewModel> createDescriptionRenderer,
        IMarkdownRendererViewModel? linkRenderer)
    {
        Config = propertyConfig;

        InteractionControlViewModel = interactionControlViewModel;
        LinkRenderer = linkRenderer;
        _descriptionRenderer = new Lazy<IMarkdownRendererViewModel>(createDescriptionRenderer);

        var link = propertyConfig.Options.HelpLink;
        if (link is not null && linkRenderer is not null)
        {
            linkRenderer.Contents = $"[{UiText.LearnMore}]({link})";
        }

        this.WhenActivated(disposables =>
        {
            this.WhenAnyValue(x => x.InteractionControlViewModel.ValueContainer.CurrentValue)
                .Select(value => propertyConfig.Options.DescriptionFactory.Invoke(value))
                .DistinctUntilChanged()
                .SubscribeWithErrorLogging(description => Description = description)
                .DisposeWith(disposables);
        });
    }
}
