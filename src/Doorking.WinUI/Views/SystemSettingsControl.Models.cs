using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Doorking.WinUI.Views;

public sealed class GateUserDisplayItem : IEquatable<GateUserDisplayItem>
{
    public GateUserDisplayItem(
        GateUserDto user,
        bool canEdit,
        IReadOnlyDictionary<string, string>? ssoProviderNames = null)
    {
        User = user ?? throw new ArgumentNullException(nameof(user));
        CanEdit = canEdit;
        ContactLine = XamlHelpers.FormatGateUserContact(user.Email, user.PendingEmail, user.Phone);
        SsoBadgeText = XamlHelpers.FormatSsoBadge(user.SsoProviders);
        string? resolvedProviderName = null;
        if (!string.IsNullOrWhiteSpace(user.SsoProviderId))
        {
            resolvedProviderName = ssoProviderNames is not null
                && ssoProviderNames.TryGetValue(user.SsoProviderId, out var name)
                ? name
                : user.SsoProviderId;
        }

        SsoModeBadgeText = XamlHelpers.FormatSsoModeBadge(user.SsoMode, resolvedProviderName);
        MfaBadgeText = XamlHelpers.FormatMfaBadge(user.PasskeyCount, user.BiometricKeyCount);
        PortalUnitsLine = XamlHelpers.FormatPortalUnits(user.PortalUnits);
        LastSignInLine = XamlHelpers.FormatPrefixedLocalDateTime("Last sign-in", user.LastSignIn, "Never");
    }

    public GateUserDto User { get; }

    public bool CanEdit { get; }

    public string Username => User.Username;

    public string Role => User.Role;

    public bool IsInvited => User.Invited;

    public string ContactLine { get; }

    public string SsoBadgeText { get; }

    public string SsoModeBadgeText { get; }

    public string MfaBadgeText { get; }

    public string PortalUnitsLine { get; }

    public string LastSignInLine { get; }

