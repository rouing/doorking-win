using Doorking.Core.Auth;
using Doorking.Core.Helpers;
using Doorking.Core.Network;
using Doorking.WinUI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Doorking.WinUI.Services;

public sealed class WinUiStepUpCoordinator : IStepUpCoordinator, IDisposable
{
    private readonly IServiceProvider _serviceProvider;
    private readonly DialogService _dialogService;
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private Func<XamlRoot?>? _xamlRootProvider;
    private Func<DispatcherQueue?>? _dispatcherProvider;

    public WinUiStepUpCoordinator(IServiceProvider serviceProvider, DialogService dialogService)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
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

        var api = _serviceProvider.GetRequiredService<DoorkingApiClient>();
        var sessionStore = _serviceProvider.GetRequiredService<ISessionStore>();

        if (challenge.HasPasskey && WebAuthnService.IsAvailable())
        {
            var passkeyResult = await TryPasskeyStepUpAsync(api, sessionStore, challenge, ct);
            if (passkeyResult == PasskeyStepUpOutcome.Confirmed)
            {
                return true;
            }

            if (passkeyResult == PasskeyStepUpOutcome.Cancelled || !challenge.CanUsePassword)
            {
                return false;
            }
        }
        else if (!challenge.CanUsePassword)
        {
            await _dialogService.ShowAsync(
                () => _xamlRootProvider?.Invoke(),
                root =>
                {
                    var passkeyOnlyDialog = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = "Passkey Confirmation Required",
                        Content = new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(challenge.Message)
                                ? "This action requires a passkey, but Windows WebAuthn is unavailable on this device. Add a passkey in Account Settings or complete the action in the web portal."
                                : $"{challenge.Message}\n\nWindows WebAuthn is unavailable on this device. Add a passkey in Account Settings or complete the action in the web portal.",
                            TextWrapping = TextWrapping.Wrap,
                        },
                        CloseButtonText = "OK",
                        DefaultButton = ContentDialogButton.Close,
                    };
                    AutomationProperties.SetAutomationId(passkeyOnlyDialog, "StepUpPasskeyOnlyDialog");
                    return passkeyOnlyDialog;
                },
                ct);
            return false;
        }

        while (!ct.IsCancellationRequested)
        {
            var confirmed = false;

            var result = await _dialogService.ShowAsync(
                () => _xamlRootProvider?.Invoke(),
                root =>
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
                        Text = string.Empty,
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
                        XamlRoot = root,
                        Title = "Confirm Your Identity",
                        Content = panel,
                        PrimaryButtonText = "Confirm",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    AutomationProperties.SetAutomationId(dialog, "StepUpPasswordDialog");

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

                    return dialog;
                },
                ct);

            return result == ContentDialogResult.Primary && confirmed;
        }

        return false;
    }

    private enum PasskeyStepUpOutcome
    {
        Confirmed,
        Cancelled,
        Failed,
    }

    private async Task<PasskeyStepUpOutcome> TryPasskeyStepUpAsync(
        DoorkingApiClient api,
        ISessionStore sessionStore,
        StepUpChallenge challenge,
        CancellationToken ct)
    {
        var serverUrl = sessionStore.Current.ServerUrl;
        if (!ServerUrlHelper.TryParseServerUri(serverUrl, out _))
        {
            return PasskeyStepUpOutcome.Failed;
        }

        var origin = WebAuthnPayloadHelper.NormalizeOrigin(serverUrl);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var options = await api.GetStepUpPasskeyOptionsAsync(ct);
                var hwnd = WebAuthnService.GetMainWindowHandle();
                var assertion = await WebAuthnService.GetAssertionAsync(hwnd, origin, options, ct);
                await api.VerifyStepUpPasskeyAsync(assertion, ct);
                return PasskeyStepUpOutcome.Confirmed;
            }
            catch (OperationCanceledException)
            {
                return PasskeyStepUpOutcome.Cancelled;
            }
            catch (WebAuthnException ex) when (ex.IsCancelled)
            {
                return PasskeyStepUpOutcome.Cancelled;
            }
            catch (Exception ex)
            {
                if (challenge.CanUsePassword)
                {
                    return PasskeyStepUpOutcome.Failed;
                }

                var retryResult = await _dialogService.ShowAsync(
                    () => _xamlRootProvider?.Invoke(),
                    root =>
                    {
                        var dialog = new ContentDialog
                        {
                            XamlRoot = root,
                            Title = "Passkey Confirmation Failed",
                            Content = new TextBlock
                            {
                                Text = ex.Message,
                                TextWrapping = TextWrapping.Wrap,
                            },
                            PrimaryButtonText = "Try Again",
                            CloseButtonText = "Cancel",
                            DefaultButton = ContentDialogButton.Primary,
                        };
                        AutomationProperties.SetAutomationId(dialog, "StepUpPasskeyRetryDialog");
                        return dialog;
                    },
                    ct);

                if (retryResult != ContentDialogResult.Primary)
                {
                    return PasskeyStepUpOutcome.Cancelled;
                }
            }
        }

        return PasskeyStepUpOutcome.Cancelled;
    }

    public void Dispose() => _dialogGate.Dispose();
}
