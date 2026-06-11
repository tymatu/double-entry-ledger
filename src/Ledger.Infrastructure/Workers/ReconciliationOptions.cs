namespace Ledger.Infrastructure.Workers;

/// <summary>Settings for the scheduled reconciliation job. Bound from the <c>Reconciliation</c> config section.</summary>
public sealed class ReconciliationOptions
{
    /// <summary>How often the job runs. Accepts a <c>hh:mm:ss</c> string in configuration.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);
}
