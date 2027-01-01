using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.System;

namespace Doorking.WinUI.Views;

/// <summary>Directory search, selection, bulk actions, and resident detail pane for StaffShellPage.</summary>
public sealed partial class StaffShellPage
{
    private void PopulateBulkSecurityLevelCombo()
    {
        BulkSecurityLevelComboBox.Items.Clear();
        for (var level = 0; level <= 30; level++)
        {
            BulkSecurityLevelComboBox.Items.Add(new ComboBoxItem
            {
                Content = string.Create(CultureInfo.CurrentCulture, $"Level {level:D2}"),
                Tag = level,
            });
        }

        BulkSecurityLevelComboBox.SelectedIndex = 0;
    }

    public string AddDirectoryEntryLabel =>
        string.Equals(_directoryTypeFilter, "Vendor", StringComparison.OrdinalIgnoreCase)
            ? "Add Vendor"
            : "Add Resident";

    public string DirectorySearchText
    {
        get => _directorySearchText;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _directorySearchText, safe))
            {
                _directorySearchDebounceTimer.Stop();
                if (safe.Length == 0)
                {
                    ApplyDirectorySearchFilter();
                }
                else
                {
                    _directorySearchDebounceTimer.Start();
                }
            }
        }
    }

    public string TransactionSearchText
    {
        get => _transactionSearchText;
        set
        {
            var safe = value ?? string.Empty;
            if (SetField(ref _transactionSearchText, safe))
            {
                _transactionSearchDebounceTimer.Stop();
                if (safe.Length == 0)
                {
                    SyncFilteredTransactions();
                }
                else
                {
                    _transactionSearchDebounceTimer.Start();
                }
            }
        }
    }

    private void OnDirectorySearchDebounceTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) =>
        ApplyDirectorySearchFilter();

    private void OnTransactionSearchDebounceTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) =>
        SyncFilteredTransactions();

    private void ApplyDirectorySearchFilter()
    {
        _vm.SearchQuery = _directorySearchText;
        SyncResidentsCollectionPreservingSelection();
    }

    public bool ShowEmptySlots
    {
        get => _showEmptySlots;
        set
        {
            if (SetField(ref _showEmptySlots, value))
            {
                _vm.ShowEmptySlots = value;
                SyncResidentsCollectionPreservingSelection();
            }
        }
    }

    public bool HasSelectedResident => _selectedResident is not null;

    public string SelectedResidentName =>
        string.IsNullOrWhiteSpace(_selectedResident?.Name) ? "(Unnamed)" : _selectedResident!.Name;

    public string SelectedResidentCodeLabel =>
        _selectedResident is null ? string.Empty : $"#{_selectedResident.DirectoryCode}";

    public string SelectedResidentType =>
        string.IsNullOrWhiteSpace(_selectedResident?.Type) ? "Resident" : _selectedResident!.Type;

    public bool SelectedResidentIsVendor =>
        string.Equals(_selectedResident?.Type, "Vendor", StringComparison.OrdinalIgnoreCase);

    public bool SelectedResidentHidden => _selectedResident?.Hidden == true;

    public string SelectedResidentPhone
    {
        get
        {
            if (_selectedResident is null)
            {
                return "—";
            }

            var area = (_selectedResident.AreaCode ?? string.Empty).Trim();
            var phone = (_selectedResident.Phone ?? string.Empty).Trim();
            if (area.Length == 0 && phone.Length == 0)
            {
                return "—";
            }

            return area.Length > 0 && phone.Length > 0 ? $"({area}) {phone}" : area.Length > 0 ? area : phone;
        }
    }

    public string SelectedResidentEmail =>
        string.IsNullOrWhiteSpace(_selectedResident?.Email) ? "—" : _selectedResident!.Email!;

    public string SelectedResidentPortalStatus
    {
        get
        {
            if (_selectedResident is null)
            {
                return "Not linked";
            }

            if (_selectedResident.PortalEnabled == true)
            {
                return "Portal Enabled";
            }

            if (_selectedResident.PortalInvited == true)
            {
                return "Invited";
            }

            return "Not linked";
        }
    }

    public bool SelectedResidentHasEntryCode => !string.IsNullOrWhiteSpace(_selectedResident?.EntryCode);

    public string SelectedResidentEntryCodeDisplay
    {
        get
        {
            var code = _selectedResident?.EntryCode;
            if (string.IsNullOrWhiteSpace(code))
            {
                return "None";
            }

            return _isDetailCodeRevealed ? code : "••••";
        }
    }

    public string DetailRevealCodeButtonText => _isDetailCodeRevealed ? "Hide" : "Reveal";

    public string SelectedResidentNote
    {
        get => _selectedResidentNote;
        set => SetField(ref _selectedResidentNote, value ?? string.Empty);
    }

    public string SelectedResidentTxCountText =>
        SelectedResidentTransactions.Count.ToString(CultureInfo.CurrentCulture);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanAdminForceOverwrite));
                OnPropertyChanged(nameof(CanRetryCloudSendNow));
                OnPropertyChanged(nameof(CanCheckPullCloudNow));
            }
        }
    }

    public bool IsLoadingOlderTransactions
    {
        get => _isLoadingOlderTransactions;
        private set => SetField(ref _isLoadingOlderTransactions, value);
    }

    public bool IsRelaysBusy
    {
        get => _isRelaysBusy;
        private set => SetField(ref _isRelaysBusy, value);
    }

    public bool IsSendPreviewBusy
    {
        get => _isSendPreviewBusy;
        private set
        {
            if (SetField(ref _isSendPreviewBusy, value))
            {
                OnPropertyChanged(nameof(CanPreviewSend));
                OnPropertyChanged(nameof(CanRetryCloudSendNow));
            }
        }
    }

    public bool CanPreviewSend => SupportsServerInitiated && !IsSendPreviewBusy && _canOfferSend;

    public bool HasUnsentOrPendingChanges
    {
        get => _hasUnsentOrPendingChanges;
        private set => SetField(ref _hasUnsentOrPendingChanges, value);
    }

    public bool CanOfferSend
    {
        get => _canOfferSend;
        private set
        {
            if (SetField(ref _canOfferSend, value))
            {
                OnPropertyChanged(nameof(CanPreviewSend));
            }
        }
    }

    public bool CanResetWorkingCopy
    {
        get => _canResetWorkingCopy;
        private set => SetField(ref _canResetWorkingCopy, value);
    }

    public bool HasOlderTransactions
    {
        get => _hasOlderTransactions;
        private set => SetField(ref _hasOlderTransactions, value);
    }

    public bool CanLoadOlderTransactions
    {
        get => _canLoadOlderTransactions;
        private set => SetField(ref _canLoadOlderTransactions, value);
    }

    public string BridgeUnsafeWarning
    {
        get => _bridgeUnsafeWarning;
        private set
        {
            if (SetField(ref _bridgeUnsafeWarning, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBridgeUnsafeWarning));
            }
        }
    }

    public bool HasBridgeUnsafeWarning => _bridgeUnsafeWarning.Length > 0;

    public string ClockWarningNote
    {
        get => _clockWarningNote;
        private set
        {
            if (SetField(ref _clockWarningNote, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasClockWarning));
            }
        }
    }

    public bool HasClockWarning => _clockWarningNote.Length > 0;

    public string PreviewFenceNotice
    {
        get => _previewFenceNotice;
        private set
        {
            if (SetField(ref _previewFenceNotice, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasPreviewFenceNotice));
            }
        }
    }

    public bool HasPreviewFenceNotice => _previewFenceNotice.Length > 0;

    public string CheckGateFirstNotice
    {
        get => _checkGateFirstNotice;
        private set
        {
            if (SetField(ref _checkGateFirstNotice, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasCheckGateFirstNotice));
            }
        }
    }

    public bool HasCheckGateFirstNotice => _checkGateFirstNotice.Length > 0;

    public bool CanConfirmSend
    {
        get => _canConfirmSend;
        private set
        {
            if (SetField(ref _canConfirmSend, value))
            {
                OnPropertyChanged(nameof(CanConfirmSendNow));
            }
        }
    }

    public bool CanConfirmSendNow => SupportsServerInitiated && WritesEnabled && _canConfirmSend && !HasSendBlockers;

    public bool IsOutOfBandConflict
    {
        get => _isOutOfBandConflict;
        private set
        {
            if (SetField(ref _isOutOfBandConflict, value))
            {
                OnPropertyChanged(nameof(CanAdminForceOverwrite));
            }
        }
    }

    public string OutOfBandErrorMessage
    {
        get => _outOfBandErrorMessage;
        private set => SetField(ref _outOfBandErrorMessage, value ?? string.Empty);
    }

    public bool HasCloudRecoveryBanner
    {
        get => _hasCloudRecoveryBanner;
        private set => SetField(ref _hasCloudRecoveryBanner, value);
    }

    public string CloudRecoveryBannerTitle
    {
        get => _cloudRecoveryBannerTitle;
        private set => SetField(ref _cloudRecoveryBannerTitle, value ?? string.Empty);
    }

    public string CloudRecoveryErrorMessage
    {
        get => _cloudRecoveryErrorMessage;
        private set => SetField(ref _cloudRecoveryErrorMessage, value ?? string.Empty);
    }

    public string CloudRecoveryInstruction
    {
        get => _cloudRecoveryInstruction;
        private set => SetField(ref _cloudRecoveryInstruction, value ?? string.Empty);
    }

    public bool CanCloudRetry
    {
        get => _canCloudRetry;
        private set => SetField(ref _canCloudRetry, value);
    }

    public bool IsCloudRetryDisabled
    {
        get => _isCloudRetryDisabled;
        private set
        {
            if (SetField(ref _isCloudRetryDisabled, value))
            {
                OnPropertyChanged(nameof(CanRetryCloudSendNow));
            }
        }
    }

    public bool CanCloudRepairInPortal
    {
        get => _canCloudRepairInPortal;
        private set => SetField(ref _canCloudRepairInPortal, value);
    }

    public bool CanCloudCheckPull
    {
        get => _canCloudCheckPull;
        private set => SetField(ref _canCloudCheckPull, value);
    }

    public bool IsCloudCheckPullDisabled
    {
        get => _isCloudCheckPullDisabled;
        private set
        {
            if (SetField(ref _isCloudCheckPullDisabled, value))
            {
                OnPropertyChanged(nameof(CanCheckPullCloudNow));
                OnPropertyChanged(nameof(CanPullResidents));
            }
        }
    }

    public bool CanCloudOverwrite
    {
        get => _canCloudOverwrite;
        private set => SetField(ref _canCloudOverwrite, value);
    }

    public string LinkOfflineText
    {
        get => _linkOfflineText;
        private set
        {
            if (SetField(ref _linkOfflineText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasLinkOffline));
            }
        }
    }

    public bool HasLinkOffline => _linkOfflineText.Length > 0;

    public bool HasSendPreview
    {
        get => _hasSendPreview;
        private set => SetField(ref _hasSendPreview, value);
    }

    /// <summary>False for client-initiated connection types (Local RS-232 / Web Serial).</summary>
    public bool SupportsServerInitiated
    {
        get => _supportsServerInitiated;
        private set
        {
            if (SetField(ref _supportsServerInitiated, value))
            {
                OnPropertyChanged(nameof(CanPreviewSend));
                OnPropertyChanged(nameof(CanConfirmSendNow));
                OnPropertyChanged(nameof(CanRetryCloudSendNow));
                OnPropertyChanged(nameof(CanCheckPullCloudNow));
                OnPropertyChanged(nameof(CanPullResidents));
            }
        }
    }

    public string ServerInitiatedUnavailableNote
    {
        get => _serverInitiatedUnavailableNote;
        private set => SetField(ref _serverInitiatedUnavailableNote, value ?? string.Empty);
    }

    /// <summary>False for connection types without live relays (IM Server Modem, Local RS-232).</summary>
    public bool SupportsLiveRelays
    {
        get => _supportsLiveRelays;
        private set => SetField(ref _supportsLiveRelays, value);
    }

    public string LiveRelaysUnavailableNote
    {
        get => _liveRelaysUnavailableNote;
        private set => SetField(ref _liveRelaysUnavailableNote, value ?? string.Empty);
    }

    /// <summary>Send preview note for connection types that sync the full board image; empty otherwise.</summary>
    public string FullImageSyncNote
    {
        get => _fullImageSyncNote;
        private set => SetField(ref _fullImageSyncNote, value ?? string.Empty);
    }

    public bool HasConfiguredCameras
    {
        get => _hasConfiguredCameras;
        private set => SetField(ref _hasConfiguredCameras, value);
    }

    public string GateDisplayName
    {
        get => _gateDisplayName;
        private set => SetField(ref _gateDisplayName, value ?? string.Empty);
    }

    public ImageSource? GateLogoSource
    {
        get => _gateLogoSource;
        private set => SetField(ref _gateLogoSource, value);
    }

    public double GateLogoMaxWidth => _gateLogoIsBanner ? 160.0 : 120.0;

    public bool ShowGateLogo => _gateLogoUri is not null && !_gateLogoFailed;

    public bool ShowGateSiteName
    {
        get
        {
            var mode = _shellVm.ActiveGate is not null ? _shellVm.ActiveGateLogoMode : _vm.LogoMode;
            return BrandHelper.ShouldShowGateName(ShowGateLogo, _gateLogoIsBanner, mode);
        }
    }

    private bool IsDarkTheme => ActualTheme == ElementTheme.Dark;

    public string GateSubtitle
    {
        get => _gateSubtitle;
        private set => SetField(ref _gateSubtitle, value ?? string.Empty);
    }

    public string RelaysStatusText
    {
        get => _relaysStatusText;
        private set => SetField(ref _relaysStatusText, value ?? string.Empty);
    }

    public string SendPreviewSummary
    {
        get => _sendPreviewSummary;
        private set => SetField(ref _sendPreviewSummary, value ?? string.Empty);
    }

    public string JobStateBadge
    {
        get => _jobStateBadge;
        private set => SetField(ref _jobStateBadge, value ?? string.Empty);
    }

    public string JobTitle
    {
        get => _jobTitle;
        private set => SetField(ref _jobTitle, value ?? string.Empty);
    }

    public string JobErrorText
    {
        get => _jobErrorText;
        private set => SetField(ref _jobErrorText, value ?? string.Empty);
    }

    private void SyncResidentsCollectionPreservingSelection()
    {
        if (!IsLoaded)
        {
            return;
        }

        _isSyncingSelection = true;
        try
        {
            var filtered = _vm.Snapshot(_vm.FilteredResidents);
            var validCodes = new HashSet<string>(
                _vm.Snapshot(_vm.Residents).Select(r => r.DirectoryCode),
                StringComparer.OrdinalIgnoreCase);
            _selectedDirectoryCodes.RemoveWhere(code => !validCodes.Contains(code));

            var wrapped = filtered
                .Select(r => new DirectoryRowItem(r, _selectedDirectoryCodes.Contains(r.DirectoryCode)))
                .ToList();
            UiDispatcherHelper.SyncCollection(ResidentItems, wrapped);

            if (!string.IsNullOrWhiteSpace(_selectedResidentCode))
            {
                var matching = ResidentItems.FirstOrDefault(r =>
                    string.Equals(r.DirectoryCode, _selectedResidentCode, StringComparison.OrdinalIgnoreCase));
                DirectoryListView.SelectedItem = matching;
            }

            UpdateSelectAllCheckBoxState();
            OnPropertyChanged(nameof(HasBulkSelection));
            OnPropertyChanged(nameof(BulkSelectionLabel));
        }
        finally
        {
            _isSyncingSelection = false;
        }
    }

    private void UpdateSelectAllCheckBoxState()
    {
        if (ResidentItems.Count == 0)
        {
            DirectorySelectAllCheckBox.IsChecked = false;
            return;
        }

        var checkedVisible = ResidentItems.Count(item => _selectedDirectoryCodes.Contains(item.DirectoryCode));
        if (checkedVisible == 0)
        {
            DirectorySelectAllCheckBox.IsChecked = false;
        }
        else if (checkedVisible == ResidentItems.Count)
        {
            DirectorySelectAllCheckBox.IsChecked = true;
        }
        else
        {
            DirectorySelectAllCheckBox.IsChecked = null;
        }
    }

    private void RefreshSelectedResidentDetails(bool preserveDraftNote)
    {
        if (string.IsNullOrWhiteSpace(_selectedResidentCode))
        {
            SetSelectedResidentCore(null, preserveDraftNote: false);
            return;
        }

        var refreshed = _vm.Snapshot(_vm.Residents).FirstOrDefault(r =>
            string.Equals(r.DirectoryCode, _selectedResidentCode, StringComparison.OrdinalIgnoreCase));
        SetSelectedResidentCore(refreshed, preserveDraftNote);
    }

    private void SetSelectedResidentCore(ResidentRowDto? resident, bool preserveDraftNote)
    {
        var previousCode = _selectedResident?.DirectoryCode ?? string.Empty;
        var nextCode = resident?.DirectoryCode ?? string.Empty;
        var isSameResident = string.Equals(previousCode, nextCode, StringComparison.OrdinalIgnoreCase) && resident is not null;

        _selectedResident = resident;
        _selectedResidentCode = nextCode;

        if (!isSameResident)
        {
            _isDetailCodeRevealed = false;
        }

        var serverNote = resident?.Note ?? string.Empty;
        if (!preserveDraftNote || !isSameResident || string.Equals(SelectedResidentNote, _lastSavedNote, StringComparison.Ordinal))
        {
            SelectedResidentNote = serverNote;
        }

        _lastSavedNote = serverNote;

        if (resident is null)
        {
            SelectedResidentCards.Clear();
            SelectedResidentTransactions.Clear();
        }
        else
        {
            var cards = (resident.Cards ?? [])
                .Select(card => new ResidentCardDisplayItem(card, _vm.GetCardDeviceName(card)))
                .ToList();
            UiDispatcherHelper.SyncCollection(SelectedResidentCards, cards);

            var recentTx = _vm.GetRecentTransactionsForResident(resident.DirectoryCode, 20)
                .Select(tx => new ResidentTransactionDisplayItem(
                    tx,
                    XamlHelpers.FormatTransactionTimestamp(tx.Date, tx.Time),
                    TransactionHelper.FormatHeadline(tx),
                    tx.Access ?? string.Empty,
                    FormatTransactionRelayDisplay(tx.Relay),
                    tx.Camera))
                .ToList();
            UiDispatcherHelper.SyncCollection(SelectedResidentTransactions, recentTx);
        }

        OnPropertyChanged(nameof(HasSelectedResident));
        OnPropertyChanged(nameof(SelectedResidentName));
        OnPropertyChanged(nameof(SelectedResidentCodeLabel));
        OnPropertyChanged(nameof(SelectedResidentType));
        OnPropertyChanged(nameof(SelectedResidentIsVendor));
        OnPropertyChanged(nameof(SelectedResidentHidden));
        OnPropertyChanged(nameof(SelectedResidentPhone));
        OnPropertyChanged(nameof(SelectedResidentEmail));
        OnPropertyChanged(nameof(SelectedResidentPortalStatus));
        OnPropertyChanged(nameof(SelectedResidentHasEntryCode));
        OnPropertyChanged(nameof(SelectedResidentEntryCodeDisplay));
        OnPropertyChanged(nameof(DetailRevealCodeButtonText));
        OnPropertyChanged(nameof(SelectedResidentTxCountText));
    }

    private string FormatTransactionRelayDisplay(string? rawRelay)
    {
        if (string.IsNullOrWhiteSpace(rawRelay))
        {
            return string.Empty;
        }

        var trimmed = rawRelay.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var relayIndex))
        {
            return _vm.GetRelayDisplayName(relayIndex);
        }

        return trimmed;
    }

    private void OnResidentSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingSelection)
        {
            return;
        }

        var selected = (DirectoryListView.SelectedItem as DirectoryRowItem)?.Row;
        SetSelectedResidentCore(selected, preserveDraftNote: false);
    }

    private void OnDirectoryRowSelectClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: DirectoryRowItem item } cb)
        {
            return;
        }

        var isChecked = cb.IsChecked == true;
        item.IsSelected = isChecked;
        if (isChecked)
        {
            _selectedDirectoryCodes.Add(item.DirectoryCode);
        }
        else
        {
            _selectedDirectoryCodes.Remove(item.DirectoryCode);
        }

        UpdateSelectAllCheckBoxState();
        OnPropertyChanged(nameof(HasBulkSelection));
        OnPropertyChanged(nameof(BulkSelectionLabel));
    }

    private void OnDirectorySelectAllClick(object sender, RoutedEventArgs e)
    {
        var selectAll = DirectorySelectAllCheckBox.IsChecked == true;
        foreach (var item in ResidentItems)
        {
            item.IsSelected = selectAll;
            if (selectAll)
            {
                _selectedDirectoryCodes.Add(item.DirectoryCode);
            }
            else
            {
                _selectedDirectoryCodes.Remove(item.DirectoryCode);
            }
        }

        UpdateSelectAllCheckBoxState();
        OnPropertyChanged(nameof(HasBulkSelection));
        OnPropertyChanged(nameof(BulkSelectionLabel));
    }

    private void OnBulkClearSelectionClick(object sender, RoutedEventArgs e)
    {
        _selectedDirectoryCodes.Clear();
        foreach (var item in ResidentItems)
        {
            item.IsSelected = false;
        }

        UpdateSelectAllCheckBoxState();
        OnPropertyChanged(nameof(HasBulkSelection));
        OnPropertyChanged(nameof(BulkSelectionLabel));
    }

    private async void OnBulkSetSecurityLevelClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.SupportsSecurityLevels || _selectedDirectoryCodes.Count == 0)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var level = (BulkSecurityLevelComboBox.SelectedItem as ComboBoxItem)?.Tag is int lvl ? lvl : 0;
            var codes = _selectedDirectoryCodes.ToList();
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = $"Set Security Level {level:D2}",
                        Content = new TextBlock
                        {
                            Text = $"Set security level to {level:D2} on {codes.Count} selected entry(ies) in the working copy?",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Apply",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "BulkSetSecurityLevelDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.BulkResidentsAsync("setSecurityLevel", codes, level);
            _selectedDirectoryCodes.Clear();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnBulkSetSecurityLevelClick");
    }

    private async void OnBulkDeleteSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_selectedDirectoryCodes.Count == 0)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var codes = _selectedDirectoryCodes.ToList();
            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Delete Selected Entries",
                        Content = new TextBlock
                        {
                            Text = $"Delete {codes.Count} selected entry(ies) from the working copy? The physical gate will not change until you Send to Gate.",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        PrimaryButtonText = "Delete selected",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "BulkDeleteSelectedDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            await _vm.BulkResidentsAsync("delete", codes);
            if (_selectedDirectoryCodes.Contains(_selectedResidentCode))
            {
                SetSelectedResidentCore(null, preserveDraftNote: false);
            }

            _selectedDirectoryCodes.Clear();
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnBulkDeleteSelectedClick");
    }

    private void OnCloseResidentDetailClick(object sender, RoutedEventArgs e)
    {
        _isSyncingSelection = true;
        try
        {
            DirectoryListView.SelectedItem = null;
        }
        finally
        {
            _isSyncingSelection = false;
        }

        SetSelectedResidentCore(null, preserveDraftNote: false);
    }

    private void OnDetailToggleRevealCodeClick(object sender, RoutedEventArgs e)
    {
        if (!SelectedResidentHasEntryCode)
        {
            return;
        }

        _isDetailCodeRevealed = !_isDetailCodeRevealed;
        OnPropertyChanged(nameof(SelectedResidentEntryCodeDisplay));
        OnPropertyChanged(nameof(DetailRevealCodeButtonText));
    }

    private void OnDetailCopyCodeClick(object sender, RoutedEventArgs e)
    {
        var code = _selectedResident?.EntryCode;
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(code);
        Clipboard.SetContent(package);
        BannerText = "Entry code copied to clipboard.";
    }

    private async void OnDetailSaveNoteClick(object sender, RoutedEventArgs e)
    {
        if (_selectedResident is not { } resident)
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            var noteToSave = SelectedResidentNote;
            await _vm.SaveResidentNoteAsync(resident.DirectoryCode, noteToSave);
            _lastSavedNote = noteToSave;
            SyncFromVm();
        }, msg => ErrorText = msg, "StaffShellPage.OnDetailSaveNoteClick");
    }

    private async void OnDetailEditResidentClick(object sender, RoutedEventArgs e)
    {
        if (_selectedResident is not { } resident)
        {
            return;
        }

        await UiErrorGuard.RunAsync(() => ShowResidentEditorDialogAsync(resident), msg => ErrorText = msg, "StaffShellPage.OnDetailEditResidentClick");
    }

    private async void OnDetailPdfResidentClick(object sender, RoutedEventArgs e)
    {
        if (_selectedResident is not { } resident)
        {
            return;
        }

        await UiErrorGuard.RunAsync(() => DownloadAndSaveResidentPdfAsync(resident), msg => ErrorText = msg, "StaffShellPage.OnDetailPdfResidentClick");
    }

    private async void OnDetailDeleteResidentClick(object sender, RoutedEventArgs e)
    {
        if (_selectedResident is not { } resident)
        {
            return;
        }

        await UiErrorGuard.RunAsync(() => ConfirmAndDeleteResidentAsync(resident), msg => ErrorText = msg, "StaffShellPage.OnDetailDeleteResidentClick");
    }
}
