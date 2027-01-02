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

/// <summary>Gate branding assets, preview images, and logo upload/resize handlers for System Settings.</summary>
public sealed partial class SystemSettingsControl
{
    public string GateDisplayName
    {
        get
        {
            var gate = _shellVm.ActiveGate;
            return gate is not null
                ? XamlHelpers.FormatGateDisplayName(gate.SiteName, gate.PhoneNumber)
                : "Gate Logo";
        }
    }

    public ImageSource? IconThumbSource
    {
        get => _iconThumbSource;
        private set => SetField(ref _iconThumbSource, value);
    }

    public ImageSource? IconDarkThumbSource
    {
        get => _iconDarkThumbSource;
        private set => SetField(ref _iconDarkThumbSource, value);
    }

    public ImageSource? BannerThumbSource
    {
        get => _bannerThumbSource;
        private set => SetField(ref _bannerThumbSource, value);
    }

    public ImageSource? BannerDarkThumbSource
    {
        get => _bannerDarkThumbSource;
        private set => SetField(ref _bannerDarkThumbSource, value);
    }

    public ImageSource? PreviewLightCompactSource
    {
        get => _previewLightCompactSource;
        private set => SetField(ref _previewLightCompactSource, value);
    }

    public ImageSource? PreviewLightHeroSource
    {
        get => _previewLightHeroSource;
        private set => SetField(ref _previewLightHeroSource, value);
    }

    public ImageSource? PreviewDarkCompactSource
    {
        get => _previewDarkCompactSource;
        private set => SetField(ref _previewDarkCompactSource, value);
    }

    public ImageSource? PreviewDarkHeroSource
    {
        get => _previewDarkHeroSource;
        private set => SetField(ref _previewDarkHeroSource, value);
    }

    public bool HasIcon
    {
        get => _hasIcon;
        private set
        {
            if (SetField(ref _hasIcon, value))
            {
                OnPropertyChanged(nameof(ShowIconThumb));
                OnPropertyChanged(nameof(IconUploadButtonText));
                OnPropertyChanged(nameof(HasAnyBrandingAsset));
                OnPropertyChanged(nameof(CanRemoveLogo));
            }
        }
    }

    public bool HasIconDark
    {
        get => _hasIconDark;
        private set
        {
            if (SetField(ref _hasIconDark, value))
            {
                OnPropertyChanged(nameof(ShowIconDarkThumb));
                OnPropertyChanged(nameof(IconDarkUploadButtonText));
                OnPropertyChanged(nameof(ShowIconDarkPendingRemovalHint));
                OnPropertyChanged(nameof(HasAnyBrandingAsset));
                OnPropertyChanged(nameof(CanRemoveLogo));
            }
        }
    }

    public bool HasBrandBanner
    {
        get => _hasBanner;
        private set
        {
            if (SetField(ref _hasBanner, value))
            {
                OnPropertyChanged(nameof(ShowBannerThumb));
                OnPropertyChanged(nameof(BannerUploadButtonText));
                OnPropertyChanged(nameof(HasAnyBrandingAsset));
                OnPropertyChanged(nameof(CanRemoveLogo));
            }
        }
    }

    public bool HasBannerDark
    {
        get => _hasBannerDark;
        private set
        {
            if (SetField(ref _hasBannerDark, value))
            {
                OnPropertyChanged(nameof(ShowBannerDarkThumb));
                OnPropertyChanged(nameof(BannerDarkUploadButtonText));
                OnPropertyChanged(nameof(ShowBannerDarkPendingRemovalHint));
                OnPropertyChanged(nameof(HasAnyBrandingAsset));
                OnPropertyChanged(nameof(CanRemoveLogo));
            }
        }
    }

    public bool HasAnyBrandingAsset => HasIcon || HasIconDark || HasBrandBanner || HasBannerDark;

    public bool ShowIconThumb => HasIcon && !_iconThumbFailed;
    public bool ShowIconDarkThumb => HasIconDark && !_iconDarkThumbFailed;
    public bool ShowBannerThumb => HasBrandBanner && !_bannerThumbFailed;
    public bool ShowBannerDarkThumb => HasBannerDark && !_bannerDarkThumbFailed;

