using System.Diagnostics;
using Microsoft.Win32;

namespace Doorking.WinUI.Services;

/// <summary>
/// Registers the <c>doorking://</c> custom URI protocol under <c>HKCU\Software\Classes</c>
/// when running as an unpackaged (portable ZIP) build so browser SSO and invite deep links
/// launch DoorKing Gate Manager without administrator privileges.
/// Packaged MSIX builds use <c>Package.appxmanifest</c> protocol registration instead.
/// </summary>
public static class ProtocolRegistrationService
{
    public const string Scheme = "doorking";

    public static bool IsPackaged()
    {
        try
        {
            _ = Windows.ApplicationModel.Package.Current.Id;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void EnsureRegistered()
    {
        if (IsPackaged())
        {
            return;
        }

        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                exePath = Process.GetCurrentProcess().MainModule?.FileName;
            }

            if (string.IsNullOrWhiteSpace(exePath)
                || !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(exePath))
            {
                return;
            }

            using var rootKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Scheme}");
            if (rootKey is null)
            {
                return;
            }

            rootKey.SetValue(string.Empty, "URL:DoorKing Protocol", RegistryValueKind.String);
            rootKey.SetValue("URL Protocol", string.Empty, RegistryValueKind.String);

            using (var iconKey = rootKey.CreateSubKey("DefaultIcon"))
            {
                iconKey?.SetValue(string.Empty, $"\"{exePath}\",0", RegistryValueKind.String);
            }

            using (var commandKey = rootKey.CreateSubKey(@"shell\open\command"))
            {
                commandKey?.SetValue(string.Empty, $"\"{exePath}\" \"%1\"", RegistryValueKind.String);
            }
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("ProtocolRegistrationService.EnsureRegistered", ex);
        }
    }
}
