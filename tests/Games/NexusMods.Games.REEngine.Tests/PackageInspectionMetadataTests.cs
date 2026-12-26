using System.Text;
using Xunit;
using static NexusMods.Games.REEngine.RePackageIssueCode;
using static NexusMods.Games.REEngine.Tests.PackageInspectionData;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PackageInspectionMetadataTests
{
    [Fact]
    public void OnlyReferencedCoverIsBoundWithoutReadingAnyImage()
    {
        var calls = 0;
        var cover = Item("Pack/art/portrait.JPEG") with
        {
            ReadCoverAsync = _ =>
            {
                calls++;
                throw new InvalidOperationException("The inspector must never read an image.");
            },
        };
        foreach (var prefix in new[] { string.Empty, "\uFEFF" })
        {
            var ini = Ini(prefix + "; comments\r\nNAME = Пример\nAuthor=Alice\nversion=1.02b\n" +
                          "description=Text <tag> = literal\nhomepage=https://example.org/mod?a=1\nscreenshot=art\\PORTRAIT.jpeg",
                "Pack/MODINFO.INI");
            var result = Inspect(ini, cover, Item("Pack/" + Main));
            Assert.True(result.Complete);
            Assert.False(result.HasBlockingIssues);
            Assert.Equal("Пример", result.Metadata.Name);
            Assert.Equal("Alice", result.Metadata.Author);
            Assert.Equal("1.02b", result.Metadata.Version);
            Assert.Equal("Text <tag> = literal", result.Metadata.Description);
            Assert.Equal("example.org", result.Metadata.Homepage?.Host);
            Assert.Equal(cover.Name, result.Metadata.Cover?.Name);
            Assert.Equal(1, result.Metadata.Cover?.Ordinal);
            Assert.NotNull(result.Metadata.Cover?.ReadCoverAsync);
            Assert.Equal(2, result.Items.Count(i => i.Role == RePackageRole.Metadata));
            Assert.All(result.Items, i =>
            {
                Assert.Null(i.Entry.DescriptionBytes);
                Assert.Null(i.Entry.ReadCoverAsync);
            });
            Assert.Equal(0, calls);
        }
    }

    [Fact]
    public void AnInvalidDisplayFieldDoesNotHideAValidDescriptionOrAuthorizeInvalidStructure()
    {
        var bytes = Encoding.ASCII.GetBytes("name=Ok\ndescription=").Concat(new byte[] { 0xff, 10 }).ToArray();
        var display = Inspect(Item(Main), Manifest(bytes));
        Assert.False(display.HasBlockingIssues);
        Assert.Equal("Ok", display.Metadata.Name);
        Assert.Null(display.Metadata.Description);
        Assert.Contains(display.Issues, i => i.Code == InvalidDescription && i.Severity == RePackageSeverity.Warning);

        var structure = Inspect(Item(Main), Manifest([0xff, 61, 65]));
        Assert.True(structure.HasBlockingIssues);
        Assert.Contains(structure.Issues, i => i.Code == UnsupportedMetadata);
        var changed = Inspect(Item(Main), Ini("name=A") with { DescriptionBytes = "name=B"u8.ToArray() });
        Assert.False(changed.Complete);
        Assert.Null(changed.Metadata.Name);
        Assert.Contains(changed.Issues, i => i.Code == Corrupt);
    }

    [Fact]
    public void DuplicateKeysChoicesAndCommandsNeverSelectAValueOrCreateAnAction()
    {
        foreach (var text in new[]
                 {
                     "name=B\nNAME=C", "name=B\nName=B", "name=A\n[option]\nversion=2", "require=dep", "option=true",
                     "install=script", "name=$(command)", "description=%APPDATA%", "name={{variant}}", "bad line",
                 })
        {
            var plan = Inspect(Item(Main), Ini(text + "\nhomepage=https://example.org"));
            Assert.True(plan.HasBlockingIssues);
            Assert.Null(plan.Metadata.Homepage);
            Assert.Contains(plan.Issues, i => i.Code is Ambiguous or UnsupportedMetadata);
        }

        var duplicate = Inspect(Item(Main), Ini("name=First\nName=Last"));
        Assert.Null(duplicate.Metadata.Name);
        var variants = Inspect(Item(Main), Ini("name=First"), Ini("name=Other", "extra/modinfo.ini"));
        Assert.Null(variants.Metadata.Name);
        Assert.Contains(variants.Issues, i => i.Code == Ambiguous && i.Entry != null && i.Other != null);
    }

    [Fact]
    public void HomepageRequiresVisibleHttpsAuthorityWithoutCredentialsOrEscapes()
    {
        foreach (var location in new[]
                 {
                     "javascript:run()", "file:///tmp/path", "http://example.org", "https://user:pwd@example.org",
                     "https://@example.org", "https:example.org", "https://ex ample.org", "https://example.org\\@elsewhere",
                     "//example.org", "../local", "https://",
                 })
        {
            var plan = Inspect(Item(Main), Ini("name=Still visible\nhomepage=" + location));
            Assert.Equal("Still visible", plan.Metadata.Name);
            Assert.Null(plan.Metadata.Homepage);
            Assert.Contains(plan.Issues, i => i.Code == InvalidHomepage);
            Assert.False(plan.HasBlockingIssues);
        }
    }

    [Fact]
    public void CoverReferenceCannotEscapeTheArchiveOrSilentlyExcludeAnUnrelatedFile()
    {
        foreach (var reference in new[] { "../cover.png", @"C:\cover.png", @"\\remote\cover.png", "https://example.org/c.png", "file:ads", "cover.gif" })
        {
            var plan = Inspect(Item(Main), Ini("name=Ok\nscreenshot=" + reference));
            Assert.Equal("Ok", plan.Metadata.Name);
            Assert.Null(plan.Metadata.Cover);
            Assert.Contains(plan.Issues, i => i.Code == InvalidCover);
            Assert.False(plan.HasBlockingIssues);
        }

        var image = Item("cover.png") with { ReadCoverAsync = _ => throw new InvalidOperationException() };
        var ambiguous = Inspect(Item(Main), Ini("screenshot=cover.png"), image, image with { Name = "Cover.png" });
        Assert.Null(ambiguous.Metadata.Cover);
        Assert.Contains(ambiguous.Issues, i => i.Code == Duplicate);
        var unrelated = Inspect(Item(Main), Ini("screenshot=missing.png"), image);
        Assert.Null(unrelated.Metadata.Cover);
        Assert.Contains(unrelated.Issues, i => i.Code == Unknown && i.Entry?.Name == image.Name);
        var linked = Inspect(Item(Main), Ini("screenshot=cover.png"), image with { Kind = ReEntryKind.Link });
        Assert.Null(linked.Metadata.Cover);
        Assert.Contains(linked.Issues, i => i.Code == UnsafePath);
    }

    [Fact]
    public void CoverByteBudgetIsInclusiveAndNeverTriggersEagerRead()
    {
        const int max = 8 << 20;
        foreach (var size in new[] { 0, 1, max - 1, max, max + 1 })
        {
            var image = Item("cover.JPG", size) with { ReadCoverAsync = _ => throw new InvalidOperationException() };
            var result = Inspect(Item(Main), Ini("name=Ok\nscreenshot=cover.JPG"), image);
            Assert.Equal("Ok", result.Metadata.Name);
            Assert.Equal(RePackageRole.Metadata, Assert.Single(result.Items, i => i.Entry.Name == image.Name).Role);
            Assert.False(result.HasBlockingIssues);
            if (size is > 0 and <= max)
            {
                Assert.Equal(size, result.Metadata.Cover?.Size);
                Assert.DoesNotContain(result.Issues, i => i.Code == InvalidCover);
            }
            else
            {
                Assert.Null(result.Metadata.Cover);
                Assert.Contains(result.Issues, i => i.Code == InvalidCover);
            }
        }
    }

    [Fact]
    public void MetadataDoesNotInventProvenanceOrOverrideWrongGameOrVariant()
    {
        var tree = Tree(Item(Main), Ini("name=Same Name\nversion=1"));
        var unknown = RePackageInspector.Inspect(Game, tree);
        Assert.Null(unknown.Origin);
        Assert.Contains(unknown.Issues, i => i.Code == SelectionRequired);
        var selected = RePackageInspector.Inspect(Game, tree, Local);
        Assert.False(selected.HasBlockingIssues);
        Assert.Null(selected.Origin?.FileId);
        Assert.Null(selected.Origin?.ModId);

        var trusted = new RePackageOrigin(Game.Key, ExplicitSelection: false)
        {
            ModId = "42",
            FileId = "200",
            Variant = "light",
            Version = "2",
        };
        var bound = RePackageInspector.Inspect(Game, tree, trusted);
        Assert.False(bound.HasBlockingIssues);
        Assert.Equal("1", bound.Metadata.Version);
        Assert.Equal("2", bound.Origin?.Version);
        Assert.Equal("light", bound.Origin?.Variant);
        Assert.Equal("200", bound.Origin?.FileId);
        var other = RePackageInspector.Inspect(Game, tree, trusted with { GameKey = "other", ExplicitSelection = true });
        Assert.True(other.HasBlockingIssues);
        Assert.Contains(other.Issues, i => i.Code == WrongGame && i.Severity == RePackageSeverity.Blocked);
    }
}
