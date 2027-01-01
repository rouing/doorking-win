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

/// <summary>Per-gate custom domain and outbound SMTP email properties and handlers for System Settings.</summary>
public sealed partial class SystemSettingsControl
{
    public bool DomainBusy
    {
        get => _domainBusy;
        private set
        {
            if (SetField(ref _domainBusy, value))
            {
                OnPropertyChanged(nameof(CanEditDomain));
                OnPropertyChanged(nameof(CanSaveDomain));
                OnPropertyChanged(nameof(CanVerifyDomain));
                OnPropertyChanged(nameof(CanRemoveDomain));
            }
        }
    }

    public string DomainInput
    {
        get => _domainInput;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _domainInput, safe))
            {
                if (!_isSyncingForms)
                {
                    _vm.DomainInput = safe;
                }

                OnPropertyChanged(nameof(CanSaveDomain));
            }
        }
    }

    public string DomainStatusText
    {
        get => _domainStatusText;
        private set
        {
            if (SetField(ref _domainStatusText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasDomainStatus));
            }
        }
    }

    public bool HasDomainStatus => !string.IsNullOrWhiteSpace(DomainStatusText);

    public string DomainErrorText
    {
        get => _domainErrorText;
        private set
        {
            if (SetField(ref _domainErrorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasDomainError));
            }
        }
    }

    public bool HasDomainError => !string.IsNullOrWhiteSpace(DomainErrorText);

    public string DomainLastCheckErrorText
    {
        get => _domainLastCheckErrorText;
        private set
        {
            if (SetField(ref _domainLastCheckErrorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasDomainLastCheckError));
            }
        }
    }

    public bool HasDomainLastCheckError => !string.IsNullOrWhiteSpace(DomainLastCheckErrorText);

    public string DomainMetaLine
    {
        get => _domainMetaLine;
        private set => SetField(ref _domainMetaLine, value ?? string.Empty);
    }

    public string DomainCnameTarget
    {
        get => _domainCnameTarget;
        private set
        {
            if (SetField(ref _domainCnameTarget, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(ShowDomainDnsSetup));
            }
        }
    }

    public string DomainTxtName
    {
        get => _domainTxtName;
        private set
        {
            if (SetField(ref _domainTxtName, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(ShowDomainTxtRecord));
            }
        }
    }

    public string DomainTxtValue
    {
        get => _domainTxtValue;
        private set
        {
            if (SetField(ref _domainTxtValue, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(ShowDomainTxtRecord));
            }
        }
    }

    public bool IsCustomDomainsEnabled => _vm.GateDomain?.Enabled == true;

    public bool ShowCustomDomainsDisabledNotice => _vm.GateDomain is not null && !_vm.GateDomain.Enabled;

    public bool ShowDomainTxtDisabledWarning => _vm.GateDomain is { Enabled: true, Expected.RequireTxt: false };

    public bool HasConfiguredDomain => !string.IsNullOrWhiteSpace(_vm.GateDomain?.Domain?.Domain);

    public bool IsDomainVerified =>
        HasConfiguredDomain
        && string.Equals(_vm.GateDomain?.Domain?.Status, "verified", StringComparison.OrdinalIgnoreCase);

    public bool IsDomainPending => HasConfiguredDomain && !IsDomainVerified;

    public bool IsDomainNotConfigured => !HasConfiguredDomain;

    public bool ShowDomainTxtRecord =>
        _vm.GateDomain is { Enabled: true, Expected.RequireTxt: true }
        && !string.IsNullOrWhiteSpace(DomainTxtName)
        && !string.IsNullOrWhiteSpace(DomainTxtValue);

    public bool ShowDomainDnsSetup =>
        IsCustomDomainsEnabled
        && (HasConfiguredDomain || !string.IsNullOrWhiteSpace(DomainCnameTarget) || DomainATargetItems.Count > 0);

    public bool CanEditDomain => IsAdmin && !DomainBusy && IsCustomDomainsEnabled;

    public bool CanSaveDomain => CanEditDomain && _vm.CanSaveDomain;

    public bool CanVerifyDomain => CanEditDomain && HasConfiguredDomain;

    public bool CanRemoveDomain => IsAdmin && !DomainBusy && HasConfiguredDomain;

    public bool IsEmailAnyBusy => _emailBusy || _emailTestBusy;

    public bool EmailBusy
    {
        get => _emailBusy;
        private set
        {
            if (SetField(ref _emailBusy, value))
            {
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public bool EmailTestBusy
    {
        get => _emailTestBusy;
        private set
        {
            if (SetField(ref _emailTestBusy, value))
            {
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailStatusText
    {
        get => _emailStatusText;
        private set
        {
            if (SetField(ref _emailStatusText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasEmailStatus));
            }
        }
    }

    public bool EmailStatusIsError
    {
        get => _emailStatusIsError;
        private set
        {
            if (SetField(ref _emailStatusIsError, value))
            {
                OnPropertyChanged(nameof(EmailStatusSeverity));
            }
        }
    }

    public bool HasEmailStatus => !string.IsNullOrWhiteSpace(EmailStatusText);

    public InfoBarSeverity EmailStatusSeverity =>
        EmailStatusIsError ? InfoBarSeverity.Error : InfoBarSeverity.Success;

    public string EmailFromName
    {
        get => _emailFromName;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _emailFromName, safe) && !_isSyncingForms)
            {
                _vm.EmailFromName = safe;
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailReplyTo
    {
        get => _emailReplyTo;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _emailReplyTo, safe) && !_isSyncingForms)
            {
                _vm.EmailReplyTo = safe;
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailSmtpHost
    {
        get => _emailSmtpHost;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _emailSmtpHost, safe) && !_isSyncingForms)
            {
                _vm.EmailSmtpHost = safe;
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailFromAddress
    {
        get => _emailFromAddress;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _emailFromAddress, safe) && !_isSyncingForms)
            {
                _vm.EmailFromAddress = safe;
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailSmtpUsername
    {
        get => _emailSmtpUsername;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _emailSmtpUsername, safe) && !_isSyncingForms)
            {
                _vm.EmailSmtpUsername = safe;
                NotifyGateEmailComputedProperties();
            }
        }
    }

    public string EmailMetaLine
    {
        get => _emailMetaLine;
        private set => SetField(ref _emailMetaLine, value ?? string.Empty);
    }

    public bool IsSmtpEmailMode => _vm.IsSmtpEmailMode;

    public bool IsSavedSmtpEmailMode =>
        string.Equals(_vm.GateEmailSettings?.Mode, "smtp", StringComparison.OrdinalIgnoreCase);

    public bool IsSavedDefaultEmailMode => !IsSavedSmtpEmailMode;

    public bool HasEmailTestedAt => !string.IsNullOrWhiteSpace(_vm.EmailTestedAt);

    public bool HasUnsavedEmailChanges => _vm.HasUnsavedEmailChanges;

    public bool HasCustomEmailSettings => _vm.HasCustomEmailSettings;

    public bool ShowPlatformEmailDisabledNotice =>
        _vm.GateEmailSettings is not null && !_vm.EmailPlatformEnabled && !IsSmtpEmailMode;

    public string EmailPlatformSummaryLine =>
        !IsSmtpEmailMode
        && _vm.EmailPlatformEnabled
        && !string.IsNullOrWhiteSpace(_vm.EmailPlatformFromAddress)
            ? $"Sending via platform default address: {_vm.EmailPlatformFromAddress}"
            : string.Empty;

    public bool ShowEmailSmtpPasswordReentryWarning =>
        IsSmtpEmailMode && _vm.EmailSmtpCredentialsChanged && string.IsNullOrEmpty(_vm.EmailSmtpPassword);

    public string EmailSmtpPasswordPlaceholder =>
        _vm.EmailSmtpCredentialsChanged
            ? "Re-enter password (host, port, security mode, or username changed)"
            : _vm.EmailHasSavedPassword
                ? "Saved (leave blank to keep)"
                : "Enter SMTP password";

    public string EmailSmtpPasswordHint =>
        _vm.EmailHasSavedPassword
            ? "A password is saved on the server. Leave blank to keep it unless you change the host, port, security mode, or username."
            : "Leave blank only if your SMTP server does not require authentication.";

    public bool CanEditGateEmail => IsAdmin && !IsEmailAnyBusy;

    public bool CanSaveGateEmail => IsAdmin && _vm.CanSaveGateEmail;

    public bool HasGateEmailLoadError => IsAdmin && _vm.HasGateEmailLoadError;

    public string GateEmailLoadErrorText => _vm.GateEmailLoadError ?? string.Empty;

    public bool CanTestGateEmail => IsAdmin && _vm.CanTestGateEmail;

    public bool CanResetGateEmail => IsAdmin && _vm.CanResetGateEmail;

    private void NotifyGateEmailComputedProperties()
    {
        OnPropertyChanged(nameof(IsEmailAnyBusy));
        OnPropertyChanged(nameof(IsSmtpEmailMode));
        OnPropertyChanged(nameof(IsSavedSmtpEmailMode));
        OnPropertyChanged(nameof(IsSavedDefaultEmailMode));
        OnPropertyChanged(nameof(HasEmailTestedAt));
        OnPropertyChanged(nameof(HasUnsavedEmailChanges));
        OnPropertyChanged(nameof(HasCustomEmailSettings));
        OnPropertyChanged(nameof(ShowPlatformEmailDisabledNotice));
        OnPropertyChanged(nameof(EmailPlatformSummaryLine));
        OnPropertyChanged(nameof(ShowEmailSmtpPasswordReentryWarning));
        OnPropertyChanged(nameof(EmailSmtpPasswordPlaceholder));
        OnPropertyChanged(nameof(EmailSmtpPasswordHint));
        OnPropertyChanged(nameof(CanEditGateEmail));
        OnPropertyChanged(nameof(CanSaveGateEmail));
        OnPropertyChanged(nameof(HasGateEmailLoadError));
        OnPropertyChanged(nameof(GateEmailLoadErrorText));
        OnPropertyChanged(nameof(CanTestGateEmail));
        OnPropertyChanged(nameof(CanResetGateEmail));
    }

    // --- Per-Gate Custom Domain Handlers ---

    private static string FormatDomainMetaLine(GateDomainRecordDto? record)
    {
        if (record is null || string.IsNullOrWhiteSpace(record.Domain))
        {
            return string.Empty;
        }

        var parts = new List<string>(3);
        var isVerified = string.Equals(record.Status, "verified", StringComparison.OrdinalIgnoreCase);
        if (isVerified)
        {
            parts.Add($"Active domain: {record.Domain}");
            if (!string.IsNullOrWhiteSpace(record.RecordType))
            {
                var recordLabel = string.Equals(record.RecordType, "cname", StringComparison.OrdinalIgnoreCase)
                    ? "CNAME"
                    : string.Equals(record.RecordType, "a", StringComparison.OrdinalIgnoreCase)
                        ? "A / AAAA"
                        : record.RecordType.ToUpperInvariant();
                parts.Add($"Matched via {recordLabel}");
            }

            if (!string.IsNullOrWhiteSpace(record.VerifiedAt))
            {
                parts.Add($"Verified: {XamlHelpers.FormatLocalDateTimeOrFallback(record.VerifiedAt, "Just now")}");
            }
        }
        else
        {
            parts.Add($"Pending domain: {record.Domain}");
            if (!string.IsNullOrWhiteSpace(record.LastCheckedAt))
            {
                parts.Add($"Last checked: {XamlHelpers.FormatLocalDateTimeOrFallback(record.LastCheckedAt, "Never")}");
            }
        }

        return string.Join(" · ", parts);
    }

    private void OnDomainErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.DomainError = null;
        DomainErrorText = string.Empty;
    }

    private void OnDomainStatusClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.DomainStatusMessage = null;
        DomainStatusText = string.Empty;
    }

    private void OnCopyDomainValueClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string value } && TryCopyTextToClipboard(value))
        {
            DomainStatusText = "Copied to clipboard.";
        }
    }

    private async void OnSaveGateDomainClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanSaveDomain)
            {
                return;
            }

            var candidate = SystemSettingsViewModel.NormalizeDomainInput(DomainInput);
            if (string.IsNullOrWhiteSpace(candidate))
            {
                _vm.DomainError = "Enter a custom domain name (e.g. gate.example.com).";
                ApplySync(SyncFlags.CustomDomain, forceRebuild: false);
                return;
            }

            if (_vm.GateDomain?.Domain is { } existing
                && string.Equals(existing.Status, "verified", StringComparison.OrdinalIgnoreCase))
            {
                var hostWarning = _vm.IsCurrentServerHost(existing.Domain)
                    ? "\n\nWarning: This app is currently connected through this domain."
                    : string.Empty;

                var message = $"Replace the verified custom domain \"{existing.Domain}\" with \"{candidate}\"? HTTPS routing on \"{existing.Domain}\" will stop until \"{candidate}\" passes DNS verification.{hostWarning}";

                var confirmed = await ConfirmActionAsync(
                    "Replace Verified Custom Domain",
                    message,
                    "Save Domain");
                if (!confirmed)
                {
                    return;
                }
            }

            await _vm.SaveGateDomainAsync(candidate);
            ApplySync(SyncFlags.CustomDomain | SyncFlags.GateSso, forceRebuild: false);
        }, msg => DomainErrorText = msg, "SystemSettingsControl.OnSaveGateDomainClick");
    }

    private async void OnVerifyGateDomainClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanVerifyDomain)
            {
                return;
            }

            await _vm.VerifyGateDomainAsync();
            ApplySync(SyncFlags.CustomDomain | SyncFlags.GateSso, forceRebuild: false);
        }, msg => DomainErrorText = msg, "SystemSettingsControl.OnVerifyGateDomainClick");
    }

    private async void OnRemoveGateDomainClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanRemoveDomain || _vm.GateDomain?.Domain is not { } existing || string.IsNullOrWhiteSpace(existing.Domain))
            {
                return;
            }

            var message = _vm.IsCurrentServerHost(existing.Domain)
                ? $"Warning: You are currently connected to this app via \"{existing.Domain}\". Removing it will immediately stop HTTPS and sign-in routing on this hostname, and you will need to reconnect using the server's primary hub URL.\n\nRemove custom domain \"{existing.Domain}\"?"
                : $"Remove custom domain \"{existing.Domain}\" from this gate? HTTPS certificate routing and custom-domain OIDC callbacks for this hostname will stop working.";

            var confirmed = await ConfirmActionAsync(
                "Remove Custom Domain",
                message,
                "Remove Domain");
            if (!confirmed)
            {
                return;
            }

            await _vm.DeleteGateDomainAsync();
            ApplySync(SyncFlags.CustomDomain | SyncFlags.GateSso, forceRebuild: true);
        }, msg => DomainErrorText = msg, "SystemSettingsControl.OnRemoveGateDomainClick");
    }

    // --- Per-Gate Outbound Email Handlers ---

    private static string FormatGateEmailMetaLine(GateEmailSettingsReply? settings, string? testedAt)
    {
        var parts = new List<string>(2);
        var effectiveTestedAt = !string.IsNullOrWhiteSpace(testedAt) ? testedAt : settings?.TestedAt;
        if (!string.IsNullOrWhiteSpace(effectiveTestedAt))
        {
            parts.Add($"Last tested: {XamlHelpers.FormatLocalDateTimeOrFallback(effectiveTestedAt, "Just now")}");
        }

        if (!string.IsNullOrWhiteSpace(settings?.UpdatedAt))
        {
            var updatedAt = XamlHelpers.FormatLocalDateTimeOrFallback(settings.UpdatedAt, "Just now");
            parts.Add(!string.IsNullOrWhiteSpace(settings.UpdatedBy)
                ? $"Updated by {settings.UpdatedBy} · {updatedAt}"
                : $"Updated: {updatedAt}");
        }

        return string.Join("  ·  ", parts);
    }

    private void OnEmailStatusClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.EmailStatusMessage = null;
        _vm.EmailStatusIsError = false;
        EmailStatusIsError = false;
        EmailStatusText = string.Empty;
    }

    private void OnEmailModeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingForms || EmailModeComboBox is null)
        {
            return;
        }

        _vm.EmailMode = GetSelectedComboTag(EmailModeComboBox, "default");
        NotifyGateEmailComputedProperties();
    }

    private void OnEmailSmtpPortSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingForms || EmailSmtpPortComboBox is null)
        {
            return;
        }

        var tag = GetSelectedComboTag(EmailSmtpPortComboBox, "587");
        if (int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
        {
            _vm.EmailSmtpPort = port;
            if (EmailSmtpSecurityComboBox is not null)
            {
                _isSyncingForms = true;
                try
                {
                    XamlHelpers.SelectComboByTag(EmailSmtpSecurityComboBox, _vm.EmailSmtpSecurity, 0);
                }
                finally
                {
                    _isSyncingForms = false;
                }
            }

            NotifyGateEmailComputedProperties();
        }
    }

    private void OnEmailSmtpSecuritySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingForms || EmailSmtpSecurityComboBox is null)
        {
            return;
        }

        _vm.EmailSmtpSecurity = GetSelectedComboTag(EmailSmtpSecurityComboBox, "starttls");
        NotifyGateEmailComputedProperties();
    }

    private void OnEmailSmtpPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncingForms || EmailSmtpPasswordBox is null)
        {
            return;
        }

        _vm.EmailSmtpPassword = EmailSmtpPasswordBox.Password ?? string.Empty;
        NotifyGateEmailComputedProperties();
    }

    private async void OnSaveGateEmailClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanSaveGateEmail)
            {
                return;
            }

            if (string.Equals(_vm.EmailMode, "default", StringComparison.OrdinalIgnoreCase)
                && _vm.GateEmailSettings?.Smtp is not null)
            {
                var confirmed = await ConfirmActionAsync(
                    "Switch to Platform Email",
                    "Switch this gate to platform email? Saved custom SMTP server settings and credentials will be removed. From Name and Reply-To will be saved as entered.",
                    "Switch to Platform Email");
                if (!confirmed)
                {
                    return;
                }
            }

            var saved = await _vm.SaveGateEmailAsync();
            ApplySync(SyncFlags.GateEmail, forceRebuild: saved is not null);
        }, msg =>
        {
            EmailStatusIsError = true;
            EmailStatusText = msg;
        }, "SystemSettingsControl.OnSaveGateEmailClick");
    }

    private async void OnTestGateEmailClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanTestGateEmail)
            {
                return;
            }

            await _vm.TestGateEmailAsync();
            ApplySync(SyncFlags.GateEmail, forceRebuild: false);
        }, msg =>
        {
            EmailStatusIsError = true;
            EmailStatusText = msg;
        }, "SystemSettingsControl.OnTestGateEmailClick");
    }

    private async void OnRetryGateEmailLoadClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (await _vm.RefreshGateEmailAsync())
            {
                ApplySync(SyncFlags.GateEmail, forceRebuild: true);
            }
        }, msg =>
        {
            EmailStatusIsError = true;
            EmailStatusText = msg;
        }, "SystemSettingsControl.OnRetryGateEmailLoadClick");
    }

    private async void OnResetGateEmailClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!CanResetGateEmail)
            {
                return;
            }

            var confirmed = await ConfirmActionAsync(
                "Reset Outbound Email",
                "Reset this gate's outbound email settings to the platform default? Any saved custom SMTP host, credentials, From Name, and Reply-To address will be removed.",
                "Reset to Default");
            if (!confirmed)
            {
                return;
            }

            await _vm.ResetGateEmailAsync();
            ApplySync(SyncFlags.GateEmail, forceRebuild: true);
        }, msg =>
        {
            EmailStatusIsError = true;
            EmailStatusText = msg;
        }, "SystemSettingsControl.OnResetGateEmailClick");
    }
}
