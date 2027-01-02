using System.Text.RegularExpressions;
using Doorking.Core.Auth;

namespace Doorking.Core.Helpers;

/// <summary>
/// Wire slot identifiers and client-side upload limits for Gate Branding v2.
/// </summary>
public static class BrandSlots
{
    public const string Icon = "icon";
    public const string IconDark = "icon_dark";
    public const string Banner = "banner";
    public const string BannerDark = "banner_dark";

    public const int MaxIconBytes = 512 * 1024;
    public const int MaxBannerBytes = 1024 * 1024;
    public const uint MaxIconWidth = 256;
    public const uint MaxIconHeight = 256;
    public const uint MaxBannerWidth = 1024;
    public const uint MaxBannerHeight = 256;

    public static bool IsValid(string? slot) =>
        string.Equals(slot, Icon, StringComparison.Ordinal)
        || string.Equals(slot, IconDark, StringComparison.Ordinal)
        || string.Equals(slot, Banner, StringComparison.Ordinal)
        || string.Equals(slot, BannerDark, StringComparison.Ordinal);

    public static string Normalize(string? slot)
    {
        var candidate = (slot ?? string.Empty).Trim().ToLowerInvariant();
        return IsValid(candidate) ? candidate : Icon;
    }

    public static bool IsBannerSlot(string? slot) =>
        string.Equals(slot, Banner, StringComparison.Ordinal)
        || string.Equals(slot, BannerDark, StringComparison.Ordinal);

    public static int MaxBytesFor(string? slot) =>
        IsBannerSlot(slot) ? MaxBannerBytes : MaxIconBytes;

    public static (uint MaxWidth, uint MaxHeight) MaxDimensionsFor(string? slot) =>
        IsBannerSlot(slot) ? (MaxBannerWidth, MaxBannerHeight) : (MaxIconWidth, MaxIconHeight);
}

public enum BrandSurface
{
    Compact,
    Hero,
}

public readonly record struct ResolvedBrandAsset(string? Url, bool IsBanner);

public readonly record struct ResolvedBrandUri(Uri? Uri, bool IsBanner);

public sealed record DirectSignInContext(
    bool HideHubSlug,
    string? CustomDomain,
    string? CustomDomainWebUrl,
    string? CustomDomainOpenAppUrl,
    string? HubBaseOrigin,
    string? HubSlugWebUrl,
    string? HubSlugOpenAppUrl,
    string? DormantHubSlug = null);

/// <summary>
/// Platform-neutral helpers for resolving Gate Branding v2 assets (Icon / Banner, Light / Dark)
/// and Direct Sign-In URLs (verified Custom Domain vs Hub Slug).
/// </summary>
public static partial class BrandHelper
{
    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex GateSlugRegex();

    public static bool IsValidSlug(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        return GateSlugRegex().IsMatch(raw.Trim().ToLowerInvariant());
    }

    public static string? NormalizeSlug(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var candidate = raw.Trim().ToLowerInvariant();
        return GateSlugRegex().IsMatch(candidate) ? candidate : null;
    }

    public static bool HasAnyAsset(
        string? logoUrl,
        string? logoDarkUrl,
        string? bannerUrl,
        string? bannerDarkUrl) =>
        !string.IsNullOrWhiteSpace(logoUrl)
        || !string.IsNullOrWhiteSpace(logoDarkUrl)
        || !string.IsNullOrWhiteSpace(bannerUrl)
        || !string.IsNullOrWhiteSpace(bannerDarkUrl);

