using WordZ.App;

namespace WordZ.Diagnostics.Tests;

public sealed class DesktopIntegrationRulesTests
{
    [Fact]
    public void NotificationBuilderArgumentsRecoverOnlyRouteAndOpaqueTask()
    {
        const string id = "7f70d60ed4904b43b78d11a01ef24f97";
        var request = DesktopActivationRequest.FromNotification("route=kwic;task=" + id + ";query=private;path=C%3A%5Cprivate.txt");
        Assert.Equal("kwic", request.Route);
        Assert.Equal(id, request.TaskId);
        Assert.Empty(request.Files);
    }

    [Theory]
    [InlineData("route=..%2Fprivate;task=private-text")]
    [InlineData("route=https%3A%2F%2Fexample.com;task=not-a-guid")]
    [InlineData("route=delete;task=")]
    public void NotificationCannotChooseAnUnknownActionOrExposeTextAsTaskId(string arguments)
    {
        var request = DesktopActivationRequest.FromNotification(arguments);
        Assert.Null(request.Route); Assert.Null(request.TaskId); Assert.Empty(request.Files);
    }

    [Fact]
    public void AutomaticPolicyUsesOneWorkerWhenBatteryIsLow()
    {
        var background = DesktopWorkloadRules.Calculate("auto", true, true, false, 16);
        Assert.Equal(1, background.Concurrency); Assert.True(background.Efficiency);
        Assert.False(background.HighPerformance); Assert.True(background.BatchDelayMilliseconds > 0);
        var foreground = DesktopWorkloadRules.Calculate("auto", true, true, true, 16);
        Assert.Equal(1, foreground.Concurrency); Assert.False(foreground.Efficiency);
    }

    [Fact]
    public void SavingModeAndAutomaticBatteryPreferenceRemainIndependent()
    {
        Assert.True(DesktopWorkloadRules.Calculate("saving", false, false, false, 16).Efficiency);
        var automatic = DesktopWorkloadRules.Calculate("auto", false, true, false, 16);
        Assert.False(automatic.Efficiency); Assert.Equal(4, automatic.Concurrency);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(4, 3)]
    [InlineData(64, 8)]
    public void PerformanceModeHasBoundedConcurrencyAndAvoidsEcoQos(int processors, int expected)
    {
        var policy = DesktopWorkloadRules.Calculate("performance", true, true, false, processors);
        Assert.Equal(expected, policy.Concurrency); Assert.True(policy.HighPerformance);
        Assert.False(policy.Efficiency); Assert.Equal(0, policy.BatchDelayMilliseconds);
    }
}
