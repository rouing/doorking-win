using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>
/// Builds minimal changed-only <see cref="ResidentEditRequest"/> payloads for resident/device edits
/// so untouched or dormant server fields (such as orphan Series 30 area codes, Series 1812 dormant
/// phones on slots 01..23 / dev-51..dev-100, and orphan 1812 device types) are omitted instead of wiped.
/// </summary>
public static class ResidentEditDiffBuilder
{
    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="entryCode"/> must be validated for exact
    /// digit length: always on create, and on edit only when changed from the stored value.
    /// </summary>
    public static bool ShouldValidateEntryCode(ResidentRowDto? existing, string? entryCode)
    {
        if (existing is null)
        {
            return true;
        }

        var next = (entryCode ?? string.Empty).Trim();
        var prev = (existing.EntryCode ?? string.Empty).Trim();
        return !string.Equals(next, prev, StringComparison.Ordinal);
    }

    /// <summary>
    /// Compares <paramref name="edited"/> against the opened Series 30 <paramref name="existing"/> row
    /// and returns a request carrying only changed fields, or <see langword="null"/> when nothing changed.
    /// </summary>
    public static ResidentEditRequest? BuildSeries30Update(ResidentRowDto existing, ResidentEditRequest edited)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(edited);

        var hasChanges = false;
        var patch = new ResidentEditRequest();

        var nextName = (edited.Name ?? string.Empty).Trim();
        var prevName = (existing.Name ?? string.Empty).Trim();
        if (!string.Equals(nextName, prevName, StringComparison.Ordinal))
        {
            patch.Name = nextName;
            hasChanges = true;
        }

        var nextType = (edited.Type ?? "Resident").Trim();
        var prevType = (existing.Type ?? "Resident").Trim();
        if (!string.Equals(nextType, prevType, StringComparison.OrdinalIgnoreCase))
        {
            patch.Type = nextType;
            patch.Vendor = edited.Vendor ?? string.Equals(nextType, "Vendor", StringComparison.OrdinalIgnoreCase);
            hasChanges = true;
        }

        if (edited.Hidden is bool nextHidden && nextHidden != existing.Hidden)
        {
            patch.Hidden = nextHidden;
            hasChanges = true;
        }

        var nextAreaCode = (edited.AreaCode ?? string.Empty).Trim();
        var prevAreaCode = (existing.AreaCode ?? string.Empty).Trim();
        if (!string.Equals(nextAreaCode, prevAreaCode, StringComparison.Ordinal))
        {
            patch.AreaCode = nextAreaCode;
            hasChanges = true;
        }

        var nextPhone = (edited.Phone ?? string.Empty).Trim();
        var prevPhone = (existing.Phone ?? string.Empty).Trim();
        if (!string.Equals(nextPhone, prevPhone, StringComparison.Ordinal))
        {
            patch.Phone = nextPhone;
            hasChanges = true;
        }

        var nextEntryCode = (edited.EntryCode ?? string.Empty).Trim();
        var prevEntryCode = (existing.EntryCode ?? string.Empty).Trim();
        if (!string.Equals(nextEntryCode, prevEntryCode, StringComparison.Ordinal))
        {
            patch.EntryCode = nextEntryCode;
            hasChanges = true;
        }

        if (edited.Cards is not null)
        {
            var prevCards = existing.Cards ?? [];
            if (!AreStringListsEqual(edited.Cards, prevCards, StringComparer.OrdinalIgnoreCase))
            {
                patch.Cards = [.. edited.Cards];
                hasChanges = true;
            }
        }

        var nextEmail = NormalizeOptionalText(edited.Email);
        var prevEmail = NormalizeOptionalText(existing.Email);
        if (!string.Equals(nextEmail, prevEmail, StringComparison.Ordinal))
        {
            patch.Email = nextEmail ?? string.Empty;
            hasChanges = true;
        }

        var nextIsVendor = string.Equals(nextType, "Vendor", StringComparison.OrdinalIgnoreCase);
        if (!nextIsVendor && edited.PortalEnabled is bool nextPortal && nextPortal != (existing.PortalEnabled == true))
        {
            patch.PortalEnabled = nextPortal;
            hasChanges = true;
        }

        var nextNote = NormalizeOptionalText(edited.Note);
        var prevNote = NormalizeOptionalText(existing.Note);
        if (!string.Equals(nextNote, prevNote, StringComparison.Ordinal))
        {
            patch.Note = nextNote ?? string.Empty;
            hasChanges = true;
        }

