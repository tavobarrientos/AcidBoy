using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using AcidBoy.Client.Link;
using AcidBoy.Mobile.Game.Link;
using Android;
using Android.Bluetooth;
using Android.Bluetooth.LE;
using Android.Content;
using Android.OS;
using Java.Util;
using Application = Android.App.Application;

namespace AcidBoy.Mobile.Droid;

/// <summary>
/// The Bluetooth LE link on Android: a GATT server plus advertiser to host, a scanner plus GATT client to join.
/// Callbacks arrive on binder threads; <see cref="PacketStream"/> takes care of ordering and buffering.
/// </summary>
#pragma warning disable CA1422, CS0618 // the pre-API-33 GATT calls are the ones that also work on API 26-32
public sealed class AndroidBleLink : IBleLink
{
    private static readonly UUID ServiceUuid = UUID.FromString(BleUuids.Service)!;
    private static readonly UUID RxUuid = UUID.FromString(BleUuids.Rx)!;
    private static readonly UUID TxUuid = UUID.FromString(BleUuids.Tx)!;
    private static readonly UUID CccdUuid = UUID.FromString(BleUuids.Cccd)!;

    private static Context AppContext => Application.Context;
    private static BluetoothAdapter? Adapter => (AppContext.GetSystemService(Context.BluetoothService) as BluetoothManager)?.Adapter;

    // Devices found by the last scan, by address, so ConnectAsync can find them again.
    private readonly Dictionary<string, BluetoothDevice> _found = [];

    public bool IsSupported => AppContext.PackageManager?.HasSystemFeature(Android.Content.PM.PackageManager.FeatureBluetoothLe) == true;

    public async Task<string?> PrepareAsync(bool host)
    {
        if (!IsSupported || Adapter is null) return "This phone has no Bluetooth LE";
        var status = await MainThread.InvokeOnMainThreadAsync(() =>
            host ? Permissions.RequestAsync<HostPermission>() : Permissions.RequestAsync<JoinPermission>());
        if (status != PermissionStatus.Granted) return "AcidBoy needs the Nearby devices permission for Bluetooth play";
        if (!Adapter.IsEnabled) return "Turn on Bluetooth, then try again";
        if (host && (!Adapter.IsMultipleAdvertisementSupported || Adapter.BluetoothLeAdvertiser is null))
            return "This phone can't host over Bluetooth; join from it instead";
        return null;
    }

    // ------------------------------------------------------------------ host (GATT server)

    public async Task<Stream> HostAsync(string name, CancellationToken ct)
    {
        var manager = AppContext.GetSystemService(Context.BluetoothService) as BluetoothManager
                      ?? throw new IOException("Bluetooth is not available");
        var adapter = manager.Adapter ?? throw new IOException("Bluetooth is not available");
        var advertiser = adapter.BluetoothLeAdvertiser ?? throw new IOException("This phone can't host over Bluetooth");

        var server = new HostServer();
        var gatt = manager.OpenGattServer(AppContext, server) ?? throw new IOException("Could not start the Bluetooth server");
        server.Gatt = gatt;
        var advertising = new AdvertiseResult();
        try
        {
            var service = new BluetoothGattService(ServiceUuid, GattServiceType.Primary);
            var rx = new BluetoothGattCharacteristic(RxUuid, GattProperty.WriteNoResponse, GattPermission.Write);
            var tx = new BluetoothGattCharacteristic(TxUuid, GattProperty.Notify, GattPermission.Read);
            tx.AddDescriptor(new BluetoothGattDescriptor(CccdUuid, GattDescriptorPermission.Read | GattDescriptorPermission.Write));
            service.AddCharacteristic(rx);
            service.AddCharacteristic(tx);
            server.Tx = tx;
            if (!gatt.AddService(service)) throw new IOException("Could not start the Bluetooth server");
            await server.ServiceAdded.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

            var settings = new AdvertiseSettings.Builder()
                .SetAdvertiseMode(AdvertiseMode.LowLatency)!.SetConnectable(true)!.SetTimeout(0)!
                .SetTxPowerLevel(AdvertiseTx.PowerHigh)!.Build();
            var data = new AdvertiseData.Builder().AddServiceUuid(new ParcelUuid(ServiceUuid))!.SetIncludeDeviceName(false)!.Build();
            // The game's name goes in the scan response; the phone's own Bluetooth name is left alone.
            var response = new AdvertiseData.Builder().AddManufacturerData(BleUuids.ManufacturerId, Encoding.UTF8.GetBytes(name))!.Build();
            advertiser.StartAdvertising(settings, data, response, advertising);
            await advertising.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

            // Waits for a joiner to connect and turn on notifications.
            using (ct.Register(() => server.Subscribed.TrySetCanceled(ct)))
                await server.Subscribed.Task;
            advertiser.StopAdvertising(advertising); // one partner per cable
            return server.Stream!;
        }
        catch
        {
            try
            {
                advertiser.StopAdvertising(advertising);
            }
            catch (Java.Lang.Exception) { }
            server.Close();
            throw;
        }
    }