    /// <summary>
    /// Resolves the best branding asset URL for a given <paramref name="surface"/>, theme, and <paramref name="logoMode"/>.
    /// <list type="bullet">
    ///   <item>Banner-first (<see cref="BrandSurface.Hero"/> or <c>logoMode == "replace_name"</c>):
    ///     dark: <c>bannerDark ?? banner ?? logoDark ?? logo</c>;
    ///     light: <c>banner ?? logo ?? bannerDark ?? logoDark</c>.</item>
    ///   <item>Icon-first (<see cref="BrandSurface.Compact"/> when <c>logoMode != "replace_name"</c>):
    ///     dark: <c>logoDark ?? logo ?? bannerDark ?? banner</c>;
    ///     light: <c>logo ?? banner ?? logoDark ?? bannerDark</c>.</item>
    /// </list>
    /// </summary>
    public static ResolvedBrandAsset ResolveBrandAsset(
        BrandSurface surface,
        bool isDark,
        string? logoUrl,
        string? logoDarkUrl,
        string? bannerUrl,
        string? bannerDarkUrl,
        string? logoMode = null)
    {
        var logo = CleanUrl(logoUrl);
        var logoDark = CleanUrl(logoDarkUrl);
        var banner = CleanUrl(bannerUrl);
        var bannerDark = CleanUrl(bannerDarkUrl);
        var preferBanner = surface == BrandSurface.Hero
            || string.Equals(logoMode, "replace_name", StringComparison.OrdinalIgnoreCase);

        if (preferBanner)
        {
            if (isDark)
            {
                if (bannerDark is not null)
                {
                    return new ResolvedBrandAsset(bannerDark, IsBanner: true);
                }

                if (banner is not null)
                {
                    return new ResolvedBrandAsset(banner, IsBanner: true);
                }

                if (logoDark is not null)
                {
                    return new ResolvedBrandAsset(logoDark, IsBanner: false);
                }

                if (logo is not null)
                {
                    return new ResolvedBrandAsset(logo, IsBanner: false);
                }

                return new ResolvedBrandAsset(null, IsBanner: false);
            }

            if (banner is not null)
            {
                return new ResolvedBrandAsset(banner, IsBanner: true);
            }

            if (logo is not null)
            {
                return new ResolvedBrandAsset(logo, IsBanner: false);
            }

            if (bannerDark is not null)
            {
                return new ResolvedBrandAsset(bannerDark, IsBanner: true);
            }

            if (logoDark is not null)
            {
                return new ResolvedBrandAsset(logoDark, IsBanner: false);
            }

            return new ResolvedBrandAsset(null, IsBanner: false);
        }

        // Icon-first (Compact + not replace_name)
        if (isDark)
        {
            if (logoDark is not null)
            {
                return new ResolvedBrandAsset(logoDark, IsBanner: false);
            }

            if (logo is not null)
            {
                return new ResolvedBrandAsset(logo, IsBanner: false);
            }

            if (bannerDark is not null)
            {
                return new ResolvedBrandAsset(bannerDark, IsBanner: true);
            }

            if (banner is not null)
            {
                return new ResolvedBrandAsset(banner, IsBanner: true);
            }

            return new ResolvedBrandAsset(null, IsBanner: false);
        }

        if (logo is not null)
        {
            return new ResolvedBrandAsset(logo, IsBanner: false);
        }

        if (banner is not null)
        {
            return new ResolvedBrandAsset(banner, IsBanner: true);
        }

        if (logoDark is not null)
        {
            return new ResolvedBrandAsset(logoDark, IsBanner: false);
        }

        if (bannerDark is not null)
        {
            return new ResolvedBrandAsset(bannerDark, IsBanner: true);
        }

        return new ResolvedBrandAsset(null, IsBanner: false);
    }

