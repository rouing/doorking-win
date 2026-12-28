using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>
/// Display formatters for connected AI and voice client sessions.
/// </summary>
public static class AiClientFormatting
{
    public static string FormatRelaySummary(IReadOnlyList<AiClientGateRelaysDto>? summary)
    {
        if (summary is not { Count: > 0 })
        {
            return string.Empty;
        }

        var gatesWithRelays = summary.Where(g => g.Relays is { Count: > 0 }).ToList();
        if (gatesWithRelays.Count == 0)
        {
            return string.Empty;
        }

        var showGatePrefix = gatesWithRelays.Count > 1;
        var parts = new List<string>(gatesWithRelays.Count);
        foreach (var gate in gatesWithRelays)
        {
            var relayList = string.Join(
                ", ",
                gate.Relays.Select(r => RelayHelper.GetRelayLabel(r.Relay, null, r.Name)));

            if (!showGatePrefix)
            {
                parts.Add(relayList);
                continue;
            }

            var gateLabel = !string.IsNullOrWhiteSpace(gate.SiteName)
                ? gate.SiteName.Trim()
                : gate.Phone?.Trim() ?? string.Empty;
            parts.Add(string.IsNullOrEmpty(gateLabel) ? relayList : $"{gateLabel}: {relayList}");
        }

        return string.Join(" · ", parts);
    }
}
