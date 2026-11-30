using System.Text.RegularExpressions;
using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>
/// Detects whether a DoorKing gate's LCD panel uses the 8-Line or 2-Line (single line) display layout.
/// Mirrors <c>web-ui/settings/RelaysDisplay.tsx</c> and <c>android/BoardSettingsScreen.kt</c>.
/// </summary>
public static partial class DisplayModeHelper
{
    public const string TwoLineGroupName = "Display (single line)";
    public const string EightLineGroupName = "Display (8 line)";

    private static readonly Dictionary<string, string> FactoryDisplayDefaults = new(StringComparer.Ordinal)
    {
        ["displayLine1"] = "this space is",
        ["displayLine2"] = "for your user",
        ["displayLine3"] = "programmable",
        ["displayLine4"] = "message",
        ["displayLine5"] = "use a-z to find name",
        ["displayLine6"] = "or number-enter code",
        ["displayLine7"] = "or push call-if busy",
        ["displayLine8"] = "press # - try again.",
        ["systemInstruction"] = "push a-z to find name or no. enter code or push call",
    };

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    /// <summary>
    /// Returns <see langword="true"/> when the 8-Line LCD display group should be preferred over the 2-Line group,
    /// ignoring DoorKing factory placeholder defaults before falling back to non-blank field counts.
    /// </summary>
    public static bool PreferEightLineDisplay(IReadOnlyList<GateSettingRowDto>? fields)
    {
        if (fields is null || fields.Count == 0)
        {
            return false;
        }

        var twoLineCustom = 0;
        var eightLineCustom = 0;
        var twoLineNonBlank = 0;
        var eightLineNonBlank = 0;

        foreach (var field in fields)
        {
            if (field is null)
            {
                continue;
            }

            if (string.Equals(field.Group, TwoLineGroupName, StringComparison.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(field.Value))
                {
                    twoLineNonBlank++;
                    if (IsCustomizedDisplayField(field))
                    {
                        twoLineCustom++;
                    }
                }
            }
            else if (string.Equals(field.Group, EightLineGroupName, StringComparison.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(field.Value))
                {
                    eightLineNonBlank++;
                    if (IsCustomizedDisplayField(field))
                    {
                        eightLineCustom++;
                    }
                }
            }
        }

        if (twoLineCustom > 0 && eightLineCustom == 0)
        {
            return false;
        }

        if (eightLineCustom > 0 && twoLineCustom == 0)
        {
            return true;
        }

        if (eightLineCustom > twoLineCustom)
        {
            return true;
        }

        if (twoLineCustom > 0)
        {
            return false;
        }

        return twoLineNonBlank == 0 && eightLineNonBlank > 0;
    }

    private static bool IsCustomizedDisplayField(GateSettingRowDto field)
    {
        var normalized = WhitespaceRegex().Replace((field.Value ?? string.Empty).Trim().ToLowerInvariant(), " ");
        if (normalized.Length == 0)
        {
            return false;
        }

        return !FactoryDisplayDefaults.TryGetValue(field.Key, out var factoryDefault)
            || !string.Equals(normalized, factoryDefault, StringComparison.Ordinal);
    }
}