        return hasChanges ? patch : null;
    }

    /// <summary>
    /// Compares <paramref name="edited"/> against the opened Series 1812 <paramref name="existing"/> row
    /// and returns a request carrying only changed fields, or <see langword="null"/> when nothing changed.
    /// On slots where phone numbers are dormant (<paramref name="phoneAllowed"/> is <see langword="false"/>),
    /// <see cref="ResidentEditRequest.Phone"/> is always omitted so stored dormant values are preserved.
    /// </summary>
    public static ResidentEditRequest? BuildSeries1812Update(
        ResidentRowDto existing,
        ResidentEditRequest edited,
        bool phoneAllowed)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(edited);

        var hasChanges = false;
        var patch = new ResidentEditRequest();

        var nextName = (edited.Name ?? string.Empty).Trim();
        var prevName = (existing.Name ?? string.Empty).Trim();
        if (!string.Equals(nextName, prevName, StringComparison.Ordinal))
        {
            patch.Name = nextName;
            hasChanges = true;
        }

        if (phoneAllowed)
        {
            var nextPhone = (edited.Phone ?? string.Empty).Trim();
            var prevPhone = (existing.Phone ?? string.Empty).Trim();
            if (!string.Equals(nextPhone, prevPhone, StringComparison.Ordinal))
            {
                patch.Phone = nextPhone;
                hasChanges = true;
            }
        }

        var nextDevType = (edited.DevType ?? string.Empty).Trim();
        var prevDevType = (existing.DevType ?? string.Empty).Trim();
        var nextDeviceNumber = (edited.DeviceNumber ?? string.Empty).Trim();
        var prevDeviceNumber = (existing.DeviceNumber ?? string.Empty).Trim();
        var devTypeChanged = !string.Equals(nextDevType, prevDevType, StringComparison.OrdinalIgnoreCase);
        var devNumberChanged = !string.Equals(nextDeviceNumber, prevDeviceNumber, StringComparison.Ordinal);
        if (devTypeChanged || devNumberChanged)
        {
            patch.DevType = nextDevType;
            patch.DeviceNumber = nextDeviceNumber;
            hasChanges = true;
        }

        if (edited.TimeZones is not null)
        {
            var prevZones = existing.TimeZones ?? [];
            if (!AreSortedIntSetsEqual(edited.TimeZones, prevZones))
            {
                patch.TimeZones = [.. edited.TimeZones];
                hasChanges = true;
            }
        }

        var nextRelayMode = string.IsNullOrWhiteSpace(edited.RelayMode) ? "momentary" : edited.RelayMode.Trim().ToLowerInvariant();
        var prevRelayMode = string.IsNullOrWhiteSpace(existing.RelayMode) ? "momentary" : existing.RelayMode.Trim().ToLowerInvariant();
        if (!string.Equals(nextRelayMode, prevRelayMode, StringComparison.OrdinalIgnoreCase))
        {
            patch.RelayMode = nextRelayMode;
            hasChanges = true;
        }

        var deviceOnly = existing.DeviceOnly == true || edited.DeviceOnly == true;
        if (!deviceOnly)
        {
            var nextEmail = NormalizeOptionalText(edited.Email);
            var prevEmail = NormalizeOptionalText(existing.Email);
            if (!string.Equals(nextEmail, prevEmail, StringComparison.Ordinal))
            {
                patch.Email = nextEmail ?? string.Empty;
                hasChanges = true;
            }

            if (edited.PortalEnabled is bool nextPortal && nextPortal != (existing.PortalEnabled == true))
            {
                patch.PortalEnabled = nextPortal;
                hasChanges = true;
            }
        }

        var nextNote = NormalizeOptionalText(edited.Note);
        var prevNote = NormalizeOptionalText(existing.Note);
        if (!string.Equals(nextNote, prevNote, StringComparison.Ordinal))
        {
            patch.Note = nextNote ?? string.Empty;
            hasChanges = true;
        }

        return hasChanges ? patch : null;
    }

    private static string? NormalizeOptionalText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }

    private static bool AreStringListsEqual(
        IReadOnlyList<string> left,
        IReadOnlyList<string> right,
        StringComparer comparer)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!comparer.Equals(left[i].Trim(), right[i].Trim()))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreSortedIntSetsEqual(IReadOnlyList<int> left, IReadOnlyList<int> right)
    {
        var leftSorted = left.Distinct().Order().ToArray();
        var rightSorted = right.Distinct().Order().ToArray();
        return leftSorted.SequenceEqual(rightSorted);
    }
}
