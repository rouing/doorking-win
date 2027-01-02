using System.Globalization;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Doorking.WinUI.Helpers;

public static class XamlHelpers
{
    private static readonly DependencyProperty IsSyntheticComboItemProperty = DependencyProperty.RegisterAttached(
        "IsSyntheticComboItem",
        typeof(bool),
        typeof(XamlHelpers),
        new PropertyMetadata(false));

    private static int FindComboIndexByTag(ComboBox combo, string? tag)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem { Tag: string itemTag }
                && string.Equals(itemTag, tag, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    public static void SelectComboByTag(ComboBox combo, string? tag, int fallbackIndex = -1)
    {
        var idx = FindComboIndexByTag(combo, tag);
        if (idx >= 0)
        {
            combo.SelectedIndex = idx;
            return;
        }

        if (fallbackIndex >= 0 && fallbackIndex < combo.Items.Count)
        {
            combo.SelectedIndex = fallbackIndex;
        }
    }

    /// <summary>
    /// Selects the item whose string <c>Tag</c> matches <paramref name="tag"/>; removes any stale
    /// synthetic item for a different tag, and when non-empty and unlisted appends a synthetic item
    /// labeled <c>"{tag} (stored)"</c> and selects it so saves never overwrite it.
    /// </summary>
    public static void SelectComboByTagOrAdd(ComboBox combo, string? tag, int fallbackIndex = -1)
    {
        for (var i = combo.Items.Count - 1; i >= 0; i--)
        {
            if (combo.Items[i] is ComboBoxItem item
                && (bool)item.GetValue(IsSyntheticComboItemProperty)
                && !string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.Items.RemoveAt(i);
            }
        }

        var idx = FindComboIndexByTag(combo, tag);
        if (idx >= 0)
        {
            combo.SelectedIndex = idx;
            return;
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            var added = new ComboBoxItem { Content = $"{tag} (stored)", Tag = tag };
            added.SetValue(IsSyntheticComboItemProperty, true);
            combo.Items.Add(added);
            combo.SelectedIndex = combo.Items.Count - 1;
            return;
        }

        if (fallbackIndex >= 0 && fallbackIndex < combo.Items.Count)
        {
            combo.SelectedIndex = fallbackIndex;
        }
    }

    public static Visibility BoolToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility InvertBoolToVisibility(bool value) =>
        value ? Visibility.Collapsed : Visibility.Visible;

    public static bool Not(bool value) => !value;

    public static Visibility NonEmptyToVisibility(string? value) =>
        string.IsNullOrWhiteSpace(value) ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ZeroToVisibility(int count) =>
        count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility PositiveToVisibility(int count) =>
        count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public static bool IsPositive(int count) => count > 0;

    public static Visibility GreaterThanOneToVisibility(int count) =>
        count > 1 ? Visibility.Visible : Visibility.Collapsed;

    public static string BoolToYesNo(bool value) => value ? "Yes" : "No";

    public static ImageSource? UriToImageSource(Uri? uri) =>
        uri is null ? null : new BitmapImage(uri);

    public static Uri? TryResolveAssetUri(string assetFileName, bool isPackaged)
    {
        if (string.IsNullOrWhiteSpace(assetFileName))
        {
            return null;
        }

        var normalized = assetFileName.TrimStart('/');
        if (isPackaged)
        {
            return new Uri($"ms-appx:///Assets/{normalized}");
        }

        var path = Path.Combine(AppContext.BaseDirectory, "Assets", normalized);
        return File.Exists(path) ? new Uri(path) : null;
    }

    public static string FormatTransactionHeadline(
        string name,
        string eventType,
        string directoryCode,
        string? number) =>
        TransactionHelper.FormatHeadline(new TransactionRowDto
        {
            Name = name,
            EventType = eventType,
            DirectoryCode = directoryCode,
            Number = number,
        });

    public static string FormatTransactionTimestamp(string date, string time)
    {
        if (string.IsNullOrWhiteSpace(date))
        {
            return time;
        }

        if (string.IsNullOrWhiteSpace(time))
        {
            return date;
        }

        return $"{date} {time}";
    }

    public static string FormatCardsList(IReadOnlyList<string>? cards) =>
        cards is { Count: > 0 } ? string.Join(", ", cards) : "—";

    public static string FormatAiScopes(IReadOnlyList<string>? scopes) =>
        scopes is { Count: > 0 } ? string.Join(", ", scopes) : "Default";

    public static string FormatRelayLabel(int relay, string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? string.Format(CultureInfo.CurrentCulture, "Relay {0}", relay)
            : name;

    public static string FormatRelayNumber(int relay) =>
        string.Format(CultureInfo.CurrentCulture, "Relay {0}", relay);

    public static string FormatGateDisplayName(string? siteName, string phoneNumber) =>
        string.IsNullOrWhiteSpace(siteName) ? phoneNumber : siteName;

    public static string FormatUnitLabel(string directoryCode, string? name) =>
        string.IsNullOrWhiteSpace(name) ? $"#{directoryCode}" : $"#{directoryCode} · {name}";

    public static string FormatSendChangeSummary(string label, string change) =>
        string.IsNullOrWhiteSpace(change) ? label : $"{label} ({change})";

    public static string FormatSendBlockerSummary(SendChangeDto? change, string message) =>
        DkCloudHelper.FormatSendBlocker(change?.Label, message);

    public static string FormatCloudConflictSummary(string kind, string? directoryCode, IReadOnlyList<string>? fields) =>
        DkCloudHelper.FormatConflictItem(kind, directoryCode, fields);

    public static string FormatFallback(string? value, string? fallback) =>
        string.IsNullOrWhiteSpace(value) ? (fallback ?? string.Empty) : value;

    public static string SafeText(string? value) => value ?? string.Empty;

    public static string FormatLocalDateTime(string? iso) =>
        TimestampFormatter.FormatLocalDateTime(iso);

    public static string FormatLocalDate(string? iso) =>
        TimestampFormatter.FormatLocalDate(iso);

    public static string FormatLocalDateTimeOrFallback(string? iso, string fallback)
    {
        var formatted = TimestampFormatter.FormatLocalDateTime(iso);
        return string.IsNullOrWhiteSpace(formatted) ? fallback : formatted;
    }

    public static string FormatLocalDateOrFallback(string? iso, string fallback)
    {
        var formatted = TimestampFormatter.FormatLocalDate(iso);
        return string.IsNullOrWhiteSpace(formatted) ? fallback : formatted;
    }

    public static string FormatCount(int value) => value.ToString(CultureInfo.CurrentCulture);

    public static string FormatStringList(IReadOnlyList<string>? items, string fallback) =>
        items is { Count: > 0 } ? string.Join(", ", items) : fallback;

    public static string FormatDays(IReadOnlyList<int>? days)
    {
        if (days is null || days.Count == 0)
        {
            return "No days";
        }

        var unique = days.Where(d => d is >= 0 and <= 6).Distinct().OrderBy(d => d).ToList();
        if (unique.Count == 7)
        {
            return "Every day";
        }

        if (unique.SequenceEqual((int[])[1, 2, 3, 4, 5]))
        {
            return "Weekdays";
        }

        if (unique.SequenceEqual((int[])[0, 6]))
        {
            return "Weekends";
        }

        string[] names = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
        return string.Join(", ", unique.Select(d => names[d]));
    }

    public static string FormatScheduleActions(IReadOnlyList<string>? actions)
    {
        if (actions is null || actions.Count == 0)
        {
            return "No actions";
        }

        return string.Join(", ", actions.Select(static action => action switch
        {
            "residents" or "pull_residents" => "Pull Residents",
            "transactions" or "pull_transactions" => "Pull Transactions",
            "snapshots" or "pull_snapshots" => "Pull Snapshots",
            "send" or "send_changes" => "Send Changes",
            _ => action,
        }));
    }

    public static string FormatPullStats(int residentsCount, int cardsCount) =>
        string.Format(CultureInfo.CurrentCulture, "{0} residents · {1} cards", residentsCount, cardsCount);

    public static string FormatUnitCode(string? code) =>
        string.IsNullOrWhiteSpace(code) ? "—" : $"#{code}";

    public static string FormatResidentDisplay(string? name, string? directoryCode, string? username)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(directoryCode))
        {
            parts.Add($"#{directoryCode}");
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            parts.Add(name);
        }

        if (!string.IsNullOrWhiteSpace(username))
        {
            parts.Add($"({username})");
        }

        return parts.Count > 0 ? string.Join(" ", parts) : "Resident";
    }

