using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.MyGames;

public sealed partial class GameArchivePanel
{
    private Bitmap? _bitmap;
    private CancellationTokenSource? _coverRequest;
    private bool _openingLink;

    private void ClearCover()
    {
        var pending = _coverRequest;
        _coverRequest = null;
        pending?.Cancel();
        Artwork.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
        Fallback.IsVisible = true;
        _indicator.Update(false);
        ShowCover.IsVisible = _current?.Cover is not null;
        Summary.Text = _current?.Status;
    }

    private async Task FetchCoverAsync()
    {
        if (_current?.Cover is not { } cover || !Ready || _coverRequest is not null || _bitmap != null) return;
        using var pending = new CancellationTokenSource();
        _coverRequest = pending;
        ShowNotice(null);
        Summary.Text = null;
        _indicator.Update(true);
        UpdateActions();
        try
        {
            var bytes = await cover.ReadAsync(pending.Token).ConfigureAwait(true);
            if (!ReferenceEquals(_coverRequest, pending) || !Ready) return;
            var bitmap = await ArchiveCoverDecoder.DecodeAsync(cover.Name, bytes, pending.Token).ConfigureAwait(true);
            if (!ReferenceEquals(_coverRequest, pending) || !Ready)
            {
                bitmap.Dispose();
                return;
            }

            _bitmap = bitmap;
            Artwork.Source = bitmap;
            Fallback.IsVisible = false;
            ShowCover.IsVisible = false;
        }
        catch (Exception error) when (Expected(error))
        {
            if (ReferenceEquals(_coverRequest, pending) && Ready)
                ShowNotice(error is TimeoutException ? UiText.PkgCoverTimeout : UiText.PkgCoverError);
        }
        finally
        {
            if (ReferenceEquals(_coverRequest, pending))
            {
                _coverRequest = null;
                _indicator.Update(false);
                Summary.Text = _current?.Status;
                UpdateActions();
            }
        }
    }

    private void ShowNotice(string? text)
    {
        DecorationNotice.Text = text;
        DecorationNotice.IsVisible = !string.IsNullOrEmpty(text);
    }

    private static bool Allowed(Uri? site) => site is { IsAbsoluteUri: true } &&
        string.Equals(site.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal) &&
        site.IsWellFormedOriginalString() && site.UserInfo.Length == 0 && !string.IsNullOrEmpty(site.Host);

    private void ShowWebsite(Uri? site)
    {
        Visit.IsVisible = Allowed(site);
        if (!Visit.IsVisible || site is null)
        {
            Visit.Text = string.Empty;
            AutomationProperties.SetName(Visit, string.Empty);
            return;
        }

        var label = $"{UiText.OpenBrowser} · {site.IdnHost}";
        Visit.Text = label;
        AutomationProperties.SetName(Visit, label);
    }

    private async Task OpenWebsiteAsync()
    {
        if (_openingLink || _historical || !Ready || _current?.Homepage is not { } site || !Allowed(site) ||
            TopLevel.GetTopLevel(this) is not { } window) return;
        var epoch = _selection;
        _openingLink = true;
        Visit.IsEnabled = false;
        try
        {
            var launched = await window.Launcher.LaunchUriAsync(site).ConfigureAwait(true);
            if (_selection == epoch && !launched) ShowNotice(UiText.PkgLink);
        }
        catch (Exception failure) when (Expected(failure))
        {
            if (_selection == epoch) ShowNotice(UiText.PkgLink);
        }
        finally
        {
            _openingLink = false;
            UpdateActions();
        }
    }
}
