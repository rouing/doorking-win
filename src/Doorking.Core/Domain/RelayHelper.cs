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
    public static IReadOnlyList<int> GetTrackerRelays(GateTrackerDto? tracker)
    {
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
    public static IReadOnlyList<int> GetOpenableRelays(GateTrackerDto? tracker)
    {
        var all = GetTrackerRelays(tracker);
        if (tracker is not { Enabled: true } || (!tracker.Tracker1 && !tracker.Tracker2))
        {
            return all;
        }

        var openable = new List<int>(all.Count);
        foreach (var relay in all)
        {
            if (!IsTrackerCommandRelay(relay, tracker))
            {
                openable.Add(relay);
            }
        }

        return openable;
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="relay"/> is acting as a Tracker command relay
    /// (relay 2 for Tracker 2, or relay 1 for Tracker 1) and therefore cannot be held open directly.
    /// </summary>
    public static bool IsTrackerCommandRelay(int relay, GateTrackerDto? tracker) =>
        tracker is { Enabled: true }
        && ((relay == 2 && tracker.Tracker2) || (relay == 1 && tracker.Tracker1));

    /// <summary>
    /// Returns a human-readable explanation when <paramref name="relay"/> is a Tracker command relay,
    /// or an empty string otherwise.
    /// </summary>
    public static string GetTrackerCommandNote(int relay, GateTrackerDto? tracker)
    {
        if (tracker is not { Enabled: true })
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
