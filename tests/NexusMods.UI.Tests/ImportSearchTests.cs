using System.Globalization;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

public sealed class ImportSearchTests
{
    [Theory]
    [InlineData("ru-RU")]
    [InlineData("en-US")]
    public void SearchUnderstandsMixedCaseComposedAndDecomposedText(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var mod = new NmaMod(EntityId.From(1), "Е\u0308лка • Cafe\u0301", "Архив (beta) [02].zip", "v2.5",
                "Cyberpunk 2077", 2000, 1, NmaStatus.Ready, []);
            var row = new NmaImportRow(mod, _ => { });
            Assert.True(row.Matches("ёлКА"));
            Assert.True(row.Matches("CAFÉ"));
            Assert.True(row.Matches("архив (BETA) [02].ZIP"));
            Assert.True(row.Matches("V2.5"));
            Assert.True(row.Matches("cyberPUNK"));
            Assert.False(row.Matches("02.7z"));
            Assert.Equal(mod.Name, row.Name);
            var profile = new NmaProfile(EntityId.From(2), "Тестовыи\u0306", "Второй профиль", "Skyrim",
                NmaStatus.GameRequired, [mod.Id], new HashSet<EntityId>(), 0, false);
            var blocked = new NmaImportRow(profile, _ => { });
            Assert.True(blocked.Matches("ТЕСТОВЫЙ"));
            Assert.True(blocked.Matches("второй ПРОФИЛЬ"));
            Assert.True(blocked.Matches("skyrim"));
            Assert.False(blocked.CanSelect);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
