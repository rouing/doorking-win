using System.Globalization;
using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>
/// Maps DoorKing card/transmitter numbers to human-readable device names using configured Device Association ranges.
/// Mirrors <c>api/src/shared.ts</c>.
/// </summary>
public static class DeviceAssociationHelper
{
    /// <summary>
    /// Default DoorKing device association range used when no custom ranges are configured for a gate.
    /// </summary>
    public static IReadOnlyList<DeviceRangeDto> DefaultRanges { get; } =
    [
        new DeviceRangeDto { Name = "Cards", From = "00000", To = "65535" },
    ];

    /// <summary>
    /// Parses <paramref name="cardNumber"/> as a numeric card/device ID and returns the first matching
    /// range's <see cref="DeviceRangeDto.Name"/> (falling back to <see cref="DefaultRanges"/> when
    /// <paramref name="ranges"/> is null or empty), or <c>"Card"</c> when no range matches.
    /// </summary>
    public static string GetDeviceName(IReadOnlyList<DeviceRangeDto>? ranges, string? cardNumber)
    {
        if (string.IsNullOrWhiteSpace(cardNumber)
            || !long.TryParse(cardNumber.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericCard))
        {
            return "Card";
        }

        var effectiveRanges = ranges is { Count: > 0 } ? ranges : DefaultRanges;
        foreach (var range in effectiveRanges)
        {
            if (range is null)
            {
                continue;
            }

            if (long.TryParse((range.From ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var from)
                && long.TryParse((range.To ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var to)
                && numericCard >= from
                && numericCard <= to)
            {
                return string.IsNullOrWhiteSpace(range.Name) ? "Card" : range.Name.Trim();
            }
        }

        return "Card";
    }
}
