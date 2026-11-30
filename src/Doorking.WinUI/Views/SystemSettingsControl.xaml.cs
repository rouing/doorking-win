using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Doorking.WinUI.Views;

public sealed partial class SystemSettingsControl : UserControl, INotifyPropertyChanged
{
    private static readonly string[] DefaultApiKeyScopes =
    [
        "residents:read",
        "residents:write",
        "transactions:read",
        "relays:control",
        "sync:trigger",
        "settings:read",
        "settings:write",
        "audit:read",
    ];

    private static readonly string[] FallbackWebhookEvents =
    [
        "access.admit",
        "access.deny",
        "relay.changed",
        "sync.completed",
        "resident.changed",
        "request.created",
        "report.created",
    ];

    private readonly SystemSettingsViewModel _vm;
    private readonly DialogService _dialogService;
    private readonly HashSet<int> _selectedPortalBuzzRelays = [];
    private readonly List<DeviceRangeDto> _deviceAssociationDrafts = [];

    private string _loadedPhone = string.Empty;
    private string _activeSection = "general";
    private bool _isBusy;
    private string _dksUser = string.Empty;
    private string _dksLoginDescription = "Configure DoorKing DKS Cloud login credentials.";
    private string _dksPasswordPlaceholder = "Enter new DKS password";
    private bool _portalEnabled;
    private bool _portalBuzzEnabled;
    private bool _portalRequirePasskeyForBuzz;
    private bool _portalShowSnapshots = true;
    private bool _portalAllowRequests = true;
    private bool _portalAutoSendReroll;
    private bool _portalAutoSendVisibility;
    private double _portalMaxRerollsPerDay = 1;
    private string _errorText = string.Empty;
    private string _bannerText = string.Empty;

