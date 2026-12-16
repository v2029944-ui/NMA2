using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.GuidedInstallers;
using NexusMods.Abstractions.GuidedInstallers.ValueObjects;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Workbench;
using NexusMods.Games.FOMOD.CoreDelegates;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class FomodChoiceTests(IServiceProvider services)
{
    internal sealed class Wizard : IGuidedInstaller
    {
        internal readonly ConcurrentQueue<int> Answers = new();
        internal int Calls;
        public void SetupInstaller(string name) { }
        public void CleanupInstaller() { }
        public void Dispose() { }

        public Task<UserChoice> RequestUserChoice(GuidedInstallationStep step, Percent progress, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if (!Answers.TryDequeue(out var n) || n < 0)
                return Task.FromResult(new UserChoice(new UserChoice.CancelInstallation()));
            var group = step.Groups.Single();
            return Task.FromResult(new UserChoice(new UserChoice.GoToNextStep([new SelectedOption(group.Id, group.Options[n].Id)])));
        }
    }

    private static GuidedInstallationStep Language(string option) => new()
    {
        Id = StepId.From(Guid.NewGuid()), Name = "Language",
        Groups = [new OptionGroup
        {
            Id = GroupId.From(Guid.NewGuid()), Name = "Voice", Type = OptionGroupType.ExactlyOne,
            Options = new[] { "Original", option }.Select(name => new Option
            {
                Id = OptionId.From(Guid.NewGuid()), Name = name, Type = OptionType.Available,
            }).ToArray(),
        }],
    };

    [Theory]
    [InlineData("same", 0)]
    [InlineData("changed labels", 1)]
    [InlineData("changed script", 1)]
    [InlineData("invalid recipe", 1)]
    [InlineData("corrupt choice", 1)]
    public async Task OnlyRepeatForTheSameScriptAndAvailableOptions(string change, int expectedCalls)
    {
        var first = new Wizard();
        first.Answers.Enqueue(1);
        using var recorder = new RememberedInstaller(first, "<config><moduleName>One</moduleName></config>", null);
        await recorder.RequestUserChoice(Language("Русский"), default, default);
        var saved = recorder.Save()!;
        var wizard = new Wizard();
        wizard.Answers.Enqueue(0);
        var xml = change == "changed script" ? "<config><installSteps/></config>" : "<config><moduleName>Two</moduleName></config>";
        if (change == "invalid recipe") saved = "{";
        if (change == "corrupt choice") saved = saved.Replace("[[1]]", "[[55]]");
        using var repeat = new RememberedInstaller(wizard, xml, saved);
        var step = Language(change == "changed labels" ? "Другая озвучка" : "Русский");
        var choice = await repeat.RequestUserChoice(step, default, default);
        wizard.Calls.Should().Be(expectedCalls);
        choice.AsT2.SelectedOptions.Single().OptionId.Should().Be(step.Groups.Single().Options[1 - expectedCalls].Id);
    }

    private static string Archive(DirectoryInfo dir, int version, string label)
    {
        var path = Path.Combine(dir.FullName, $"Ambient v{version}.0.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string file, string text)
        {
            using var entry = zip.CreateEntry(file).Open();
            entry.Write(Encoding.UTF8.GetBytes(text));
        }
        Add("blue.archive", $"Blue {version}");
        Add("red.archive", $"Red {version}");
        Add("fomod/info.xml", $"<fomod><Name>Ambient</Name><Version>{version}.0</Version></fomod>");
        Add("fomod/ModuleConfig.xml", $"""
            <config xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:noNamespaceSchemaLocation="http://qconsulting.ca/fo3/ModConfig5.0.xsd">
              <moduleName>Ambient {version}</moduleName>
              <installSteps order="Explicit">
                <installStep name="Choose colour">
                  <optionalFileGroups order="Explicit">
                    <group name="{label}" type="SelectExactlyOne">
                      <plugins order="Explicit">
                        <plugin name="Blue">
                          <description>Blue</description>
                          <files><file source="blue.archive" destination="archive/pc/mod/blue.archive"/></files>
                          <typeDescriptor><type name="Optional"/></typeDescriptor>
                        </plugin>
                        <plugin name="Red">
                          <description>Red</description>
                          <files><file source="red.archive" destination="archive/pc/mod/red.archive"/></files>
                          <typeDescriptor><type name="Optional"/></typeDescriptor>
                        </plugin>
                      </plugins>
                    </group>
                  </optionalFileGroups>
                </installStep>
              </installSteps>
            </config>
            """);
        return path;
    }

    [Fact]
    public async Task RealFomodKeepsDistinctOptionsPerProfileAndAsksAgainForChangedComponents()
    {
        var temp = Directory.CreateTempSubdirectory("NMA2-components-");
        try
        {
            var game = services.GetRequiredService<IGameRegistry>().LocateGameInstallations()
                .Single(x => x.LocatorResult.Locator is UniversalStubbedGameLocator<Cyberpunk2077Game>);
            var manager = services.GetRequiredService<ILoadoutManager>();
            var catalog = new VersionCatalog(services);
            var db = services.GetRequiredService<IConnection>();
            var wizard = services.GetRequiredService<Wizard>();
            var a = (await manager.CreateLoadout(game, "Синий")).LoadoutId;
            var b = (await manager.CreateLoadout(game, "Красный")).LoadoutId;
            var mod = (await catalog.AddArchivesAsync([Archive(temp, 1, "Tint"), Archive(temp, 2, "Tint")], default));
            wizard.Answers.Enqueue(0);
            wizard.Answers.Enqueue(1);
            foreach (var profile in new[] { a, b })
            {
                var install = await manager.InstallItem(LibraryItem.Load(db.Db, mod[0].Id), profile);
                install.LoadoutItemGroup!.Value.InstallerChoices.HasValue.Should().BeTrue();
            }
            async Task Update(ModRelease old)
            {
                var row = (await catalog.ReadAsync(a, default)).Single(r => r.File.Id == old.Id);
                await catalog.UpdateBatchAsync([row], true, false, default, options: new BatchOptions(a, true, true, []));
            }
            await Update(mod[0]);
            wizard.Calls.Should().Be(2);
            var groups = LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, mod[1].Id).ToArray();
            string FileAt(LoadoutId id) => LoadoutItem.FindByParent(db.Db, groups.Single(x => x.AsLoadoutItem().LoadoutId == id).Id).Single().Name;
            FileAt(a).Should().Be("blue.archive");
            FileAt(b).Should().Be("red.archive");
            await catalog.AddArchivesAsync([Archive(temp, 3, "New options")], default);
            var count = catalog.History().Length;
            wizard.Answers.Enqueue(1);
            wizard.Answers.Enqueue(-1);
            await FluentActions.Awaiting(() => Update(mod[1]).WaitAsync(TimeSpan.FromSeconds(8)))
                .Should().ThrowAsync<OperationCanceledException>();
            wizard.Calls.Should().Be(4);
            catalog.History().Should().HaveCount(count);
            LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, mod[1].Id).Should().HaveCount(2);
            FileAt(a).Should().Be("blue.archive");
            FileAt(b).Should().Be("red.archive");
            wizard.Answers.Enqueue(1);
            wizard.Answers.Enqueue(1);
            await Update(mod[1]);
            wizard.Calls.Should().Be(6);
        }
        finally { temp.Delete(recursive: true); }
    }
}
