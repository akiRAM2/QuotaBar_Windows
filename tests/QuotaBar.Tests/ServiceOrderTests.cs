using System.IO;
using QuotaBar.Core;
using Xunit;

namespace QuotaBar.Tests;

public class ServiceOrderTests
{
    [Fact]
    public void DefaultOrderMatchesCanonicalProviders()
    {
        var settings = new AppSettings();
        Assert.Equal([Provider.Codex, Provider.Claude, Provider.Antigravity], settings.OrderedProviders());
    }

    [Fact]
    public void CustomOrderSurvivesSaveAndReload()
    {
        var directory = Path.Combine(Path.GetTempPath(), "qb-order-" + Guid.NewGuid());
        try
        {
            var settings = new AppSettings();
            settings.SetOrder([Provider.Claude, Provider.Antigravity, Provider.Codex]);
            settings.Save(directory);

            var restored = AppSettings.Load(directory);
            Assert.Equal([Provider.Claude, Provider.Antigravity, Provider.Codex], restored.OrderedProviders());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public void PartialDuplicateOrUnknownOrderKeysAreNormalized()
    {
        var settings = new AppSettings
        {
            ServiceOrder = ["unknown", "CLAUDE", "claude"],
        };
        Assert.Equal([Provider.Claude, Provider.Codex, Provider.Antigravity], settings.OrderedProviders());
    }

    [Fact]
    public void ModelMoveProviderUpdatesVisibleOrderAndStatusTitle()
    {
        var model = new UsageModel(preview: true);
        Assert.Equal([Provider.Codex, Provider.Claude, Provider.Antigravity], model.VisibleProviders);

        model.MoveProvider(Provider.Claude, 0);
        Assert.Equal([Provider.Claude, Provider.Codex, Provider.Antigravity], model.ProviderOrder);
        Assert.Equal([Provider.Claude, Provider.Codex, Provider.Antigravity], model.VisibleProviders);

        // Disabling the middle provider preserves relative order of the remaining visible providers.
        model.SetConfiguration(Provider.Codex, new PollingConfiguration { IsEnabled = false });
        Assert.Equal([Provider.Claude, Provider.Antigravity], model.VisibleProviders);
        Assert.StartsWith("Claude Code", model.StatusTitle);

        // Out-of-range targets clamp safely.
        model.MoveProvider(Provider.Antigravity, -5);
        Assert.Equal([Provider.Antigravity, Provider.Claude, Provider.Codex], model.ProviderOrder);
        Assert.Equal([Provider.Antigravity, Provider.Claude], model.VisibleProviders);
    }
}
