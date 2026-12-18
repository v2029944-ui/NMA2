using System.Globalization;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Converters;
using NexusMods.App.UI.Helpers;
using NexusMods.App.UI.Pages.Downloads;
using NexusMods.Paths;
using R3;

namespace NexusMods.UI.Tests;

public sealed class LocalizedSizeTests
{
    [Theory]
    [InlineData("ru-RU", "КиБ", "МиБ", "1,5 КиБ/с")]
    [InlineData("uk-UA", "КіБ", "МіБ", "1,5 КіБ/с")]
    [InlineData("fr-FR", "Kio", "Mio", "1,5 Kio/s")]
    [InlineData("tr-TR", "KiB", "MiB", "1,5 KiB/sn")]
    [InlineData("en-US", "KiB", "MiB", "1.5 KiB/s")]
    public void TableProgressAndSpeedUseTheSameBinaryUnits(string language, string kib, string mib, string rate)
    {
        var before = CultureInfo.CurrentUICulture;
        var numbers = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var source = Observable.Never<Size>();
            var part = Size.FromLong(1024);
            var total = Size.FromLong(2 * 1024 * 1024);
            using var size = new SizeComponent(total);
            using var progress = new DownloadComponents.SizeProgressComponent(part, total, source, source);
            using var speed = new DownloadComponents.SpeedComponent(Size.FromLong(1536), source);
            Assert.Equal("2 " + mib, size.FormattedValue.Value);
            Assert.Contains("1 " + kib, progress.DisplayText.Value);
            Assert.Contains("2 " + mib, progress.DisplayText.Value);
            Assert.Equal(rate, speed.DisplayText.Value);
            Assert.Equal(rate, StringFormatters.ToThroughputString(3072, TimeSpan.FromSeconds(2)));
            var converter = new SizeToStringTypeConverter();
            Assert.True(converter.TryConvert(total, typeof(string), null, out var value));
            Assert.Equal(size.FormattedValue.Value, value);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
            CultureInfo.CurrentCulture = numbers;
        }
    }

    [Fact]
    public void ZeroBytesAndInactiveTransferAreDistinctInRussian()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ru-RU");
            using var inactive = new DownloadComponents.SpeedComponent(Size.Zero, Observable.Never<Size>());
            Assert.Equal("—", inactive.DisplayText.Value);
            Assert.Equal("0 Б / 1 ТиБ", StringFormatters.ToSizeString(0, 1L << 40));
            Assert.Equal("1 ПиБ / 1 ЭиБ", StringFormatters.ToSizeString(1L << 50, 1L << 60));
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }
}
