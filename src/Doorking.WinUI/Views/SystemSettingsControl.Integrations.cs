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

/// <summary>API keys, webhooks, one-time secret dialog, and confirmation helpers for System Settings.</summary>
public sealed partial class SystemSettingsControl
{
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

            var availableScopes = _vm.ApiKeyScopes;
            var scopesStack = new StackPanel { Spacing = 4 };
            var scopeCheckBoxes = new List<(string Scope, CheckBox Box)>(availableScopes.Count);
            foreach (var scope in availableScopes)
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

            if (availableScopes.Count == 0)
            {
                var noScopesText = new TextBlock
                {
                    Text = "No granular scopes were returned by the server. Leave unchecked for full role access.",
                    TextWrapping = TextWrapping.Wrap,
                };
                ApplyCaptionSubtleStyle(noScopesText);
                scopesStack.Children.Add(noScopesText);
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

            var eventList = _vm.Snapshot(_vm.AvailableWebhookEvents);
            var eventsError = eventList.Count == 0
                ? _vm.AvailableWebhookEventsError ?? "Could not load available webhook events. Refresh settings to try again."
                : null;

            var eventsStack = new StackPanel { Spacing = 4 };
            var eventCheckBoxes = new List<(string EventName, CheckBox Box)>(eventList.Count);
            if (eventsError is not null)
            {
                eventsStack.Children.Add(new InfoBar
                {
                    Severity = InfoBarSeverity.Error,
                    IsClosable = false,
                    IsOpen = true,
                    Message = eventsError,
                });
            }
            else
            {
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
                        IsPrimaryButtonEnabled = eventsError is null,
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
            },
            closeWhenSignInChanges: false);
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
}