    /// <summary>
    /// Determines whether the gate name text should be shown next to or below the branding asset.
    /// Always shows the name when no logo is rendered, hides it whenever a banner is rendered
    /// (banners already contain the wordmark), and hides it for icons when <paramref name="logoMode"/>
    /// is <c>"replace_name"</c>.
    /// </summary>
    public static bool ShouldShowGateName(bool showLogo, bool isBanner, string? logoMode) =>
        !showLogo || (!isBanner && !string.Equals(logoMode, "replace_name", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Validates every candidate branding path against <paramref name="serverUrl"/> first, then selects
    /// the highest-priority valid <see cref="Uri"/> for the surface, theme, and <paramref name="logoMode"/>.
    /// </summary>
    public static ResolvedBrandUri ResolveBrandUri(
        string? serverUrl,
        BrandSurface surface,
        bool isDark,
        string? logoUrl,
        string? logoDarkUrl,
        string? bannerUrl,
        string? bannerDarkUrl,
        string? logoMode = null)
    {
        var validLogo = ServerUrlHelper.ResolveBrandingImageUri(serverUrl, logoUrl);
        var validLogoDark = ServerUrlHelper.ResolveBrandingImageUri(serverUrl, logoDarkUrl);
        var validBanner = ServerUrlHelper.ResolveBrandingImageUri(serverUrl, bannerUrl);
        var validBannerDark = ServerUrlHelper.ResolveBrandingImageUri(serverUrl, bannerDarkUrl);

        var resolved = ResolveBrandAsset(
            surface,
            isDark,
            validLogo is not null ? logoUrl : null,
            validLogoDark is not null ? logoDarkUrl : null,
            validBanner is not null ? bannerUrl : null,
            validBannerDark is not null ? bannerDarkUrl : null,
            logoMode);

        if (resolved.Url is null)
        {
            return new ResolvedBrandUri(null, IsBanner: false);
        }

        var uri = ServerUrlHelper.ResolveBrandingImageUri(serverUrl, resolved.Url);
        return uri is null
            ? new ResolvedBrandUri(null, IsBanner: false)
            : new ResolvedBrandUri(uri, resolved.IsBanner);
    }

    /// <summary>
    /// Computes direct sign-in links and hub slug visibility for a gate.
    /// <para>
    /// When a verified custom domain exists and <paramref name="verifiedGateCount"/> is <c>&lt;= 1</c>,
    /// the hub slug controls are hidden (<see cref="DirectSignInContext.HideHubSlug"/> is <c>true</c>).
    /// Hub slug links are always anchored to <see cref="DirectSignInContext.HubBaseOrigin"/> (never the custom domain).
    /// </para>
    /// </summary>
    public static DirectSignInContext ResolveDirectSignInContext(
        string? customDomain,
        string? hubOrigin,
        string? fallbackServerUrl,
        int? verifiedGateCount,
        string? slug)
    {
        var cleanDomain = NormalizeCustomDomain(customDomain);
        var hasCustomDomain = cleanDomain is not null;
        var hideHubSlug = hasCustomDomain && verifiedGateCount is <= 1;

        var customDomainWebUrl = hasCustomDomain ? $"https://{cleanDomain}" : null;
        var customDomainOpenAppUrl = hasCustomDomain ? $"https://{cleanDomain}/open-app" : null;

        var normalizedHubOrigin = NormalizeOrigin(hubOrigin);
        var normalizedFallback = NormalizeOrigin(fallbackServerUrl);
        var hubBaseOrigin = normalizedHubOrigin ?? (hasCustomDomain ? null : normalizedFallback);

        var normalizedSlug = NormalizeSlug(slug);
        var dormantHubSlug = hideHubSlug
            ? (normalizedSlug ?? (string.IsNullOrWhiteSpace(slug) ? null : slug.Trim()))
            : null;

        string? hubSlugWebUrl = null;
        string? hubSlugOpenAppUrl = null;
        if (!hideHubSlug && hubBaseOrigin is not null && normalizedSlug is not null)
        {
            var encoded = Uri.EscapeDataString(normalizedSlug);
            hubSlugWebUrl = $"{hubBaseOrigin}/?gate={encoded}";
            hubSlugOpenAppUrl = $"{hubBaseOrigin}/open-app?gate={encoded}";
        }

        return new DirectSignInContext(
            HideHubSlug: hideHubSlug,
            CustomDomain: cleanDomain,
            CustomDomainWebUrl: customDomainWebUrl,
            CustomDomainOpenAppUrl: customDomainOpenAppUrl,
            HubBaseOrigin: hubBaseOrigin,
            HubSlugWebUrl: hubSlugWebUrl,
            HubSlugOpenAppUrl: hubSlugOpenAppUrl,
            DormantHubSlug: dormantHubSlug);
    }

    private static string? CleanUrl(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeCustomDomain(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                trimmed = uri.Host;
            }
            else
            {
                return null;
            }
        }

        var slashIdx = trimmed.IndexOf('/');
        if (slashIdx >= 0)
        {
            trimmed = trimmed[..slashIdx];
        }

        trimmed = trimmed.Trim().TrimEnd('.').ToLowerInvariant();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static string? NormalizeOrigin(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!ServerUrlHelper.TryParseServerUri(raw, out var uri) || uri is null)
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority);
    }
}
