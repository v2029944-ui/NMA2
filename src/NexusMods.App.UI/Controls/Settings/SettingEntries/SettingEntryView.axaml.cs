using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia.ReactiveUI;
using JetBrains.Annotations;
using NexusMods.App.UI.Resources;
using ReactiveUI;

namespace NexusMods.App.UI.Controls.Settings.SettingEntries;

[UsedImplicitly]
public partial class SettingEntryView : ReactiveUserControl<ISettingEntryViewModel>
{
    public SettingEntryView()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            this.WhenAnyValue(x => x.ViewModel)
                .WhereNotNull()
                .Do(PopulateFromViewModel)
                .Subscribe()
                .DisposeWith(disposables);

            this.WhenAnyValue(x =>
                    x.ViewModel!.InteractionControlViewModel.ValueContainer.HasChanged,
                    x => x.ViewModel!.Config.Options.RequiresRestart,
                    (hasChanged, requiresRestart) => requiresRestart && hasChanged
                )
                .BindToView(this, view => view.RequiresRestartBanner.IsVisible)
                .DisposeWith(disposables);

            this.WhenAnyValue(x => x.ViewModel!.Description)
                .Subscribe(text =>
                {
                    // A Markdown viewer creates its own styles, scroll host and plugin pipeline.
                    // Keep the full renderer for rich descriptions and links only.
                    var formatted = NeedsMarkdown(text);
                    Description.IsVisible = !formatted;
                    Description.Text = formatted ? null : text;
                    FormattedDescription.IsVisible = formatted;
                    var renderer = formatted ? ViewModel?.DescriptionMarkdownRenderer : null;
                    if (renderer != null) renderer.Contents = text;
                    FormattedDescription.Content = renderer;
                })
                .DisposeWith(disposables);
        });
    }

    internal static bool NeedsMarkdown(string? text) => !string.IsNullOrEmpty(text) &&
        (text.AsSpan().ContainsAny("\r\n*_#[]<>~|\x60\\".AsSpan()) || text.Contains("://", StringComparison.Ordinal) ||
         text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("+ ", StringComparison.Ordinal) ||
         text.StartsWith("1. ", StringComparison.Ordinal));

    private void PopulateFromViewModel(ISettingEntryViewModel viewModel)
    {
        EntryName.Text = viewModel.Config.Options.DisplayName;
        RequiresRestartMessage.Text = viewModel.Config.Options.RestartMessage ?? Language.SettingEntryView_NeedRestartMessage;

        InteractionControl.ViewModel = viewModel.InteractionControlViewModel;

        LinkViewModel.Content = viewModel.LinkRenderer;
        LinkViewModel.IsVisible = viewModel.LinkRenderer is not null;
    }
}
