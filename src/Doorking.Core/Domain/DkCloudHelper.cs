using System.Globalization;
using Doorking.Core.Models;

namespace Doorking.Core.Domain;

/// <summary>Shared conditional wording for Send and Overwrite confirmation dialogs.</summary>
public sealed record SendSummaryCopyText(
    string ClockWarning,
    string PhysicalGate,
    string PostSendCheck,
    string OverrideHistory,
    string CloudOverwrite);

/// <summary>Evaluated timed DK Cloud account fence state for a <see cref="SendPreviewDto"/>.</summary>
public sealed record SendDialogFenceState(
    string? FenceLabel,
    DateTimeOffset? ActiveFenceUntil,
    IReadOnlyList<SendBlockerDto> SendBlockers,
    bool ActionDisabled);

/// <summary>Mapped UI recovery instruction and button state for a failed job.</summary>
public sealed record JobRecoveryView(
    bool ShowOverwrite,
    bool ShowRetry,
    bool RetryDisabled,
    bool ShowPortalLink,
    bool ShowPull,
    bool PullDisabled,
    string Instruction,
    IReadOnlyList<CloudConflictItemDto> Conflicts,
    DateTimeOffset? ActiveFenceUntil);

/// <summary>Shared DK Cloud contract logic kept in Core (no WinUI dependency).</summary>
public static class DkCloudHelper
{
    public const string CheckGateFirstBannerText =
        "The last send was not completed. The gate is read first; your changes are sent only if they are still missing.";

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

    /// <summary>Returns the local short time label (e.g. "5:32 PM") while the fence is strictly in the future.</summary>
    public static string? ActiveAccountFenceLabel(string? accountFenceUntil, DateTimeOffset? now = null)
    {
        if (!TryParseFenceTimestamp(accountFenceUntil, out var fence))
        {
            return null;
        }

        return fence > (now ?? DateTimeOffset.UtcNow) ? FormatLocalShortTime(fence) : null;
    }

    /// <summary>Plain-English notice shown while an active DK Cloud account fence blocks sending and pulling.</summary>
    public static string AccountFenceMessage(string localTime) =>
        $"The last send may still be running. You can send again or pull residents at {localTime}.";

    /// <summary>Formats a job heading based on its kind, status, and <c>sendResult</c>.</summary>
    public static string FormatJobTitle(string? what, string? state, string? sendResult = null)
    {
        var w = (what ?? string.Empty).Trim().ToLowerInvariant();
        var normalizedState = (state ?? string.Empty).Trim().ToLowerInvariant();

        if (normalizedState == "done")
        {
            return w switch
            {
                "transactions" => "Transactions pulled",
                "residents" => "Residents pulled",
                "send" => sendResult == JobSendResults.EarlierSendArrived
                    ? "The last send had arrived. Nothing more to send."
                    : "Sent to gate",
                _ => "Gate job complete",
            };
        }

        if (normalizedState == "failed")
        {
            if (sendResult == JobSendResults.EarlierSendArrivedChangesLeft)
            {
                return "The last send had arrived. Changes are still waiting.";
            }

            if (sendResult == JobSendResults.StoppedBeforeSend)
            {
                return "Nothing was sent";
            }
        }

        return w switch
        {
            "transactions" => "Pulling transactions",
            "residents" => "Pulling residents",
            "send" => "Sending to gate",
            _ => string.IsNullOrEmpty(w) ? "Gate connection" : $"Gate job ({what!.Trim()})",
        };
    }

    /// <summary>Shared conditional wording for Send and Overwrite confirmation dialogs.</summary>
    public static SendSummaryCopyText SendSummaryCopy(bool checkGateFirst = false) =>
        checkGateFirst
            ? new SendSummaryCopyText(
                ClockWarning: "If the changes are sent, this is a full transfer and will also set the gate's clock.",
                PhysicalGate: "If the changes are sent, this changes the physical gate.",
                PostSendCheck: "If the changes are sent, a residents pull runs afterwards to verify the gate holds these changes.",
                OverrideHistory: "If the changes are sent, this override is recorded in History.",
                CloudOverwrite: "If the changes are sent, overwriting replaces those changes with this app's copy.")
            : new SendSummaryCopyText(
                ClockWarning: "This send is a full transfer and will also set the gate's clock.",
                PhysicalGate: "This changes the physical gate.",
                PostSendCheck: "A residents pull runs afterwards to verify the gate holds these changes.",
                OverrideHistory: "This override is recorded in History.",
                CloudOverwrite: "Overwriting replaces those changes with this app's copy.");

