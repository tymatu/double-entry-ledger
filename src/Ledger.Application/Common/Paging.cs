namespace Ledger.Application.Common;

/// <summary>Normalizes caller-supplied paging into a safe (skip, take): take clamped to [1, 500], skip to ≥ 0.</summary>
public static class Paging
{
    public const int DefaultTake = 100;
    public const int MaxTake = 500;

    public static (int Skip, int Take) Normalize(int? limit, int? offset)
    {
        var take = Math.Clamp(limit ?? DefaultTake, 1, MaxTake);
        var skip = Math.Max(offset ?? 0, 0);
        return (skip, take);
    }
}
