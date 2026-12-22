using System.Globalization;
using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>
/// Relay display labels and Tracker command badges.
/// </summary>
public static class RelayHelper
{
    public static bool IsTrackerCommandRelay(int relay, GateTrackerDto? tracker, bool supportsTracker) =>
        supportsTracker
        && tracker is { Enabled: true }
        && ((relay == 2 && tracker.Tracker2) || (relay == 1 && tracker.Tracker1));

    // Returns a note explaining why a Series-30 Tracker command relay cannot be held open directly.
    internal static string GetTrackerCommandNote(int relay) =>
        relay == 1 ? "Tracker command relay (relays 11-18)" : "Tracker command relay (relays 3-10)";

    /// <summary>
    /// Resolves a relay's display label: configured <paramref name="relayLabels"/> entry if non-blank,
    /// else trimmed <paramref name="fallbackName"/> if non-blank and non-generic, else <c>"Relay {relay}"</c>.
    /// </summary>
    public static string GetRelayLabel(
        int relay,
        IReadOnlyDictionary<string, string>? relayLabels,
        string? fallbackName = null)
    {
        var key = relay.ToString(CultureInfo.InvariantCulture);
        if (relayLabels is not null
            && relayLabels.TryGetValue(key, out var configured)
            && !string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }

        var defaultLabel = $"Relay {key}";
        if (!string.IsNullOrWhiteSpace(fallbackName))
        {
            var trimmed = fallbackName.Trim();
            if (!string.Equals(trimmed, defaultLabel, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(trimmed, "Relay", StringComparison.OrdinalIgnoreCase)
                && trimmed is not ("-" or "—"))
            {
                return trimmed;
            }
        }

        return defaultLabel;
    }
}