    /// <summary>
    /// Evaluates a <see cref="SendPreviewDto"/>'s timed DK Cloud account fence.
    /// Strips <c>CLOUD_OPERATION_FENCED</c> from displayed blockers only when <c>accountFenceUntil</c>
    /// parses as a valid ISO timestamp; fails closed otherwise.
    /// </summary>
    public static SendDialogFenceState ResolveSendDialogFence(SendPreviewDto preview, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var hasValidFence = TryParseFenceTimestamp(preview.AccountFenceUntil, out var parsedFence);
        var effectiveNow = now ?? DateTimeOffset.UtcNow;
        var activeFence = hasValidFence && parsedFence > effectiveNow ? parsedFence : (DateTimeOffset?)null;
        var fenceLabel = activeFence is not null ? FormatLocalShortTime(activeFence.Value) : null;
        var rawBlockers = preview.SendBlockers ?? [];
        var sendBlockers = hasValidFence
            ? rawBlockers.Where(static b => !string.Equals(b.Code, JobErrorCodes.CloudOperationFenced, StringComparison.Ordinal)).ToList()
            : rawBlockers.ToList();
        var actionDisabled = !string.IsNullOrWhiteSpace(preview.BridgeUnsafeSection)
            || sendBlockers.Count > 0
            || fenceLabel is not null;
        return new SendDialogFenceState(fenceLabel, activeFence, sendBlockers, actionDisabled);
    }

