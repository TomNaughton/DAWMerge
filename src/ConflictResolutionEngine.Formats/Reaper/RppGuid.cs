using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ConflictResolutionEngine.Formats.Reaper;

/// <summary>
/// Helpers for REAPER GUID tokens: <c>{XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX}</c> (upper-case,
/// braced) used on track headers, <c>FXID</c> structs and item <c>GUID</c> structs.
/// </summary>
public static class RppGuid
{
    /// <summary>Parses a braced or bare dashed GUID token.</summary>
    public static bool TryParse(string? text, out Guid parsed)
    {
        parsed = Guid.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '{' && trimmed[^1] == '}')
        {
            trimmed = trimmed[1..^1];
        }

        return Guid.TryParseExact(trimmed, "D", out parsed);
    }

    /// <summary>Returns the canonical braced upper-case form, or <c>null</c> when the token is not a GUID.</summary>
    public static string? Normalize(string? text)
    {
        return TryParse(text, out var parsed) ? Format(parsed) : null;
    }

    /// <summary>Formats a GUID as <c>{XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX}</c> (upper-case).</summary>
    public static string Format(Guid value)
    {
        return "{" + value.ToString("D", CultureInfo.InvariantCulture).ToUpperInvariant() + "}";
    }

    /// <summary>Derives a deterministic GUID from a seed (SHA-256, first 16 bytes).</summary>
    public static Guid FromSeed(string seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>Formats the deterministic GUID for <paramref name="seed"/> as a braced upper-case token.</summary>
    public static string FormatFromSeed(string seed)
    {
        return Format(FromSeed(seed));
    }

    /// <summary>
    /// Derives a deterministic replacement GUID for an imported entity whose donor GUID collides
    /// with an id already present in the target document.
    /// </summary>
    public static string Derive(
        ConflictResolutionEngine.Core.Model.EntityKind kind,
        ConflictResolutionEngine.Core.Model.EntityId donorId,
        ConflictResolutionEngine.Core.Model.DonorSide side,
        int attempt = 0)
    {
        var seed = string.Create(
            CultureInfo.InvariantCulture,
            $"rpp-derive|{kind}|{donorId.Kind}|{donorId.LocalId}|{side}|{attempt}");
        return FormatFromSeed(seed);
    }
}
