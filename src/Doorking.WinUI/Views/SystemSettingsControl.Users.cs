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

/// <summary>Gate users, sharing, and gate login connection settings for System Settings.</summary>
public sealed partial class SystemSettingsControl
{
    private async void OnCreateGateUserClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var usernameBox = new TextBox
            {
                Header = "Username",
                PlaceholderText = "New account username",
            };
            AutomationProperties.SetAutomationId(usernameBox, "CreateGateUserUsernameBox");

            var emailBox = new TextBox
            {
                Header = "Email (optional — sends invite link if no password)",
                PlaceholderText = "name@example.com",
            };
            AutomationProperties.SetAutomationId(emailBox, "CreateGateUserEmailBox");

            var passwordBox = new PasswordBox
            {
                Header = "Temporary Password (optional, 12+ chars)",
                PlaceholderText = "Leave blank to email an invitation link",
            };
            AutomationProperties.SetAutomationId(passwordBox, "CreateGateUserPasswordBox");

            var roleCombo = new ComboBox
            {
                Header = "Role",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SelectedIndex = 2,
            };
            roleCombo.Items.Add(new ComboBoxItem { Content = "Admin", Tag = "admin" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Editor", Tag = "editor" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Read-Only", Tag = "readonly" });
            AutomationProperties.SetAutomationId(roleCombo, "CreateGateUserRoleComboBox");

            var validationText = CreateValidationTextBlock();

