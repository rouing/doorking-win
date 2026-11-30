using Doorking.Core.Auth;
using Doorking.Core.Network;
using Doorking.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Doorking.WinUI.Services;

public sealed class WinUiStepUpCoordinator : IStepUpCoordinator
{
    private readonly IServiceProvider _serviceProvider;
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private Func<XamlRoot?>? _xamlRootProvider;
    private Func<DispatcherQueue?>? _dispatcherProvider;

    public WinUiStepUpCoordinator(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    public void AttachWindow(Func<XamlRoot?> xamlRootProvider, Func<DispatcherQueue?> dispatcherProvider)
    {
        _xamlRootProvider = xamlRootProvider;
        _dispatcherProvider = dispatcherProvider;
    }

    public async Task<bool> RequestStepUpAsync(StepUpChallenge challenge, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(challenge);

        var dispatcher = _dispatcherProvider?.Invoke();
        if (dispatcher is null)
        {
            return false;
        }

        await _dialogGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await UiDispatcherHelper.RunOnUiAsync(
                dispatcher,
                () => ShowStepUpDialogOnUiAsync(challenge, ct)).ConfigureAwait(false);
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    private async Task<bool> ShowStepUpDialogOnUiAsync(StepUpChallenge challenge, CancellationToken ct)
    {
        var xamlRoot = _xamlRootProvider?.Invoke();
        if (xamlRoot is null)
        {
            return false;
        }

        if (!challenge.CanUsePassword)
        {
            var passkeyOnlyDialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = "Passkey Confirmation Required",
                Content = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(challenge.Message)
                        ? "This account requires a passkey for step-up confirmation. Complete the action in the web portal or enable password authentication."
                        : $"{challenge.Message}\n\nThis account requires a passkey for step-up confirmation. Complete the action in the web portal.",
                    TextWrapping = TextWrapping.Wrap,
                },
                CloseButtonText = "OK",
                DefaultButton = ContentDialogButton.Close,
            };
            AutomationProperties.SetAutomationId(passkeyOnlyDialog, "StepUpPasskeyOnlyDialog");
            await passkeyOnlyDialog.ShowAsync();
            return false;
        }

        var api = _serviceProvider.GetRequiredService<DoorkingApiClient>();

        while (!ct.IsCancellationRequested)
        {
            var panel = new StackPanel { Spacing = 12 };

            var promptText = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(challenge.Message)
                    ? "Enter your password to confirm this sensitive action."
                    : challenge.Message,
                TextWrapping = TextWrapping.Wrap,
            };
            panel.Children.Add(promptText);

            var passwordBox = new PasswordBox
            {
                Header = "Password",
                PlaceholderText = "Enter your account password",
            };
            AutomationProperties.SetAutomationId(passwordBox, "StepUpPasswordBox");
            panel.Children.Add(passwordBox);

            var errorText = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
            };
            if (Application.Current.Resources.TryGetValue("DangerAccentBrush", out var brushObj)
                && brushObj is Microsoft.UI.Xaml.Media.Brush dangerBrush)
            {
                errorText.Foreground = dangerBrush;
            }

            panel.Children.Add(errorText);

            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = "Confirm Your Identity",
                Content = panel,
                PrimaryButtonText = "Confirm",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
            };
            AutomationProperties.SetAutomationId(dialog, "StepUpPasswordDialog");

            var confirmed = false;
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                var deferral = args.GetDeferral();
                try
                {
                    var enteredPassword = passwordBox.Password;
                    if (string.IsNullOrWhiteSpace(enteredPassword))
                    {
                        errorText.Text = "Please enter your password.";
                        errorText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    dialog.IsPrimaryButtonEnabled = false;
                    errorText.Visibility = Visibility.Collapsed;

                    await api.ConfirmStepUpWithPasswordAsync(enteredPassword, ct);
                    confirmed = true;
                }
                catch (Exception ex)
                {
                    errorText.Text = ex.Message;
                    errorText.Visibility = Visibility.Visible;
                    args.Cancel = true;
                }
                finally
                {
                    dialog.IsPrimaryButtonEnabled = true;
                    deferral.Complete();
                }
            };

            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary && confirmed;
        }

        return false;
    }
}
