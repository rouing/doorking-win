using System.Runtime.InteropServices;
using Doorking.Core.Auth;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Doorking.WinUI.Services;

/// <summary>
/// Serializes all <see cref="ContentDialog"/> presentations across the application so WinUI 3 never
/// throws <c>0x80000019</c> / <c>0xc000027b</c> from concurrent dialogs or detached <see cref="XamlRoot"/>s.
/// An open dialog closes when the sign-in or server changes, so that nothing typed for one server is sent to another.
/// Only a dialog that shows something once and sends nothing may stay open.
/// </summary>
public sealed class DialogService(ISessionStore sessionStore) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Task<ContentDialogResult> ShowAsync(
        Func<XamlRoot?> getXamlRoot,
        Func<XamlRoot, ContentDialog> buildDialog,
        CancellationToken ct = default) =>
        ShowAsync(getXamlRoot, buildDialog, closeWhenSignInChanges: true, ct);

    public async Task<ContentDialogResult> ShowAsync(
        Func<XamlRoot?> getXamlRoot,
        Func<XamlRoot, ContentDialog> buildDialog,
        bool closeWhenSignInChanges,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(getXamlRoot);
        ArgumentNullException.ThrowIfNull(buildDialog);

        try
        {
            await _gate.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return ContentDialogResult.None;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var xamlRoot = getXamlRoot();
            if (xamlRoot is null)
            {
                return ContentDialogResult.None;
            }

            var dialog = buildDialog(xamlRoot);
            if (dialog is null)
            {
                return ContentDialogResult.None;
            }

            dialog.XamlRoot = xamlRoot;
            var opened = sessionStore.Current;
            var isOpen = true;
            void Close() => _ = dialog.DispatcherQueue.TryEnqueue(() =>
            {
                if (isOpen)
                {
                    dialog.Hide();
                }
            });

            void OnStateChanged(object? sender, SessionState state)
            {
                if (closeWhenSignInChanges && (state.ServerUrl != opened.ServerUrl || state.Token != opened.Token))
                {
                    Close();
                }
            }

            sessionStore.StateChanged += OnStateChanged;
            using var cancellation = ct.Register(Close);
            try
            {
                return await dialog.ShowAsync();
            }
            finally
            {
                isOpen = false;
                sessionStore.StateChanged -= OnStateChanged;
            }
        }
        catch (OperationCanceledException)
        {
            return ContentDialogResult.None;
        }
        catch (COMException ex)
        {
            App.WriteCrashLog("DialogService.ShowAsync(COMException)", ex);
            return ContentDialogResult.None;
        }
        catch (InvalidOperationException ex)
        {
            App.WriteCrashLog("DialogService.ShowAsync(InvalidOperationException)", ex);
            return ContentDialogResult.None;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<ContentDialogResult> ShowAsync(
        XamlRoot? xamlRoot,
        ContentDialog dialog,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        return ShowAsync(() => xamlRoot, _ => dialog, ct);
    }

    public async Task<bool> ShowConfirmAsync(
        Func<XamlRoot?> getXamlRoot,
        string title,
        string message,
        string primaryButtonText = "Continue",
        string closeButtonText = "Cancel",
        string? automationId = null,
        CancellationToken ct = default)
    {
        var result = await ShowAsync(
            getXamlRoot,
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
                    CloseButtonText = closeButtonText,
                    DefaultButton = ContentDialogButton.Close,
                };

                if (!string.IsNullOrWhiteSpace(automationId))
                {
                    AutomationProperties.SetAutomationId(dialog, automationId);
                }

                return dialog;
            },
            ct);

        return result == ContentDialogResult.Primary;
    }

    public void Dispose() => _gate.Dispose();
}
