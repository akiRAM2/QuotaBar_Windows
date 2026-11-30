using System.Globalization;
using QuotaBar.Core;
using Xunit;

namespace QuotaBar.Tests;

public class ResetTooltipTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 3, 0, 0, TimeSpan.FromHours(9));

    [Fact]
    public void ResetTimeFormatsLocalDateAndHandlesMissingStates()
    {
        var reset = Now.AddHours(2).AddMinutes(28);
        var expected = reset.ToLocalTime().ToString("M月d日 H:mm", CultureInfo.InvariantCulture);
        Assert.Equal(expected, UsageFormatting.ResetTime(new UsageWindow(40, reset), Now));
        Assert.Equal("未取得", UsageFormatting.ResetTime(null, Now));
        Assert.Equal("リセット時刻は未提供", UsageFormatting.ResetTime(new UsageWindow(40, null), Now));
        Assert.Equal("リセット済み・更新待ち", UsageFormatting.ResetTime(new UsageWindow(40, Now), Now));
    }

    [Fact]
    public void TooltipListsOnlyVisibleServicesResetTimes()
    {
        var model = new UsageModel(preview: true);
        model.SetConfiguration(Provider.Antigravity, new PollingConfiguration { IsEnabled = false });
        var tip = model.ResetTooltip;
        Assert.Contains("Codex", tip);
        Assert.Contains("Claude Code", tip);
        Assert.DoesNotContain("Antigravity", tip);
        Assert.Equal(2, CountOf(tip, "5時間リセット"));
        Assert.Equal(2, CountOf(tip, "週間リセット"));
        // Only reset times: no percentages, legends, or polling notes.
        Assert.DoesNotContain("%", tip);
        Assert.DoesNotContain("残量", tip);
        Assert.DoesNotContain("自動更新", tip);
    }

    [Fact]
    public void TooltipNamesTheSelectedAntigravityGroup()
    {
        var model = new UsageModel(preview: true);
        Assert.Contains("Antigravity（Gemini Models）", model.ResetTooltip);
    }

    [Fact]
    public void TooltipExplainsWhenEverythingIsHidden()
    {
        var model = new UsageModel(preview: true);
        foreach (var provider in ProviderInfo.All)
            model.SetConfiguration(provider, new PollingConfiguration { IsEnabled = false });
        Assert.Contains("全サービスを非表示中", model.ResetTooltip);
    }

    private static int CountOf(string text, string value) =>
        (text.Length - text.Replace(value, "").Length) / value.Length;
}