    private sealed class AdvertiseResult : AdvertiseCallback
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void OnStartSuccess(AdvertiseSettings? settingsInEffect) => Started.TrySetResult();
        public override void OnStartFailure(AdvertiseFailure errorCode) =>
            Started.TrySetException(new IOException($"Could not advertise over Bluetooth ({errorCode})"));
    }

    private sealed class HostServer : BluetoothGattServerCallback
    {
        public readonly TaskCompletionSource ServiceAdded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Subscribed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim _sent = new(0);
        public BluetoothGattServer? Gatt;
        public BluetoothGattCharacteristic? Tx;
        public PacketStream? Stream;
        private BluetoothDevice? _partner;
        private int _closed;

        public override void OnServiceAdded(GattStatus status, BluetoothGattService? service)
        {
            if (status == GattStatus.Success) ServiceAdded.TrySetResult();
            else ServiceAdded.TrySetException(new IOException($"Could not start the Bluetooth server ({status})"));
        }

        public override void OnConnectionStateChange(BluetoothDevice? device, ProfileState status, ProfileState newState)
        {
            if (device is null) return;
            if (newState == ProfileState.Connected)
            {
                if (_partner is null)
                {
                    _partner = device;
                    Stream = new PacketStream(SendAsync, BleUuids.DefaultPacket, Close);
                }
                else if (device.Address != _partner.Address)
                {
                    Gatt?.CancelConnection(device); // a third phone: the cable is taken
                }
            }
            else if (newState == ProfileState.Disconnected && device.Address == _partner?.Address)
            {
                Stream?.Complete(new IOException("The Bluetooth connection was lost"));
                Subscribed.TrySetException(new IOException("The other phone disconnected"));
            }
        }

        public override void OnMtuChanged(BluetoothDevice? device, int mtu)
        {
            if (Stream is not null && device?.Address == _partner?.Address) Stream.MaxPacket = Math.Max(1, mtu - BleUuids.AttHeader);
        }

        public override void OnCharacteristicWriteRequest(BluetoothDevice? device, int requestId, BluetoothGattCharacteristic? characteristic,
                                                          bool preparedWrite, bool responseNeeded, int offset, byte[]? value)
        {
            if (device?.Address == _partner?.Address && characteristic?.Uuid?.Equals(RxUuid) == true && value is not null)
                Stream?.Receive(value);
            if (responseNeeded && device is not null) Gatt?.SendResponse(device, requestId, GattStatus.Success, 0, []);
        }

        public override void OnDescriptorWriteRequest(BluetoothDevice? device, int requestId, BluetoothGattDescriptor? descriptor,
                                                      bool preparedWrite, bool responseNeeded, int offset, byte[]? value)
        {
            if (responseNeeded && device is not null) Gatt?.SendResponse(device, requestId, GattStatus.Success, 0, []);
            if (device?.Address == _partner?.Address && descriptor?.Uuid?.Equals(CccdUuid) == true && value is { Length: > 0 } && value[0] != 0)
                Subscribed.TrySetResult();
        }

        public override void OnNotificationSent(BluetoothDevice? device, GattStatus status) => _sent.Release();

        private async ValueTask SendAsync(ReadOnlyMemory<byte> packet, CancellationToken ct)
        {
            if (Gatt is not { } gatt || Tx is not { } tx || _partner is not { } partner) throw new IOException("Not connected");
            for (int attempt = 0; ; attempt++)
            {
                tx.SetValue(packet.ToArray());
                if (gatt.NotifyCharacteristicChanged(partner, tx, false)) break;
                if (attempt >= 50) throw new IOException("Bluetooth stopped sending");
                await Task.Delay(5, ct); // the stack is busy: try again shortly
            }
            // One notification in flight: the next goes once this one left the radio.
            if (!await _sent.WaitAsync(TimeSpan.FromSeconds(2), ct)) throw new IOException("Bluetooth stopped sending");
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            Stream?.Complete();
            try
            {
                if (_partner is not null) Gatt?.CancelConnection(_partner);
                Gatt?.Close();
            }
            catch (Java.Lang.Exception) { }
        }
    }

    // ------------------------------------------------------------------ join (scanner and GATT client)

    public async IAsyncEnumerable<BleHost> ScanAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var scanner = Adapter?.BluetoothLeScanner ?? throw new IOException("Bluetooth is off");
        var channel = Channel.CreateUnbounded<BleHost>();
        var callback = new Scan(this, channel.Writer);
        var filters = new List<ScanFilter> { new ScanFilter.Builder().SetServiceUuid(new ParcelUuid(ServiceUuid))!.Build()! };
        var settings = new ScanSettings.Builder().SetScanMode(Android.Bluetooth.LE.ScanMode.LowLatency)!.Build();
        scanner.StartScan(filters, settings, callback);
        try
        {
            await foreach (var host in channel.Reader.ReadAllAsync(ct))
                yield return host;
        }
        finally
        {
            try
            {
                scanner.StopScan(callback);
            }
            catch (Java.Lang.Exception) { } // Bluetooth was turned off meanwhile
        }
    }

    private sealed class Scan(AndroidBleLink owner, ChannelWriter<BleHost> found) : ScanCallback
    {
        public override void OnScanResult(ScanCallbackType callbackType, ScanResult? result)
        {
            if (result?.Device is not { Address: { } address } device) return;
            byte[]? data = result.ScanRecord?.GetManufacturerSpecificData(BleUuids.ManufacturerId);
            string name = data is { Length: > 0 } ? Encoding.UTF8.GetString(data)
                : result.ScanRecord?.DeviceName is { Length: > 0 } advertised ? advertised // an iPhone hosting: its local name
                : "AcidBoy";
            lock (owner._found) owner._found[address] = device;
            found.TryWrite(new BleHost(address, name, result.Rssi));
        }

        public override void OnScanFailed(ScanFailure errorCode) =>
            found.TryComplete(new IOException($"Bluetooth search failed ({errorCode})"));
    }

    public async Task<Stream> ConnectAsync(BleHost host, CancellationToken ct)
    {
        BluetoothDevice? device;
        lock (_found) _found.TryGetValue(host.Id, out device);
        device ??= Adapter?.GetRemoteDevice(host.Id) ?? throw new IOException("Bluetooth is off");

        var client = new JoinClient();
        var gatt = device.ConnectGatt(AppContext, false, client, BluetoothTransports.Le) ?? throw new IOException("Could not connect over Bluetooth");
        client.Gatt = gatt;
        try
        {
            using (ct.Register(() => client.Ready.TrySetCanceled(ct)))
                await client.Ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
            return client.Stream!;
        }
        catch (TimeoutException)
        {
            client.Close();
            throw new IOException("The other phone did not answer over Bluetooth");
        }
        catch
        {
            client.Close();
            throw;
        }
    }

    private sealed class JoinClient : BluetoothGattCallback
    {
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim _sent = new(0);
        public BluetoothGatt? Gatt;
        public PacketStream? Stream;
        private BluetoothGattCharacteristic? _rx;
        private int _packet = BleUuids.DefaultPacket;
        private int _closed;

        public override void OnConnectionStateChange(BluetoothGatt? gatt, GattStatus status, ProfileState newState)
        {
            if (gatt is null) return;
            if (newState == ProfileState.Connected && status == GattStatus.Success)
            {
                gatt.RequestConnectionPriority(GattConnectionPriority.High); // the shortest connection interval
                if (!gatt.RequestMtu(BleUuids.RequestedMtu)) gatt.DiscoverServices();
            }
            else if (newState == ProfileState.Disconnected || status != GattStatus.Success)
            {
                Stream?.Complete(new IOException("The Bluetooth connection was lost"));
                Ready.TrySetException(new IOException($"Could not connect over Bluetooth ({status})"));
                Close();
            }
        }

        public override void OnMtuChanged(BluetoothGatt? gatt, int mtu, GattStatus status)
        {
            if (status == GattStatus.Success) _packet = Math.Max(1, mtu - BleUuids.AttHeader);
            gatt?.DiscoverServices();
        }

        public override void OnServicesDiscovered(BluetoothGatt? gatt, GattStatus status)
        {
            var service = gatt?.GetService(ServiceUuid);
            var tx = service?.GetCharacteristic(TxUuid);
            _rx = service?.GetCharacteristic(RxUuid);
            var cccd = tx?.GetDescriptor(CccdUuid);
            if (gatt is null || tx is null || _rx is null || cccd is null)
            {
                Ready.TrySetException(new IOException("That phone is not hosting an AcidBoy link"));
                return;
            }
            _rx.WriteType = GattWriteType.NoResponse;
            gatt.SetCharacteristicNotification(tx, true);
            cccd.SetValue(BluetoothGattDescriptor.EnableNotificationValue!.ToArray());
            if (!gatt.WriteDescriptor(cccd)) Ready.TrySetException(new IOException("Could not subscribe over Bluetooth"));
        }

        public override void OnDescriptorWrite(BluetoothGatt? gatt, BluetoothGattDescriptor? descriptor, GattStatus status)
        {
            if (status != GattStatus.Success)
            {
                Ready.TrySetException(new IOException($"Could not subscribe over Bluetooth ({status})"));
                return;
            }
            Stream = new PacketStream(SendAsync, _packet, Close);
            Ready.TrySetResult();
        }

        // The old overload: on API 33+ the new one calls it, so overriding only this one delivers each packet once.
        public override void OnCharacteristicChanged(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic)
        {
            if (characteristic?.Uuid?.Equals(TxUuid) == true && characteristic.GetValue() is { } value) Stream?.Receive(value);
        }

        public override void OnCharacteristicWrite(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic, GattStatus status) =>
            _sent.Release();

        private async ValueTask SendAsync(ReadOnlyMemory<byte> packet, CancellationToken ct)
        {
            if (Gatt is not { } gatt || _rx is not { } rx) throw new IOException("Not connected");
            for (int attempt = 0; ; attempt++)
            {
                rx.SetValue(packet.ToArray());
                if (gatt.WriteCharacteristic(rx)) break;
                if (attempt >= 50) throw new IOException("Bluetooth stopped sending");
                await Task.Delay(5, ct); // the previous write is still queued
            }
            if (!await _sent.WaitAsync(TimeSpan.FromSeconds(2), ct)) throw new IOException("Bluetooth stopped sending");
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            Stream?.Complete();
            try
            {
                Gatt?.Disconnect();
                Gatt?.Close();
            }
            catch (Java.Lang.Exception) { }
        }
    }

    // ------------------------------------------------------------------ permissions

    /// <summary>Android 12+: "Nearby devices" (advertise and connect). Older: none at runtime.</summary>
    private sealed class HostPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            OperatingSystem.IsAndroidVersionAtLeast(31)
                ? [(Manifest.Permission.BluetoothAdvertise, true), (Manifest.Permission.BluetoothConnect, true)]
                : [(Manifest.Permission.Bluetooth, false), (Manifest.Permission.BluetoothAdmin, false)];
    }

    /// <summary>Android 12+: "Nearby devices" (scan and connect). Older: location, which Android requires to scan.</summary>
    private sealed class JoinPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            OperatingSystem.IsAndroidVersionAtLeast(31)
                ? [(Manifest.Permission.BluetoothScan, true), (Manifest.Permission.BluetoothConnect, true)]
                : [(Manifest.Permission.Bluetooth, false), (Manifest.Permission.BluetoothAdmin, false), (Manifest.Permission.AccessFineLocation, true)];
    }
}
#pragma warning restore CA1422, CS0618
