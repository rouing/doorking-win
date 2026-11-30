using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Doorking.WinUI.Services;

/// <summary>
/// Serializes all <see cref="ContentDialog"/> presentations across the application so WinUI 3 never
/// throws <c>0x80000019</c> / <c>0xc000027b</c> from concurrent dialogs or detached <see cref="XamlRoot"/>s.
/// </summary>
public sealed class DialogService : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<ContentDialogResult> ShowAsync(
        Func<XamlRoot?> getXamlRoot,
        Func<XamlRoot, ContentDialog> buildDialog,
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
            return await dialog.ShowAsync();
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

    public void Dispose() => _gate.Dispose();
}
