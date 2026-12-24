using Doorking.Core.Bridge;
using Doorking.Core.Domain;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Doorking.WinUI.Views.Bridge;

/// <summary>
/// <c>AC-33</c>: approve or deny a bridge USB-C console sign-in code. The dialog only looks the code up (a read);
/// the step-up-gated approve POST runs after it closes so <see cref="WinUiStepUpCoordinator"/> can show its own dialog.
/// </summary>
public sealed partial class BridgeConsoleApproveDialog : ContentDialog, IDisposable
{
    private const string ConsoleMenuTag = "";

    private readonly DoorkingApiClient _api;
    private readonly string? _defaultGatePhone;
    private readonly bool _codeFromLink;
    private CancellationTokenSource? _lookupCts;
    private BridgeConsoleAuthInfo? _info;
    private string? _firstAdminGateLabel;

    private BridgeConsoleApproveDialog(DoorkingApiClient api, string? initialCode, string? defaultGatePhone, bool codeFromLink)
    {
        _api = api;
        _defaultGatePhone = defaultGatePhone;
        _codeFromLink = codeFromLink;
        InitializeComponent();
        CodeBox.Text = initialCode ?? string.Empty;
        Opened += OnOpened;
        Closed += OnClosed;
    }

    /// <summary>
    /// Shows the dialog and, when the user chose Approve or Deny, posts the decision. Returns the result text to show,
    /// or <see langword="null"/> when the user closed the dialog. API errors propagate to the caller's
    /// <see cref="UiErrorGuard"/>.
    /// </summary>
    public static async Task<string?> RunAsync(
        DialogService dialogs,
        DoorkingApiClient api,
        Func<XamlRoot?> getXamlRoot,
        string? initialCode,
        string? defaultGatePhone,
        bool codeFromLink = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(api);
        BridgeConsoleApproveDialog? dialog = null;
        var result = await dialogs.ShowAsync(
            getXamlRoot,
            _ => dialog = new BridgeConsoleApproveDialog(api, initialCode, defaultGatePhone, codeFromLink),
            ct);
        if (dialog?._info is not { } info || result is not (ContentDialogResult.Primary or ContentDialogResult.Secondary))
        {
            return null;
        }

        var approve = result == ContentDialogResult.Primary;
        var request = new BridgeConsoleAuthApproveRequest
        {
            Approve = approve,
            GatePhone = approve ? dialog.SelectedGatePhone : null,
            Name = approve && !info.Linked ? NullIfBlank(dialog.NameBox.Text) : null,
        };
        var reply = await api.ApproveBridgeConsoleAuthAsync(info.Code, request, ct);
        return FormatReply(reply);
    }

    /// <summary>Result line matching Android's <c>BridgeConsoleApproveDialog</c>.</summary>
    internal static string FormatReply(BridgeConsoleAuthApproveReply reply) =>
        reply.Status switch
        {
            "approved" when reply.Claimed == true =>
                $"Bridge claimed and console login approved ({reply.GatesSent} gate(s) sent to the console menu).",
            "approved" => $"Console login approved ({reply.GatesSent} gate(s) sent to the console menu).",
            "denied" => "Console login denied.",
            _ => $"Console login {reply.Status}.",
        };