            var form = new StackPanel { Spacing = 12, MinWidth = 420 };
            form.Children.Add(usernameBox);
            form.Children.Add(emailBox);
            form.Children.Add(passwordBox);
            form.Children.Add(roleCombo);
            form.Children.Add(validationText);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Create User",
                        Content = form,
                        PrimaryButtonText = "Create",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "CreateGateUserDialog");

                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        var uname = usernameBox.Text.Trim();
                        var email = emailBox.Text.Trim();
                        var pass = passwordBox.Password;

                        if (string.IsNullOrWhiteSpace(uname))
                        {
                            validationText.Text = "Username is required.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                            return;
                        }

                        if (string.IsNullOrWhiteSpace(email) && string.IsNullOrEmpty(pass))
                        {
                            validationText.Text = "Enter an email for an invite link or set a temporary password.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                            return;
                        }

                        if (!string.IsNullOrEmpty(pass) && pass.Length < 12)
                        {
                            validationText.Text = "Temporary password must be at least 12 characters.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                        }
                    };

                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var role = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "readonly";
            await _vm.CreateGateUserAsync(new CreateGateUserRequest(
                username: usernameBox.Text.Trim(),
                role: role,
                email: string.IsNullOrWhiteSpace(emailBox.Text) ? null : emailBox.Text.Trim(),
                password: string.IsNullOrEmpty(passwordBox.Password) ? null : passwordBox.Password));
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnCreateGateUserClick");
    }

    private async void OnSaveGateLoginClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!_vm.IsConnTypeKnown)
            {
                return;
            }

            var selectedConnType = _selectedGateConnType;
            var connTypeChange = !string.Equals(
                selectedConnType,
                ConnTypeHelper.Normalize(_vm.GateLogin?.ConnType),
                StringComparison.Ordinal)
                    ? selectedConnType
                    : null;
            var masterCode = MasterCodePasswordBox.Password.Trim();
            var masterCodeOrNull = string.IsNullOrEmpty(masterCode) ? null : masterCode;
            var request = selectedConnType switch
            {
                ConnTypes.LocalSerial => new GateLoginUpdateRequest(
                    dksUser: null,
                    masterCode: masterCodeOrNull,
                    connType: connTypeChange,
                    serialBaud: SelectedGateSerialBaud()),
                ConnTypes.NetworkTcp => new GateLoginUpdateRequest(
                    dksUser: null,
                    masterCode: masterCodeOrNull,
                    connType: connTypeChange,
                    netHost: GateNetHost.Trim(),
                    netPort: double.IsNaN(GateNetPort) ? Series1812Helper.DefaultNetPort(_vm.SystemFamily) : (int)Math.Round(GateNetPort)),
                ConnTypes.Rs232 => new GateLoginUpdateRequest(
                    dksUser: null,
                    masterCode: masterCodeOrNull,
                    connType: connTypeChange,
                    serialDevice: GateSerialDevice.Trim(),
                    serialBaud: SelectedGateSerialBaud()),
                ConnTypes.SerialBridge => new GateLoginUpdateRequest(
                    dksUser: null,
                    masterCode: masterCodeOrNull,
                    connType: connTypeChange),
                _ => new GateLoginUpdateRequest(
                    dksUser: DksUser.Trim(),
                    dksPassword: string.IsNullOrEmpty(DksPasswordBox.Password) ? null : DksPasswordBox.Password,
                    masterCode: masterCodeOrNull,
                    connType: connTypeChange,
                    dksPhone: GateDksPhone.Trim()),
            };

            await _vm.SaveGateLoginAsync(request);
            if (string.IsNullOrWhiteSpace(_vm.ErrorMessage))
            {
                DksPasswordBox.Password = string.Empty;
                MasterCodePasswordBox.Password = string.Empty;
            }

            if (_vm.GateLogin is { } savedLogin)
            {
                _shellVm.UpdateActiveGateConnection(savedLogin.ConnType, savedLogin.Capabilities);
            }

            ApplySync(
                string.IsNullOrWhiteSpace(_vm.ErrorMessage) ? SyncFlags.Status | SyncFlags.GateLogin : SyncFlags.Status,
                forceRebuild: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveGateLoginClick");
    }

    private void OnGateConnTypeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingGateConnType)
        {
            return;
        }

        var index = GateConnTypeComboBox.SelectedIndex;
        if (index >= 0 && index < _gateConnTypeOptions.Count)
        {
            SetSelectedGateConnType(_gateConnTypeOptions[index].Value);
        }
    }

    private void RebuildGateConnTypeItems(string? selectedConnType)
    {
        var options = _vm.ConnTypeOptions;
        _isSyncingGateConnType = true;
        try
        {
            _gateConnTypeOptions = options;
            GateConnTypeComboBox.Items.Clear();
            foreach (var option in options)
            {
                GateConnTypeComboBox.Items.Add(option.Label);
            }

            GateConnTypeComboBox.SelectedIndex = options.Count > 0 ? ConnTypeHelper.IndexOf(options, selectedConnType) : -1;
        }
        finally
        {
            _isSyncingGateConnType = false;
        }

        var index = GateConnTypeComboBox.SelectedIndex;
        SetSelectedGateConnType(index >= 0 && index < options.Count ? options[index].Value : ConnTypes.DksCellular);
    }

    private void SetSelectedGateConnType(string connType)
    {
        _selectedGateConnType = ConnTypeHelper.Normalize(connType);
        ConnTypeHelpText = ConnTypeHelper.GetDescription(_selectedGateConnType);
        OnPropertyChanged(nameof(IsSoapLinkSelected));
        OnPropertyChanged(nameof(IsTcpLinkSelected));
        OnPropertyChanged(nameof(IsSerialLinkSelected));
        OnPropertyChanged(nameof(IsClientLinkSelected));
        OnPropertyChanged(nameof(IsBaudRateVisible));
        OnPropertyChanged(nameof(IsMasterCodeEditable));
    }

    private void NotifyGateLoginEditabilityChanged()
    {
        OnPropertyChanged(nameof(IsSoapLinkSelected));
        OnPropertyChanged(nameof(IsTcpLinkSelected));
        OnPropertyChanged(nameof(IsSerialLinkSelected));
        OnPropertyChanged(nameof(IsClientLinkSelected));
        OnPropertyChanged(nameof(IsBaudRateVisible));
        OnPropertyChanged(nameof(IsMasterCodeEditable));
    }

    private void SelectGateSerialBaud(int baud)
    {
        var rates = ConnTypeHelper.SerialBaudRates;
        var index = 0;
        for (var i = 0; i < rates.Count; i++)
        {
            if (rates[i] == baud)
            {
                index = i;
                break;
            }
        }

        GateSerialBaudComboBox.SelectedIndex = index;
    }

    private int SelectedGateSerialBaud()
    {
        var index = GateSerialBaudComboBox.SelectedIndex;
        var rates = ConnTypeHelper.SerialBaudRates;
        return index >= 0 && index < rates.Count ? rates[index] : ConnTypeHelper.DefaultSerialBaud;
    }

    private async void OnShareGateClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var usernameBox = new TextBox
            {
                Header = "Username or email",
                PlaceholderText = "Enter existing DoorKing username or email",
            };
            AutomationProperties.SetAutomationId(usernameBox, "ShareGateUsernameBox");

            var roleCombo = new ComboBox
            {
                Header = "Role",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SelectedIndex = 2,
            };
            roleCombo.Items.Add(new ComboBoxItem { Content = "Admin", Tag = "admin" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Editor", Tag = "editor" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Read-Only", Tag = "readonly" });
            AutomationProperties.SetAutomationId(roleCombo, "ShareGateRoleComboBox");

            var validationText = CreateValidationTextBlock();

            var form = new StackPanel { Spacing = 12, MinWidth = 380 };
            form.Children.Add(usernameBox);
            form.Children.Add(roleCombo);
            form.Children.Add(validationText);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Share Gate",
                        Content = form,
                        PrimaryButtonText = "Share",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "ShareGateDialog");

                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        if (string.IsNullOrWhiteSpace(usernameBox.Text))
                        {
                            validationText.Text = "Username or email is required.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                        }
                    };

                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var role = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "readonly";
            await _vm.ShareGateAsync(usernameBox.Text.Trim(), role);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnShareGateClick");
    }

    private async void OnEditGateUserClick(object sender, RoutedEventArgs e)
    {
        if (!IsAdmin
            || sender is not Button { Tag: GateUserDto user }
            || string.Equals(user.Username, CurrentUsername, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await UiErrorGuard.RunAsync(
            () => ShowEditGateUserDialogAsync(user),
            msg => ErrorText = msg,
            "SystemSettingsControl.OnEditGateUserClick");
    }

    private async Task ShowEditGateUserDialogAsync(GateUserDto user)
    {
        var isResident = string.Equals(user.Role, "resident", StringComparison.OrdinalIgnoreCase);
        var hasPortalUnits = user.PortalUnits is { Count: > 0 };
        var isSelf = string.Equals(user.Username, CurrentUsername, StringComparison.OrdinalIgnoreCase);
        var totalMfa = user.PasskeyCount + user.BiometricKeyCount;

        var draftRole = string.IsNullOrWhiteSpace(user.Role) ? "readonly" : user.Role;
        var draftEmail = user.Email ?? string.Empty;
        var draftPhone = user.Phone ?? string.Empty;
        var draftTempPassword = string.Empty;
        var initialSsoMode = string.IsNullOrWhiteSpace(user.SsoMode)
            ? "off"
            : user.SsoMode.Trim().ToLowerInvariant();
        var draftSsoMode = isResident ? "off" : initialSsoMode;
        var draftSsoProviderId = isResident ? null : user.SsoProviderId;
        var gateSsoProviders = _vm.Snapshot(_vm.GateSsoProviders);

        while (true)
        {
            var pendingAction = EditGateUserDialogAction.None;
            ContentDialog? activeDialog = null;

            var headerStack = new StackPanel { Spacing = 4 };
            var usernameHeader = new TextBlock
            {
                Text = user.Username,
                TextWrapping = TextWrapping.Wrap,
            };
            if (Application.Current.Resources.TryGetValue("SubtitleTextBlockStyle", out var subtitleObj)
                && subtitleObj is Style subtitleStyle)
            {
                usernameHeader.Style = subtitleStyle;
            }

            headerStack.Children.Add(usernameHeader);

            var lastSignInText = new TextBlock
            {
                Text = XamlHelpers.FormatPrefixedLocalDateTime("Last sign-in", user.LastSignIn, "Never"),
                TextWrapping = TextWrapping.Wrap,
            };
            ApplyCaptionSubtleStyle(lastSignInText);
            headerStack.Children.Add(lastSignInText);

            var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            badgeRow.Children.Add(CreateBadgeBorder(user.Role));
            if (user.Invited)
            {
                badgeRow.Children.Add(CreateBadgeBorder("Invited", isWarning: true));
            }

            var ssoBadge = XamlHelpers.FormatSsoBadge(user.SsoProviders);
            if (!string.IsNullOrEmpty(ssoBadge))
            {
                badgeRow.Children.Add(CreateBadgeBorder(ssoBadge));
            }

            badgeRow.Children.Add(CreateBadgeBorder(XamlHelpers.FormatMfaBadge(user.PasskeyCount, user.BiometricKeyCount)));
            headerStack.Children.Add(badgeRow);

            var portalUnitsText = XamlHelpers.FormatPortalUnits(user.PortalUnits);
            if (!string.IsNullOrEmpty(portalUnitsText))
            {
                var portalBlock = new TextBlock
                {
                    Text = portalUnitsText,
                    TextWrapping = TextWrapping.Wrap,
                };
                ApplyCaptionSubtleStyle(portalBlock);
                headerStack.Children.Add(portalBlock);
            }

            var roleCombo = new ComboBox
            {
                Header = "Role",
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            roleCombo.Items.Add(new ComboBoxItem { Content = "Admin", Tag = "admin" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Editor", Tag = "editor" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Read-Only", Tag = "readonly" });
            if (isResident || hasPortalUnits)
            {
                roleCombo.Items.Add(new ComboBoxItem { Content = "Resident", Tag = "resident" });
            }

            var matchedRoleIndex = 2;
            for (var i = 0; i < roleCombo.Items.Count; i++)
            {
                if (roleCombo.Items[i] is ComboBoxItem { Tag: string roleTag }
                    && string.Equals(roleTag, draftRole, StringComparison.OrdinalIgnoreCase))
                {
                    matchedRoleIndex = i;
                    break;
                }
            }

            roleCombo.SelectedIndex = matchedRoleIndex;
            AutomationProperties.SetAutomationId(roleCombo, "EditGateUserRoleComboBox");

            var emailBox = new TextBox
            {
                Header = "Email",
                PlaceholderText = "Optional email address",
                Text = draftEmail,
            };
            AutomationProperties.SetAutomationId(emailBox, "EditGateUserEmailBox");

            var phoneBox = new TextBox
            {
                Header = "Phone",
                PlaceholderText = "Optional phone number",
                Text = draftPhone,
            };
            AutomationProperties.SetAutomationId(phoneBox, "EditGateUserPhoneBox");

            var ssoModeCombo = new ComboBox
            {
                Header = "Single Sign-On",
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            ssoModeCombo.Items.Add(new ComboBoxItem { Content = "Off (password / passkey)", Tag = "off" });
            ssoModeCombo.Items.Add(new ComboBoxItem { Content = "Optional (SSO or password)", Tag = "optional" });
            ssoModeCombo.Items.Add(new ComboBoxItem { Content = "Required (SSO only)", Tag = "required" });
            XamlHelpers.SelectComboByTag(ssoModeCombo, draftSsoMode, 0);
            AutomationProperties.SetAutomationId(ssoModeCombo, "EditGateUserSsoModeComboBox");

            var ssoProviderCombo = new ComboBox
            {
                Header = "SSO Provider",
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var matchedProviderIndex = -1;
            var firstEnabledIndex = -1;
            for (var i = 0; i < gateSsoProviders.Count; i++)
            {
                var provider = gateSsoProviders[i];
                var label = provider.Enabled ? provider.Name : $"{provider.Name} (Disabled)";
                ssoProviderCombo.Items.Add(new ComboBoxItem { Content = label, Tag = provider.Id });
                if (firstEnabledIndex < 0 && provider.Enabled)
                {
                    firstEnabledIndex = i;
                }

                if (!string.IsNullOrWhiteSpace(draftSsoProviderId)
                    && string.Equals(provider.Id, draftSsoProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    matchedProviderIndex = i;
                }
            }

            if (matchedProviderIndex >= 0)
            {
                ssoProviderCombo.SelectedIndex = matchedProviderIndex;
            }
            else if (!string.Equals(draftSsoMode, "off", StringComparison.OrdinalIgnoreCase) && gateSsoProviders.Count > 0)
            {
                ssoProviderCombo.SelectedIndex = firstEnabledIndex >= 0 ? firstEnabledIndex : 0;
            }

            AutomationProperties.SetAutomationId(ssoProviderCombo, "EditGateUserSsoProviderComboBox");

            var ssoSectionPanel = new StackPanel { Spacing = 8 };
            ssoSectionPanel.Children.Add(ssoModeCombo);
            ssoSectionPanel.Children.Add(ssoProviderCombo);

            var editUserValidationText = CreateValidationTextBlock();

            void UpdateSsoFieldVisibility()
            {
                var currentRoleTag = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? draftRole;
                var isResidentRole = string.Equals(currentRoleTag, "resident", StringComparison.OrdinalIgnoreCase);
                ssoSectionPanel.Visibility = !isResidentRole && gateSsoProviders.Count > 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                var currentModeTag = (ssoModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "off";
                var ssoActive = !string.Equals(currentModeTag, "off", StringComparison.OrdinalIgnoreCase);
                ssoProviderCombo.IsEnabled = ssoActive;
                ssoProviderCombo.Visibility = ssoActive ? Visibility.Visible : Visibility.Collapsed;
                if (ssoActive && ssoProviderCombo.SelectedIndex < 0 && gateSsoProviders.Count > 0)
                {
                    ssoProviderCombo.SelectedIndex = firstEnabledIndex >= 0 ? firstEnabledIndex : 0;
                }
            }

            roleCombo.SelectionChanged += (_, _) => UpdateSsoFieldVisibility();
            ssoModeCombo.SelectionChanged += (_, _) => UpdateSsoFieldVisibility();
            UpdateSsoFieldVisibility();

            var tempPasswordBox = new PasswordBox
            {
                Header = "Temporary password (optional)",
                PlaceholderText = "Leave blank to send a reset email",
                Password = draftTempPassword,
            };
            AutomationProperties.SetAutomationId(tempPasswordBox, "EditGateUserTempPasswordBox");

            var forceResetButton = new Button
            {
                Content = "Force password reset",
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetAutomationId(forceResetButton, "EditGateUserForceResetButton");

            var clearMfaButton = new Button
            {
                Content = $"Delete MFA ({XamlHelpers.FormatMfaCounts(user.PasskeyCount, user.BiometricKeyCount)})",
                IsEnabled = totalMfa > 0,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetAutomationId(clearMfaButton, "EditGateUserClearMfaButton");

            var resendInviteButton = new Button
            {
                Content = "Resend invite",
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetAutomationId(resendInviteButton, "EditGateUserResendInviteButton");

            var removeUserButton = new Button
            {
                Content = "Remove user",
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var dangerBrushObj)
                && dangerBrushObj is Microsoft.UI.Xaml.Media.Brush dangerBrush)
            {
                removeUserButton.Foreground = dangerBrush;
            }

            AutomationProperties.SetAutomationId(removeUserButton, "EditGateUserRemoveButton");

            void CaptureDraftInputs()
            {
                draftRole = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? draftRole;
                draftEmail = emailBox.Text ?? string.Empty;
                draftPhone = phoneBox.Text ?? string.Empty;
                draftTempPassword = tempPasswordBox.Password ?? string.Empty;
                if (string.Equals(draftRole, "resident", StringComparison.OrdinalIgnoreCase))
                {
                    draftSsoMode = "off";
                    draftSsoProviderId = null;
                }
                else
                {
                    draftSsoMode = (ssoModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "off";
                    draftSsoProviderId = string.Equals(draftSsoMode, "off", StringComparison.OrdinalIgnoreCase)
                        ? null
                        : (ssoProviderCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                }
            }

            forceResetButton.Click += (_, _) =>
            {
                CaptureDraftInputs();
                pendingAction = EditGateUserDialogAction.ForcePasswordReset;
                activeDialog?.Hide();
            };

            clearMfaButton.Click += (_, _) =>
            {
                CaptureDraftInputs();
                pendingAction = EditGateUserDialogAction.ClearMfa;
                activeDialog?.Hide();
            };

            resendInviteButton.Click += (_, _) =>
            {
                CaptureDraftInputs();
                pendingAction = EditGateUserDialogAction.ResendInvite;
                activeDialog?.Hide();
            };

            removeUserButton.Click += (_, _) =>
            {
                CaptureDraftInputs();
                pendingAction = EditGateUserDialogAction.RemoveUser;
                activeDialog?.Hide();
            };

            var actionsHeader = new TextBlock { Text = "Security & Account Actions" };
            if (Application.Current.Resources.TryGetValue("BodyStrongTextBlockStyle", out var strongObj)
                && strongObj is Style strongStyle)
            {
                actionsHeader.Style = strongStyle;
            }

            var actionsStack = new StackPanel { Spacing = 10 };
            actionsStack.Children.Add(actionsHeader);
            actionsStack.Children.Add(tempPasswordBox);
            actionsStack.Children.Add(forceResetButton);
            actionsStack.Children.Add(clearMfaButton);

            if (user.Invited)
            {
                actionsStack.Children.Add(resendInviteButton);
            }

            if (!isSelf)
            {
                actionsStack.Children.Add(removeUserButton);
            }

            var actionsCard = new Border { Child = actionsStack };
            if (Application.Current.Resources.TryGetValue("DoorkingCardBorderStyle", out var cardStyleObj)
                && cardStyleObj is Style cardStyle)
            {
                actionsCard.Style = cardStyle;
            }

            var formStack = new StackPanel { Spacing = 12, MinWidth = 440 };
            formStack.Children.Add(headerStack);
            formStack.Children.Add(roleCombo);
            if (hasPortalUnits)
            {
                var portalRoleCaption = new TextBlock
                {
                    Text = "Changing this user's role preserves their Resident Portal login and unit binding.",
                    TextWrapping = TextWrapping.Wrap,
                };
                ApplyCaptionSubtleStyle(portalRoleCaption);
                formStack.Children.Add(portalRoleCaption);
            }

            formStack.Children.Add(emailBox);

            if (!string.IsNullOrWhiteSpace(user.PendingEmail))
            {
                var pendingEmailBlock = new TextBlock
                {
                    Text = $"Pending verification: {user.PendingEmail}",
                    TextWrapping = TextWrapping.Wrap,
                };
                ApplyCaptionSubtleStyle(pendingEmailBlock);
                formStack.Children.Add(pendingEmailBlock);
            }

            formStack.Children.Add(phoneBox);
            formStack.Children.Add(ssoSectionPanel);
            formStack.Children.Add(editUserValidationText);
            formStack.Children.Add(actionsCard);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Edit User",
                        Content = new ScrollViewer
                        {
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            MaxHeight = 540,
                            Content = formStack,
                        },
                        PrimaryButtonText = "Save changes",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "EditGateUserDialog");
                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        var selectedRoleTag = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? user.Role;
                        var isResTarget = string.Equals(selectedRoleTag, "resident", StringComparison.OrdinalIgnoreCase);
                        if (!isResTarget && gateSsoProviders.Count > 0)
                        {
                            var selectedModeTag = (ssoModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "off";
                            var selectedProviderTag = (ssoProviderCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                            if (!string.Equals(selectedModeTag, "off", StringComparison.OrdinalIgnoreCase)
                                && string.IsNullOrWhiteSpace(selectedProviderTag))
                            {
                                editUserValidationText.Text = "Select an SSO provider when Single Sign-On is enabled.";
                                editUserValidationText.Visibility = Visibility.Visible;
                                args.Cancel = true;
                                return;
                            }
                        }

                        editUserValidationText.Visibility = Visibility.Collapsed;
                    };
                    activeDialog = dialog;
                    return dialog;
                });

            if (result == ContentDialogResult.Primary)
            {
                var selectedRole = (roleCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? user.Role;
                var trimmedEmail = (emailBox.Text ?? string.Empty).Trim();
                var trimmedPhone = (phoneBox.Text ?? string.Empty).Trim();
                var isResidentTarget = string.Equals(selectedRole, "resident", StringComparison.OrdinalIgnoreCase);

                var nextRole = !string.Equals(selectedRole, user.Role, StringComparison.OrdinalIgnoreCase)
                    ? selectedRole
                    : null;
                var nextEmail = !string.Equals(trimmedEmail, user.Email ?? string.Empty, StringComparison.Ordinal)
                    ? trimmedEmail
                    : null;
                var nextPhone = !string.Equals(trimmedPhone, user.Phone ?? string.Empty, StringComparison.Ordinal)
                    ? trimmedPhone
                    : null;

                string? nextSsoMode = null;
                string? nextSsoProviderId = null;
                if (isResidentTarget)
                {
                    if (!string.Equals(initialSsoMode, "off", StringComparison.OrdinalIgnoreCase)
                        || !string.IsNullOrWhiteSpace(user.SsoProviderId))
                    {
                        nextSsoMode = "off";
                        nextSsoProviderId = null;
                    }
                }
                else if (gateSsoProviders.Count > 0)
                {
                    var selectedMode = (ssoModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "off";
                    var selectedProviderId = string.Equals(selectedMode, "off", StringComparison.OrdinalIgnoreCase)
                        ? null
                        : (ssoProviderCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                    var modeChanged = !string.Equals(selectedMode, initialSsoMode, StringComparison.OrdinalIgnoreCase);
                    var providerChanged = !string.Equals(
                        selectedProviderId ?? string.Empty,
                        user.SsoProviderId ?? string.Empty,
                        StringComparison.OrdinalIgnoreCase);
                    if (modeChanged || providerChanged)
                    {
                        nextSsoMode = selectedMode;
                        nextSsoProviderId = selectedProviderId;
                    }
                }

                if (nextRole is null
                    && nextEmail is null
                    && nextPhone is null
                    && nextSsoMode is null
                    && nextSsoProviderId is null)
                {
                    return;
                }

                await _vm.UpdateGateUserAsync(
                    user.Username,
                    new UpdateGateUserRequest(nextRole, nextEmail, nextPhone, nextSsoMode, nextSsoProviderId));
                SyncFromVm(syncFormFields: false);
                return;
            }

            switch (pendingAction)
            {
                case EditGateUserDialogAction.ForcePasswordReset:
                {
                    var hasTempPassword = !string.IsNullOrEmpty(draftTempPassword);
                    var confirmMsg = hasTempPassword
                        ? $"Set a temporary password for \"{user.Username}\"? Active sessions will be revoked and the user will be required to change their password on next sign-in."
                        : $"Force a password reset for \"{user.Username}\"? Active sessions will be revoked and a reset email will be sent if configured.";

                    if (!await ConfirmActionAsync("Force Password Reset", confirmMsg, "Force Reset"))
                    {
                        continue;
                    }

                    await _vm.ForcePasswordResetAsync(
                        user.Username,
                        hasTempPassword ? draftTempPassword : null);
                    SyncFromVm(syncFormFields: false);
                    return;
                }

                case EditGateUserDialogAction.ClearMfa:
                {
                    var confirmMsg =
                        $"Delete all MFA credentials for \"{user.Username}\" ({XamlHelpers.FormatMfaCounts(user.PasskeyCount, user.BiometricKeyCount)})? The user will need to re-enroll passkeys or biometric keys.";
                    if (!await ConfirmActionAsync("Delete MFA", confirmMsg, "Delete MFA"))
                    {
                        continue;
                    }

                    await _vm.ClearUserMfaAsync(user.Username);
                    SyncFromVm(syncFormFields: false);
                    return;
                }

                case EditGateUserDialogAction.ResendInvite:
                {
                    await _vm.ResendInviteAsync(user.Username);
                    SyncFromVm(syncFormFields: false);
                    return;
                }

                case EditGateUserDialogAction.RemoveUser:
                {
                    var isResidentTarget = isResident || user.PortalUnits is { Count: > 0 };
                    var confirmMsg = isResidentTarget
                        ? $"Remove \"{user.Username}\"? Portal access will be deactivated for their linked unit(s) and the portal user will be removed. The resident directory entry will NOT be deleted."
                        : $"Remove \"{user.Username}\" ({user.Role}) from this gate? They will lose access to this gate immediately.";

                    if (!await ConfirmActionAsync("Remove User", confirmMsg, "Remove User"))
                    {
                        continue;
                    }

                    await _vm.RemoveGateUserAsync(user.Username);
                    SyncFromVm(syncFormFields: false);
                    return;
                }

                default:
                    return;
            }
        }
    }

    private static Border CreateBadgeBorder(string text, bool isWarning = false)
    {
        var label = new TextBlock { Text = text };
        if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var captionObj)
            && captionObj is Style captionStyle)
        {
            label.Style = captionStyle;
        }

        var border = new Border { Child = label };
        if (isWarning)
        {
            border.Padding = new Thickness(6, 2, 6, 2);
            if (Application.Current.Resources.TryGetValue("ControlCornerRadius", out var radiusObj)
                && radiusObj is CornerRadius cornerRadius)
            {
                border.CornerRadius = cornerRadius;
            }

            if (Application.Current.Resources.TryGetValue("WarningSurfaceBrush", out var surfaceObj)
                && surfaceObj is Microsoft.UI.Xaml.Media.Brush surfaceBrush)
            {
                border.Background = surfaceBrush;
            }

            if (Application.Current.Resources.TryGetValue("WarningAccentBrush", out var accentObj)
                && accentObj is Microsoft.UI.Xaml.Media.Brush accentBrush)
            {
                label.Foreground = accentBrush;
            }
        }
        else if (Application.Current.Resources.TryGetValue("StatusBadgeBorderStyle", out var badgeStyleObj)
            && badgeStyleObj is Style badgeStyle)
        {
            border.Style = badgeStyle;
        }

        return border;
    }

    private static void ApplyCaptionSubtleStyle(TextBlock block)
    {
        if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var captionObj)
            && captionObj is Style captionStyle)
        {
            block.Style = captionStyle;
        }

        if (Application.Current.Resources.TryGetValue("SubtleTextBrush", out var subtleObj)
            && subtleObj is Microsoft.UI.Xaml.Media.Brush subtleBrush)
        {
            block.Foreground = subtleBrush;
        }
    }
}
