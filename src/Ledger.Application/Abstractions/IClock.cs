namespace Ledger.Application.Abstractions;

/// <summary>Abstracts the current time so use cases stay deterministic and testable.</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
