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

/// <summary>Per-gate OAuth / OIDC SSO properties, handlers, and provider editor dialog for System Settings.</summary>
public sealed partial class SystemSettingsControl
{
    public bool SsoBusy
    {
        get => _ssoBusy;
        private set
        {
            if (SetField(ref _ssoBusy, value))
            {
                OnPropertyChanged(nameof(CanEditSso));
            }
        }
    }

    public bool CanEditSso => IsAdmin && !SsoBusy;

    public string SsoStatusText
    {
        get => _ssoStatusText;
        private set
        {
            if (SetField(ref _ssoStatusText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSsoStatus));
            }
        }
    }

    public bool HasSsoStatus => !string.IsNullOrWhiteSpace(SsoStatusText);

    public string SsoErrorText
    {
        get => _ssoErrorText;
        private set
        {
            if (SetField(ref _ssoErrorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSsoError));
            }
        }
    }

    public bool HasSsoError => !string.IsNullOrWhiteSpace(SsoErrorText);

    public string LastSsoTestSummary
    {
        get => _lastSsoTestSummary;
        private set
        {
            if (SetField(ref _lastSsoTestSummary, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasLastSsoTestSummary));
            }
        }
    }

    public bool HasLastSsoTestSummary => !string.IsNullOrWhiteSpace(LastSsoTestSummary);

    // --- Per-Gate OAuth / OIDC SSO Handlers & Dialogs ---

    private Dictionary<string, string> BuildSsoProviderNameLookup()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in _vm.Snapshot(_vm.GateSsoProviders))
        {
            if (!string.IsNullOrWhiteSpace(provider.Id) && !string.IsNullOrWhiteSpace(provider.Name))
            {
                map[provider.Id] = provider.Name;
            }
        }

        return map;
    }

    private static string FormatSsoTestSummary(GateSsoTestReply? result)
    {
        if (result is null)
        {
            return string.Empty;
        }

        if (!result.Ok)
        {
            return string.IsNullOrWhiteSpace(result.Error)
                ? "Last OIDC discovery test failed."
                : $"Last OIDC discovery test failed: {result.Error}";
        }

        var parts = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(result.Issuer))
        {
            parts.Add($"Issuer: {result.Issuer}");
        }

        parts.Add(result.IssuerMatch ? "Issuer verified" : "Issuer mismatch");
        parts.Add($"JWKS keys: {result.JwksCount}");
        if (!string.IsNullOrWhiteSpace(result.TestedAt))
        {
            parts.Add($"Tested: {XamlHelpers.FormatLocalDateTimeOrFallback(result.TestedAt, "Just now")}");
        }

        return string.Join(" · ", parts);
    }

    private static bool TryCopyTextToClipboard(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        return true;
    }

    private void OnCopySsoRedirectUriClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string uri } && TryCopyTextToClipboard(uri))
        {
            SsoStatusText = "Redirect URI copied to clipboard.";
        }
    }

    private async void OnAddGateSsoProviderClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin)
            {
                return;
            }

            await ShowGateSsoProviderDialogAsync(existing: null);
        }, msg => SsoErrorText = msg, "SystemSettingsControl.OnAddGateSsoProviderClick");
    }

    private async void OnEditGateSsoProviderClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || sender is not FrameworkElement { Tag: GateSsoProviderDto provider })
            {
                return;
            }

            await ShowGateSsoProviderDialogAsync(provider);
        }, msg => SsoErrorText = msg, "SystemSettingsControl.OnEditGateSsoProviderClick");
    }

    private async void OnTestGateSsoProviderClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || sender is not FrameworkElement { Tag: GateSsoProviderDto provider })
            {
                return;
            }

            await _vm.TestGateSsoProviderAsync(provider.Id);
            ApplySync(SyncFlags.GateSso, forceRebuild: false);
        }, msg => SsoErrorText = msg, "SystemSettingsControl.OnTestGateSsoProviderClick");
    }

    private async void OnApplyAllGateSsoClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || sender is not FrameworkElement { Tag: GateSsoProviderDto provider })
            {
                return;
            }

            var modeCombo = new ComboBox
            {
                Header = "SSO policy for all staff accounts on this gate",
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            modeCombo.Items.Add(new ComboBoxItem { Content = "Optional (allow SSO or password)", Tag = "optional" });
            modeCombo.Items.Add(new ComboBoxItem { Content = "Required (SSO only)", Tag = "required" });
            modeCombo.SelectedIndex = 0;
            AutomationProperties.SetAutomationId(modeCombo, "SysApplyAllGateSsoModeCombo");

            var noteBlock = new TextBlock
            {
                Text = $"Assign \"{provider.Name}\" to all staff and admin accounts on this gate. Resident portal accounts are never modified.",
                TextWrapping = TextWrapping.Wrap,
            };
            ApplyCaptionSubtleStyle(noteBlock);

            var content = new StackPanel { Spacing = 12, MinWidth = 400 };
            content.Children.Add(noteBlock);
            content.Children.Add(modeCombo);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = $"Apply \"{provider.Name}\" to Staff",
                        Content = content,
                        PrimaryButtonText = "Apply to Staff",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "SysApplyAllGateSsoDialog");
                    return dialog;
                });

            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            var selectedMode = (modeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "optional";
            await _vm.ApplyAllGateSsoAsync(provider.Id, selectedMode);
            ApplySync(SyncFlags.GateSso | SyncFlags.GateUsers, forceRebuild: false);
        }, msg => SsoErrorText = msg, "SystemSettingsControl.OnApplyAllGateSsoClick");
    }

    private async void OnDeleteGateSsoProviderClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            if (!IsAdmin || sender is not FrameworkElement { Tag: GateSsoProviderDto provider })
            {
                return;
            }

            var confirmed = await ConfirmActionAsync(
                "Delete SSO Provider",
                $"Delete \"{provider.Name}\"? Staff accounts assigned to this provider will be reverted to SSO Off.",
                "Delete Provider");
            if (!confirmed)
            {
                return;
            }

            await _vm.DeleteGateSsoProviderAsync(provider.Id);
            ApplySync(SyncFlags.GateSso | SyncFlags.GateUsers, forceRebuild: false);
        }, msg => SsoErrorText = msg, "SystemSettingsControl.OnDeleteGateSsoProviderClick");
    }

    private async Task ShowGateSsoProviderDialogAsync(GateSsoProviderDto? existing)
    {
        var isEditing = existing is not null;

        var presetCombo = new ComboBox
        {
            Header = "Quick Preset",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "Choose a provider preset (optional)",
        };
        presetCombo.Items.Add(new ComboBoxItem { Content = "Custom OIDC", Tag = "custom" });
        presetCombo.Items.Add(new ComboBoxItem { Content = "Google Workspace", Tag = "google" });
        presetCombo.Items.Add(new ComboBoxItem { Content = "Microsoft Entra ID", Tag = "entra" });
        presetCombo.Items.Add(new ComboBoxItem { Content = "Okta", Tag = "okta" });
        presetCombo.SelectedIndex = 0;
        AutomationProperties.SetAutomationId(presetCombo, "SysGateSsoPresetCombo");

        var nameBox = new TextBox
        {
            Header = "Provider Name",
            PlaceholderText = "e.g. Acme Okta",
            Text = existing?.Name ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(nameBox, "SysGateSsoNameBox");

        var issuerBox = new TextBox
        {
            Header = "OIDC Issuer URL",
            PlaceholderText = "https://accounts.google.com",
            Text = existing?.Issuer ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(issuerBox, "SysGateSsoIssuerBox");

        var clientIdBox = new TextBox
        {
            Header = "Client ID",
            PlaceholderText = "OAuth 2.0 client identifier",
            Text = existing?.ClientId ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(clientIdBox, "SysGateSsoClientIdBox");

        var clientSecretBox = new PasswordBox
        {
            Header = existing?.HasClientSecret == true
                ? "Client Secret (leave blank to keep existing)"
                : "Client Secret",
            PlaceholderText = existing?.HasClientSecret == true
                ? "Stored on server — leave blank to keep"
                : "Enter client secret",
        };
        AutomationProperties.SetAutomationId(clientSecretBox, "SysGateSsoClientSecretBox");

        var domainsBox = new TextBox
        {
            Header = "Allowed Email Domains (comma-separated)",
            PlaceholderText = "example.com, corp.example.com",
            Text = existing?.AllowedDomains is { Count: > 0 }
                ? string.Join(", ", existing.AllowedDomains)
                : string.Empty,
        };
        AutomationProperties.SetAutomationId(domainsBox, "SysGateSsoDomainsBox");

        var groupClaimBox = new TextBox
        {
            Header = "Group / Role Claim (optional)",
            PlaceholderText = "e.g. groups",
            Text = existing?.RoleMap?.Claim ?? string.Empty,
        };
        AutomationProperties.SetAutomationId(groupClaimBox, "SysGateSsoGroupClaimBox");

        var roleMapRows = new List<(TextBox GroupBox, ComboBox RoleCombo, Grid RowContainer)>();
        var roleMapPanel = new StackPanel { Spacing = 8 };

        void AddRoleMapRow(string groupValue, string roleValue)
        {
            var groupInput = new TextBox
            {
                PlaceholderText = "IdP group name or ID",
                Text = groupValue,
            };

            var roleSelect = new ComboBox
            {
                MinWidth = 120,
            };
            roleSelect.Items.Add(new ComboBoxItem { Content = "Admin", Tag = "admin" });
            roleSelect.Items.Add(new ComboBoxItem { Content = "Editor", Tag = "editor" });
            roleSelect.Items.Add(new ComboBoxItem { Content = "Read-Only", Tag = "readonly" });
            XamlHelpers.SelectComboByTag(roleSelect, roleValue, 2);

            var removeBtn = new Button { Content = "Remove" };
            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(groupInput, 0);
            Grid.SetColumn(roleSelect, 1);
            Grid.SetColumn(removeBtn, 2);
            rowGrid.Children.Add(groupInput);
            rowGrid.Children.Add(roleSelect);
            rowGrid.Children.Add(removeBtn);

            var entry = (groupInput, roleSelect, rowGrid);
            roleMapRows.Add(entry);
            roleMapPanel.Children.Add(rowGrid);

            removeBtn.Click += (_, _) =>
            {
                roleMapRows.Remove(entry);
                roleMapPanel.Children.Remove(rowGrid);
            };
        }

        if (existing?.RoleMap?.Map is { Count: > 0 } existingRoleMap)
        {
            foreach (var (groupKey, roleVal) in existingRoleMap)
            {
                AddRoleMapRow(groupKey, roleVal);
            }
        }

        var addRoleMapButton = new Button
        {
            Content = "Add Role Mapping",
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(addRoleMapButton, "SysGateSsoAddRoleMapButton");
        addRoleMapButton.Click += (_, _) => AddRoleMapRow(string.Empty, "readonly");

        var strongAcrsBox = new TextBox
        {
            Header = "Strong ACR Values (optional, comma-separated)",
            PlaceholderText = "e.g. urn:mace:incommon:iap:silver",
            Text = existing?.StrongAcrs is { Count: > 0 }
                ? string.Join(", ", existing.StrongAcrs)
                : string.Empty,
        };
        AutomationProperties.SetAutomationId(strongAcrsBox, "SysGateSsoStrongAcrsBox");

        var maxAgeBox = new NumberBox
        {
            Header = "Max Session Age in Hours (0 = no limit, max 720)",
            Minimum = 0,
            Maximum = 720,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = existing?.MaxAgeHours ?? 0,
        };
        AutomationProperties.SetAutomationId(maxAgeBox, "SysGateSsoMaxAgeBox");

        var enabledToggle = new ToggleSwitch
        {
            Header = "Enabled",
            OnContent = "Enabled",
            OffContent = "Disabled",
            IsOn = existing?.Enabled ?? true,
        };
        AutomationProperties.SetAutomationId(enabledToggle, "SysGateSsoEnabledToggle");

        var passwordsToggle = new ToggleSwitch
        {
            Header = "Allow Passwords",
            OnContent = "Allowed alongside SSO",
            OffContent = "Disabled for users linked to this provider",
            IsOn = existing?.Passwords ?? true,
        };
        AutomationProperties.SetAutomationId(passwordsToggle, "SysGateSsoPasswordsToggle");

        var autoCreateToggle = new ToggleSwitch
        {
            Header = "Auto-Create Staff Accounts",
            OnContent = "Auto-create matching domain users",
            OffContent = "Pre-provisioned staff only",
            IsOn = existing?.AutoCreate ?? false,
        };
        AutomationProperties.SetAutomationId(autoCreateToggle, "SysGateSsoAutoCreateToggle");

        var defaultForNewToggle = new ToggleSwitch
        {
            Header = "Default for New Staff",
            OnContent = "Assign automatically to new staff accounts",
            OffContent = "Manual assignment",
            IsOn = existing?.DefaultForNew ?? false,
        };
        AutomationProperties.SetAutomationId(defaultForNewToggle, "SysGateSsoDefaultForNewToggle");

        var showOnLoginToggle = new ToggleSwitch
        {
            Header = "Show on Login Screen",
            OnContent = "Shown on this gate's branded ?gate= URL (verified custom domains always show SSO; generic hub always uses email-first)",
            OffContent = "Email-first discovery on branded ?gate= URL & generic hub (verified custom domains always show SSO)",
            IsOn = existing?.ShowOnLogin ?? false,
        };
        AutomationProperties.SetAutomationId(showOnLoginToggle, "SysGateSsoShowOnLoginToggle");

        var nativeGoogleToggle = new ToggleSwitch
        {
            Header = "Native Android Google Sign-In",
            OnContent = "Enabled for Android Credential Manager",
            OffContent = "Browser OIDC flow only",
            IsOn = existing?.NativeGoogle ?? false,
        };
        AutomationProperties.SetAutomationId(nativeGoogleToggle, "SysGateSsoNativeGoogleToggle");

        if (!isEditing)
        {
            presetCombo.SelectionChanged += (_, _) =>
            {
                var presetTag = (presetCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "custom";
                switch (presetTag)
                {
                    case "google":
                        if (string.IsNullOrWhiteSpace(nameBox.Text)
                            || nameBox.Text is "Microsoft Entra ID" or "Okta")
                        {
                            nameBox.Text = "Google Workspace";
                        }

                        issuerBox.Text = "https://accounts.google.com";
                        break;

                    case "entra":
                        if (string.IsNullOrWhiteSpace(nameBox.Text)
                            || nameBox.Text is "Google Workspace" or "Okta")
                        {
                            nameBox.Text = "Microsoft Entra ID";
                        }

                        issuerBox.Text = "https://login.microsoftonline.com/<tenant-id>/v2.0";
                        if (string.IsNullOrWhiteSpace(groupClaimBox.Text))
                        {
                            groupClaimBox.Text = "groups";
                        }

                        break;

                    case "okta":
                        if (string.IsNullOrWhiteSpace(nameBox.Text)
                            || nameBox.Text is "Google Workspace" or "Microsoft Entra ID")
                        {
                            nameBox.Text = "Okta";
                        }

                        issuerBox.Text = "https://<your-domain>.okta.com/oauth2/default";
                        if (string.IsNullOrWhiteSpace(groupClaimBox.Text))
                        {
                            groupClaimBox.Text = "groups";
                        }

                        break;
                }
            };
        }

        var roleMapHeader = new TextBlock { Text = "Group-to-Role Mapping (optional)" };
        if (Application.Current.Resources.TryGetValue("BodyStrongTextBlockStyle", out var strongObj)
            && strongObj is Style strongStyle)
        {
            roleMapHeader.Style = strongStyle;
        }

        var validationText = CreateValidationTextBlock();
        var form = new StackPanel { Spacing = 12, MinWidth = 480 };

        if (!isEditing)
        {
            form.Children.Add(presetCombo);
        }

        if (isEditing)
        {
            var existingUris = new List<string>();
            if (existing!.RedirectUris is { Count: > 0 })
            {
                foreach (var rawUri in existing.RedirectUris)
                {
                    var trimmedUri = (rawUri ?? string.Empty).Trim();
                    if (trimmedUri.Length > 0 && !existingUris.Any(u => string.Equals(u, trimmedUri, StringComparison.Ordinal)))
                    {
                        existingUris.Add(trimmedUri);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(existing.RedirectUri))
            {
                var primaryUri = existing.RedirectUri.Trim();
                if (!existingUris.Any(u => string.Equals(u, primaryUri, StringComparison.Ordinal)))
                {
                    existingUris.Insert(0, primaryUri);
                }
            }

            if (existingUris.Count > 0)
            {
                var redirectSection = new StackPanel { Spacing = 8 };
                var redirectHeader = new TextBlock
                {
                    Text = existingUris.Count > 1
                        ? "Redirect URIs (register all in your IdP)"
                        : "Redirect URI (register in your IdP)",
                };
                ApplyCaptionSubtleStyle(redirectHeader);
                redirectSection.Children.Add(redirectHeader);

                foreach (var uriValue in existingUris)
                {
                    var capturedUri = uriValue;
                    var redirectBox = new TextBox
                    {
                        Text = capturedUri,
                        IsReadOnly = true,
                    };
                    var copyRedirectBtn = new Button
                    {
                        Content = "Copy",
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    copyRedirectBtn.Click += (_, _) =>
                    {
                        if (TryCopyTextToClipboard(capturedUri))
                        {
                            SsoStatusText = "Redirect URI copied to clipboard.";
                        }
                    };

                    var uriGrid = new Grid { ColumnSpacing = 8 };
                    uriGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    uriGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(redirectBox, 0);
                    Grid.SetColumn(copyRedirectBtn, 1);
                    uriGrid.Children.Add(redirectBox);
                    uriGrid.Children.Add(copyRedirectBtn);
                    redirectSection.Children.Add(uriGrid);
                }

                form.Children.Add(redirectSection);
            }
        }
        else if (!string.IsNullOrWhiteSpace(_vm.SsoCallbackBaseUrl))
        {
            var callbackHint = new TextBlock
            {
                Text = $"After creating this provider, register its generated Redirect URI ({_vm.SsoCallbackBaseUrl.TrimEnd('/')}/<provider-id>/callback) in your identity provider.",
                TextWrapping = TextWrapping.Wrap,
            };
            ApplyCaptionSubtleStyle(callbackHint);
            form.Children.Add(callbackHint);
        }

        form.Children.Add(nameBox);
        form.Children.Add(issuerBox);
        form.Children.Add(clientIdBox);
        form.Children.Add(clientSecretBox);
        form.Children.Add(domainsBox);
        form.Children.Add(roleMapHeader);
        form.Children.Add(groupClaimBox);
        form.Children.Add(roleMapPanel);
        form.Children.Add(addRoleMapButton);
        form.Children.Add(strongAcrsBox);
        form.Children.Add(maxAgeBox);
        form.Children.Add(enabledToggle);
        form.Children.Add(passwordsToggle);
        form.Children.Add(autoCreateToggle);
        form.Children.Add(defaultForNewToggle);
        form.Children.Add(showOnLoginToggle);
        form.Children.Add(nativeGoogleToggle);
        form.Children.Add(validationText);

        var result = await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = isEditing ? $"Edit SSO Provider — {existing!.Name}" : "Add SSO Provider",
                    Content = new ScrollViewer
                    {
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        MaxHeight = 560,
                        Content = form,
                    },
                    PrimaryButtonText = isEditing ? "Save Provider" : "Create Provider",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                };
                AutomationProperties.SetAutomationId(dialog, "SysGateSsoProviderDialog");

                dialog.PrimaryButtonClick += (_, args) =>
                {
                    var name = (nameBox.Text ?? string.Empty).Trim();
                    var issuer = (issuerBox.Text ?? string.Empty).Trim();
                    var clientId = (clientIdBox.Text ?? string.Empty).Trim();

                    if (string.IsNullOrWhiteSpace(name))
                    {
                        validationText.Text = "Provider name is required.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    if (issuer.Contains('<', StringComparison.Ordinal)
                        || issuer.Contains('>', StringComparison.Ordinal)
                        || !Uri.TryCreate(issuer, UriKind.Absolute, out var parsedIssuer)
                        || (!string.Equals(parsedIssuer.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                            && !(string.Equals(parsedIssuer.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                                && (parsedIssuer.IsLoopback || string.Equals(parsedIssuer.Host, "localhost", StringComparison.OrdinalIgnoreCase)))))
                    {
                        validationText.Text = "Enter a valid https:// OIDC issuer URL (replace any placeholder values).";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(clientId))
                    {
                        validationText.Text = "Client ID is required.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    var parsedDomains = ParseCommaSeparatedList(domainsBox.Text);
                    if (autoCreateToggle.IsOn && parsedDomains.Count == 0)
                    {
                        validationText.Text = "Auto-create requires at least one allowed email domain.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    if (!double.IsNaN(maxAgeBox.Value) && (maxAgeBox.Value < 0 || maxAgeBox.Value > 720))
                    {
                        validationText.Text = "Max session age must be between 0 and 720 hours.";
                        validationText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    validationText.Visibility = Visibility.Collapsed;
                };

                return dialog;
            });

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        var allowedDomains = ParseCommaSeparatedList(domainsBox.Text);
        var strongAcrs = ParseCommaSeparatedList(strongAcrsBox.Text);
        var roleMapDict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (groupInput, roleSelect, _) in roleMapRows)
        {
            var groupKey = (groupInput.Text ?? string.Empty).Trim();
            var roleVal = (roleSelect.SelectedItem as ComboBoxItem)?.Tag as string ?? "readonly";
            if (!string.IsNullOrWhiteSpace(groupKey))
            {
                roleMapDict[groupKey] = roleVal;
            }
        }

        var claimText = (groupClaimBox.Text ?? string.Empty).Trim();
        GateSsoRoleMapDto? roleMap = !string.IsNullOrEmpty(claimText) || roleMapDict.Count > 0
            ? new GateSsoRoleMapDto(string.IsNullOrEmpty(claimText) ? null : claimText, roleMapDict)
            : null;

        var maxAgeHours = double.IsNaN(maxAgeBox.Value)
            ? 0
            : Math.Clamp((int)Math.Round(maxAgeBox.Value), 0, 720);

        var secretInput = clientSecretBox.Password;
        var request = new GateSsoWriteRequest(
            name: (nameBox.Text ?? string.Empty).Trim(),
            issuer: (issuerBox.Text ?? string.Empty).Trim(),
            clientId: (clientIdBox.Text ?? string.Empty).Trim(),
            clientSecret: string.IsNullOrEmpty(secretInput) ? null : secretInput,
            allowedDomains: allowedDomains,
            autoCreate: autoCreateToggle.IsOn,
            roleMap: roleMap,
            strongAcrs: strongAcrs.Count > 0 ? strongAcrs : null,
            maxAgeHours: maxAgeHours,
            passwords: passwordsToggle.IsOn,
            defaultForNew: defaultForNewToggle.IsOn,
            showOnLogin: showOnLoginToggle.IsOn,
            nativeGoogle: nativeGoogleToggle.IsOn,
            enabled: enabledToggle.IsOn);

        await _vm.SaveGateSsoProviderAsync(existing?.Id, request);
        ApplySync(SyncFlags.GateSso | SyncFlags.GateUsers, forceRebuild: false);
    }

    private static List<string> ParseCommaSeparatedList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return raw
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
