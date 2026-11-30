using Sims4ModSieve.Core.Health;

namespace Sims4ModSieve.Desktop.ViewModels;

internal enum HealthRunState { Initial, Scanning, Complete, Cancelled, Failed }

internal sealed class HealthResultSession
{
    public HealthRunState State { get; set; }
    public string Status { get; set; } = "尚未检查";
    public HealthCheckReport? Report { get; set; }
    public IReadOnlyList<object> Rows { get; set; } = [];
}

public sealed record HealthGroupHeader(string Title);
