using System.Globalization;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Microsoft.UI.Xaml;

namespace Doorking.WinUI.Helpers;

public static class XamlHelpers
{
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

    public static string FormatGateDisplayName(string? siteName, string phoneNumber) =>
        string.IsNullOrWhiteSpace(siteName) ? phoneNumber : siteName;

    public static string FormatUnitLabel(string directoryCode, string? name) =>
        string.IsNullOrWhiteSpace(name) ? $"#{directoryCode}" : $"#{directoryCode} · {name}";

    public static string FormatSendChangeSummary(string label, string change) =>
        string.IsNullOrWhiteSpace(change) ? label : $"{label} ({change})";

    public static string FormatFallback(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    public static string FormatLocalDateTime(string? iso) =>
        TimestampFormatter.FormatLocalDateTime(iso);

    public static string FormatLocalDate(string? iso) =>
        TimestampFormatter.FormatLocalDate(iso);
}