    public bool Equals(GateUserDisplayItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return CanEdit == other.CanEdit
            && IsInvited == other.IsInvited
            && User.PasskeyCount == other.User.PasskeyCount
            && User.BiometricKeyCount == other.User.BiometricKeyCount
            && string.Equals(Username, other.Username, StringComparison.Ordinal)
            && string.Equals(Role, other.Role, StringComparison.Ordinal)
            && string.Equals(ContactLine, other.ContactLine, StringComparison.Ordinal)
            && string.Equals(SsoBadgeText, other.SsoBadgeText, StringComparison.Ordinal)
            && string.Equals(SsoModeBadgeText, other.SsoModeBadgeText, StringComparison.Ordinal)
            && string.Equals(User.SsoMode, other.User.SsoMode, StringComparison.Ordinal)
            && string.Equals(User.SsoProviderId, other.User.SsoProviderId, StringComparison.Ordinal)
            && string.Equals(MfaBadgeText, other.MfaBadgeText, StringComparison.Ordinal)
            && string.Equals(PortalUnitsLine, other.PortalUnitsLine, StringComparison.Ordinal)
            && string.Equals(LastSignInLine, other.LastSignInLine, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => Equals(obj as GateUserDisplayItem);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(CanEdit);
        hash.Add(IsInvited);
        hash.Add(User.PasskeyCount);
        hash.Add(User.BiometricKeyCount);
        hash.Add(Username, StringComparer.Ordinal);
        hash.Add(Role, StringComparer.Ordinal);
        hash.Add(ContactLine, StringComparer.Ordinal);
        hash.Add(SsoBadgeText, StringComparer.Ordinal);
        hash.Add(SsoModeBadgeText, StringComparer.Ordinal);
        hash.Add(User.SsoMode, StringComparer.Ordinal);
        hash.Add(User.SsoProviderId, StringComparer.Ordinal);
        hash.Add(MfaBadgeText, StringComparer.Ordinal);
        hash.Add(PortalUnitsLine, StringComparer.Ordinal);
        hash.Add(LastSignInLine, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

public sealed class CopyableTextItem : IEquatable<CopyableTextItem>
{
    public CopyableTextItem(string value)
    {
        Value = value ?? string.Empty;
    }

    public string Value { get; }

    public bool Equals(CopyableTextItem? other) =>
        other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as CopyableTextItem);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);
}

public sealed class GateSsoProviderDisplayItem : IEquatable<GateSsoProviderDisplayItem>
{
    public GateSsoProviderDisplayItem(GateSsoProviderDto provider)
    {
        Provider = provider ?? throw new ArgumentNullException(nameof(provider));
        VisibilityPillText = provider.ShowOnLogin ? "Show on login" : "Email-first";

        var metaParts = new List<string>(3)
        {
            XamlHelpers.FormatIssuerHost(provider.Issuer),
            $"Domains: {XamlHelpers.FormatStringList(provider.AllowedDomains, "Any")}",
        };
        if (!string.IsNullOrWhiteSpace(provider.TestedAt))
        {
            metaParts.Add($"Tested: {XamlHelpers.FormatLocalDateTimeOrFallback(provider.TestedAt, "Never")}");
        }

        IssuerHostLine = string.Join(" · ", metaParts);

        var uris = new List<string>();
        if (provider.RedirectUris is { Count: > 0 })
        {
            foreach (var rawUri in provider.RedirectUris)
            {
                var trimmed = (rawUri ?? string.Empty).Trim();
                if (trimmed.Length > 0 && !uris.Any(u => string.Equals(u, trimmed, StringComparison.Ordinal)))
                {
                    uris.Add(trimmed);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(provider.RedirectUri))
        {
            var primary = provider.RedirectUri.Trim();
            if (!uris.Any(u => string.Equals(u, primary, StringComparison.Ordinal)))
            {
                uris.Insert(0, primary);
            }
        }

        RedirectUriItems = uris.Select(static u => new CopyableTextItem(u)).ToList();
        RedirectUrisLabel = RedirectUriItems.Count > 1
            ? "Redirect URIs (register all in your IdP)"
            : "Redirect URI";
    }

    public GateSsoProviderDto Provider { get; }

    public string Id => Provider.Id;

    public string Name => Provider.Name;

    public bool Enabled => Provider.Enabled;

    public bool Disabled => !Provider.Enabled;

    public string VisibilityPillText { get; }

    public bool IsDefaultForNew => Provider.DefaultForNew;

    public string IssuerHostLine { get; }

    public string RedirectUri => Provider.RedirectUri;

    public bool HasRedirectUri => !string.IsNullOrWhiteSpace(Provider.RedirectUri);

    public IReadOnlyList<CopyableTextItem> RedirectUriItems { get; }

    public bool HasRedirectUris => RedirectUriItems.Count > 0;

    public string RedirectUrisLabel { get; }

    public bool Equals(GateSsoProviderDisplayItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Enabled == other.Enabled
            && IsDefaultForNew == other.IsDefaultForNew
            && Provider.ShowOnLogin == other.Provider.ShowOnLogin
            && Provider.Passwords == other.Provider.Passwords
            && Provider.AutoCreate == other.Provider.AutoCreate
            && Provider.NativeGoogle == other.Provider.NativeGoogle
            && Provider.HasClientSecret == other.Provider.HasClientSecret
            && Provider.MaxAgeHours == other.Provider.MaxAgeHours
            && string.Equals(Id, other.Id, StringComparison.Ordinal)
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && string.Equals(Provider.Issuer, other.Provider.Issuer, StringComparison.Ordinal)
            && string.Equals(Provider.ClientId, other.Provider.ClientId, StringComparison.Ordinal)
            && string.Equals(RedirectUri, other.RedirectUri, StringComparison.Ordinal)
            && RedirectUriItems.SequenceEqual(other.RedirectUriItems)
            && string.Equals(IssuerHostLine, other.IssuerHostLine, StringComparison.Ordinal)
            && string.Equals(Provider.UpdatedAt, other.Provider.UpdatedAt, StringComparison.Ordinal)
            && string.Equals(Provider.TestedAt, other.Provider.TestedAt, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => Equals(obj as GateSsoProviderDisplayItem);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Enabled);
        hash.Add(IsDefaultForNew);
        hash.Add(Provider.ShowOnLogin);
        hash.Add(Provider.Passwords);
        hash.Add(Provider.AutoCreate);
        hash.Add(Provider.NativeGoogle);
        hash.Add(Provider.HasClientSecret);
        hash.Add(Provider.MaxAgeHours);
        hash.Add(Id, StringComparer.Ordinal);
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(Provider.Issuer, StringComparer.Ordinal);
        hash.Add(Provider.ClientId, StringComparer.Ordinal);
        hash.Add(RedirectUri, StringComparer.Ordinal);
        foreach (var item in RedirectUriItems)
        {
            hash.Add(item);
        }

        hash.Add(IssuerHostLine, StringComparer.Ordinal);
        hash.Add(Provider.UpdatedAt, StringComparer.Ordinal);
        hash.Add(Provider.TestedAt, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

public sealed class AlertExtraRecipientDisplayItem : IEquatable<AlertExtraRecipientDisplayItem>
{
    public AlertExtraRecipientDisplayItem(Guid rowId, AlertExtraRecipient recipient)
    {
        RowId = rowId;
        Recipient = recipient ?? throw new ArgumentNullException(nameof(recipient));
        Email = recipient.Email;
        Label = recipient.Label ?? string.Empty;
        DisplayTitle = string.IsNullOrWhiteSpace(recipient.Label)
            ? recipient.Email
            : $"{recipient.Label} ({recipient.Email})";
        CategoriesSummary = XamlHelpers.FormatAlertCategories(recipient.Categories);
    }

    public Guid RowId { get; }
    public AlertExtraRecipient Recipient { get; }
    public string Email { get; }
    public string Label { get; }
    public string DisplayTitle { get; }
    public string CategoriesSummary { get; }

    public bool Equals(AlertExtraRecipientDisplayItem? other) =>
        other is not null
        && RowId == other.RowId
        && string.Equals(Email, other.Email, StringComparison.Ordinal)
        && string.Equals(Label, other.Label, StringComparison.Ordinal)
        && string.Equals(CategoriesSummary, other.CategoriesSummary, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as AlertExtraRecipientDisplayItem);

    public override int GetHashCode() => HashCode.Combine(RowId, Email, Label, CategoriesSummary);
}
