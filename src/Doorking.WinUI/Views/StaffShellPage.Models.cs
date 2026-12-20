using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Doorking.Core.Domain;
using Doorking.Core.Helpers;
using Doorking.Core.Models;
using Doorking.Core.Network;
using Doorking.Core.ViewModels;
using Doorking.WinUI.Helpers;
using Doorking.WinUI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.System;

namespace Doorking.WinUI.Views;

public sealed class DirectoryRowItem : INotifyPropertyChanged, IEquatable<DirectoryRowItem>
{
    private bool _isSelected;

    public DirectoryRowItem(ResidentRowDto row, bool isSelected)
    {
        Row = row ?? throw new ArgumentNullException(nameof(row));
        _isSelected = isSelected;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ResidentRowDto Row { get; }
    public string DirectoryCode => Row.DirectoryCode;
    public string Name => Row.Name;
    public string Type => Row.Type;
    public string Phone => Row.Phone;
    public string EntryCode => Row.EntryCode;
    public IReadOnlyList<string> Cards => Row.Cards;
    public bool IsVendor => string.Equals(Row.Type, "Vendor", StringComparison.OrdinalIgnoreCase);
    public bool HasDirCodeAnomaly => Series1812ResidentHelper.HasDirCodeAnomaly(Row);
    public string? DirCodeAnomalyToolTip =>
        HasDirCodeAnomaly
            ? $"Raw DirCode byte {Row.DirCodeByte} does not match expected {(Row.SlotIndex ?? 0) + 1}"
            : null;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
    }

    public bool Equals(DirectoryRowItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (_isSelected != other._isSelected)
        {
            return false;
        }

        if (ReferenceEquals(Row, other.Row))
        {
            return true;
        }

        return string.Equals(Row.DirectoryCode, other.Row.DirectoryCode, StringComparison.Ordinal)
            && string.Equals(Row.Name, other.Row.Name, StringComparison.Ordinal)
            && string.Equals(Row.Type, other.Row.Type, StringComparison.Ordinal)
            && Row.Hidden == other.Row.Hidden
            && string.Equals(Row.AreaCode, other.Row.AreaCode, StringComparison.Ordinal)
            && string.Equals(Row.Phone, other.Row.Phone, StringComparison.Ordinal)
            && string.Equals(Row.EntryCode, other.Row.EntryCode, StringComparison.Ordinal)
            && string.Equals(Row.SecurityLevel, other.Row.SecurityLevel, StringComparison.Ordinal)
            && string.Equals(Row.ElevatorRef, other.Row.ElevatorRef, StringComparison.Ordinal)
            && string.Equals(Row.Floor, other.Row.Floor, StringComparison.Ordinal)
            && string.Equals(Row.Note, other.Row.Note, StringComparison.Ordinal)
            && string.Equals(Row.Email, other.Row.Email, StringComparison.Ordinal)
            && Row.PortalEnabled == other.Row.PortalEnabled
            && Row.PortalInvited == other.Row.PortalInvited
            && string.Equals(Row.PortalUsername, other.Row.PortalUsername, StringComparison.Ordinal)
            && Row.SlotIndex == other.Row.SlotIndex
            && Row.DeviceOnly == other.Row.DeviceOnly
            && string.Equals(Row.DevType, other.Row.DevType, StringComparison.Ordinal)
            && string.Equals(Row.DeviceNumber, other.Row.DeviceNumber, StringComparison.Ordinal)
            && IntListsEqual(Row.TimeZones, other.Row.TimeZones)
            && string.Equals(Row.RelayMode, other.Row.RelayMode, StringComparison.Ordinal)
            && Row.DirCodeByte == other.Row.DirCodeByte
            && CardsEqual(Row.Cards, other.Row.Cards);
    }

