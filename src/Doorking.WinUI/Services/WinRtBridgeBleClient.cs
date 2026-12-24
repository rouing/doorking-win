using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Doorking.Core.Bridge;
using Doorking.Core.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace Doorking.WinUI.Services;

/// <summary>A <c>DKS-Bridge-*</c> advertisement seen by <see cref="WinRtBridgeBleClient.StartScan"/>.</summary>
public sealed record BridgeBleAdvertisement(ulong Address, string Name, short Rssi);

/// <summary>
/// WinRT BLE GATT transport for Serial Bridge provisioning and OTA (<c>prov_ble.c</c>). Framing, chunking, MTU rules
/// and the 16 KiB OTA ACK window come from <see cref="BridgeBleProtocol"/>; this class only moves bytes over WinRT.
/// </summary>
public static class WinRtBridgeBleClient
{
    /// <summary>
    /// Starts an active scan for <c>DKS-Bridge-*</c> advertisers. <paramref name="onFound"/> runs on a background
    /// thread for every matching advertisement (callers de-duplicate by address). Dispose the result to stop.
    /// </summary>
    public static IDisposable StartScan(Action<BridgeBleAdvertisement> onFound, Action<string> onError)
    {
        ArgumentNullException.ThrowIfNull(onFound);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (_, args) =>
        {
            var name = args.Advertisement?.LocalName ?? string.Empty;
            if (name.StartsWith(BridgeBleProtocol.BridgeBleNamePrefix, StringComparison.Ordinal))
            {
                onFound(new BridgeBleAdvertisement(args.BluetoothAddress, name, args.RawSignalStrengthInDBm));
            }
        };
        watcher.Stopped += (_, args) =>
        {
            if (args.Error != BluetoothError.Success)
            {
                onError("Bluetooth scanning stopped. Turn on Bluetooth and allow this app to use it in Windows Settings.");
            }
        };
        watcher.Start();
        return new ScanHandle(watcher);
    }

    /// <summary>Connects, discovers the bridge service, subscribes to notifications and reads <c>info</c>.</summary>
    public static Task<WinRtBridgeBleSession> ConnectAsync(ulong address, CancellationToken ct = default) =>
        WinRtBridgeBleSession.ConnectAsync(address, ct);

    private sealed class ScanHandle(BluetoothLEAdvertisementWatcher watcher) : IDisposable
    {
        private int _stopped;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _stopped, 1) == 0 && watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started)
            {
                watcher.Stop();
            }
        }
    }
}

