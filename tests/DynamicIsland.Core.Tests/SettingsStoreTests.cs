using DynamicIsland.Core.Settings;
using Xunit;

namespace DynamicIsland.Core.Tests;

public sealed class SettingsStoreTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsAndNormalizes()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"di_settings_{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(tempFile);
            var settings = new AppSettings
            {
                TargetMonitorId = "DISPLAY2",
                Scale = 9.0,           // Should clamp to 1.35
                Opacity = 0.1,         // Should clamp to 0.65
                HoverDwellMs = -50,    // Should clamp to 0
                CustomAccentHex = "bad",
                IgnoredAppIds = ["spotify", "SPOTIFY", "  ", "vlc"]
            };

            store.Save(settings);
            var loaded = store.Load();

            Assert.Equal("DISPLAY2", loaded.TargetMonitorId);
            Assert.Equal(1.35, loaded.Scale, 3);
            Assert.Equal(0.65, loaded.Opacity, 3);
            Assert.Equal(0, loaded.HoverDwellMs);
            Assert.Equal("#64B5F6", loaded.CustomAccentHex);
            Assert.Equal(2, loaded.IgnoredAppIds.Count);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }
}
