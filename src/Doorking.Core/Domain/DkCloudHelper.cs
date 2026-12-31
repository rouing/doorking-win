using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>DK Cloud gating, send-availability, and job recovery decisions.</summary>
public enum CloudRecoveryKind
{
    None,
    BoardChangedOutOfBand,
    Overwrite,
    Retry,
    RepairInPortal,
    CheckPull,
}

/// <summary>Shared DK Cloud contract logic kept in Core (no WinUI dependency).</summary>
public static class DkCloudHelper
{
    public const string ClockWarningNote =
        "The next DK Cloud send is a full transfer that will also set the gate's clock.";

    public const string LeaveSupportedConnTypeWarning =
        "Changing to this connection type turns DK Cloud off for this gate.";

    public const string LockedDisplayLineFallbackTooltip =
        "Managed through DK Cloud or locked by this gate's profile.";

    public const string PortalReconcileSummary =
        "The last DK Cloud send did not finish.";

    public const string PortalReconcileConfirmText =
        "Send again to finish it?";

    public const string ResetKeepsPendingNote =
        "Your pending DK Cloud send or Tracker settings will stay.";

    public static bool CanEnableOrDiscoverDkCloud(TransportsInfo? transports, GateCapabilities? capabilities) =>
        transports?.CloudWebEnabled == true && capabilities?.SupportsDkCloud == true;

    /// <summary>Preselects an entry system only when exactly one discovered system matches.</summary>
    public static string? GetPreselectedSystemId(IReadOnlyList<DkCloudDiscoverSystemDto>? systems)
    {
        if (systems is null || systems.Count == 0)
        {
            return null;
        }

        string? match = null;
        foreach (var system in systems)
        {
            if (!system.Matched)
            {
                continue;
            }

            if (match is not null)
            {
                return null;
            }

            match = system.Id;
        }

        return match;
    }

    public static bool CanOfferSend(
        bool edited,
        bool portalReconcilePending,
        bool nonBinaryPending,
        int undecidedConflictCount) =>
        (edited || portalReconcilePending || nonBinaryPending) && undecidedConflictCount == 0;

    public static bool CanOfferReset(bool exists, bool edited, int undecidedConflictCount) =>
        exists && (edited || undecidedConflictCount > 0);

    /// <summary>
    /// Resolves the recovery action to offer for a failed job.
    /// Existing <c>BOARD_CHANGED_OUT_OF_BAND</c> stays unchanged; DK Cloud failures branch on <c>recovery</c>.
    /// </summary>
    public static CloudRecoveryKind GetRecoveryKind(JobDto? job, bool isAdmin)
    {
        if (job is null || !string.Equals(job.State, "failed", StringComparison.OrdinalIgnoreCase))
        {
            return CloudRecoveryKind.None;
        }

        if (string.Equals(job.ErrorCode, JobErrorCodes.BoardChangedOutOfBand, StringComparison.Ordinal))
        {
            return CloudRecoveryKind.BoardChangedOutOfBand;
        }

        return CloudRecoveryActions.Normalize(job.Recovery) switch
        {
            CloudRecoveryActions.Overwrite => isAdmin ? CloudRecoveryKind.Overwrite : CloudRecoveryKind.None,
            CloudRecoveryActions.Retry => isAdmin ? CloudRecoveryKind.Retry : CloudRecoveryKind.None,
            CloudRecoveryActions.RepairInPortal => CloudRecoveryKind.RepairInPortal,
            CloudRecoveryActions.CheckPull => CloudRecoveryKind.CheckPull,
            _ => CloudRecoveryKind.None,
        };
    }

    public static string FormatSendBlocker(string? label, string? message)
    {
        var trimmedLabel = label?.Trim();
        var trimmedMessage = message?.Trim();
        if (!string.IsNullOrEmpty(trimmedLabel) && !string.IsNullOrEmpty(trimmedMessage))
        {
            return $"{trimmedLabel}: {trimmedMessage}";
        }

        return !string.IsNullOrEmpty(trimmedMessage) ? trimmedMessage : trimmedLabel ?? "Send blocked.";
    }

    public static string FormatConflictItem(string? kind, string? directoryCode, IReadOnlyList<string>? fields)
    {
        var normalizedKind = string.IsNullOrWhiteSpace(kind) ? "Item" : kind.Trim();
        var code = string.IsNullOrWhiteSpace(directoryCode) ? null : directoryCode.Trim();
        var fieldList = fields is { Count: > 0 } ? string.Join(", ", fields) : null;

        if (code is not null && fieldList is not null)
        {
            return $"{normalizedKind} {code}: {fieldList}";
        }

        if (code is not null)
        {
            return $"{normalizedKind} {code}";
        }

        return fieldList is not null ? $"{normalizedKind}: {fieldList}" : normalizedKind;
    }

    public static string FormatDiscoverSystemLabel(DkCloudDiscoverSystemDto system)
    {
        ArgumentNullException.ThrowIfNull(system);
        var name = string.IsNullOrWhiteSpace(system.Name) ? system.Id : system.Name.Trim();
        var suffix = string.IsNullOrWhiteSpace(system.SystemPhone) ? string.Empty : $" ({system.SystemPhone.Trim()})";
        var matched = system.Matched ? " - Matched" : string.Empty;
        return $"{name}{suffix}{matched}";
    }
}