/// <summary>One connected BLE GATT provisioning / OTA session. Not thread-safe for concurrent OTA; control ops are serialized.</summary>
public sealed class WinRtBridgeBleSession : IAsyncDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(12);

    private readonly BluetoothLEDevice _device;
    private readonly GattSession _session;
    private readonly GattDeviceService _service;
    private readonly GattCharacteristic? _infoChar;
    private readonly GattCharacteristic _controlChar;
    private readonly GattCharacteristic? _otaChar;
    private readonly SemaphoreSlim _controlLock = new(1, 1);
    private readonly object _waiterLock = new();
    private readonly BleNdjsonReassembler _ndjson = new();
    private readonly BleSec2FrameReassembler _sec2 = new();
    private readonly Channel<BleOtaAck> _otaAcks = Channel.CreateUnbounded<BleOtaAck>();
    private TaskCompletionSource<string>? _plainWaiter;
    private (byte Channel, TaskCompletionSource<byte[]> Tcs)? _sec2Waiter;
    private readonly BridgeBleSec2Channel _secureChannel = new();
    private int _disposed;
    private volatile int _mtu;
    private volatile bool _closed;

    private WinRtBridgeBleSession(
        BluetoothLEDevice device,
        GattSession session,
        GattDeviceService service,
        GattCharacteristic? infoChar,
        GattCharacteristic controlChar,
        GattCharacteristic? otaChar)
    {
        _device = device;
        _session = session;
        _service = service;
        _infoChar = infoChar;
        _controlChar = controlChar;
        _otaChar = otaChar;
        _mtu = session.MaxPduSize;
        _session.MaxPduSizeChanged += OnMaxPduSizeChanged;
        _session.SessionStatusChanged += OnSessionStatusChanged;
        _controlChar.ValueChanged += OnControlValueChanged;
        if (_otaChar is not null)
        {
            _otaChar.ValueChanged += OnOtaValueChanged;
        }
    }

    public BridgeProvisionInfo Info { get; private set; } = new();

    /// <summary>Negotiated ATT MTU (<see cref="GattSession.MaxPduSize"/>).</summary>
    public int Mtu => _mtu;

    public bool HasOtaCharacteristic => _otaChar is not null;

    public bool IsSec2Authenticated => _secureChannel.IsAuthenticated;

    public bool IsClosed => _closed;

    internal static async Task<WinRtBridgeBleSession> ConnectAsync(ulong address, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ConnectTimeout);
        var token = timeout.Token;

        BluetoothLEDevice? device = null;
        GattSession? session = null;
        GattDeviceService? service = null;
        WinRtBridgeBleSession? result = null;
        try
        {
            device = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(token)
                ?? throw new BridgeBleException("connect_failed", "Could not open the Bluetooth bridge.");
            session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId).AsTask(token)
                ?? throw new BridgeBleException("connect_failed", "Could not open a Bluetooth GATT session.");
            session.MaintainConnection = true;

            var services = await device.GetGattServicesForUuidAsync(BridgeBleProtocol.ServiceUuid, BluetoothCacheMode.Uncached).AsTask(token);
            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            {
                throw new BridgeBleException("service_missing", "Bridge GATT service not found on device.");
            }

            service = services.Services[0];
            for (var i = 1; i < services.Services.Count; i++)
            {
                services.Services[i].Dispose();
            }

            var control = await GetCharacteristicAsync(service, BridgeBleProtocol.ControlCharacteristicUuid, token)
                ?? throw new BridgeBleException("char_missing", "Bridge Control characteristic not found.");
            var info = await GetCharacteristicAsync(service, BridgeBleProtocol.InfoCharacteristicUuid, token);
            var ota = await GetCharacteristicAsync(service, BridgeBleProtocol.OtaCharacteristicUuid, token);

            result = new WinRtBridgeBleSession(device, session, service, info, control, ota);
            await EnableNotifyAsync(control, token);
            if (ota is not null)
            {
                await EnableNotifyAsync(ota, token);
            }

            await result.ReadInfoAsync(token);
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await CleanupAsync();
            throw new BridgeBleException("timeout", "The Bluetooth bridge did not answer in time.");
        }
        catch
        {
            await CleanupAsync();
            throw;
        }

        async Task CleanupAsync()
        {
            if (result is not null)
            {
                await result.DisposeAsync();
                return;
            }

            if (session is not null)
            {
                session.MaintainConnection = false;
            }

            service?.Dispose();
            session?.Dispose();
            device?.Dispose();
        }
    }

    /// <summary>SRP6a Security 2 handshake over the Control characteristic (<c>&gt;= 15 s</c> per round trip).</summary>
    public async Task AuthenticateSec2Async(string username, string password, CancellationToken ct = default)
    {
        await _controlLock.WaitAsync(ct);
        try
        {
            EnsureOpen();
            _secureChannel.Dispose();
            try
            {
                var client = await Task.Run(() => new Sec2Client(username, password), ct);
                var resp0 = await SendSec2FrameLockedAsync(BridgeBleProtocol.ChanSec2Session, client.BuildCmd0(), BridgeBleProtocol.SrpTimeout, ct);
                var cmd1 = await Task.Run(() => client.ProcessResp0(resp0), ct);
                var resp1 = await SendSec2FrameLockedAsync(BridgeBleProtocol.ChanSec2Session, cmd1, BridgeBleProtocol.SrpTimeout, ct);
                _secureChannel.SetCipher(client.ProcessResp1(resp1));
            }
            catch (Sec2Exception ex)
            {
                throw new BridgeBleException(ex.Code, ex.Message);
            }
        }
        finally
        {
            _controlLock.Release();
        }
    }

    /// <summary>Reads <c>info</c>: encrypted <c>{"op":"info"}</c> when unlocked, else the Info characteristic (falls back to plain NDJSON).</summary>
    public async Task<BridgeProvisionInfo> ReadInfoAsync(CancellationToken ct = default)
    {
        if (!IsSec2Authenticated && _infoChar is not null)
        {
            var read = await _infoChar.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(ct);
            if (read.Status == GattCommunicationStatus.Success && read.Value is { Length: > 0 } value)
            {
                try
                {
                    var parsed = JsonSerializer.Deserialize(value.ToArray(), DoorkingJsonContext.Default.BridgeProvisionInfo);
                    if (parsed is { Ok: true })
                    {
                        return Info = parsed;
                    }
                }
                catch (JsonException)
                {
                    // Windows WinRT can return a truncated Info characteristic payload before ATT MTU negotiates up from 23 B;
                    // Control {"op":"info"} chunks safely over notifications using (s_conn_mtu - 3).
                }
            }
        }

        var reply = await SendControlJsonAsync("""{"op":"info"}"""u8.ToArray(), BridgeBleProtocol.CommandTimeout, ct, requireAuth: false);
        return Info = Deserialize(reply, DoorkingJsonContext.Default.BridgeProvisionInfo);
    }

    /// <summary>Blinks the bridge LED (<c>identify_led</c>).</summary>
    public Task IdentifyAsync(CancellationToken ct = default) =>
        SendControlJsonAsync("""{"op":"identify"}"""u8.ToArray(), BridgeBleProtocol.CommandTimeout, ct);

    /// <summary>Sends <c>configure</c>; Wi-Fi fields are refused on boards without Wi-Fi (<c>CP-5</c>).</summary>
    public async Task<BridgeConfigureReply> ConfigureAsync(BridgeConfigureRequest command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        // Wi-Fi may travel over the direct BLE link even unlinked (Android parity); only the board must have Wi-Fi.
        BridgeLanClient.EnsureConfigureAllowed(command, Info, sec2: true);
        var wireCommand = BridgeAdminHelpers.ForDirectProvisioning(command);
        var reply = await SendControlJsonAsync(
            JsonSerializer.SerializeToUtf8Bytes(wireCommand, DoorkingJsonContext.Default.BridgeConfigureRequest),
            BridgeBleProtocol.CommandTimeout,
            ct);
        var result = Deserialize(reply, DoorkingJsonContext.Default.BridgeConfigureReply);
        if (result.Restart)
        {
            _secureChannel.Dispose();
        }

        return result;
    }

    /// <summary>
    /// BLE GATT OTA: <c>ota_begin</c> (&gt;= 15 s) -> <c>[offset_le32][chunk]</c> writes (Write Without Response, falling
    /// back to Write With Response) with a 10 s ACK at every 16 KiB boundary and EOF -> <c>ota_finish</c>. Sends a
    /// best-effort <c>ota_abort</c> on failure or cancellation once <c>ota_begin</c> succeeded.
    /// </summary>
    public async Task FlashOtaAsync(
        byte[] bytes,
        string boardVariant,
        IProgress<BridgeLanOtaProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        EnsureOpen();
        var otaChar = _otaChar ?? throw new BridgeBleException("unknown_op", "This bridge firmware does not support Bluetooth OTA.");
        BridgeBleProtocol.RequireOtaMtu(_mtu);
        BridgeFirmwareImage.ValidateSize(bytes.Length);

        if (Info.IsSec2Required && !IsSec2Authenticated)
        {
            throw new BridgeBleException("auth_required", "Unlock Security 2 before starting Bluetooth OTA.");
        }

        while (_otaAcks.Reader.TryRead(out _))
        {
            // Drop stale ACKs from an earlier transfer.
        }

        var otaBegun = false;
        var otaFinished = false;
        try
        {
            var begin = JsonSerializer.SerializeToUtf8Bytes(
                new BridgeLanOtaBeginRequest
                {
                    BoardVariant = boardVariant.Trim(),
                    Size = bytes.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                },
                DoorkingJsonContext.Default.BridgeLanOtaBeginRequest);
            var beginReply = Deserialize(
                await SendControlJsonAsync(begin, BridgeBleProtocol.OtaBeginTimeout, ct),
                DoorkingJsonContext.Default.BridgeLanOtaBeginReply);
            otaBegun = true;

            var chunkSize = BridgeBleProtocol.GetOtaChunkSize(_mtu, beginReply.MaxChunk ?? BridgeBleProtocol.OtaMaxChunkBytes);
            var option = otaChar.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
                ? GattWriteOption.WriteWithoutResponse
                : GattWriteOption.WriteWithResponse;
            var tracker = new BleOtaWindowTracker(bytes.Length);
            var started = Environment.TickCount64;
            var offset = 0;
            while (offset < bytes.Length)
            {
                ct.ThrowIfCancellationRequested();
                EnsureOpen();
                var len = Math.Min(chunkSize, bytes.Length - offset);
                var packet = BridgeBleProtocol.EncodeBleOtaPacket((uint)offset, bytes.AsSpan(offset, len)).AsBuffer();
                var write = await otaChar.WriteValueWithResultAsync(packet, option).AsTask(ct);
                if (write.Status != GattCommunicationStatus.Success && option == GattWriteOption.WriteWithoutResponse)
                {
                    option = GattWriteOption.WriteWithResponse;
                    write = await otaChar.WriteValueWithResultAsync(packet, option).AsTask(ct);
                }

                if (write.Status != GattCommunicationStatus.Success)
                {
                    throw new BridgeBleException("gatt_write_failed", $"Bluetooth OTA write failed ({write.Status}).");
                }

                offset += len;
                var seconds = Math.Max(0.001, (Environment.TickCount64 - started) / 1000.0);
                progress?.Report(new BridgeLanOtaProgress(offset, bytes.Length, offset * 100.0 / bytes.Length, offset / seconds));

                if (tracker.ShouldAwaitAck(offset))
                {
                    BleOtaAck ack;
                    using var ackCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    ackCts.CancelAfter(BridgeBleProtocol.OtaAckTimeout);
                    try
                    {
                        // Cancel (not abandon) the read on timeout so a late ACK is not swallowed by a dangling reader.
                        ack = await _otaAcks.Reader.ReadAsync(ackCts.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new BridgeBleException("ota_timeout", "Bluetooth OTA timed out waiting for bridge acknowledgement.");
                    }

                    if (!ack.Ok)
                    {
                        throw new BridgeBleException(ack.Error ?? "ota_failed");
                    }

                    tracker.OnAckReceived(ack.Offset ?? offset);
                }
            }

            await SendControlJsonAsync("""{"op":"ota_finish"}"""u8.ToArray(), BridgeBleProtocol.CommandTimeout, ct);
            otaFinished = true;
            _secureChannel.Dispose();
        }
        catch
        {
            if (otaBegun && !otaFinished && !_closed)
            {
                try
                {
                    using var abortTimeout = new CancellationTokenSource(BridgeBleProtocol.CommandTimeout);
                    await SendControlJsonAsync("""{"op":"ota_abort"}"""u8.ToArray(), BridgeBleProtocol.CommandTimeout, abortTimeout.Token);
                }
                catch (Exception ex) when (ex is BridgeBleException or ObjectDisposedException or OperationCanceledException or System.Runtime.InteropServices.COMException)
                {
                    // Best-effort cleanup.
                }
            }

            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (!_closed && IsSec2Authenticated)
        {
            using var logoutTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await SendControlJsonAsync("""{"op":"logout"}"""u8.ToArray(), TimeSpan.FromSeconds(2), logoutTimeout.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or BridgeBleException or System.Runtime.InteropServices.COMException)
            {
                // A lost link also ends the session on the bridge.
            }
        }

        _closed = true;
        FailWaiters(new BridgeBleException("closed", "Bluetooth session closed."));
        _otaAcks.Writer.TryComplete();
        _session.MaxPduSizeChanged -= OnMaxPduSizeChanged;
        _session.SessionStatusChanged -= OnSessionStatusChanged;
        _controlChar.ValueChanged -= OnControlValueChanged;
        if (_otaChar is not null)
        {
            _otaChar.ValueChanged -= OnOtaValueChanged;
        }

        _secureChannel.Dispose();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await DisableNotifyAsync(_controlChar, timeout.Token);
            if (_otaChar is not null)
            {
                await DisableNotifyAsync(_otaChar, timeout.Token);
            }
        }
        finally
        {
            try
            {
                _session.MaintainConnection = false;
            }
            finally
            {
                _service.Dispose();
                _session.Dispose();
                _device.Dispose();
                _controlLock.Dispose();
            }
        }
    }

    // Unsubscribe remotely before releasing the last local reference to the GATT link.
    private static async Task DisableNotifyAsync(GattCharacteristic characteristic, CancellationToken ct)
    {
        try
        {
            await characteristic.WriteClientCharacteristicConfigurationDescriptorWithResultAsync(
                GattClientCharacteristicConfigurationDescriptorValue.None).AsTask(ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // The bridge may already have disconnected or restarted.
        }
    }

    private static async Task<GattCharacteristic?> GetCharacteristicAsync(GattDeviceService service, Guid uuid, CancellationToken ct)
    {
        var result = await service.GetCharacteristicsForUuidAsync(uuid, BluetoothCacheMode.Uncached).AsTask(ct);
        if (result.Status != GattCommunicationStatus.Success || result.Characteristics.Count == 0)
        {
            return null;
        }

        var characteristic = result.Characteristics[0];

        // prov_ble.c keeps unbonded links: never ask Windows to encrypt or pair.
        characteristic.ProtectionLevel = GattProtectionLevel.Plain;
        return characteristic;
    }

    private static async Task EnableNotifyAsync(GattCharacteristic characteristic, CancellationToken ct)
    {
        var result = await characteristic
            .WriteClientCharacteristicConfigurationDescriptorWithResultAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify)
            .AsTask(ct);
        if (result.Status != GattCommunicationStatus.Success)
        {
            throw new BridgeBleException("cccd_failed", "Could not enable Bluetooth notifications.");
        }
    }

    /// <summary>Sends one Control op; <paramref name="requireAuth"/> false only for <c>info</c>, which linked bridges answer in plain text.</summary>
    private async Task<byte[]> SendControlJsonAsync(byte[] json, TimeSpan timeout, CancellationToken ct, bool requireAuth = true)
    {
        await _controlLock.WaitAsync(ct);
        try
        {
            EnsureOpen();
            byte[] reply;
            if (IsSec2Authenticated)
            {
                reply = await _secureChannel.ExchangeAsync(json, (payload, token) =>
                    SendSec2FrameLockedAsync(BridgeBleProtocol.ChanSec2Cmd, payload, timeout, token), ct);
            }
            else if (requireAuth && Info.IsSec2Required)
            {
                throw new BridgeBleException("auth_required", "Local Security 2 sign-in is required.");
            }
            else
            {
                reply = Encoding.UTF8.GetBytes(await SendPlainLineLockedAsync(json, timeout, ct));
            }

            ThrowIfError(reply);
            return reply;
        }
        finally
        {
            _controlLock.Release();
        }
    }

    private async Task<string> SendPlainLineLockedAsync(byte[] json, TimeSpan timeout, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_waiterLock)
        {
            _sec2Waiter = null;
            _ndjson.Reset();
            _plainWaiter = tcs;
        }

        try
        {
            await WriteControlChunksAsync(BridgeBleProtocol.ChunkPlainWrite(json, BridgeBleProtocol.GetAttPayloadSize(_mtu)), ct);
            return await AwaitReplyAsync(tcs.Task, timeout, ct);
        }
        finally
        {
            lock (_waiterLock)
            {
                _plainWaiter = null;
            }
        }
    }

    private async Task<byte[]> SendSec2FrameLockedAsync(byte channel, byte[] payload, TimeSpan timeout, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_waiterLock)
        {
            _plainWaiter = null;
            _sec2.Reset();
            _sec2Waiter = (channel, tcs);
        }

        try
        {
            var frame = BridgeBleProtocol.EncodeSec2Frame(channel, payload);
            await WriteControlChunksAsync(BridgeBleProtocol.ChunkBytes(frame, BridgeBleProtocol.GetAttPayloadSize(_mtu)), ct);
            return await AwaitReplyAsync(tcs.Task, timeout, ct);
        }
        finally
        {
            lock (_waiterLock)
            {
                _sec2Waiter = null;
            }
        }
    }

    private async Task WriteControlChunksAsync(IReadOnlyList<byte[]> chunks, CancellationToken ct)
    {
        foreach (var chunk in chunks)
        {
            var result = await _controlChar.WriteValueWithResultAsync(chunk.AsBuffer(), GattWriteOption.WriteWithResponse).AsTask(ct);
            if (result.Status != GattCommunicationStatus.Success)
            {
                throw new BridgeBleException("gatt_write_failed", $"Bluetooth write failed ({result.Status}).");
            }
        }
    }

    private static async Task<T> AwaitReplyAsync<T>(Task<T> reply, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            return await reply.WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            var seconds = (int)Math.Ceiling(timeout.TotalSeconds);
            throw new BridgeBleException("timeout", $"The bridge did not answer within {seconds} seconds.");
        }
    }

    private void OnControlValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = args.CharacteristicValue.ToArray();
        lock (_waiterLock)
        {
            try
            {
                if (_sec2Waiter is { } waiter)
                {
                    foreach (var frame in _sec2.Push(bytes))
                    {
                        if (frame.Channel == waiter.Channel)
                        {
                            _sec2Waiter = null;
                            waiter.Tcs.TrySetResult(frame.Payload);
                            return;
                        }
                    }
                }
                else if (_plainWaiter is { } plain)
                {
                    var lines = _ndjson.Push(bytes);
                    if (lines.Count > 0)
                    {
                        _plainWaiter = null;
                        plain.TrySetResult(lines[0]);
                    }
                }
            }
            catch (BridgeBleException ex)
            {
                FailWaitersLocked(ex);
            }
        }
    }

    private void OnOtaValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        try
        {
            _otaAcks.Writer.TryWrite(BridgeBleProtocol.ParseBleOtaAck(Encoding.UTF8.GetString(args.CharacteristicValue.ToArray())));
        }
        catch (BridgeBleException)
        {
            _otaAcks.Writer.TryWrite(new BleOtaAck { Ok = false, Error = "invalid_json" });
        }
    }

    private void OnMaxPduSizeChanged(GattSession sender, object args) => _mtu = sender.MaxPduSize;

    private void OnSessionStatusChanged(GattSession sender, GattSessionStatusChangedEventArgs args)
    {
        if (args.Status == GattSessionStatus.Closed)
        {
            _closed = true;
            FailWaiters(new BridgeBleException("disconnected", "The Bluetooth bridge disconnected."));
            _otaAcks.Writer.TryWrite(new BleOtaAck { Ok = false, Error = "disconnected" });
        }
    }

    private void FailWaiters(Exception error)
    {
        lock (_waiterLock)
        {
            FailWaitersLocked(error);
        }
    }

    private void FailWaitersLocked(Exception error)
    {
        _plainWaiter?.TrySetException(error);
        _plainWaiter = null;
        _sec2Waiter?.Tcs.TrySetException(error);
        _sec2Waiter = null;
    }

    private void EnsureOpen()
    {
        if (_closed)
        {
            throw new BridgeBleException("disconnected", "Bluetooth session is closed.");
        }
    }

    /// <summary>Throws the bridge's <c>{"ok":false,"error":...}</c> as a <see cref="BridgeBleException"/>.</summary>
    private static void ThrowIfError(byte[] reply)
    {
        try
        {
            using var doc = JsonDocument.Parse(reply);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new BridgeBleException("invalid_json");
            }

            if (doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
            {
                var code = doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String
                    ? error.GetString()
                    : null;
                throw new BridgeBleException(string.IsNullOrEmpty(code) ? "internal_error" : code, BridgeLanClient.FormatErrorText(code ?? "internal_error"));
            }
        }
        catch (JsonException)
        {
            throw new BridgeBleException("invalid_json");
        }
    }

    private static T Deserialize<T>(byte[] bytes, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        try
        {
            return JsonSerializer.Deserialize(bytes, typeInfo) ?? throw new BridgeBleException("invalid_json");
        }
        catch (JsonException)
        {
            throw new BridgeBleException("invalid_json");
        }
    }
}