    private string? SelectedGatePhone =>
        GateCombo.SelectedItem is ComboBoxItem { Tag: string phone } && phone.Length > 0 ? phone : null;

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) =>
        await UiErrorGuard.RunAsync(async () =>
        {
            await LoadGatesAsync();
            if (CanLookUp())
            {
                await LookupAsync();
            }
        }, ShowError, "BridgeConsoleApproveDialog.OnOpened");

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        Opened -= OnOpened;
        Closed -= OnClosed;
        Dispose();
    }

    public void Dispose()
    {
        _lookupCts?.Cancel();
        _lookupCts?.Dispose();
        _lookupCts = null;
    }

    private void OnCodeTextChanged(object sender, TextChangedEventArgs e)
    {
        LookupButton.IsEnabled = CanLookUp();
        if (_info is not null && !string.Equals(_info.Code, CrockfordCodeHelper.Normalize(CodeBox.Text), StringComparison.Ordinal))
        {
            ShowInfo(null);
        }
    }

    private async void OnLookupClick(object sender, RoutedEventArgs e) =>
        await UiErrorGuard.RunAsync(LookupAsync, ShowError, "BridgeConsoleApproveDialog.OnLookupClick");

    private bool CanLookUp() => CrockfordCodeHelper.Normalize(CodeBox.Text) is not null;

    private void OnLinkConfirmChanged(object sender, RoutedEventArgs e) => UpdatePrimaryButtonEnabled();

    private void UpdatePrimaryButtonEnabled()
    {
        var pending = _info is not null && string.Equals(_info.Status, "pending", StringComparison.OrdinalIgnoreCase);
        IsPrimaryButtonEnabled = pending && (!_codeFromLink || LinkConfirmCheckBox.IsChecked == true);
    }

    private async Task LoadGatesAsync()
    {
        GateCombo.Items.Clear();
        _firstAdminGateLabel = null;
        GateCombo.Items.Add(new ComboBoxItem { Content = "Console menu (choose on bridge)", Tag = ConsoleMenuTag });
        GateCombo.SelectedIndex = 0;
        try
        {
            var reply = await _api.ListGatesAsync();
            foreach (var gate in reply.Gates.Where(g => string.Equals(g.Role, "admin", StringComparison.OrdinalIgnoreCase)))
            {
                var display = XamlHelpers.FormatGateDisplayName(gate.SiteName, gate.PhoneNumber);
                _firstAdminGateLabel ??= string.IsNullOrWhiteSpace(gate.SiteName) ? gate.PhoneNumber : gate.SiteName;
                var item = new ComboBoxItem
                {
                    Content = display,
                    Tag = gate.PhoneNumber,
                };
                GateCombo.Items.Add(item);
                if (string.Equals(gate.PhoneNumber, _defaultGatePhone, StringComparison.Ordinal))
                {
                    GateCombo.SelectedItem = item;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The gate list is optional: approving with no gate leaves the choice to the bridge's console menu.
            UiErrorGuard.Report(ex, "BridgeConsoleApproveDialog.LoadGates");
        }
    }

    private async Task LookupAsync()
    {
        var code = CrockfordCodeHelper.Normalize(CodeBox.Text);
        if (code is null)
        {
            ShowError("Enter the 8-character code shown on the bridge console.");
            return;
        }

        _lookupCts?.Cancel();
        _lookupCts?.Dispose();
        var cts = _lookupCts = new CancellationTokenSource();
        ShowError(null);
        LookupButton.IsEnabled = false;
        LookupProgress.IsActive = true;
        try
        {
            var info = await _api.GetBridgeConsoleAuthAsync(code, cts.Token);
            if (!cts.IsCancellationRequested)
            {
                ShowInfo(info);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Superseded or dialog closed.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            UiErrorGuard.Report(ex, "BridgeConsoleApproveDialog.Lookup");
            ShowInfo(null);
            ShowError(ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_lookupCts, cts))
            {
                LookupProgress.IsActive = false;
                LookupButton.IsEnabled = CanLookUp();
            }
        }
    }

    private void ShowInfo(BridgeConsoleAuthInfo? info)
    {
        _info = info;
        var pending = info is not null && string.Equals(info.Status, "pending", StringComparison.OrdinalIgnoreCase);
        if (pending && _codeFromLink)
        {
            LinkConfirmCheckBox.IsChecked = false;
        }

        UpdatePrimaryButtonEnabled();
        IsSecondaryButtonEnabled = pending;
        InfoPanel.Visibility = info is null ? Visibility.Collapsed : Visibility.Visible;
        UnlinkedPanel.Visibility = pending && info is { Linked: false } ? Visibility.Visible : Visibility.Collapsed;
        GateCombo.Visibility = pending && GateCombo.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        LinkConfirmPanel.Visibility = pending && _codeFromLink ? Visibility.Visible : Visibility.Collapsed;
        if (info is null)
        {
            return;
        }

        if ((GateCombo.Items.Count > 0 ? GateCombo.Items[0] : null) is ComboBoxItem unassignedItem)
        {
            unassignedItem.Content = !info.Linked && _firstAdminGateLabel is not null
                ? $"First admin gate ({_firstAdminGateLabel})"
                : "Console menu (choose on bridge)";
        }

        if (!string.IsNullOrWhiteSpace(info.GatePhone)
            && GateCombo.SelectedIndex <= 0
            && GateCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag as string, info.GatePhone, StringComparison.Ordinal)) is { } current)
        {
            GateCombo.SelectedItem = current;
        }

        DeviceIdText.Text = info.DeviceId;
        DetailText.Text = string.Join(
            " · ",
            new[]
            {
                ConnTypeHelper.FormatBoardVariant(info.BoardVariant),
                info.Linked ? "Linked" : "Not linked",
                $"Status: {info.Status}",
            });
        MetaText.Text = string.Join(
            Environment.NewLine,
            new[]
            {
                string.IsNullOrWhiteSpace(info.DeviceName) ? null : $"Name: {info.DeviceName}",
                string.IsNullOrWhiteSpace(info.GatePhone) ? null : $"Current gate: {info.GatePhone}",
                string.IsNullOrWhiteSpace(info.ExpiresAt) ? null : $"Expires: {XamlHelpers.FormatLocalDateTime(info.ExpiresAt)}",
            }.Where(line => line is not null));
        if (!pending)
        {
            ShowError($"This code is {info.Status}; ask for a new code on the bridge console.");
        }
    }

    private void ShowError(string? message)
    {
        ErrorBar.Message = message ?? string.Empty;
        ErrorBar.IsOpen = !string.IsNullOrEmpty(message);
    }
}
