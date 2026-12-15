using System.Globalization;
using FluentAssertions;
using NexusMods.App.UI.Controls.Settings.SettingEntries.PathsList;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Localization;

namespace NexusMods.UI.Tests;

public sealed class ManagerUsabilityTests
{
    [Fact]
    public void StorageSelectionKeepsExistingLocationsAndDoesNotAdoptUnrelatedArchives()
    {
        var temp = Directory.CreateTempSubdirectory("NMA2-");
        try
        {
            var source = temp.CreateSubdirectory("Старая");
            var destination = temp.CreateSubdirectory("Новая");
            var other = temp.CreateSubdirectory("Другая");
            var otherStore = other.CreateSubdirectory("NMA2-Archives");
            var old = Path.Combine(source.FullName, "example.nx");
            var foreign = Path.Combine(otherStore.FullName, "another.nx");
            File.WriteAllText(old, "first");
            File.WriteAllText(foreign, "second");

            ConfigurablePath[] locations = [new(null, source.FullName)];
            var changed = SettingPathsViewModel.PrepareLocation(locations, destination.FullName)!;
            changed.Should().HaveCount(2);
            changed[1].Should().Be(locations[0]);
            Path.GetFileName(changed[0].File).Should().Be("NMA2-Archives");
            var same = SettingPathsViewModel.PrepareLocation(changed, destination.FullName);
            same.Should().BeSameAs(changed);
            var restored = SettingPathsViewModel.PrepareLocation(changed, source.FullName)!;
            restored.Should().Equal(changed.Reverse());
            SettingPathsViewModel.PrepareLocation(changed, other.FullName).Should().BeNull();
            var nested = source.CreateSubdirectory("Nested");
            SettingPathsViewModel.PrepareLocation(changed, nested.FullName).Should().BeNull();
            File.ReadAllText(old).Should().Be("first");
            File.ReadAllText(foreign).Should().Be("second");
        }
        finally { temp.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("ru-RU", "компонент", "кодом", "Размер")]
    [InlineData("en-US", "component", "code", "Size")]
    public void LaunchFailuresAndHeadersFollowTheSelectedLanguage(string language, string component, string code, string size)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            LaunchButtonViewModel.LaunchMessage(unchecked((int)0xC0000139)).Should().Contain(component).And.Contain("0xC0000139");
            LaunchButtonViewModel.LaunchMessage(321).Should().Contain(code).And.Contain("321");
            LaunchButtonViewModel.LaunchMessage(null).Should().Be(UiText.LaunchUnknownError);
            UiText.Size.Should().Be(size);
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }
}
