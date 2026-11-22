namespace WordZ.App;

internal static class DesktopWorkloadRules
{
    public static DesktopWorkloadSnapshot Calculate(string mode, bool reduceOnBattery, bool lowPower, bool foreground, int processors)
    {
        processors = Math.Max(1, processors);
        var saving = mode == "saving" || (mode == "auto" && reduceOnBattery && lowPower);
        var high = mode == "performance";
        var concurrency = saving ? 1 : high ? Math.Clamp(processors - 1, 1, 8) : Math.Clamp(processors / 2, 1, 4);
        return new(concurrency, saving && !foreground, high, saving ? 40 : 0);
    }
}
