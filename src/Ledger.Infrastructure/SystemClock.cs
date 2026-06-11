using Ledger.Application.Abstractions;

namespace Ledger.Infrastructure;

/// <summary>The real wall clock, in UTC.</summary>
internal sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