    public static string FormatFieldDiff(string field, string? from, string? to)
    {
        var fromDisplay = string.IsNullOrEmpty(from) ? "(empty)" : from;
        var toDisplay = string.IsNullOrEmpty(to) ? "(empty)" : to;
        return $"{field}: {fromDisplay} → {toDisplay}";
    }

    public static StackPanel BuildChangeBlock(SendChangeDto change)
    {
        var itemStack = new StackPanel { Spacing = 4 };
        var titleBlock = new TextBlock
        {
            Text = FormatSendChangeSummary(change.Label, change.Change),
            TextWrapping = TextWrapping.Wrap,
        };
        if (Application.Current.Resources.TryGetValue("BodyStrongTextBlockStyle", out var strongStyleObj)
            && strongStyleObj is Style strongStyle)
        {
            titleBlock.Style = strongStyle;
        }

        itemStack.Children.Add(titleBlock);

        foreach (var field in change.Fields)
        {
            var fieldBlock = new TextBlock
            {
                Text = FormatFieldDiff(field.Field, field.From, field.To),
                TextWrapping = TextWrapping.Wrap,
            };
            if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var captionStyleObj)
                && captionStyleObj is Style captionStyle)
            {
                fieldBlock.Style = captionStyle;
            }

            itemStack.Children.Add(fieldBlock);
        }

        return itemStack;
    }

    public static string FormatRevertedBy(HistoryRevertedByDto? revertedBy)
    {
        if (revertedBy is null)
        {
            return string.Empty;
        }

        var localTime = TimestampFormatter.FormatLocalDateTime(revertedBy.Time);
        return string.IsNullOrWhiteSpace(localTime)
            ? $"Reverted by {revertedBy.User}"
            : $"Reverted by {revertedBy.User} on {localTime}";
    }

    public static Visibility RevertedByToVisibility(HistoryRevertedByDto? revertedBy) =>
        revertedBy is null ? Visibility.Collapsed : Visibility.Visible;

    public static bool IsPendingStatus(string? status) =>
        string.Equals(status, "pending", StringComparison.OrdinalIgnoreCase)
        || string.Equals(status, "open", StringComparison.OrdinalIgnoreCase);

    public static Visibility IsPendingToVisibility(string? status) =>
        IsPendingStatus(status) ? Visibility.Visible : Visibility.Collapsed;

    public static string FormatUnknownCardStats(int uses, int admits, int denies) =>
        string.Format(CultureInfo.CurrentCulture, "{0} uses ({1} admits, {2} denies)", uses, admits, denies);

    public static string FormatEntryCodeStats(int uses, int distinctDays, int offHoursUses) =>
        string.Format(CultureInfo.CurrentCulture, "{0} uses · {1} day(s) · {2} off-hours", uses, distinctDays, offHoursUses);

    public static string FormatAuditDayCounts(int admits, int denies) =>
        string.Format(CultureInfo.CurrentCulture, "{0} admits · {1} denies", admits, denies);

    public static string FormatConflictSummary(string? gate, string? mine)
    {
        var gateText = string.IsNullOrWhiteSpace(gate) ? "(empty)" : gate;
        var mineText = string.IsNullOrWhiteSpace(mine) ? "(empty)" : mine;
        return $"Gate: {gateText}  |  Working copy: {mineText}";
    }

    public static string FormatPrefixedLocalDateTime(string prefix, string? iso, string fallback) =>
        $"{prefix}: {FormatLocalDateTimeOrFallback(iso, fallback)}";

    public static string FormatPrefixedLocalDate(string prefix, string? iso, string fallback) =>
        $"{prefix}: {FormatLocalDateOrFallback(iso, fallback)}";

    public static string FormatGateUserContact(string? email, string? pendingEmail, string? phone)
    {
        var parts = new List<string>(2);
        var trimmedEmail = (email ?? string.Empty).Trim();
        var trimmedPending = (pendingEmail ?? string.Empty).Trim();
        var trimmedPhone = (phone ?? string.Empty).Trim();

        if (trimmedEmail.Length > 0 && trimmedPending.Length > 0)
        {
            parts.Add($"{trimmedEmail} (pending: {trimmedPending})");
        }
        else if (trimmedEmail.Length > 0)
        {
            parts.Add(trimmedEmail);
        }
        else if (trimmedPending.Length > 0)
        {
            parts.Add($"Pending email: {trimmedPending}");
        }

        if (trimmedPhone.Length > 0)
        {
            parts.Add(trimmedPhone);
        }

        return string.Join(" · ", parts);
    }

    public static string FormatSsoBadge(IReadOnlyList<string>? ssoProviders) =>
        ssoProviders is { Count: > 0 } ? $"SSO: {string.Join(", ", ssoProviders)}" : string.Empty;

    public static string FormatSsoSignInLabel(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "Continue with Single Sign-On" : $"Sign in with {name.Trim()}";

    public static string FormatSocialSignInLabel(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "Continue with Social Sign-In" : $"Continue with {name.Trim()}";

    public static string FormatSocialLinkLabel(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "Link Social Account" : $"Link {name.Trim()}";

    public static string FormatSsoModeBadge(string? ssoMode, string? providerName = null)
    {
        var mode = (ssoMode ?? "off").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(mode) || string.Equals(mode, "off", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        var modeLabel = string.Equals(mode, "required", StringComparison.Ordinal) ? "Required" : "Optional";
        var provider = (providerName ?? string.Empty).Trim();
        return provider.Length > 0 ? $"SSO: {modeLabel} ({provider})" : $"SSO: {modeLabel}";
    }

    public static string FormatIssuerHost(string? issuer)
    {
        if (string.IsNullOrWhiteSpace(issuer))
        {
            return "—";
        }

        if (Uri.TryCreate(issuer.Trim(), UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        }

        return issuer.Trim();
    }

    public static string FormatMfaCounts(int passkeyCount, int biometricKeyCount)
    {
        var passkeyLabel = passkeyCount == 1
            ? "1 passkey"
            : string.Format(CultureInfo.CurrentCulture, "{0} passkeys", passkeyCount);
        var biometricLabel = biometricKeyCount == 1
            ? "1 biometric"
            : string.Format(CultureInfo.CurrentCulture, "{0} biometrics", biometricKeyCount);
        return $"{passkeyLabel}, {biometricLabel}";
    }

    public static string FormatMfaBadge(int passkeyCount, int biometricKeyCount)
    {
        var total = passkeyCount + biometricKeyCount;
        if (total <= 0)
        {
            return "MFA: 0";
        }

        if (passkeyCount > 0 && biometricKeyCount > 0)
        {
            return $"MFA: {FormatMfaCounts(passkeyCount, biometricKeyCount)}";
        }

        if (passkeyCount > 0)
        {
            return passkeyCount == 1
                ? "MFA: 1 passkey"
                : string.Format(CultureInfo.CurrentCulture, "MFA: {0} passkeys", passkeyCount);
        }

        return biometricKeyCount == 1
            ? "MFA: 1 biometric"
            : string.Format(CultureInfo.CurrentCulture, "MFA: {0} biometrics", biometricKeyCount);
    }

    public static string FormatPortalUnits(IReadOnlyList<string>? portalUnits)
    {
        if (portalUnits is null || portalUnits.Count == 0)
        {
            return string.Empty;
        }

        var formatted = portalUnits
            .Where(static u => !string.IsNullOrWhiteSpace(u))
            .Select(static u =>
            {
                var trimmed = u.Trim();
                return trimmed.StartsWith('#') ? trimmed : $"#{trimmed}";
            })
            .ToList();

        if (formatted.Count == 0)
        {
            return string.Empty;
        }

        var prefix = formatted.Count == 1 ? "Portal unit" : "Portal units";
        return $"{prefix}: {string.Join(", ", formatted)}";
    }

    public static string FormatGateUserMeta(string? email, string? lastSignIn, IReadOnlyList<string>? ssoProviders)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(email))
        {
            parts.Add(email);
        }

        parts.Add($"SSO: {FormatStringList(ssoProviders, "Password only")}");
        parts.Add($"Last sign-in: {FormatLocalDateTimeOrFallback(lastSignIn, "Never")}");
        return string.Join(" · ", parts);
    }

    public static string FormatApiKeyMeta(string? createdAt, string? expiresAt, string? lastUsedAt, IReadOnlyList<string>? scopes)
    {
        var parts = new List<string>(4)
        {
            $"Scopes: {FormatStringList(scopes, "All role scopes")}",
            $"Created: {FormatLocalDateTimeOrFallback(createdAt, "—")}",
            $"Expires: {FormatLocalDateTimeOrFallback(expiresAt, "Never")}",
            $"Last used: {FormatLocalDateTimeOrFallback(lastUsedAt, "Never")}",
        };
        return string.Join(" · ", parts);
    }

    public static string FormatDeviceTimestamps(string? createdAt, string? lastUsedAt) =>
        $"Added: {FormatLocalDateTimeOrFallback(createdAt, "—")} · Last used: {FormatLocalDateTimeOrFallback(lastUsedAt, "Never")}";

    public static string FormatSsoIdentityMeta(string? email, string? linkedAt, string? lastUsedAt)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(email))
        {
            parts.Add(email);
        }

        parts.Add($"Linked: {FormatLocalDateTimeOrFallback(linkedAt, "—")}");
        parts.Add($"Last used: {FormatLocalDateTimeOrFallback(lastUsedAt, "Never")}");
        return string.Join(" · ", parts);
    }

    public static string FormatEmailCategoryOrKind(string? category, string? kind) =>
        !string.IsNullOrWhiteSpace(category)
            ? AlertCategories.LabelFor(category)
            : kind ?? string.Empty;

    public static string FormatAlertCategories(IReadOnlyList<string>? categories) =>
        categories is { Count: > 0 }
            ? string.Join(", ", categories.Select(AlertCategories.LabelFor))
            : "None";

    public static Visibility IsAlexaClientToVisibility(string? clientType) =>
        string.Equals(clientType, "alexa", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public static string FormatPortalEventBadge(string? source, string? eventType) =>
        TransactionHelper.GetPortalEventLabel(source, eventType);

    public static Visibility HasPortalEventBadgeToVisibility(string? source, string? eventType) =>
        NonEmptyToVisibility(TransactionHelper.GetPortalEventLabel(source, eventType));

    public static string FormatShareInviteSummary(string invitedBy, string expiresAt, string? portalCode)
    {
        var summary = $"Invited by {invitedBy} · Expires {FormatLocalDateTime(expiresAt)}";
        return string.IsNullOrWhiteSpace(portalCode)
            ? summary
            : $"Unit {portalCode.Trim()} · {summary}";
    }

    public static string FormatShareInviteActionName(string action, string target, string? portalCode) =>
        string.IsNullOrWhiteSpace(portalCode)
            ? $"{action} {target}"
            : $"{action} {target} (unit {portalCode.Trim()})";

    public static string FormatAiClientRelays(IReadOnlyList<AiClientGateRelaysDto>? summary) =>
        AiClientFormatting.FormatRelaySummary(summary);

    public static Visibility HasAiClientRelaysToVisibility(IReadOnlyList<AiClientGateRelaysDto>? summary) =>
        NonEmptyToVisibility(AiClientFormatting.FormatRelaySummary(summary));

    public static bool HasDormantNotes(IReadOnlyList<DormantNoteDto>? notes) =>
        SettingDormancyEvaluator.HasAnyNoteMessage(notes);

    public static Visibility HasDormantNotesToVisibility(IReadOnlyList<DormantNoteDto>? notes) =>
        HasDormantNotes(notes) ? Visibility.Visible : Visibility.Collapsed;

    public static string FormatDormantNotes(IReadOnlyList<DormantNoteDto>? notes) =>
        SettingDormancyEvaluator.FormatNotesMessage(notes);
}