    public SystemSettingsControl()
    {
        var services = App.CurrentApp.Services;
        _vm = services.GetRequiredService<SystemSettingsViewModel>();
        _dialogService = services.GetRequiredService<DialogService>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? GateDataDeleted;

    public ObservableCollection<GateUserDto> GateUserItems { get; } = [];
    public ObservableCollection<ApiKeyInfoDto> ApiKeyItems { get; } = [];
    public ObservableCollection<WebhookInfoDto> WebhookItems { get; } = [];

    public bool IsGeneralSection => string.Equals(_activeSection, "general", StringComparison.Ordinal);
    public bool IsPortalSection => string.Equals(_activeSection, "portal", StringComparison.Ordinal);
    public bool IsIntegrationsSection => string.Equals(_activeSection, "integrations", StringComparison.Ordinal);

    public bool CanAddDeviceAssociation => !IsBusy && _deviceAssociationDrafts.Count < SystemSettingsViewModel.MaxDeviceAssociations;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanAddDeviceAssociation));
            }
        }
    }

    public string DksUser
    {
        get => _dksUser;
        set => SetField(ref _dksUser, value ?? string.Empty);
    }

    public string DksLoginDescription
    {
        get => _dksLoginDescription;
        private set => SetField(ref _dksLoginDescription, value ?? string.Empty);
    }

    public string DksPasswordPlaceholder
    {
        get => _dksPasswordPlaceholder;
        private set => SetField(ref _dksPasswordPlaceholder, value ?? string.Empty);
    }

    public bool PortalEnabled
    {
        get => _portalEnabled;
        set => SetField(ref _portalEnabled, value);
    }

    public bool PortalBuzzEnabled
    {
        get => _portalBuzzEnabled;
        set => SetField(ref _portalBuzzEnabled, value);
    }

    public bool PortalRequirePasskeyForBuzz
    {
        get => _portalRequirePasskeyForBuzz;
        set => SetField(ref _portalRequirePasskeyForBuzz, value);
    }

    public bool PortalShowSnapshots
    {
        get => _portalShowSnapshots;
        set => SetField(ref _portalShowSnapshots, value);
    }

    public bool PortalAllowRequests
    {
        get => _portalAllowRequests;
        set => SetField(ref _portalAllowRequests, value);
    }

    public bool PortalAutoSendReroll
    {
        get => _portalAutoSendReroll;
        set => SetField(ref _portalAutoSendReroll, value);
    }

    public bool PortalAutoSendVisibility
    {
        get => _portalAutoSendVisibility;
        set => SetField(ref _portalAutoSendVisibility, value);
    }

    public double PortalMaxRerollsPerDay
    {
        get => _portalMaxRerollsPerDay;
        set => SetField(ref _portalMaxRerollsPerDay, double.IsNaN(value) ? 0 : value);
    }

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetField(ref _errorText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public string BannerText
    {
        get => _bannerText;
        private set
        {
            if (SetField(ref _bannerText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBanner));
            }
        }
    }

    public bool HasBanner => !string.IsNullOrWhiteSpace(BannerText);

    public async Task EnsureLoadedAsync(string gatePhone)
    {
        if (string.IsNullOrWhiteSpace(gatePhone))
        {
            return;
        }

        if (string.Equals(_loadedPhone, gatePhone, StringComparison.Ordinal))
        {
            return;
        }

        _loadedPhone = gatePhone;
        await _vm.LoadAsync(gatePhone);
        SyncFromVm(syncFormFields: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged += OnVmPropertyChanged;
        SyncFromVm(syncFormFields: true);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var syncForms = e.PropertyName is nameof(SystemSettingsViewModel.GateLogin)
            or nameof(SystemSettingsViewModel.Prefs)
            or nameof(SystemSettingsViewModel.IsLoading);
        UiDispatcherHelper.RunOnUi(DispatcherQueue, () => SyncFromVm(syncFormFields: syncForms), "SystemSettingsControl.SyncFromVm");
    }

    private void SyncFromVm(bool syncFormFields)
    {
        if (!IsLoaded)
        {
            return;
        }

        IsBusy = _vm.IsLoading || _vm.IsBusy;
        ErrorText = _vm.ErrorMessage ?? string.Empty;
        BannerText = _vm.BannerMessage ?? string.Empty;

        if (syncFormFields)
        {
            if (_vm.GateLogin is { } login)
            {
                DksUser = login.DksUser ?? string.Empty;
                DksLoginDescription = login.DksPasswordSet
                    ? "DKS Cloud password is stored on the server."
                    : "No DKS Cloud password is currently stored.";
                DksPasswordPlaceholder = login.DksPasswordSet
                    ? "Password set (leave blank to keep)"
                    : "Enter DKS password";
            }

            if (_vm.Prefs?.ResidentPortal is { } portal)
            {
                PortalEnabled = portal.Enabled;
                PortalBuzzEnabled = portal.BuzzEnabled;
                PortalRequirePasskeyForBuzz = portal.RequirePasskeyForBuzz;
                PortalShowSnapshots = portal.ShowSnapshots;
                PortalAllowRequests = portal.AllowRequests;
                PortalAutoSendReroll = portal.AutoSendReroll;
                PortalAutoSendVisibility = portal.AutoSendVisibility;
                PortalMaxRerollsPerDay = portal.MaxRerollsPerDay;

                _selectedPortalBuzzRelays.Clear();
                if (portal.BuzzRelays is not null)
                {
                    foreach (var relay in portal.BuzzRelays)
                    {
                        _selectedPortalBuzzRelays.Add(relay);
                    }
                }
            }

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

            RebuildDeviceAssociationRows();
            RebuildPortalBuzzRelayCheckBoxes();
        }

        UiDispatcherHelper.SyncCollection(GateUserItems, _vm.Snapshot(_vm.GateUsers));
        UiDispatcherHelper.SyncCollection(ApiKeyItems, _vm.Snapshot(_vm.ApiKeys));
        UiDispatcherHelper.SyncCollection(WebhookItems, _vm.Snapshot(_vm.Webhooks));
    }

    private void RebuildDeviceAssociationRows()
    {
        DeviceAssociationRowsPanel.Children.Clear();

        if (_deviceAssociationDrafts.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = "No custom device associations configured. Click \"Add device association\" to define card/remote ranges.",
                TextWrapping = TextWrapping.Wrap,
            };
            if (Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var styleObj) && styleObj is Style style)
            {
                emptyText.Style = style;
            }

            if (Application.Current.Resources.TryGetValue("SubtleTextBrush", out var brushObj) && brushObj is Microsoft.UI.Xaml.Media.Brush brush)
            {
                emptyText.Foreground = brush;
            }

            DeviceAssociationRowsPanel.Children.Add(emptyText);
            OnPropertyChanged(nameof(CanAddDeviceAssociation));
            return;
        }

        for (var i = 0; i < _deviceAssociationDrafts.Count; i++)
        {
            var idx = i;
            var draft = _deviceAssociationDrafts[idx];

            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = new TextBox
            {
                Header = idx == 0 ? "Device Name" : null,
                PlaceholderText = "e.g. Clickers",
                Text = draft.Name,
            };
            AutomationProperties.SetAutomationId(nameBox, $"SysDeviceAssocName_{idx}");
            nameBox.TextChanged += (_, _) => draft.Name = nameBox.Text ?? string.Empty;

            var fromBox = new TextBox
            {
                Header = idx == 0 ? "From" : null,
                PlaceholderText = "00000",
                Text = draft.From,
            };
            AutomationProperties.SetAutomationId(fromBox, $"SysDeviceAssocFrom_{idx}");
            fromBox.TextChanged += (_, _) => draft.From = fromBox.Text ?? string.Empty;

            var toBox = new TextBox
            {
                Header = idx == 0 ? "To" : null,
                PlaceholderText = "65535",
                Text = draft.To,
            };
            AutomationProperties.SetAutomationId(toBox, $"SysDeviceAssocTo_{idx}");
            toBox.TextChanged += (_, _) => draft.To = toBox.Text ?? string.Empty;

            var removeBtn = new Button
            {
                Content = "Remove",
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            AutomationProperties.SetAutomationId(removeBtn, $"SysDeviceAssocRemove_{idx}");
            removeBtn.Click += (_, _) =>
            {
                if (idx >= 0 && idx < _deviceAssociationDrafts.Count)
                {
                    _deviceAssociationDrafts.RemoveAt(idx);
                    RebuildDeviceAssociationRows();
                }
            };

            Grid.SetColumn(nameBox, 0);
            Grid.SetColumn(fromBox, 1);
            Grid.SetColumn(toBox, 2);
            Grid.SetColumn(removeBtn, 3);

            rowGrid.Children.Add(nameBox);
            rowGrid.Children.Add(fromBox);
            rowGrid.Children.Add(toBox);
            rowGrid.Children.Add(removeBtn);

            DeviceAssociationRowsPanel.Children.Add(rowGrid);
        }

        OnPropertyChanged(nameof(CanAddDeviceAssociation));
    }

    private void OnAddDeviceAssociationClick(object sender, RoutedEventArgs e)
    {
        if (_deviceAssociationDrafts.Count >= SystemSettingsViewModel.MaxDeviceAssociations)
        {
            return;
        }

        _deviceAssociationDrafts.Add(new DeviceRangeDto());
        RebuildDeviceAssociationRows();
    }

    private async void OnSaveDeviceAssociationClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.SaveDeviceAssociationAsync(_deviceAssociationDrafts);
            SyncFromVm(syncFormFields: true);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveDeviceAssociationClick");
    }

    private void RebuildPortalBuzzRelayCheckBoxes()
    {
        PortalBuzzRelaysPanel.Children.Clear();
        var openable = RelayHelper.GetOpenableRelays(_vm.Prefs?.Tracker);
        var labels = _vm.Prefs?.RelayLabels;

        if (openable.Count == 0)
        {
            PortalBuzzRelaysPanel.Children.Add(new TextBlock
            {
                Text = "No openable relays available for this gate.",
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var relay in openable)
        {
            var relayIndex = relay;
            var label = RelayHelper.GetRelayLabel(relayIndex, labels);
            var box = new CheckBox
            {
                Content = $"{label} (Relay {relayIndex})",
                IsChecked = _selectedPortalBuzzRelays.Contains(relayIndex),
            };
            AutomationProperties.SetAutomationId(box, $"SysPortalBuzzRelay_{relayIndex}");
            box.Checked += (_, _) => _selectedPortalBuzzRelays.Add(relayIndex);
            box.Unchecked += (_, _) => _selectedPortalBuzzRelays.Remove(relayIndex);
            PortalBuzzRelaysPanel.Children.Add(box);
        }
    }

    private void OnSectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is SelectorBarItem { Tag: string tag })
        {
            _activeSection = tag;
            OnPropertyChanged(nameof(IsGeneralSection));
            OnPropertyChanged(nameof(IsPortalSection));
            OnPropertyChanged(nameof(IsIntegrationsSection));
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            await _vm.LoadAsync();
            SyncFromVm(syncFormFields: true);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRefreshClick");
    }

    private async void OnSaveGateLoginClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var user = DksUser.Trim();
            if (string.IsNullOrWhiteSpace(user))
            {
                ErrorText = "DKS Cloud username is required.";
                return;
            }

            var request = new GateLoginUpdateRequest(
                dksUser: user,
                dksPassword: DksPasswordBox.Password,
                masterCode: MasterCodePasswordBox.Password.Trim());

            await _vm.SaveGateLoginAsync(request);
            if (string.IsNullOrWhiteSpace(_vm.ErrorMessage))
            {
                DksPasswordBox.Password = string.Empty;
                MasterCodePasswordBox.Password = string.Empty;
            }

            SyncFromVm(syncFormFields: true);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSaveGateLoginClick");
    }

    private async void OnShareGateClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var usernameBox = new TextBox
            {
                Header = "Username",
                PlaceholderText = "Enter existing DoorKing username",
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
                            validationText.Text = "Username is required.";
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

    private async void OnRemoveGateUserClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: GateUserDto user })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync("Remove Gate User", $"Remove \"{user.Username}\" ({user.Role}) from this gate?", "Remove"))
            {
                return;
            }

            await _vm.RemoveGateUserAsync(user.Username);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRemoveGateUserClick");
    }

    private async void OnSavePortalPrefsClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var existing = _vm.Prefs?.ResidentPortal ?? new ResidentPortalPrefsDto();
            var openableSet = new HashSet<int>(RelayHelper.GetOpenableRelays(_vm.Prefs?.Tracker));
            var buzzRelays = _selectedPortalBuzzRelays
                .Where(openableSet.Contains)
                .OrderBy(static r => r)
                .ToList();

            var updated = existing with
            {
                Enabled = PortalEnabled,
                BuzzEnabled = PortalBuzzEnabled,
                BuzzRelays = buzzRelays,
                RequirePasskeyForBuzz = PortalRequirePasskeyForBuzz,
                ShowSnapshots = PortalShowSnapshots,
                AllowRequests = PortalAllowRequests,
                AutoSendReroll = PortalAutoSendReroll,
                AutoSendVisibility = PortalAutoSendVisibility,
                MaxRerollsPerDay = Math.Clamp((int)Math.Round(PortalMaxRerollsPerDay), 0, 20),
            };

            await _vm.SavePortalPrefsAsync(updated);
            SyncFromVm(syncFormFields: true);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnSavePortalPrefsClick");
    }

    private async void OnCreateApiKeyClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var nameBox = new TextBox
            {
                Header = "Key Name",
                PlaceholderText = "e.g. Nightly Sync Script",
            };
            AutomationProperties.SetAutomationId(nameBox, "CreateApiKeyNameBox");

            var roleCombo = new ComboBox
            {
                Header = "Role",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SelectedIndex = 0,
            };
            roleCombo.Items.Add(new ComboBoxItem { Content = "Read-Only", Tag = "readonly" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Editor", Tag = "editor" });
            roleCombo.Items.Add(new ComboBoxItem { Content = "Admin", Tag = "admin" });
            AutomationProperties.SetAutomationId(roleCombo, "CreateApiKeyRoleComboBox");

            var expiryBox = new NumberBox
            {
                Header = "Expires In Days (0 = never)",
                Minimum = 0,
                Maximum = 3650,
                Value = 0,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            };
            AutomationProperties.SetAutomationId(expiryBox, "CreateApiKeyExpiryBox");

            var scopesStack = new StackPanel { Spacing = 4 };
            var scopeCheckBoxes = new List<(string Scope, CheckBox Box)>(DefaultApiKeyScopes.Length);
            foreach (var scope in DefaultApiKeyScopes)
            {
                var box = new CheckBox
                {
                    Content = scope,
                    IsChecked = false,
                };
                var safeId = scope.Replace(":", "_", StringComparison.Ordinal);
                AutomationProperties.SetAutomationId(box, $"CreateApiKeyScope_{safeId}");
                scopeCheckBoxes.Add((scope, box));
                scopesStack.Children.Add(box);
            }

            var validationText = CreateValidationTextBlock();

            var form = new StackPanel { Spacing = 12, MinWidth = 420 };
            form.Children.Add(nameBox);
            form.Children.Add(roleCombo);
            form.Children.Add(expiryBox);
            form.Children.Add(new TextBlock { Text = "Granular Scopes (optional — leave all unchecked for full role access)", TextWrapping = TextWrapping.Wrap });
            form.Children.Add(scopesStack);
            form.Children.Add(validationText);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Create API Key",
                        Content = new ScrollViewer
                        {
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            MaxHeight = 520,
                            Content = form,
                        },
                        PrimaryButtonText = "Create Key",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "CreateApiKeyDialog");

                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        if (string.IsNullOrWhiteSpace(nameBox.Text))
                        {
                            validationText.Text = "API key name is required.";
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
            var expiresDays = double.IsNaN(expiryBox.Value) ? 0 : Math.Max(0, (int)Math.Round(expiryBox.Value));
            var selectedScopes = scopeCheckBoxes
                .Where(s => s.Box.IsChecked == true)
                .Select(s => s.Scope)
                .ToList();

            var request = new CreateApiKeyRequest(
                name: nameBox.Text.Trim(),
                role: role,
                expiresDays: expiresDays,
                scopes: selectedScopes.Count > 0 ? selectedScopes : null);

            var created = await _vm.CreateApiKeyAsync(request);
            SyncFromVm(syncFormFields: false);

            if (created is not null && !string.IsNullOrWhiteSpace(created.Key))
            {
                await ShowOneTimeSecretDialogAsync(
                    title: "API Key Created",
                    warning: "Copy this API key now. For security, it will not be shown again.",
                    label: "API Key",
                    secretValue: created.Key,
                    dialogId: "ApiKeyCreatedDialog");
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnCreateApiKeyClick");
    }

    private async void OnRevokeApiKeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ApiKeyInfoDto key })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync("Revoke API Key", $"Revoke API key \"{key.Name}\"? Any integration using it will immediately stop working.", "Revoke"))
            {
                return;
            }

            await _vm.RevokeApiKeyAsync(key.Id);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnRevokeApiKeyClick");
    }

    private async void OnCreateWebhookClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var nameBox = new TextBox
            {
                Header = "Webhook Name",
                PlaceholderText = "e.g. Security Alerts",
            };
            AutomationProperties.SetAutomationId(nameBox, "CreateWebhookNameBox");

            var urlBox = new TextBox
            {
                Header = "Endpoint URL",
                PlaceholderText = "https://hooks.example.com/doorking",
            };
            AutomationProperties.SetAutomationId(urlBox, "CreateWebhookUrlBox");

            var availableEvents = _vm.Snapshot(_vm.AvailableWebhookEvents);
            var eventList = availableEvents.Count > 0
                ? availableEvents.ToList()
                : [.. FallbackWebhookEvents];

            var eventsStack = new StackPanel { Spacing = 4 };
            var eventCheckBoxes = new List<(string EventName, CheckBox Box)>(eventList.Count);
            foreach (var ev in eventList)
            {
                var box = new CheckBox
                {
                    Content = ev,
                    IsChecked = false,
                };
                var safeId = new string(ev.Where(char.IsLetterOrDigit).ToArray());
                AutomationProperties.SetAutomationId(box, $"CreateWebhookEvent_{safeId}");
                eventCheckBoxes.Add((ev, box));
                eventsStack.Children.Add(box);
            }

            var validationText = CreateValidationTextBlock();

            var form = new StackPanel { Spacing = 12, MinWidth = 420 };
            form.Children.Add(nameBox);
            form.Children.Add(urlBox);
            form.Children.Add(new TextBlock { Text = "Subscribed Events" });
            form.Children.Add(eventsStack);
            form.Children.Add(validationText);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Create Outbound Webhook",
                        Content = new ScrollViewer
                        {
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            MaxHeight = 520,
                            Content = form,
                        },
                        PrimaryButtonText = "Create Webhook",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "CreateWebhookDialog");

                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        var name = nameBox.Text.Trim();
                        var url = urlBox.Text.Trim();
                        var anyEvent = eventCheckBoxes.Any(c => c.Box.IsChecked == true);

                        if (string.IsNullOrWhiteSpace(name))
                        {
                            validationText.Text = "Webhook name is required.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                            return;
                        }

                        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
                            || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
                        {
                            validationText.Text = "Enter a valid HTTP or HTTPS webhook URL.";
                            validationText.Visibility = Visibility.Visible;
                            args.Cancel = true;
                            return;
                        }

                        if (!anyEvent)
                        {
                            validationText.Text = "Select at least one event.";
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

            var selectedEvents = eventCheckBoxes
                .Where(c => c.Box.IsChecked == true)
                .Select(c => c.EventName)
                .ToList();

            var created = await _vm.CreateWebhookAsync(
                new CreateWebhookRequest(nameBox.Text.Trim(), urlBox.Text.Trim(), selectedEvents, enabled: true));
            SyncFromVm(syncFormFields: false);

            if (created is not null && !string.IsNullOrWhiteSpace(created.Secret))
            {
                await ShowOneTimeSecretDialogAsync(
                    title: "Webhook Created",
                    warning: "Save this HMAC signing secret now to verify incoming webhook payloads. It will not be shown again.",
                    label: "Signing Secret",
                    secretValue: created.Secret,
                    dialogId: "WebhookCreatedDialog");
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnCreateWebhookClick");
    }

    private async void OnTestWebhookClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WebhookInfoDto webhook })
        {
            await UiErrorGuard.RunAsync(async () =>
            {
                await _vm.TestWebhookAsync(webhook.Id);
                SyncFromVm(syncFormFields: false);
            }, msg => ErrorText = msg, "SystemSettingsControl.OnTestWebhookClick");
        }
    }

    private async void OnDeleteWebhookClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WebhookInfoDto webhook })
        {
            return;
        }

        await UiErrorGuard.RunAsync(async () =>
        {
            if (!await ConfirmActionAsync("Delete Webhook", $"Delete outbound webhook \"{webhook.Name}\"?", "Delete"))
            {
                return;
            }

            await _vm.DeleteWebhookAsync(webhook.Id);
            SyncFromVm(syncFormFields: false);
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDeleteWebhookClick");
    }

    private async void OnDeleteGateDataClick(object sender, RoutedEventArgs e)
    {
        await UiErrorGuard.RunAsync(async () =>
        {
            var confirmBox = new TextBox
            {
                Header = "Type DELETE to confirm",
                PlaceholderText = "DELETE",
            };
            AutomationProperties.SetAutomationId(confirmBox, "DeleteGateDataConfirmBox");

            var validationText = CreateValidationTextBlock();

            var content = new StackPanel { Spacing = 12, MinWidth = 420 };
            content.Children.Add(new TextBlock
            {
                Text = "This will permanently delete all local server data for this gate (residents cache, transactions, pull archives, schedules, and history). Your physical DoorKing board is unaffected.",
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(confirmBox);
            content.Children.Add(validationText);

            var result = await _dialogService.ShowAsync(
                () => XamlRoot,
                root =>
                {
                    var dialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Delete Local Gate Data",
                        Content = content,
                        PrimaryButtonText = "Delete Permanently",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(dialog, "DeleteGateDataDialog");

                    dialog.PrimaryButtonClick += (_, args) =>
                    {
                        if (!string.Equals(confirmBox.Text.Trim(), "DELETE", StringComparison.Ordinal))
                        {
                            validationText.Text = "Type DELETE in all caps to confirm.";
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

            var deleted = await _vm.DeleteGateDataAsync();
            SyncFromVm(syncFormFields: false);
            if (deleted)
            {
                GateDataDeleted?.Invoke(this, EventArgs.Empty);
            }
        }, msg => ErrorText = msg, "SystemSettingsControl.OnDeleteGateDataClick");
    }

    private async Task ShowOneTimeSecretDialogAsync(
        string title,
        string warning,
        string label,
        string secretValue,
        string dialogId)
    {
        var secretBox = new TextBox
        {
            Header = label,
            Text = secretValue,
            IsReadOnly = true,
        };
        AutomationProperties.SetAutomationId(secretBox, $"{dialogId}_SecretBox");

        var copiedText = new TextBlock
        {
            Text = string.Empty,
            Visibility = Visibility.Collapsed,
        };

        var copyButton = new Button
        {
            Content = "Copy to Clipboard",
        };
        AutomationProperties.SetAutomationId(copyButton, $"{dialogId}_CopyButton");
        copyButton.Click += (_, _) =>
        {
            var package = new DataPackage();
            package.SetText(secretValue);
            Clipboard.SetContent(package);
            copiedText.Text = "Copied to clipboard.";
            copiedText.Visibility = Visibility.Visible;
        };

        var content = new StackPanel { Spacing = 12, MinWidth = 440 };
        content.Children.Add(new TextBlock
        {
            Text = warning,
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(secretBox);
        content.Children.Add(copyButton);
        content.Children.Add(copiedText);

        await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = title,
                    Content = content,
                    CloseButtonText = "Done",
                    DefaultButton = ContentDialogButton.Close,
                };
                AutomationProperties.SetAutomationId(dialog, dialogId);
                return dialog;
            });
    }

    private async Task<bool> ConfirmActionAsync(string title, string message, string primaryButtonText)
    {
        var result = await _dialogService.ShowAsync(
            () => XamlRoot,
            root =>
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = title,
                    Content = new TextBlock
                    {
                        Text = message,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    PrimaryButtonText = primaryButtonText,
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                };
                AutomationProperties.SetAutomationId(dialog, "SystemSettingsConfirmDialog");
                return dialog;
            });
        return result == ContentDialogResult.Primary;
    }

    private static TextBlock CreateValidationTextBlock()
    {
        var block = new TextBlock
        {
            Text = string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var brushObj)
            && brushObj is Microsoft.UI.Xaml.Media.Brush dangerBrush)
        {
            block.Foreground = dangerBrush;
        }

        return block;
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.ErrorMessage = null;
        ErrorText = string.Empty;
    }

    private void OnBannerClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _vm.BannerMessage = null;
        BannerText = string.Empty;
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

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
