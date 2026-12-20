using System.Globalization;
using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>
/// Tracker relay visibility, openability, command-relay locking, and display-label helpers.
/// Mirrors <c>web-ui/format.ts</c> and <c>android/BoardSettingsScreen.kt</c>.
/// </summary>
public static class RelayHelper
{
    /// <summary>
    /// Returns visible relay indices: relays 0–2, plus 3–10 when Tracker 2 is enabled,
    /// plus 11–18 when Tracker 1 is enabled (both require <see cref="GateTrackerDto.Enabled"/>).
    /// </summary>
    // Returns visible relay indices: 0-7 on 1812, or Series-30 Tracker expansion relays.
    public static IReadOnlyList<int> GetTrackerRelays(GateTrackerDto? tracker, string? systemFamily = null)
    {
        if (SystemFamilies.IsSeries1812(systemFamily))
        {
            return [0, 1, 2, 3, 4, 5, 6, 7];
        }

        var relays = new List<int>(19) { 0, 1, 2 };

        if (tracker is { Enabled: true })
        {
            if (tracker.Tracker2)
            {
                for (var r = 3; r <= 10; r++)
                {
                    relays.Add(r);
                }
            }

            if (tracker.Tracker1)
            {
                for (var r = 11; r <= 18; r++)
                {
                    relays.Add(r);
                }
            }
        }

        return relays;
    }

    /// <summary>
    /// Returns openable relay indices: <see cref="GetTrackerRelays"/> minus any active Tracker command relays
    /// (relay 2 when Tracker 2 is enabled, relay 1 when Tracker 1 is enabled).
    /// </summary>
    // Returns server-provided openable relay indices when present; otherwise computes from Tracker/family rules.
    public static IReadOnlyList<int> GetOpenableRelays(
        IReadOnlyList<int>? serverOpenableRelays,
        GateTrackerDto? tracker,
        string? systemFamily = null) =>
        serverOpenableRelays is not null
            ? serverOpenableRelays
            : GetOpenableRelays(tracker, systemFamily);


    // Returns openable relay indices: 0-7 on 1812, or Series-30 Tracker relays minus command relays.
    public static IReadOnlyList<int> GetOpenableRelays(GateTrackerDto? tracker, string? systemFamily = null)
    {
        var all = GetTrackerRelays(tracker, systemFamily);
        if (SystemFamilies.IsSeries1812(systemFamily)
            || tracker is not { Enabled: true }
            || (!tracker.Tracker1 && !tracker.Tracker2))
        {
            return all;
        }

        var openable = new List<int>(all.Count);
        foreach (var relay in all)
        {
            if (!IsTrackerCommandRelay(relay, tracker, systemFamily))
            {
                openable.Add(relay);
            }
        }

        return openable;
    }

    // Returns true when relay is a Series-30 Tracker command relay; always false on 1812.
    public static bool IsTrackerCommandRelay(int relay, GateTrackerDto? tracker, string? systemFamily = null) =>
        !SystemFamilies.IsSeries1812(systemFamily)
        && tracker is { Enabled: true }
        && ((relay == 2 && tracker.Tracker2) || (relay == 1 && tracker.Tracker1));

    // Returns a note explaining why a Series-30 Tracker command relay cannot be held open directly.
    public static string GetTrackerCommandNote(int relay, GateTrackerDto? tracker, string? systemFamily = null)
    {
        if (SystemFamilies.IsSeries1812(systemFamily) || tracker is not { Enabled: true })
        {
            return string.Empty;
        }

        if (relay == 1 && tracker.Tracker1)
        {
            return "Tracker command relay (relays 11-18)";
        }

        if (relay == 2 && tracker.Tracker2)
        {
            return "Tracker command relay (relays 3-10)";
        }

        return string.Empty;
    }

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
