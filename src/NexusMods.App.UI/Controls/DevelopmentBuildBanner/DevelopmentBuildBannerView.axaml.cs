using NexusMods.Sdk.Localization;
using System.Reactive.Disposables;
using Avalonia;
using Avalonia.ReactiveUI;
using JetBrains.Annotations;
using NexusMods.Sdk;
using ReactiveUI;

namespace NexusMods.App.UI.Controls.DevelopmentBuildBanner;

[UsedImplicitly]
public partial class DevelopmentBuildBannerView : ReactiveUserControl<IDevelopmentBuildBannerViewModel>
{
    private static readonly StyledProperty<string> AppNameProperty =
        AvaloniaProperty.Register<DevelopmentBuildBannerView, string>(nameof(AppName), UiText.DevUseOnly);
    
    private static readonly StyledProperty<string> AppVersionProperty =
        AvaloniaProperty.Register<DevelopmentBuildBannerView, string>(nameof(AppVersion), "vX.X.X");

    public string AppName
    {
        get => GetValue(AppNameProperty);
        set => SetValue(AppNameProperty, value);
    }
    
    public string AppVersion
    {
        get => GetValue(AppVersionProperty);
        set => SetValue(AppVersionProperty, value);
    }

    public DevelopmentBuildBannerView()
    {
        InitializeComponent();

        this.WhenActivated(d =>
            {
                this.BindCommand(ViewModel, vm => vm.GiveFeedbackCommand, view => view.GiveFeedbackButton)
                    .DisposeWith(d);
            }
        );
        
        var appName = ApplicationConstants.IsDebug ? UiText.DevUseOnly : UiText.DevPreview;

        AppVersion = GetAppVersion();
        AppName = appName;
    }

    private static string GetAppVersion()
    {
        return ApplicationConstants.IsDebug ? string.Format(UiText.DevDebug, ApplicationConstants.CommitHash) : ApplicationConstants.Version.ToString();
    }
}