    public override bool Equals(object? obj) => obj is DirectoryRowItem other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Row.DirectoryCode, StringComparer.Ordinal);
        hash.Add(Row.Name, StringComparer.Ordinal);
        hash.Add(Row.Type, StringComparer.Ordinal);
        hash.Add(Row.Phone, StringComparer.Ordinal);
        hash.Add(Row.EntryCode, StringComparer.Ordinal);
        hash.Add(_isSelected);
        hash.Add(Row.Cards?.Count ?? 0);
        hash.Add(Row.SlotIndex);
        hash.Add(Row.DeviceOnly);
        hash.Add(Row.DevType, StringComparer.Ordinal);
        hash.Add(Row.DeviceNumber, StringComparer.Ordinal);
        hash.Add(Row.RelayMode, StringComparer.Ordinal);
        hash.Add(Row.DirCodeByte);
        if (Row.TimeZones is { Count: > 0 } zones)
        {
            for (var i = 0; i < zones.Count; i++)
            {
                hash.Add(zones[i]);
            }
        }

        return hash.ToHashCode();
    }

    private static bool IntListsEqual(IReadOnlyList<int>? left, IReadOnlyList<int>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        for (var i = 0; i < leftCount; i++)
        {
            if (left![i] != right![i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool CardsEqual(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        for (var i = 0; i < leftCount; i++)
        {
            if (!string.Equals(left![i], right![i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}

public sealed class QuickJumpHitItem
{
    public QuickJumpHitItem(
        string kind,
        string title,
        string subtitle,
        string badge,
        int score,
        string? pageTag = null,
        ResidentRowDto? resident = null)
    {
        Kind = kind;
        Title = title;
        Subtitle = subtitle;
        Badge = badge;
        Score = score;
        PageTag = pageTag;
        Resident = resident;
    }

    public string Kind { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string Badge { get; }
    public int Score { get; }
    public string? PageTag { get; }
    public ResidentRowDto? Resident { get; }
}

public sealed class ResidentCardDisplayItem : IEquatable<ResidentCardDisplayItem>
{
    public ResidentCardDisplayItem(string cardNumber, string deviceName)
    {
        CardNumber = cardNumber ?? string.Empty;
        DeviceName = deviceName ?? string.Empty;
    }

    public string CardNumber { get; }

    public string DeviceName { get; }

    public bool Equals(ResidentCardDisplayItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return string.Equals(CardNumber, other.CardNumber, StringComparison.Ordinal)
            && string.Equals(DeviceName, other.DeviceName, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is ResidentCardDisplayItem other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(CardNumber, DeviceName);
}

public sealed class ResidentTransactionDisplayItem : IEquatable<ResidentTransactionDisplayItem>
{
    public ResidentTransactionDisplayItem(
        TransactionRowDto row,
        string dateTimeText,
        string headline,
        string access,
        string relayDisplay,
        bool hasCamera)
    {
        Row = row ?? throw new ArgumentNullException(nameof(row));
        DateTimeText = dateTimeText ?? string.Empty;
        Headline = headline ?? string.Empty;
        Access = access ?? string.Empty;
        RelayDisplay = relayDisplay ?? string.Empty;
        HasCamera = hasCamera;
    }

    public TransactionRowDto Row { get; }

    public string DateTimeText { get; }

    public string Headline { get; }

    public string Access { get; }

    public string RelayDisplay { get; }

    public bool HasCamera { get; }

    public bool Equals(ResidentTransactionDisplayItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Row.Ts == other.Row.Ts
            && string.Equals(Row.TxKey, other.Row.TxKey, StringComparison.Ordinal)
            && string.Equals(Row.Minute, other.Row.Minute, StringComparison.Ordinal)
            && string.Equals(DateTimeText, other.DateTimeText, StringComparison.Ordinal)
            && string.Equals(Headline, other.Headline, StringComparison.Ordinal)
            && string.Equals(Access, other.Access, StringComparison.Ordinal)
            && string.Equals(RelayDisplay, other.RelayDisplay, StringComparison.Ordinal)
            && HasCamera == other.HasCamera;
    }

    public override bool Equals(object? obj) => obj is ResidentTransactionDisplayItem other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(Row.Ts, Row.TxKey, DateTimeText, Headline, Access, RelayDisplay, HasCamera);
}

public sealed class RelayTimerDisplayItem : IEquatable<RelayTimerDisplayItem>
{
    public RelayTimerDisplayItem(RelayTimerDto timer, string relayName, string releaseAtText)
    {
        Timer = timer ?? throw new ArgumentNullException(nameof(timer));
        RelayName = relayName ?? string.Empty;
        ReleaseAtText = releaseAtText ?? string.Empty;
    }

    public RelayTimerDto Timer { get; }

    public string RelayName { get; }

    public string ReleaseAtText { get; }

    public bool Equals(RelayTimerDisplayItem? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Equals(Timer, other.Timer)
            && string.Equals(RelayName, other.RelayName, StringComparison.Ordinal)
            && string.Equals(ReleaseAtText, other.ReleaseAtText, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is RelayTimerDisplayItem other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Timer, RelayName, ReleaseAtText);
}
