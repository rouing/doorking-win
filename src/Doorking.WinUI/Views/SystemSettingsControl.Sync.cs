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

/// <summary>ViewModel-to-UI synchronization (ApplySync) for System Settings.</summary>
public sealed partial class SystemSettingsControl
{
    private void ApplySync(SyncFlags flags, bool forceRebuild)
    {
        if (!IsLoaded)
        {
            _deferredSyncFlags |= flags;
            return;
        }

        if ((flags & SyncFlags.Status) != 0)
        {
            IsBusy = _vm.IsLoading || _vm.IsBusy;
            ErrorText = _vm.ErrorMessage ?? string.Empty;
            WarningText = _vm.WarningMessage ?? string.Empty;
            BannerText = _vm.BannerMessage ?? string.Empty;
            foreach (var btn in _relayHoldRemoveButtons)
            {
                btn.IsEnabled = IsAdmin && !IsBusy;
            }
        }

        if ((flags & SyncFlags.GateLogin) != 0)
        {
            if (_vm.GateLogin is { } login)
            {
                DksUser = login.DksUser ?? string.Empty;
                DksLoginDescription = !_vm.IsConnTypeKnown
                    ? SystemSettingsViewModel.UnknownConnTypeNote
                    : ConnTypeHelper.IsClient(login.ConnType)
                    ? $"{ConnTypeHelper.GetLabel(login.ConnType)}: synced via desktop browser Web Serial. No DKS Cloud login is stored."
                    : ConnTypeHelper.IsDirect(login.ConnType)
                        ? $"{ConnTypeHelper.GetLabel(login.ConnType)}: direct link from the server. No DKS Cloud login is stored."
                        : login.DksPasswordSet
                            ? "DKS Cloud password is stored on the server."
                            : "No DKS Cloud password is currently stored.";
                DksPasswordPlaceholder = login.DksPasswordSet
                    ? "Password set (leave blank to keep)"
                    : "Enter DKS password";
                GateDksPhone = login.DksPhone ?? string.Empty;
                GateNetHost = login.NetHost ?? string.Empty;
                GateNetPort = login.NetPort ?? Series1812Helper.DefaultNetPort(_vm.SystemFamily);
                GateSerialDevice = login.SerialDevice ?? string.Empty;
                RebuildGateSerialBaudItems(_vm.AvailableSerialBauds, login.SerialBaud);
                RebuildGateBoardModelItems(login.BoardModel);
                RebuildGateBoardRevisionItems(login.BoardRevision);
                SelectGateMemPlus(login.MemPlus);
                RebuildGateConnTypeItems(login.ConnType);
            }

            LiveRelaysSupported = _vm.LiveRelaysSupported;
            OnPropertyChanged(nameof(LiveRelaysUnavailableNote));
            OnPropertyChanged(nameof(IsSeries1812));
            OnPropertyChanged(nameof(SupportsHiddenDirectory));
            OnPropertyChanged(nameof(SupportsTracker));
            OnPropertyChanged(nameof(SupportsElevators));
            OnPropertyChanged(nameof(SupportsMemPlus));
            OnPropertyChanged(nameof(SupportsApb));
            OnPropertyChanged(nameof(ShowTrackerCard));
            OnPropertyChanged(nameof(TrackerCardDescription));
            OnPropertyChanged(nameof(ProfileMismatchNotice));
            OnPropertyChanged(nameof(HasProfileMismatchNotice));
            OnPropertyChanged(nameof(ShowBoardModelSelector));
            OnPropertyChanged(nameof(ShowBoardRevisionSelector));
            OnPropertyChanged(nameof(SystemFamilyDisplayLabel));
            OnPropertyChanged(nameof(BoardSummaryText));
            OnPropertyChanged(nameof(BoardFirmwareNoticeText));
            OnPropertyChanged(nameof(HasBoardFirmwareNotice));
            OnPropertyChanged(nameof(ShowSystemFamilyCard));
            OnPropertyChanged(nameof(IsGateConfigSection));
            if (IsSeries1812 && string.Equals(_activeSection, "gateconfig", StringComparison.Ordinal) && SysTabGeneral is not null)
            {
                SystemSettingsSelectorBar.SelectedItem = SysTabGeneral;
            }
        }

        if ((flags & SyncFlags.BoardProfileOptions) != 0 && (flags & SyncFlags.GateLogin) == 0)
        {
            RebuildGateBoardModelItems(_selectedGateBoardModel);
            RebuildGateBoardRevisionItems(_selectedGateBoardRevision);
            OnPropertyChanged(nameof(ShowBoardModelSelector));
            OnPropertyChanged(nameof(ShowBoardRevisionSelector));
        }

        if ((flags & SyncFlags.RelayHolds) != 0)
        {
            RebuildRelayHolds();
        }

        if ((flags & (SyncFlags.GateLogin | SyncFlags.ConnTypeOptions | SyncFlags.Bridges)) != 0)
        {
            ApplyBridgeSync();
        }

        if ((flags & SyncFlags.ConnTypeOptions) != 0)
        {
            RebuildGateSerialBaudItems(_vm.AvailableSerialBauds, SelectedGateSerialBaud());
            RebuildGateConnTypeItems(_selectedGateConnType);
            NetPortHintText = _vm.AllowedPortsHint;
        }

        if ((flags & SyncFlags.Branding) != 0)
        {
            OnPropertyChanged(nameof(IsAdmin));
            OnPropertyChanged(nameof(GateDisplayName));
            OnPropertyChanged(nameof(CanEditBranding));
            OnPropertyChanged(nameof(CanRemoveLogo));

            LogoBusy = _vm.LogoBusy;
            LogoStatusText = _vm.LogoStatusMessage ?? string.Empty;
            LogoErrorText = _vm.LogoErrorMessage ?? string.Empty;

            SyncThumbImage(_vm.LogoUri, ref _iconUri, ref _iconThumbFailed, source => IconThumbSource = source, nameof(ShowIconThumb));
            SyncThumbImage(_vm.LogoDarkUri, ref _iconDarkUri, ref _iconDarkThumbFailed, source => IconDarkThumbSource = source, nameof(ShowIconDarkThumb));
            SyncThumbImage(_vm.BannerUri, ref _bannerUri, ref _bannerThumbFailed, source => BannerThumbSource = source, nameof(ShowBannerThumb));
            SyncThumbImage(_vm.BannerDarkUri, ref _bannerDarkUri, ref _bannerDarkThumbFailed, source => BannerDarkThumbSource = source, nameof(ShowBannerDarkThumb));

            HasIcon = _vm.HasIcon;
            HasIconDark = _vm.HasIconDark;
            HasBrandBanner = _vm.HasBanner;
            HasBannerDark = _vm.HasBannerDark;

            _isSyncingForms = true;
            try
            {
                SeparateIconDarkVariant = _vm.SeparateIconDarkVariant;
                SeparateBannerDarkVariant = _vm.SeparateBannerDarkVariant;
                ReplaceGateName = _vm.ReplaceGateName;
                LogoSlug = _vm.LogoSlug;
            }
            finally
            {
                _isSyncingForms = false;
            }

            RefreshBrandingPreviewImages();
            NotifyPreviewTitleVisibility();
            SyncDirectSignInLinks();
        }

        if ((flags & SyncFlags.PrefsGeneral) != 0)
        {
            _isSyncingForms = true;
            try
            {
                RepeatedDeniedEnabled = _vm.RepeatedDeniedEnabled;
                RepeatedDeniedThreshold = _vm.RepeatedDeniedThreshold;
                RepeatedDeniedWindowMinutes = _vm.RepeatedDeniedWindowMinutes;

                var deviceSig = BuildDeviceAssociationSignature(_vm.Prefs?.DeviceAssociation);
                if (forceRebuild || !string.Equals(_lastDeviceAssociationSignature, deviceSig, StringComparison.Ordinal))
                {
                    _deviceAssociationDrafts.Clear();
                    if (_vm.Prefs?.DeviceAssociation is { Count: > 0 } configuredRanges)
                    {
                        foreach (var range in configuredRanges.Take(SystemSettingsViewModel.MaxDeviceAssociations))
                        {
                            _deviceAssociationDrafts.Add(new DeviceRangeDto
                            {
                                Name = range.Name ?? string.Empty,
                                From = range.From ?? string.Empty,
                                To = range.To ?? string.Empty,
                            });
                        }
                    }

                    _lastDeviceAssociationSignature = deviceSig;
                    RebuildDeviceAssociationRows();
                }
            }
            finally
            {
                _isSyncingForms = false;
            }
        }

        if ((flags & SyncFlags.ExtraRecipients) != 0)
        {
            var extraItems = _vm.Snapshot(_vm.ExtraRecipients)
                .Select((r, idx) => new AlertExtraRecipientDisplayItem(idx, r))
                .ToList();
            UiDispatcherHelper.SyncCollection(ExtraRecipientItems, extraItems);
            ExtraRecipientsCountText = string.Format(
                CultureInfo.CurrentCulture,
                "{0} / {1}",
                extraItems.Count,
                SystemSettingsViewModel.MaxExtraAlertRecipients);
            OnPropertyChanged(nameof(CanAddExtraRecipient));
        }

        if ((flags & SyncFlags.GateUsers) != 0)
        {
            var isAdmin = IsAdmin;
            var currentUser = CurrentUsername;
            var providerNames = BuildSsoProviderNameLookup();
            var userItems = _vm.Snapshot(_vm.GateUsers)
                .Select(u => new GateUserDisplayItem(
                    u,
                    isAdmin && !string.Equals(u.Username, currentUser, StringComparison.OrdinalIgnoreCase),
                    providerNames))
                .ToList();
            UiDispatcherHelper.SyncCollection(GateUserItems, userItems);
            UiDispatcherHelper.SyncCollection(PendingShareInviteItems, _vm.Snapshot(_vm.PendingShareInvites));
        }

        if ((flags & SyncFlags.GateSso) != 0)
        {
            OnPropertyChanged(nameof(IsAdmin));
            OnPropertyChanged(nameof(CanEditSso));
            SsoBusy = _vm.SsoBusy;
            SsoStatusText = _vm.SsoStatusMessage ?? string.Empty;
            SsoErrorText = _vm.SsoErrorMessage ?? string.Empty;
            LastSsoTestSummary = FormatSsoTestSummary(_vm.LastSsoTestResult);

            var gateSsoItems = _vm.Snapshot(_vm.GateSsoProviders)
                .Select(static p => new GateSsoProviderDisplayItem(p))
                .ToList();
            UiDispatcherHelper.SyncCollection(GateSsoProviderItems, gateSsoItems);
        }

        if ((flags & SyncFlags.CustomDomain) != 0)
        {
            DomainBusy = _vm.DomainBusy;
            DomainStatusText = _vm.DomainStatusMessage ?? string.Empty;
            DomainErrorText = _vm.DomainError ?? string.Empty;

            var domainInfo = _vm.GateDomain;
            var record = domainInfo?.Domain;
            var expected = domainInfo?.Expected;

            var serverDomain = record?.Domain ?? string.Empty;
            if (forceRebuild || !string.Equals(_lastSyncedDomainName, serverDomain, StringComparison.Ordinal))
            {
                _isSyncingForms = true;
                try
                {
                    _vm.DomainInput = serverDomain;
                    DomainInput = serverDomain;
                    _lastSyncedDomainName = serverDomain;
                }
                finally
                {
                    _isSyncingForms = false;
                }
            }

            DomainCnameTarget = expected?.CnameTarget ?? string.Empty;
            DomainTxtName = expected?.TxtName ?? string.Empty;
            DomainTxtValue = expected?.TxtValue ?? string.Empty;

            var aTargets = (expected?.ATargets ?? [])
                .Where(static ip => !string.IsNullOrWhiteSpace(ip))
                .Select(static ip => new CopyableTextItem(ip.Trim()))
                .ToList();
            UiDispatcherHelper.SyncCollection(DomainATargetItems, aTargets);

            var recordError = record?.LastError ?? string.Empty;
            DomainLastCheckErrorText = !string.IsNullOrWhiteSpace(recordError)
                && !string.Equals(recordError.Trim(), DomainErrorText.Trim(), StringComparison.OrdinalIgnoreCase)
                ? $"Last DNS check error: {recordError.Trim()}"
                : string.Empty;

            DomainMetaLine = FormatDomainMetaLine(record);
            if (domainInfo is not null)
            {
                _shellVm.UpdateActiveGateCustomDomain(_vm.EffectiveVerifiedCustomDomain);
            }

            SyncDirectSignInLinks();

            OnPropertyChanged(nameof(IsAdmin));
            OnPropertyChanged(nameof(IsCustomDomainsEnabled));
            OnPropertyChanged(nameof(ShowCustomDomainsDisabledNotice));
            OnPropertyChanged(nameof(ShowDomainTxtDisabledWarning));
            OnPropertyChanged(nameof(HasConfiguredDomain));
            OnPropertyChanged(nameof(IsDomainVerified));
            OnPropertyChanged(nameof(IsDomainPending));
            OnPropertyChanged(nameof(IsDomainNotConfigured));
            OnPropertyChanged(nameof(ShowDomainTxtRecord));
            OnPropertyChanged(nameof(ShowDomainDnsSetup));
            OnPropertyChanged(nameof(CanEditDomain));
            OnPropertyChanged(nameof(CanSaveDomain));
            OnPropertyChanged(nameof(CanVerifyDomain));
            OnPropertyChanged(nameof(CanRemoveDomain));
        }

        if ((flags & SyncFlags.GateEmail) != 0)
        {
            EmailBusy = _vm.EmailBusy;
            EmailTestBusy = _vm.EmailTestBusy;
            EmailStatusIsError = _vm.EmailStatusIsError;
            EmailStatusText = _vm.EmailStatusMessage ?? string.Empty;

            var serverSettings = _vm.GateEmailSettings;
            if (forceRebuild || !ReferenceEquals(_lastSyncedGateEmailSettings, serverSettings))
            {
                _isSyncingForms = true;
                try
                {
                    EmailFromName = _vm.EmailFromName;
                    EmailReplyTo = _vm.EmailReplyTo;
                    EmailSmtpHost = _vm.EmailSmtpHost;
                    EmailFromAddress = _vm.EmailFromAddress;
                    EmailSmtpUsername = _vm.EmailSmtpUsername;

                    if (EmailModeComboBox is not null)
                    {
                        XamlHelpers.SelectComboByTag(EmailModeComboBox, _vm.EmailMode, 0);
                    }

                    if (EmailSmtpPortComboBox is not null)
                    {
                        XamlHelpers.SelectComboByTag(
                            EmailSmtpPortComboBox,
                            _vm.EmailSmtpPort.ToString(CultureInfo.InvariantCulture),
                            0);
                    }

                    if (EmailSmtpSecurityComboBox is not null)
                    {
                        XamlHelpers.SelectComboByTag(EmailSmtpSecurityComboBox, _vm.EmailSmtpSecurity, 0);
                    }

                    if (EmailSmtpPasswordBox is not null && string.IsNullOrEmpty(_vm.EmailSmtpPassword))
                    {
                        EmailSmtpPasswordBox.Password = string.Empty;
                    }

                    _lastSyncedGateEmailSettings = serverSettings;
                }
                finally
                {
                    _isSyncingForms = false;
                }
            }

            EmailMetaLine = FormatGateEmailMetaLine(serverSettings, _vm.EmailTestedAt);
            OnPropertyChanged(nameof(IsAdmin));
            NotifyGateEmailComputedProperties();
        }

        // Section 1: Security & Resident Portal (x:Load deferred)
        var portalFlags = flags & SyncFlags.PortalSection;
        if (portalFlags != 0)
        {
            if (!IsPortalSectionLoaded)
            {
                _deferredSyncFlags |= portalFlags;
            }
            else
            {
                if ((portalFlags & SyncFlags.PrefsPortal) != 0)
                {
                    SyncPortalFormFromVm(forceRebuild);
                }

                if ((portalFlags & SyncFlags.Reports) != 0)
                {
                    var openReports = _vm.Snapshot(_vm.SuspiciousReports)
                        .Where(r => XamlHelpers.IsPendingStatus(r.Status))
                        .ToList();
                    UiDispatcherHelper.SyncCollection(PendingReports, openReports);
                    PendingReportsCountText = openReports.Count.ToString(CultureInfo.CurrentCulture);
                }

                if ((portalFlags & SyncFlags.Requests) != 0)
                {
                    var openRequests = _vm.Snapshot(_vm.ResidentRequests)
                        .Where(r => XamlHelpers.IsPendingStatus(r.Status))
                        .ToList();
                    UiDispatcherHelper.SyncCollection(PendingRequests, openRequests);
                    PendingRequestsCountText = openRequests.Count.ToString(CultureInfo.CurrentCulture);
                }
            }
        }

        // Section 2: Gate Configuration (x:Load deferred)
        if ((flags & SyncFlags.PrefsGateConfig) != 0)
        {
            OnPropertyChanged(nameof(SupportsApb));
            OnPropertyChanged(nameof(SupportsElevators));
            OnPropertyChanged(nameof(ShowTrackerCard));
            OnPropertyChanged(nameof(TrackerCardDescription));
            if (!IsGateConfigSectionLoaded)
            {
                _deferredSyncFlags |= SyncFlags.PrefsGateConfig;
            }
            else
            {
                _isSyncingForms = true;
                try
                {
                    SyncGateConfigFormFromVm();
                }
                finally
                {
                    _isSyncingForms = false;
                }
            }
        }

        // Section 3: Cameras (x:Load deferred)
        var cameraFlags = flags & SyncFlags.CamerasSection;
        if (cameraFlags != 0)
        {
            OnPropertyChanged(nameof(CanTestOrDeleteCameras));
            if (!IsCamerasSectionLoaded)
            {
                _deferredSyncFlags |= cameraFlags;
            }
            else
            {
                if ((cameraFlags & SyncFlags.Cameras) != 0)
                {
                    _isSyncingForms = true;
                    try
                    {
                        SyncCameraFormFromVm(forceRebuild);
                    }
                    finally
                    {
                        _isSyncingForms = false;
                    }
                }

                if ((cameraFlags & SyncFlags.CameraTest) != 0)
                {
                    var camResults = _vm.LastCameraTest?.Results ?? _vm.LastCameraTest?.Channels ?? [];
                    UiDispatcherHelper.SyncCollection(CameraTestResults, camResults);
                }

                OnPropertyChanged(nameof(CanAddCameraChannel));
            }
        }

        // Section 4: API Keys & Webhooks (x:Load deferred)
        var integrationsFlags = flags & SyncFlags.IntegrationsSection;
        if (integrationsFlags != 0)
        {
            if (!IsIntegrationsSectionLoaded)
            {
                _deferredSyncFlags |= integrationsFlags;
            }
            else
            {
                if ((integrationsFlags & SyncFlags.ApiKeys) != 0)
                {
                    UiDispatcherHelper.SyncCollection(ApiKeyItems, _vm.Snapshot(_vm.ApiKeys));
                }

                if ((integrationsFlags & SyncFlags.Webhooks) != 0)
                {
                    UiDispatcherHelper.SyncCollection(WebhookItems, _vm.Snapshot(_vm.Webhooks));
                }
            }
        }
    }
}