    /// <summary>Maps a failed job's <c>recovery</c> action or <c>sendResult</c> to UI instruction and button state.</summary>
    public static JobRecoveryView? ResolveJobRecovery(JobDto? job, bool isAdmin, DateTimeOffset? now = null)
    {
        if (job is null
            || !string.Equals(job.State, "failed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(job.ErrorCode, JobErrorCodes.BoardChangedOutOfBand, StringComparison.Ordinal))
        {
            return null;
        }

        if (job.SendResult == JobSendResults.EarlierSendArrivedChangesLeft)
        {
            return new JobRecoveryView(
                ShowOverwrite: false,
                ShowRetry: isAdmin,
                RetryDisabled: false,
                ShowPortalLink: false,
                ShowPull: false,
                PullDisabled: false,
                Instruction: isAdmin ? string.Empty : "Ask a gate admin to check the remaining changes and send again.",
                Conflicts: [],
                ActiveFenceUntil: null);
        }

        var recovery = CloudRecoveryActions.Normalize(job.Recovery);
        if (recovery is null)
        {
            return null;
        }

        var conflicts = job.Conflicts ?? [];

        switch (recovery)
        {
            case CloudRecoveryActions.Overwrite:
                return new JobRecoveryView(
                    ShowOverwrite: isAdmin,
                    ShowRetry: false,
                    RetryDisabled: false,
                    ShowPortalLink: false,
                    ShowPull: false,
                    PullDisabled: false,
                    Instruction: isAdmin
                        ? "Changes were made in DK Cloud. Overwriting replaces them and sets the gate clock."
                        : "Changes were made in DK Cloud. Ask a gate admin to review and overwrite if needed.",
                    Conflicts: conflicts,
                    ActiveFenceUntil: null);

            case CloudRecoveryActions.Retry:
                return new JobRecoveryView(
                    ShowOverwrite: false,
                    ShowRetry: isAdmin,
                    RetryDisabled: false,
                    ShowPortalLink: false,
                    ShowPull: false,
                    PullDisabled: false,
                    Instruction: isAdmin
                        ? "Send again to finish applying the changes."
                        : "Ask a gate admin to send again.",
                    Conflicts: conflicts,
                    ActiveFenceUntil: null);

            case CloudRecoveryActions.RepairInPortal:
                return new JobRecoveryView(
                    ShowOverwrite: false,
                    ShowRetry: false,
                    RetryDisabled: false,
                    ShowPortalLink: true,
                    ShowPull: false,
                    PullDisabled: false,
                    Instruction: "Fix this item in DK Cloud, then send again. There is no overwrite option.",
                    Conflicts: conflicts,
                    ActiveFenceUntil: null);

            case CloudRecoveryActions.CheckPull:
                {
                    if (string.Equals(job.ErrorCode, JobErrorCodes.CloudPartialApply, StringComparison.Ordinal))
                    {
                        return new JobRecoveryView(
                            ShowOverwrite: false,
                            ShowRetry: false,
                            RetryDisabled: false,
                            ShowPortalLink: false,
                            ShowPull: true,
                            PullDisabled: false,
                            Instruction: "Pull residents to check what the gate holds before sending.",
                            Conflicts: conflicts,
                            ActiveFenceUntil: null);
                    }

                    var effectiveNow = now ?? DateTimeOffset.UtcNow;
                    var hasValidFence = TryParseFenceTimestamp(job.AccountFenceUntil, out var parsedFence);
                    if (hasValidFence && parsedFence > effectiveNow)
                    {
                        return new JobRecoveryView(
                            ShowOverwrite: false,
                            ShowRetry: isAdmin,
                            RetryDisabled: true,
                            ShowPortalLink: false,
                            ShowPull: true,
                            PullDisabled: true,
                            Instruction: AccountFenceMessage(FormatLocalShortTime(parsedFence)),
                            Conflicts: conflicts,
                            ActiveFenceUntil: parsedFence);
                    }

                    var fenceOver = hasValidFence && parsedFence <= effectiveNow;
                    return new JobRecoveryView(
                        ShowOverwrite: false,
                        ShowRetry: isAdmin && fenceOver,
                        RetryDisabled: false,
                        ShowPortalLink: false,
                        ShowPull: true,
                        PullDisabled: false,
                        Instruction: isAdmin && fenceOver
                            ? "It is not known whether the gate received the change. Send again reads the gate first, or pull residents to check what the gate holds."
                            : "It is not known whether the gate received the change. Pull residents to check what the gate holds.",
                        Conflicts: conflicts,
                        ActiveFenceUntil: null);
                }

            default:
                return null;
        }
    }

    private static string FormatLocalShortTime(DateTimeOffset timestamp) =>
        TimeZoneInfo.ConvertTime(timestamp, TimeZoneInfo.Local)
            .ToString("t", CultureInfo.CurrentCulture)
            .Replace('\u202F', ' ');

    private static readonly string[] IsoFenceFormats =
    [
        "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.fK",
        "yyyy-MM-dd'T'HH:mm:ss.ffK",
        "yyyy-MM-dd'T'HH:mm:ss.fffK",
        "yyyy-MM-dd'T'HH:mm:ss.ffffK",
        "yyyy-MM-dd'T'HH:mm:ss.fffffK",
        "yyyy-MM-dd'T'HH:mm:ss.ffffffK",
        "yyyy-MM-dd'T'HH:mm:ss.fffffffK",
    ];

    private static bool TryParseFenceTimestamp(string? value, out DateTimeOffset parsed)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            parsed = default;
            return false;
        }

        var trimmed = value.Trim();
        var hasExplicitOffset = trimmed.EndsWith('Z')
            || (trimmed.Length >= 6
                && trimmed[^6] is '+' or '-'
                && char.IsAsciiDigit(trimmed[^5])
                && char.IsAsciiDigit(trimmed[^4])
                && trimmed[^3] == ':'
                && char.IsAsciiDigit(trimmed[^2])
                && char.IsAsciiDigit(trimmed[^1]));
        if (!hasExplicitOffset)
        {
            parsed = default;
            return false;
        }

        return DateTimeOffset.TryParseExact(
            trimmed,
            IsoFenceFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out parsed);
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
