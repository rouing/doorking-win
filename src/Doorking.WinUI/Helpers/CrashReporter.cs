using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Doorking.WinUI.Services;
using Microsoft.UI.Xaml;

namespace Doorking.WinUI.Helpers;

internal static class CrashReporter
{
    private const int MaxFirstChanceEntries = 16;
    private const int MaxFirstChanceStackLines = 6;
    private const int MaxDialogSummaryChars = 1600;
    private const int MaxDialogStackFrames = 8;

    private const uint MbYesNo = 0x00000004;
    private const uint MbIconError = 0x00000010;
    private const uint MbSetForeground = 0x00010000;
    private const uint MbTopMost = 0x00040000;
    private const int IdYes = 6;

    private const uint GmemMoveable = 0x0002;
    private const uint CfUnicodeText = 13;

    private static readonly object RingLock = new();
    private static readonly object LogFileLock = new();
    private static readonly FirstChanceRecord?[] RingBuffer = new FirstChanceRecord?[MaxFirstChanceEntries];

    private static int _ringNextIndex;
    private static int _ringCount;
    private static int _earlyHandlersInstalled;
    private static int _fatalDialogShown;

    [ThreadStatic]
    private static bool _inFirstChance;

    public static string LatestCrashLogPath => Path.Combine(GetLogDirectory(), "latest_crash.txt");

    public static void InstallEarlyHandlers()
    {
        if (Interlocked.Exchange(ref _earlyHandlersInstalled, 1) != 0)
        {
            return;
        }

        AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    public static void AttachApplicationHandlers(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UnhandledException += OnAppUnhandledException;
    }

    public static string WriteLog(
        string source,
        Exception? ex,
        string? extraMessage = null,
        bool includeRecentFirstChance = true)
    {
        var report = FormatReport(source, ex, extraMessage, includeRecentFirstChance);

        try
        {
            var dir = GetLogDirectory();
            var appendPath = Path.Combine(dir, "last_crash.log");
            var latestPath = Path.Combine(dir, "latest_crash.txt");

            lock (LogFileLock)
            {
                Directory.CreateDirectory(dir);
                File.AppendAllText(appendPath, report + Environment.NewLine, Encoding.UTF8);
                File.WriteAllText(latestPath, report, Encoding.UTF8);
            }
        }
        catch
        {
            // Never throw while writing a crash log.
        }

        return report;
    }

    public static void ReportFatal(string source, Exception? ex, string? extraMessage = null)
    {
        var report = WriteLog(source, ex, extraMessage, includeRecentFirstChance: true);

        if (Interlocked.Exchange(ref _fatalDialogShown, 1) != 0)
        {
            return;
        }

        try
        {
            var dialogBody = BuildDialogBody(source, ex, extraMessage);
            var choice = MessageBoxW(
                IntPtr.Zero,
                dialogBody,
                "DoorKing Gate Manager — Crash Report",
                MbYesNo | MbIconError | MbTopMost | MbSetForeground);

            if (choice == IdYes)
            {
                TryCopyTextToClipboard(report);
            }
        }
        catch
        {
            // Never throw from the fatal crash reporter.
        }
    }

    private static void OnFirstChanceException(object? sender, FirstChanceExceptionEventArgs e)
    {
        if (_inFirstChance || e.Exception is null)
        {
            return;
        }

        _inFirstChance = true;
        try
        {
            var ex = e.Exception;
            var record = new FirstChanceRecord(
                TimestampUtc: DateTimeOffset.UtcNow,
                ManagedThreadId: Environment.CurrentManagedThreadId,
                ExceptionType: ex.GetType().FullName ?? ex.GetType().Name,
                HResultHex: $"0x{ex.HResult:X8}",
                Message: ex.Message ?? string.Empty,
                TopStackLines: ExtractTopLines(ex.StackTrace, MaxFirstChanceStackLines));

            lock (RingLock)
            {
                RingBuffer[_ringNextIndex] = record;
                _ringNextIndex = (_ringNextIndex + 1) % MaxFirstChanceEntries;
                if (_ringCount < MaxFirstChanceEntries)
                {
                    _ringCount++;
                }
            }
        }
        catch
        {
            // Never throw from FirstChanceException handler.
        }
        finally
        {
            _inFirstChance = false;
        }
    }

    private static void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        var ex = e.ExceptionObject as Exception;
        var extra = ex is null ? e.ExceptionObject?.ToString() : null;

        if (e.IsTerminating)
        {
            ReportFatal("AppDomain.UnhandledException", ex, extra);
        }
        else
        {
            _ = WriteLog("AppDomain.UnhandledException", ex, extra, includeRecentFirstChance: true);
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _ = WriteLog("TaskScheduler.UnobservedTaskException", e.Exception, includeRecentFirstChance: true);
    }

    private static void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        ReportFatal("App.UnhandledException", e.Exception, e.Message);
    }