    public string IconUploadButtonText => HasIcon ? "Replace Icon" : "Upload Icon";
    public string IconDarkUploadButtonText => HasIconDark ? "Replace Dark Icon" : "Upload Dark Icon";
    public string BannerUploadButtonText => HasBrandBanner ? "Replace Banner" : "Upload Banner";
    public string BannerDarkUploadButtonText => HasBannerDark ? "Replace Dark Banner" : "Upload Dark Banner";

    public bool SeparateIconDarkVariant
    {
        get => _separateIconDarkVariant;
        set
        {
            if (SetField(ref _separateIconDarkVariant, value))
            {
                if (!_isSyncingForms)
                {
                    _vm.SeparateIconDarkVariant = value;
                }

                OnPropertyChanged(nameof(ShowIconDarkPendingRemovalHint));
                RefreshBrandingPreviewImages();
            }
        }
    }

    public bool SeparateBannerDarkVariant
    {
        get => _separateBannerDarkVariant;
        set
        {
            if (SetField(ref _separateBannerDarkVariant, value))
            {
                if (!_isSyncingForms)
                {
                    _vm.SeparateBannerDarkVariant = value;
                }

                OnPropertyChanged(nameof(ShowBannerDarkPendingRemovalHint));
                RefreshBrandingPreviewImages();
            }
        }
    }

    public bool ShowIconDarkPendingRemovalHint => !SeparateIconDarkVariant && HasIconDark;
    public bool ShowBannerDarkPendingRemovalHint => !SeparateBannerDarkVariant && HasBannerDark;

    private string EffectivePreviewLogoMode => ReplaceGateName ? "replace_name" : "with_name";

    public bool ShowPreviewLightCompactImage => _previewLightCompactUri is not null && !_previewLightCompactFailed;
    public bool ShowPreviewLightCompactTitle =>
        BrandHelper.ShouldShowGateName(ShowPreviewLightCompactImage, _previewLightCompactIsBanner, EffectivePreviewLogoMode);
    public double PreviewLightCompactMaxWidth => _previewLightCompactIsBanner ? 160.0 : 110.0;
    public bool ShowPreviewLightHeroImage => _previewLightHeroUri is not null && !_previewLightHeroFailed;
    public bool ShowPreviewLightHeroTitle =>
        BrandHelper.ShouldShowGateName(ShowPreviewLightHeroImage, _previewLightHeroIsBanner, EffectivePreviewLogoMode);
    public double PreviewLightHeroMaxWidth => _previewLightHeroIsBanner ? 240.0 : 140.0;
    public double PreviewLightHeroMaxHeight => _previewLightHeroIsBanner ? 44.0 : 40.0;

    public bool ShowPreviewDarkCompactImage => _previewDarkCompactUri is not null && !_previewDarkCompactFailed;
    public bool ShowPreviewDarkCompactTitle =>
        BrandHelper.ShouldShowGateName(ShowPreviewDarkCompactImage, _previewDarkCompactIsBanner, EffectivePreviewLogoMode);
    public double PreviewDarkCompactMaxWidth => _previewDarkCompactIsBanner ? 160.0 : 110.0;
    public bool ShowPreviewDarkHeroImage => _previewDarkHeroUri is not null && !_previewDarkHeroFailed;
    public bool ShowPreviewDarkHeroTitle =>
        BrandHelper.ShouldShowGateName(ShowPreviewDarkHeroImage, _previewDarkHeroIsBanner, EffectivePreviewLogoMode);
    public double PreviewDarkHeroMaxWidth => _previewDarkHeroIsBanner ? 240.0 : 140.0;
    public double PreviewDarkHeroMaxHeight => _previewDarkHeroIsBanner ? 44.0 : 40.0;

    public bool LogoBusy
    {
        get => _logoBusy;
        private set
        {
            if (SetField(ref _logoBusy, value))
            {
                OnPropertyChanged(nameof(CanEditBranding));
                OnPropertyChanged(nameof(CanRemoveLogo));
            }
        }
    }

    public bool CanEditBranding => IsAdmin && !LogoBusy;

    public bool CanRemoveLogo => CanEditBranding && HasAnyBrandingAsset;

