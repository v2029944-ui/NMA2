using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.Networking.ModUpdates;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed partial class VersionPanel
{
    private sealed record Partner(VersionRow Row)
    {
        public override string ToString() => $"{Row.Name}    ·    {Row.Version}";
    }

    private void ShowLinks(VersionRow row)
    {
        var key = row.Choice.File.Key;
        LinkedList.Children.Clear();
        var editable = ArchiveAccess();
        foreach (var link in Catalog.Relations().Where(l => l.Primary == key || l.Partner == key))
            LinkedList.Children.Add(LinkPanel(link, editable(link.Primary) && editable(link.Partner)));
        LinkedList.IsVisible = LinkedList.Children.Count > 0;
        var others = _versions.Where(r => r.Installed && !r.IsReadOnly && r.Choice.File.Key != key)
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => new Partner(r)).ToArray();
        LinksForm.IsVisible = row.Installed && !row.Locked && others.Length > 0;
        LinksHint.IsVisible = !row.IsReadOnly;
        LinksHint.Text = LinksForm.IsVisible ? UiText.RLinksHelp : UiText.RLinksNone;
        LinkPeer.ItemsSource = others;
        LinkPeer.SelectedIndex = -1;
        LinkKind.ItemsSource = new[] { UiText.RTranslation, UiText.RDependency, UiText.RCompanion };
        LinkKind.SelectedIndex = 0;
        LinkMinimum.Text = "";
        LinkMode.SelectedIndex = 0;
        ShowRuleHint();
    }

    private Border LinkPanel(ModRelation link, bool editable)
    {
        var peer = _versions.FirstOrDefault(row => row.Choice.File.Key == link.Partner);
        string File(ulong id, string fallback)
        {
            var file = _versions.FirstOrDefault(r => r.Choice.File.Key == id);
            return file == null ? $"{fallback} ({UiText.RUnpaired})" : $"{file.Name} {file.Version}";
        }
        var name = $"{File(link.Primary, link.PrimaryName)}  +  {File(link.Partner, link.PartnerName)}";
        var description = $"{link.Label}   ·   {link.RuleText}";
        if (link.Minimum.Length > 0) description += $"\n{UiText.RMinimum} {link.Minimum}";
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = description, Classes = { "hint" } });
        var status = !editable && DetailRow is { IsReadOnly: false } ? UiText.GameChangesUnavailable :
            peer == null || !peer.Installed ? UiText.RUnpaired :
            peer.Pinned ? UiText.RPinned :
            link.Minimum.Length != 0 && UpdateMatcher.MeetsRequirement(peer.Version, link.Minimum) != true ?
                $"{peer.Version}   ·   {UiText.RMinimum} {link.Minimum}" :
            link.Mode == FollowRule.Wait && !peer.HasUpdate ? UiText.RHeld : "";
        if (status.Length > 0)
            panel.Children.Add(new TextBlock { Text = status, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#F2C58C") });
        var remove = new Button
        {
            Content = UiText.RDeleteRule,
            IsVisible = editable,
            Classes = { "small", "ghost" },
            Tag = link,
            HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = Brush.Parse("#FAC2CA"),
        };
        remove.Click += RemoveRelation;
        panel.Children.Add(remove);
        return new Border { Child = panel, Padding = new Thickness(12, 10, 12, 5), Background = Brush.Parse("#292937"), CornerRadius = new CornerRadius(8) };
    }

    private void SelectPartner(object? sender, SelectionChangedEventArgs e)
    {
        if (!Ready) return;
        SaveLinkButton.IsEnabled = DetailRow is { IsReadOnly: false } && LinkPeer.SelectedItem is Partner { Row.IsReadOnly: false };
        if (LinkPeer.SelectedItem is not Partner peer || DetailRow is not { } row) return;
        var existing = Catalog.Relations().FirstOrDefault(l => l.Primary == row.Choice.File.Key && l.Partner == peer.Row.Choice.File.Key);
        LinkMinimum.Text = existing?.Minimum ?? "";
        if (existing == null) return;
        LinkKind.SelectedIndex = (int)existing.Kind;
        LinkMode.SelectedIndex = (int)existing.Mode;
    }

    private void UpdateRuleHint(object? sender, SelectionChangedEventArgs e)
    {
        if (Ready) ShowRuleHint();
    }

    private void ShowRuleHint()
    {
        var kind = (RelationKind)LinkKind.SelectedIndex;
        LinkMinimum.IsVisible = kind == RelationKind.Dependency;
        var wait = kind == RelationKind.Translation ? UiText.RWaitTranslation : UiText.RWait;
        if (LinkMode.ItemsSource is not string[] options || options[1] != wait)
        {
            var index = LinkMode.SelectedIndex;
            LinkMode.ItemsSource = new[] { UiText.RTogether, wait, UiText.RNotify };
            LinkMode.SelectedIndex = Math.Max(index, 0);
        }
        LinkDescription.Text = (FollowRule)LinkMode.SelectedIndex switch
        {
            FollowRule.Wait => UiText.RWaitHint,
            FollowRule.Notify => UiText.RNotifyHint,
            _ => UiText.RTogetherHint,
        };
    }

    private void SaveRelation(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (DetailRow is not { } row || LinkPeer.SelectedItem is not Partner peer ||
            LinkMode.SelectedIndex < 0 || LinkKind.SelectedIndex < 0 || !CanEditVersion(row) || !CanEditVersion(peer.Row)) return;
        var kind = (RelationKind)LinkKind.SelectedIndex;
        var mode = (FollowRule)LinkMode.SelectedIndex;
        var minimum = kind == RelationKind.Dependency ? LinkMinimum.Text?.Trim() ?? "" : "";
        if (minimum.Length != 0 && UpdateMatcher.MeetsRequirement(minimum, minimum) != true)
        {
            Page.Notify(UiText.RBadMinimum, true);
            return;
        }
        await ChangeDetail(row, () => Catalog.RelateAsync(row.Choice.File, peer.Row.Choice.File, kind, mode, minimum), UiText.RUpdated).ConfigureAwait(true);
    });

    private void RemoveRelation(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (DetailRow is not { } row || sender is not Button { Tag: ModRelation link } ||
            (row.Choice.File.Key != link.Primary && row.Choice.File.Key != link.Partner) ||
            !CanEditVersion(row)) return;
        var editable = ArchiveAccess();
        if (!editable(link.Primary) || !editable(link.Partner)) return;
        await ChangeDetail(row, () => Catalog.UnlinkAsync(link), UiText.RRuleGone).ConfigureAwait(true);
    });
}
