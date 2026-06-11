namespace Ledger.Infrastructure.Workers;

/// <summary>Settings for the activity simulator (<c>Simulator</c> section). Off by default so it never interferes with manual testing.</summary>
public sealed class SimulatorOptions
{
    public bool Enabled { get; set; }
    public string Currency { get; set; } = "CZK";
    public int AccountCount { get; set; } = 5;
    public long InitialFundingMinor { get; set; } = 100_000;
    public int TransferIntervalMs { get; set; } = 500;
    public long MinAmountMinor { get; set; } = 1;
    public long MaxAmountMinor { get; set; } = 5_000;
}