    private static string FormatReport(
        string source,
        Exception? ex,
        string? extraMessage,
        bool includeRecentFirstChance)
    {
        var sb = new StringBuilder(2048);
        sb.AppendLine("========================================================================");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Timestamp (UTC): {DateTimeOffset.UtcNow:O}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"App Version:     {GetAppVersion()}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Packaging:       {GetPackagingLabel()}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"OS:              {RuntimeInformation.OSDescription}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Process Arch:    {RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Source:          {source}");

        if (!string.IsNullOrWhiteSpace(extraMessage))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Extra Message:   {extraMessage}");
        }

        if (ex is not null)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Exception Type:  {ex.GetType().FullName ?? ex.GetType().Name}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"HResult:         0x{ex.HResult:X8}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Message:         {ex.Message}");
        }

        sb.AppendLine();
        sb.AppendLine("Exception Details:");
        sb.AppendLine(ex?.ToString() ?? "(no exception object)");

        if (includeRecentFirstChance)
        {
            var recent = SnapshotFirstChanceRecords();
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"Recent First-Chance Exceptions ({recent.Count}, oldest to newest):");

            if (recent.Count == 0)
            {
                sb.AppendLine("  (none)");
            }
            else
            {
                for (var i = 0; i < recent.Count; i++)
                {
                    var item = recent[i];
                    sb.AppendLine(
                        CultureInfo.InvariantCulture,
                        $"  [{i + 1}] {item.TimestampUtc:O} [T{item.ManagedThreadId}] {item.ExceptionType} ({item.HResultHex}): {item.Message}");
                    foreach (var line in item.TopStackLines)
                    {
                        sb.AppendLine(CultureInfo.InvariantCulture, $"      {line}");
                    }
                }
            }
        }

        sb.AppendLine("========================================================================");
        return sb.ToString();
    }

    private static string BuildDialogBody(string source, Exception? ex, string? extraMessage)
    {
        var typeName = ex?.GetType().FullName ?? "(no exception object)";
        var hresult = ex is not null ? $"0x{ex.HResult:X8}" : "N/A";
        var primaryMessage = ex?.Message ?? string.Empty;

        var header = new StringBuilder(512);
        header.AppendLine("DoorKing Gate Manager encountered an unexpected error and must close.");
        header.AppendLine();
        header.AppendLine(CultureInfo.InvariantCulture, $"Source: {source}");
        header.AppendLine(CultureInfo.InvariantCulture, $"Exception: {typeName} ({hresult})");

        if (!string.IsNullOrWhiteSpace(primaryMessage))
        {
            header.AppendLine(CultureInfo.InvariantCulture, $"Message: {primaryMessage}");
        }

        if (!string.IsNullOrWhiteSpace(extraMessage)
            && !string.Equals(extraMessage.Trim(), primaryMessage.Trim(), StringComparison.Ordinal))
        {
            header.AppendLine(CultureInfo.InvariantCulture, $"Details: {extraMessage.Trim()}");
        }

        var footer = $"\nLog file:\n{LatestCrashLogPath}\n\nClick Yes to copy the full crash report (including recent internal exceptions) to your clipboard.";

        var stackLines = ExtractTopLines(ex?.StackTrace, MaxDialogStackFrames);
        var stackSection = stackLines.Length > 0
            ? "\nStack trace:\n" + string.Join("\n", stackLines) + "\n"
            : string.Empty;

        var maxHeaderAndStack = Math.Max(256, MaxDialogSummaryChars - footer.Length);
        var combined = header.ToString().TrimEnd() + stackSection;
        if (combined.Length > maxHeaderAndStack)
        {
            combined = combined[..Math.Max(0, maxHeaderAndStack - 3)].TrimEnd() + "...";
        }

        return combined + footer;
    }

    private static List<FirstChanceRecord> SnapshotFirstChanceRecords()
    {
        lock (RingLock)
        {
            if (_ringCount == 0)
            {
                return [];
            }

            var result = new List<FirstChanceRecord>(_ringCount);
            var start = _ringCount < MaxFirstChanceEntries ? 0 : _ringNextIndex;
            for (var i = 0; i < _ringCount; i++)
            {
                var record = RingBuffer[(start + i) % MaxFirstChanceEntries];
                if (record is not null)
                {
                    result.Add(record);
                }
            }

            return result;
        }
    }

    private static string[] ExtractTopLines(string? text, int maxLines)
    {
        if (string.IsNullOrWhiteSpace(text) || maxLines <= 0)
        {
            return [];
        }

        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length <= maxLines)
        {
            return lines;
        }

        var truncated = new string[maxLines];
        Array.Copy(lines, truncated, maxLines);
        return truncated;
    }

    private static string GetAppVersion()
    {
        try
        {
            if (ProtocolRegistrationService.IsPackaged())
            {
                var pkgVersion = Windows.ApplicationModel.Package.Current.Id.Version;
                return $"{pkgVersion.Major}.{pkgVersion.Minor}.{pkgVersion.Build}.{pkgVersion.Revision}";
            }
        }
        catch
        {
            // Fall back to assembly version if package identity version is unavailable.
        }

        try
        {
            return Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown";
        }
        catch
        {
            return "unknown";
        }
    }

    private static string GetPackagingLabel()
    {
        try
        {
            return ProtocolRegistrationService.IsPackaged() ? "Packaged (MSIX)" : "Unpackaged";
        }
        catch
        {
            return "Unknown";
        }
    }

    private static string GetLogDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DoorkingGate");

    private static void TryCopyTextToClipboard(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var opened = false;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                opened = true;
                break;
            }

            Thread.Sleep(25);
        }

        if (!opened)
        {
            return;
        }

        var hGlobal = IntPtr.Zero;
        try
        {
            if (!EmptyClipboard())
            {
                return;
            }

            var chars = new char[text.Length + 1];
            text.CopyTo(0, chars, 0, text.Length);
            chars[text.Length] = '\0';

            var byteCount = (nuint)(chars.Length * sizeof(char));
            hGlobal = GlobalAlloc(GmemMoveable, byteCount);
            if (hGlobal == IntPtr.Zero)
            {
                return;
            }

            var locked = GlobalLock(hGlobal);
            if (locked == IntPtr.Zero)
            {
                _ = GlobalFree(hGlobal);
                hGlobal = IntPtr.Zero;
                return;
            }

            try
            {
                Marshal.Copy(chars, 0, locked, chars.Length);
            }
            finally
            {
                _ = GlobalUnlock(hGlobal);
            }

            if (SetClipboardData(CfUnicodeText, hGlobal) == IntPtr.Zero)
            {
                _ = GlobalFree(hGlobal);
            }

            hGlobal = IntPtr.Zero;
        }
        catch
        {
            if (hGlobal != IntPtr.Zero)
            {
                _ = GlobalFree(hGlobal);
            }
        }
        finally
        {
            _ = CloseClipboard();
        }
    }

    private sealed record FirstChanceRecord(
        DateTimeOffset TimestampUtc,
        int ManagedThreadId,
        string ExceptionType,
        string HResultHex,
        string Message,
        string[] TopStackLines);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern int MessageBoxW(IntPtr hWnd, string lpText, string lpCaption, uint uType);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);
}
