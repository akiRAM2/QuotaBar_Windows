using System.IO;
using System.Text.Json;
using QuotaBar.Core;
using QuotaBar.UI;
using Xunit;

namespace QuotaBar.Tests;

public class WarningThresholdsTests
{
    [Fact]
    public void CustomThresholdsUseInclusiveRemainingBoundaries()
    {
        var t = new WarningThresholds(45, 20);
        Assert.Equal(QuotaLevel.Green, QuotaStyle.ForRemaining(45.01, t));
        Assert.Equal(QuotaLevel.Yellow, QuotaStyle.ForRemaining(45, t));
        Assert.Equal(QuotaLevel.Yellow, QuotaStyle.ForRemaining(20.01, t));
        Assert.Equal(QuotaLevel.Red, QuotaStyle.ForRemaining(20, t));
        Assert.Equal(QuotaLevel.Red, QuotaStyle.ForRemaining(0, t));
    }

    [Fact]
    public void EditsKeepThresholdsOrderedAndWithinPercentageRange()
    {
        var original = new WarningThresholds();
        Assert.Equal(new WarningThresholds(11, 10), original.SettingYellow(0));
        Assert.Equal(new WarningThresholds(25, 24), original.SettingRed(100));
        Assert.Equal(0, original.SettingRed(-1).Red);
        Assert.Equal(100, original.SettingYellow(101).Yellow);
    }

    [Fact]
    public void InvalidStoredThresholdsAreNormalized()
    {
        var t = JsonSerializer.Deserialize<WarningThresholds>("""{"Yellow":-2,"Red":200}""", UsageStore.Json)!;
        Assert.Equal(new WarningThresholds(1, 0), t);
        Assert.Equal(QuotaLevel.Red, QuotaStyle.ForRemaining(0, t));
        Assert.Equal(QuotaLevel.Yellow, QuotaStyle.ForRemaining(1, t));
        Assert.Equal(QuotaLevel.Green, QuotaStyle.ForRemaining(1.01, t));
    }

    [Fact]
    public void SettingsSurviveReloadAndLegacyOneMinuteMigratesToTen()
    {
        var directory = Path.Combine(Path.GetTempPath(), "qb-settings-" + Guid.NewGuid());
        try
        {
            var settings = new AppSettings { WarningThresholds = new WarningThresholds(45, 20) };
            settings.Set(Provider.Codex, new PollingConfiguration { IntervalMinutes = 15 });
            settings.Set(Provider.Claude, new PollingConfiguration { IntervalMinutes = 20 });
            settings.Save(directory);
            var restored = AppSettings.Load(directory);
            Assert.Equal(new WarningThresholds(45, 20), restored.WarningThresholds);
            Assert.Equal(15, restored.Configuration(Provider.Codex).IntervalMinutes);
            Assert.Equal(20, restored.Configuration(Provider.Claude).IntervalMinutes);

            File.WriteAllText(Path.Combine(directory, "settings.json"),
                """{"Services":{"codex":{"IsEnabled":false,"IntervalMinutes":1}}}""");
            var legacy = AppSettings.Load(directory).Configuration(Provider.Codex);
            Assert.Equal(10, legacy.IntervalMinutes);
            Assert.False(legacy.IsEnabled);
            Assert.Equal(new WarningThresholds(), AppSettings.Load(directory).WarningThresholds);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public void FifteenAndTwentyMinuteSchedulesUseTheirFullIntervals()
    {
        var schedule = new PollingSchedule();
        var now = DateTimeOffset.Now;
        schedule.DidStart(Provider.Codex, now);
        schedule.DidStart(Provider.Claude, now);
        var none = new HashSet<Provider>();
        Assert.False(schedule.IsDue(Provider.Codex, new PollingConfiguration { IntervalMinutes = 15 }, none, now.AddSeconds(899)));
        Assert.True(schedule.IsDue(Provider.Codex, new PollingConfiguration { IntervalMinutes = 15 }, none, now.AddSeconds(900)));
        Assert.False(schedule.IsDue(Provider.Claude, new PollingConfiguration { IntervalMinutes = 20 }, none, now.AddSeconds(1199)));
        Assert.True(schedule.IsDue(Provider.Claude, new PollingConfiguration { IntervalMinutes = 20 }, none, now.AddSeconds(1200)));
    }
}