    public bool ReplaceGateName
    {
        get => _replaceGateName;
        set
        {
            if (SetField(ref _replaceGateName, value))
            {
                if (!_isSyncingForms)
                {
                    _vm.ReplaceGateName = value;
                    RefreshBrandingPreviewImages();
                }
                else
                {
                    NotifyPreviewTitleVisibility();
                }
            }
        }
    }

    public string LogoSlug
    {
        get => _logoSlug;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _logoSlug, safe))
            {
                if (!_isSyncingForms)
                {
                    _vm.LogoSlug = safe;
                }

                SyncDirectSignInLinks();
            }
        }
    }

    public bool ShowHubSlugSection
    {
        get => _showHubSlugSection;
        private set => SetField(ref _showHubSlugSection, value);
    }

    public bool ShowDormantHubSlugNotice
    {
        get => _showDormantHubSlugNotice;
        private set => SetField(ref _showDormantHubSlugNotice, value);
    }

    public string DormantHubSlugNoticeText
    {
        get => _dormantHubSlugNoticeText;
        private set => SetField(ref _dormantHubSlugNoticeText, value ?? string.Empty);
    }

    public string CustomDomainWebUrl
    {
        get => _customDomainWebUrl;
        private set
        {
            if (SetField(ref _customDomainWebUrl, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasCustomDomainSignInLinks));
            }
        }
    }

    public string CustomDomainOpenAppUrl
    {
        get => _customDomainOpenAppUrl;
        private set => SetField(ref _customDomainOpenAppUrl, value ?? string.Empty);
    }

    public bool HasCustomDomainSignInLinks => !string.IsNullOrWhiteSpace(CustomDomainWebUrl);

    public string HubSlugWebUrl
    {
        get => _hubSlugWebUrl;
        private set
        {
            if (SetField(ref _hubSlugWebUrl, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasHubSlugSignInLinks));
            }
        }
    }

    public string HubSlugOpenAppUrl
    {
        get => _hubSlugOpenAppUrl;
        private set => SetField(ref _hubSlugOpenAppUrl, value ?? string.Empty);
    }

    public bool HasHubSlugSignInLinks => !string.IsNullOrWhiteSpace(HubSlugWebUrl);

    public string LogoStatusText
    {
        get => _logoStatusText;
        private set
        {
            if (SetField(ref _logoStatusText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasLogoStatus));
            }
        }
    }

    public bool HasLogoStatus => !string.IsNullOrWhiteSpace(LogoStatusText);

    public string LogoErrorText
    {
        get => _logoErrorText;
        private set
        {
            if (SetField(ref _logoErrorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasLogoError));
            }
        }
    }

    public bool HasLogoError => !string.IsNullOrWhiteSpace(LogoErrorText);

    private void OnLogoErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.LogoErrorMessage = null;
        LogoErrorText = string.Empty;
    }

    private void OnLogoStatusClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.LogoStatusMessage = null;
        LogoStatusText = string.Empty;
    }

    private void SyncThumbImage(
        Uri? nextUri,
        ref Uri? currentUri,
        ref bool failedFlag,
        Action<ImageSource?> setSource,
        string showPropertyName)
    {
        if (!Equals(currentUri, nextUri))
        {
            currentUri = nextUri;
            failedFlag = false;
            setSource(nextUri is null ? null : new BitmapImage(nextUri));
        }

        OnPropertyChanged(showPropertyName);
    }

    private void RefreshBrandingPreviewImages()
    {
        var lightCompact = _vm.ResolvePreviewAsset(BrandSurface.Compact, isDark: false);
        SyncThumbImage(
            lightCompact.Uri,
            ref _previewLightCompactUri,
            ref _previewLightCompactFailed,
            source => PreviewLightCompactSource = source,
            nameof(ShowPreviewLightCompactImage));
        if (_previewLightCompactIsBanner != lightCompact.IsBanner)
        {
            _previewLightCompactIsBanner = lightCompact.IsBanner;
            OnPropertyChanged(nameof(PreviewLightCompactMaxWidth));
        }

        var lightHero = _vm.ResolvePreviewAsset(BrandSurface.Hero, isDark: false);
        SyncThumbImage(
            lightHero.Uri,
            ref _previewLightHeroUri,
            ref _previewLightHeroFailed,
            source => PreviewLightHeroSource = source,
            nameof(ShowPreviewLightHeroImage));
        if (_previewLightHeroIsBanner != lightHero.IsBanner)
        {
            _previewLightHeroIsBanner = lightHero.IsBanner;
            OnPropertyChanged(nameof(PreviewLightHeroMaxWidth));
            OnPropertyChanged(nameof(PreviewLightHeroMaxHeight));
        }

        var darkCompact = _vm.ResolvePreviewAsset(BrandSurface.Compact, isDark: true);
        SyncThumbImage(
            darkCompact.Uri,
            ref _previewDarkCompactUri,
            ref _previewDarkCompactFailed,
            source => PreviewDarkCompactSource = source,
            nameof(ShowPreviewDarkCompactImage));
        if (_previewDarkCompactIsBanner != darkCompact.IsBanner)
        {
            _previewDarkCompactIsBanner = darkCompact.IsBanner;
            OnPropertyChanged(nameof(PreviewDarkCompactMaxWidth));
        }

        var darkHero = _vm.ResolvePreviewAsset(BrandSurface.Hero, isDark: true);
        SyncThumbImage(
            darkHero.Uri,
            ref _previewDarkHeroUri,
            ref _previewDarkHeroFailed,
            source => PreviewDarkHeroSource = source,
            nameof(ShowPreviewDarkHeroImage));
        if (_previewDarkHeroIsBanner != darkHero.IsBanner)
        {
            _previewDarkHeroIsBanner = darkHero.IsBanner;
            OnPropertyChanged(nameof(PreviewDarkHeroMaxWidth));
            OnPropertyChanged(nameof(PreviewDarkHeroMaxHeight));
        }

        NotifyPreviewTitleVisibility();
    }

    private void NotifyPreviewTitleVisibility()
    {
        OnPropertyChanged(nameof(ShowPreviewLightCompactTitle));
        OnPropertyChanged(nameof(ShowPreviewLightHeroTitle));
        OnPropertyChanged(nameof(ShowPreviewDarkCompactTitle));
        OnPropertyChanged(nameof(ShowPreviewDarkHeroTitle));
    }

    private void SyncDirectSignInLinks()
    {
        var context = _vm.DirectSignIn;
        ShowHubSlugSection = !context.HideHubSlug;
        var dormantSlug = context.DormantHubSlug;
        var hasDormantHubSlug = !string.IsNullOrEmpty(dormantSlug);
        ShowDormantHubSlugNotice = hasDormantHubSlug;
        DormantHubSlugNoticeText = hasDormantHubSlug
            ? $"Hub sign-in slug \"{dormantSlug}\" is stored, not in use while verified custom domain \"{context.CustomDomain}\" is active."
            : string.Empty;
        CustomDomainWebUrl = context.CustomDomainWebUrl ?? string.Empty;
        CustomDomainOpenAppUrl = context.CustomDomainOpenAppUrl ?? string.Empty;
        HubSlugWebUrl = context.HubSlugWebUrl ?? string.Empty;
        HubSlugOpenAppUrl = context.HubSlugOpenAppUrl ?? string.Empty;
    }

    private void OnIconThumbFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_iconThumbFailed)
        {
            _iconThumbFailed = true;
            OnPropertyChanged(nameof(ShowIconThumb));
        }
    }

    private void OnIconDarkThumbFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_iconDarkThumbFailed)
        {
            _iconDarkThumbFailed = true;
            OnPropertyChanged(nameof(ShowIconDarkThumb));
        }
    }

    private void OnBannerThumbFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_bannerThumbFailed)
        {
            _bannerThumbFailed = true;
            OnPropertyChanged(nameof(ShowBannerThumb));
        }
    }

    private void OnBannerDarkThumbFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_bannerDarkThumbFailed)
        {
            _bannerDarkThumbFailed = true;
            OnPropertyChanged(nameof(ShowBannerDarkThumb));
        }
    }

    private void OnPreviewLightCompactFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_previewLightCompactFailed)
        {
            _previewLightCompactFailed = true;
            OnPropertyChanged(nameof(ShowPreviewLightCompactImage));
            OnPropertyChanged(nameof(ShowPreviewLightCompactTitle));
        }
    }

    private void OnPreviewLightHeroFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_previewLightHeroFailed)
        {
            _previewLightHeroFailed = true;
            OnPropertyChanged(nameof(ShowPreviewLightHeroImage));
            OnPropertyChanged(nameof(ShowPreviewLightHeroTitle));
        }
    }

    private void OnPreviewDarkCompactFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_previewDarkCompactFailed)
        {
            _previewDarkCompactFailed = true;
            OnPropertyChanged(nameof(ShowPreviewDarkCompactImage));
            OnPropertyChanged(nameof(ShowPreviewDarkCompactTitle));
        }
    }

    private void OnPreviewDarkHeroFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!_previewDarkHeroFailed)
        {
            _previewDarkHeroFailed = true;
            OnPropertyChanged(nameof(ShowPreviewDarkHeroImage));
            OnPropertyChanged(nameof(ShowPreviewDarkHeroTitle));
        }
    }

    private void OnCopyBrandingLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && TryCopyTextToClipboard(url))
        {
            LogoStatusText = "Sign-in link copied to clipboard.";
        }
    }

    private async void OnUploadBrandingSlotClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || LogoBusy)
            {
                return;
            }

            var slot = sender is FrameworkElement { Tag: string rawSlot } && BrandSlots.IsValid(rawSlot)
                ? rawSlot
                : BrandSlots.Icon;

            var window = App.CurrentApp.MainWindow;
            if (window is null)
            {
                return;
            }

            var picker = new FileOpenPicker(window.AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                ViewMode = PickerViewMode.Thumbnail,
            };
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".webp");

            var file = await picker.PickSingleFileAsync();
            if (file is null || string.IsNullOrWhiteSpace(file.Path))
            {
                return;
            }

            var payload = await PrepareLogoPayloadAsync(file.Path, slot);
            if (payload is null)
            {
                _vm.LogoErrorMessage = BrandSlots.IsBannerSlot(slot)
                    ? "Select a valid PNG, JPEG, or WebP banner image (1 MB or smaller)."
                    : "Select a valid PNG, JPEG, or WebP icon image (512 KB or smaller).";
                _vm.LogoStatusMessage = null;
                ApplySync(SyncFlags.Branding, forceRebuild: false);
                return;
            }

            _vm.ReplaceGateName = ReplaceGateName;
            _vm.LogoSlug = LogoSlug;
            await _vm.UploadLogoAsync(payload.Value.Bytes, payload.Value.ContentType, slot);
            ApplySync(SyncFlags.Branding, forceRebuild: false);
        }, msg => LogoErrorText = msg, "SystemSettingsControl.OnUploadBrandingSlotClick");
    }

    private async void OnRemoveBrandingSlotClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || LogoBusy)
            {
                return;
            }

            if (sender is not FrameworkElement { Tag: string slot } || !BrandSlots.IsValid(slot))
            {
                return;
            }

            var label = slot switch
            {
                BrandSlots.IconDark => "dark-mode icon",
                BrandSlots.Banner => "banner",
                BrandSlots.BannerDark => "dark-mode banner",
                _ => "icon",
            };

            var confirmed = await _dialogService.ShowConfirmAsync(
                () => XamlRoot,
                $"Remove Gate {char.ToUpperInvariant(label[0])}{label[1..]}",
                $"Remove the {label} for this gate?",
                primaryButtonText: "Remove",
                closeButtonText: "Cancel",
                automationId: "RemoveGateBrandingSlotConfirmDialog");

            if (!confirmed)
            {
                return;
            }

            await _vm.DeleteLogoSlotAsync(slot);
            ApplySync(SyncFlags.Branding, forceRebuild: false);
        }, msg => LogoErrorText = msg, "SystemSettingsControl.OnRemoveBrandingSlotClick");
    }

    private async void OnSaveLogoSettingsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || LogoBusy)
            {
                return;
            }

            _vm.SeparateIconDarkVariant = SeparateIconDarkVariant;
            _vm.SeparateBannerDarkVariant = SeparateBannerDarkVariant;
            _vm.ReplaceGateName = ReplaceGateName;
            _vm.LogoSlug = LogoSlug;
            await _vm.SaveLogoSettingsAsync();
            ApplySync(SyncFlags.Branding, forceRebuild: false);
        }, msg => LogoErrorText = msg, "SystemSettingsControl.OnSaveLogoSettingsClick");
    }

    private async void OnRemoveLogoClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || LogoBusy || !HasAnyBrandingAsset)
            {
                return;
            }

            var confirmed = await _dialogService.ShowConfirmAsync(
                () => XamlRoot,
                "Remove Gate Branding",
                "Remove all custom icons, banners, and the direct sign-in slug for this gate?",
                primaryButtonText: "Remove All",
                closeButtonText: "Cancel",
                automationId: "RemoveGateLogoConfirmDialog");

            if (!confirmed)
            {
                return;
            }

            await _vm.DeleteLogoAsync();
            ApplySync(SyncFlags.Branding, forceRebuild: false);
        }, msg => LogoErrorText = msg, "SystemSettingsControl.OnRemoveLogoClick");
    }

    private static async Task<(byte[] Bytes, string ContentType)?> PrepareLogoPayloadAsync(
        string filePath,
        string slot)
    {
        var (maxWidth, maxHeight) = BrandSlots.MaxDimensionsFor(slot);
        var maxBytes = BrandSlots.MaxBytesFor(slot);
        var rawBytes = await File.ReadAllBytesAsync(filePath);
        var sniffedType = SniffLogoContentType(rawBytes);
        if (sniffedType is null)
        {
            return null;
        }

        var rawLogo = rawBytes.Length <= maxBytes ? (rawBytes, sniffedType) : ((byte[], string)?)null;

        try
        {
            using var inputStream = new InMemoryRandomAccessStream();
            await inputStream.WriteAsync(rawBytes.AsBuffer());
            inputStream.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(inputStream);
            var pixelWidth = decoder.PixelWidth;
            var pixelHeight = decoder.PixelHeight;
            var orientedWidth = decoder.OrientedPixelWidth;
            var orientedHeight = decoder.OrientedPixelHeight;
            if (pixelWidth == 0 || pixelHeight == 0 || orientedWidth == 0 || orientedHeight == 0)
            {
                return rawLogo;
            }

            var swappedAxes = orientedWidth != pixelWidth
                && orientedWidth == pixelHeight
                && orientedHeight == pixelWidth;
            var scale = Math.Min(
                1.0,
                Math.Min((double)maxWidth / orientedWidth, (double)maxHeight / orientedHeight));
            var scaledPixelWidth = Math.Max(1u, (uint)Math.Round(pixelWidth * scale));
            var scaledPixelHeight = Math.Max(1u, (uint)Math.Round(pixelHeight * scale));
            var finalWidth = swappedAxes ? scaledPixelHeight : scaledPixelWidth;
            var finalHeight = swappedAxes ? scaledPixelWidth : scaledPixelHeight;

            var transform = new BitmapTransform
            {
                ScaledWidth = scaledPixelWidth,
                ScaledHeight = scaledPixelHeight,
                InterpolationMode = BitmapInterpolationMode.Fant,
            };

            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb);

            var pixels = pixelData.DetachPixelData();
            if (pixels.Length != finalWidth * finalHeight * 4)
            {
                return rawLogo;
            }

            using var outputStream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outputStream);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                finalWidth,
                finalHeight,
                96,
                96,
                pixels);
            await encoder.FlushAsync();

            var encodedSize = checked((uint)outputStream.Size);
            using var reader = new DataReader(outputStream.GetInputStreamAt(0));
            var loaded = await reader.LoadAsync(encodedSize);
            var pngBytes = new byte[loaded];
            reader.ReadBytes(pngBytes);

            if (pngBytes.Length <= maxBytes)
            {
                return (pngBytes, "image/png");
            }

            return rawLogo ?? (pngBytes, "image/png");
        }
        catch
        {
            return rawLogo;
        }
    }

    private static string? SniffLogoContentType(ReadOnlySpan<byte> bytes) =>
        bytes switch
        {
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
            [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
            _ when bytes.Length >= 12 && bytes.StartsWith("RIFF"u8)
                && bytes[8..12].SequenceEqual("WEBP"u8) => "image/webp",
            _ => null,
        };
}
