using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ledger.Application.Common;

/// <summary>
/// Canonical fingerprint of a money-movement request. Reusing an idempotency key is a replay only if the
/// fingerprints match; otherwise it's a conflict (409). The field order below is the canonical form.
/// </summary>
public static class RequestHasher
{
    public static string Hash(
        string operation, Guid source, Guid destination, long amountMinor, string currency)
    {
        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"{operation}|{source:D}|{destination:D}|{amountMinor}|{currency}");

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(digest); // 64 lowercase hex chars -> char(64) column
    }
}
