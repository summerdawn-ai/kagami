namespace Summerdawn.Kagami.Models;

/// <summary>
/// Normalizes calendar time-zone identifiers and converts UTC instants for provider writes.
/// </summary>
internal static class EventTimeZoneHelper
{
    /// <summary>
    /// Returns a supported IANA identifier, mapping Windows zones returned by Graph. UTC and
    /// unknown zones use the existing UTC fallback and need no stored identifier.
    /// </summary>
    public static string? NormalizeIanaId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)
            || id.Equals("UTC", StringComparison.OrdinalIgnoreCase)
            || id.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase)
            || id.Equals("Etc/GMT", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out string? ianaId))
        {
            id = ianaId;
        }

        return TryResolve(id, out _) ? id : null;
    }

    /// <summary>
    /// Resolves a provider's time-zone identifier independent of the host platform.
    /// </summary>
    public static bool TryResolve(string? id, out TimeZoneInfo zone)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(id);
                return true;
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        zone = TimeZoneInfo.Utc;
        return false;
    }

    /// <summary>
    /// Returns the instant as a local timestamp in its original time zone.
    /// </summary>
    public static DateTimeOffset ToLocal(DateTimeOffset value, string? id) =>
        TryResolve(id, out var zone) ? TimeZoneInfo.ConvertTime(value, zone) : value.ToUniversalTime();

    /// <summary>
    /// Uses Windows identifiers when writing to Graph, which may report a Windows identifier
    /// even when the original request used an IANA identifier.
    /// </summary>
    public static string ToMicrosoftId(string? id) =>
        id is not null && TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out string? windowsId)
            ? windowsId
            : id ?? "UTC";

    /// <summary>
    /// Compares zones by their equivalent Graph identifier so a Windows/IANA alias difference
    /// (for example Europe/Zurich versus Europe/Berlin) does not cause repeated updates.
    /// </summary>
    public static string? ForHash(string? id) =>
        NormalizeIanaId(id) is string ianaId && ToMicrosoftId(ianaId) is string windowsId && windowsId != "UTC"
            ? windowsId
            : null;
}
