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
    private static readonly Lazy<bool> CachedIsPackaged = new(DetectPackaged, LazyThreadSafetyMode.ExecutionAndPublication);

    public static bool IsPackaged() => CachedIsPackaged.Value;

    private static bool DetectPackaged()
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

    public static void EnsureRegisteredInBackground()
    {
        if (IsPackaged())
        {
            return;
        }

        _ = Task.Run(EnsureRegistered);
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

            const string expectedRootName = "URL:DoorKing Protocol";
            const string expectedUrlProtocol = "";
            var expectedIcon = $"\"{exePath}\",0";
            var expectedCommand = $"\"{exePath}\" \"%1\"";

            var rootPath = $@"Software\Classes\{Scheme}";
            using (var existingRoot = Registry.CurrentUser.OpenSubKey(rootPath, writable: false))
            {
                if (existingRoot is not null)
                {
                    var currentRootName = existingRoot.GetValue(string.Empty) as string;
                    var currentUrlProtocol = existingRoot.GetValue("URL Protocol") as string;
                    using var existingIconKey = existingRoot.OpenSubKey("DefaultIcon", writable: false);
                    using var existingCommandKey = existingRoot.OpenSubKey(@"shell\open\command", writable: false);
                    var currentIcon = existingIconKey?.GetValue(string.Empty) as string;
                    var currentCommand = existingCommandKey?.GetValue(string.Empty) as string;

                    if (string.Equals(currentRootName, expectedRootName, StringComparison.Ordinal)
                        && string.Equals(currentUrlProtocol, expectedUrlProtocol, StringComparison.Ordinal)
                        && string.Equals(currentIcon, expectedIcon, StringComparison.Ordinal)
                        && string.Equals(currentCommand, expectedCommand, StringComparison.Ordinal))
                    {
                        return;
                    }
                }
            }

            using var rootKey = Registry.CurrentUser.CreateSubKey(rootPath);
            if (rootKey is null)
            {
                return;
            }

            if (!string.Equals(rootKey.GetValue(string.Empty) as string, expectedRootName, StringComparison.Ordinal))
            {
                rootKey.SetValue(string.Empty, expectedRootName, RegistryValueKind.String);
            }

            if (!string.Equals(rootKey.GetValue("URL Protocol") as string, expectedUrlProtocol, StringComparison.Ordinal))
            {
                rootKey.SetValue("URL Protocol", expectedUrlProtocol, RegistryValueKind.String);
            }

            using (var iconKey = rootKey.CreateSubKey("DefaultIcon"))
            {
                if (iconKey is not null
                    && !string.Equals(iconKey.GetValue(string.Empty) as string, expectedIcon, StringComparison.Ordinal))
                {
                    iconKey.SetValue(string.Empty, expectedIcon, RegistryValueKind.String);
                }
            }

            using (var commandKey = rootKey.CreateSubKey(@"shell\open\command"))
            {
                if (commandKey is not null
                    && !string.Equals(commandKey.GetValue(string.Empty) as string, expectedCommand, StringComparison.Ordinal))
                {
                    commandKey.SetValue(string.Empty, expectedCommand, RegistryValueKind.String);
                }
            }
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("ProtocolRegistrationService.EnsureRegistered", ex);
        }
    }
}
