using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using AcidBoy.Client.Link;
using AcidBoy.Mobile.Game.Link;
using CoreBluetooth;
using CoreFoundation;
using Foundation;

namespace AcidBoy.Mobile.Apple;

/// <summary>
/// The Bluetooth LE link on iOS: a CBPeripheralManager to host, a CBCentralManager to join. Delegate callbacks run on
/// a private serial queue; <see cref="PacketStream"/> takes care of buffering. iOS only advertises a local name and
/// service UUIDs, so the game's name travels as the local name (Android reads it from the scan record).
/// </summary>
public sealed class AppleBleLink : IBleLink
{
    private static readonly CBUUID ServiceUuid = CBUUID.FromString(BleUuids.Service);
    private static readonly CBUUID RxUuid = CBUUID.FromString(BleUuids.Rx);
    private static readonly CBUUID TxUuid = CBUUID.FromString(BleUuids.Tx);

    private readonly DispatchQueue _queue = new("io.barrientos.acidboy.ble");
    private Central? _central; // kept between scanning and connecting: peripherals belong to the manager that found them

    public bool IsSupported => true; // every iPhone that runs iOS 15 has Bluetooth LE

    public async Task<string?> PrepareAsync(bool host)
    {
        // Creating a manager shows the permission prompt the first time; its state then says whether it may be used.
        var probe = new StateProbe();
        using var manager = new CBCentralManager(probe, _queue);
        var state = await probe.Known.Task.WaitAsync(TimeSpan.FromSeconds(30));
        return state switch
        {
            CBManagerState.PoweredOn => null,
            CBManagerState.Unauthorized => "Allow Bluetooth for AcidBoy in Settings, then try again",
            CBManagerState.PoweredOff => "Turn on Bluetooth, then try again",
            CBManagerState.Unsupported => "This device has no Bluetooth LE",
            _ => "Bluetooth is not ready; try again",
        };
    }

    private sealed class StateProbe : CBCentralManagerDelegate
    {
        public readonly TaskCompletionSource<CBManagerState> Known = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void UpdatedState(CBCentralManager central)
        {
            if (central.State is not (CBManagerState.Unknown or CBManagerState.Resetting)) Known.TrySetResult(central.State);
        }
    }

    // ------------------------------------------------------------------ host (peripheral)

    public async Task<Stream> HostAsync(string name, CancellationToken ct)
    {
        var host = new Peripheral(name);
        var manager = new CBPeripheralManager(host, _queue);
        host.Manager = manager;
        try
        {
            using (ct.Register(() => host.Subscribed.TrySetCanceled(ct)))
                await host.Subscribed.Task;
            return host.Stream!;
        }
        catch
        {
            host.Close();
            throw;
        }
    }

    private sealed class Peripheral(string name) : CBPeripheralManagerDelegate
    {
        public readonly TaskCompletionSource Subscribed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim _ready = new(0);
        public CBPeripheralManager? Manager;
        public PacketStream? Stream;
        private CBMutableCharacteristic? _tx;
        private CBCentral? _partner;
        private int _closed;

        public override void StateUpdated(CBPeripheralManager peripheral)
        {
            if (peripheral.State != CBManagerState.PoweredOn)
            {
                if (peripheral.State is not (CBManagerState.Unknown or CBManagerState.Resetting))
                {
                    Subscribed.TrySetException(new IOException("Bluetooth is off or not allowed"));
                    Stream?.Complete(new IOException("Bluetooth was turned off"));
                }
                return;
            }
            if (_tx is not null) return;
            var rx = new CBMutableCharacteristic(RxUuid, CBCharacteristicProperties.WriteWithoutResponse, null, CBAttributePermissions.Writeable);
            _tx = new CBMutableCharacteristic(TxUuid, CBCharacteristicProperties.Notify, null, CBAttributePermissions.Readable);
            var service = new CBMutableService(ServiceUuid, true) { Characteristics = [rx, _tx] };
            peripheral.AddService(service);
        }

        public override void ServiceAdded(CBPeripheralManager peripheral, CBService service, NSError? error)
        {
            if (error is not null)
            {
                Subscribed.TrySetException(new IOException($"Could not start the Bluetooth server: {error.LocalizedDescription}"));
                return;
            }
            peripheral.StartAdvertising(new StartAdvertisingOptions { LocalName = name, ServiceUUIDs = [ServiceUuid] });
        }

        public override void AdvertisingStarted(CBPeripheralManager peripheral, NSError? error)
        {
            if (error is not null) Subscribed.TrySetException(new IOException($"Could not advertise over Bluetooth: {error.LocalizedDescription}"));
        }

        public override void CharacteristicSubscribed(CBPeripheralManager peripheral, CBCentral central, CBCharacteristic characteristic)
        {
            if (_partner is not null || !characteristic.UUID.Equals(TxUuid)) return;
            _partner = central;
            peripheral.StopAdvertising(); // one partner per cable
            Stream = new PacketStream(SendAsync, Math.Max(1, (int)central.MaximumUpdateValueLength), Close);
            Subscribed.TrySetResult();
        }

        public override void CharacteristicUnsubscribed(CBPeripheralManager peripheral, CBCentral central, CBCharacteristic characteristic)
        {
            if (_partner is not null && central.Identifier.Equals(_partner.Identifier))
                Stream?.Complete(new IOException("The Bluetooth connection was lost"));
        }

        public override void WriteRequestsReceived(CBPeripheralManager peripheral, CBATTRequest[] requests)
        {
            // Writes without response: nothing to answer, in order of arrival.
            foreach (var request in requests)
                if (request.Characteristic.UUID.Equals(RxUuid) && request.Value is { } value)
                    Stream?.Receive(value.ToArray());
        }

        public override void ReadyToUpdateSubscribers(CBPeripheralManager peripheral) => _ready.Release();

        private async ValueTask SendAsync(ReadOnlyMemory<byte> packet, CancellationToken ct)
        {
            if (Manager is not { } manager || _tx is not { } tx || _partner is not { } partner) throw new IOException("Not connected");
            using var data = NSData.FromArray(packet.ToArray());
            // False: the transmit queue is full; iOS says when there is room again.
            while (!manager.UpdateValue(data, tx, [partner]))
                if (!await _ready.WaitAsync(TimeSpan.FromSeconds(2), ct)) throw new IOException("Bluetooth stopped sending");
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            Stream?.Complete();
            if (Manager is { } manager)
            {
                manager.StopAdvertising();
                manager.RemoveAllServices();
                manager.Delegate = null!;
            }
        }
    }

    // ------------------------------------------------------------------ join (central)

    public async IAsyncEnumerable<BleHost> ScanAsync([EnumeratorCancellation] CancellationToken ct)
    {
        _central?.Close();
        var central = _central = new Central();
        central.Manager = new CBCentralManager(central, _queue);
        try
        {
            await foreach (var host in central.Found.Reader.ReadAllAsync(ct))
                yield return host;
        }
        finally
        {
            central.StopScan();
        }
    }

    public async Task<Stream> ConnectAsync(BleHost host, CancellationToken ct)
    {
        var central = _central ?? throw new IOException("Search for the other phone first");
        try
        {
            using (ct.Register(() => central.Ready.TrySetCanceled(ct)))
            {
                central.Connect(host.Id);
                await central.Ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
            }
            _central = null; // the stream owns it now
            return central.Stream!;
        }
        catch (TimeoutException)
        {
            central.Close();
            throw new IOException("The other phone did not answer over Bluetooth");
        }
        catch
        {
            central.Close();
            throw;
        }
    }

    private sealed class Central : CBCentralManagerDelegate
    {
        public readonly Channel<BleHost> Found = Channel.CreateUnbounded<BleHost>();
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CBCentralManager? Manager;
        public PacketStream? Stream;
        private readonly Dictionary<string, CBPeripheral> _peripherals = [];
        private readonly PeripheralEvents _events;
        private CBPeripheral? _partner;
        private int _closed;

        public Central() => _events = new PeripheralEvents(this);

        public override void UpdatedState(CBCentralManager central)
        {
            if (central.State == CBManagerState.PoweredOn)
                central.ScanForPeripherals([ServiceUuid], new PeripheralScanningOptions { AllowDuplicatesKey = false });
            else if (central.State is not (CBManagerState.Unknown or CBManagerState.Resetting))
            {
                Found.Writer.TryComplete(new IOException("Bluetooth is off or not allowed"));
                Stream?.Complete(new IOException("Bluetooth was turned off"));
            }
        }

        public override void DiscoveredPeripheral(CBCentralManager central, CBPeripheral peripheral, NSDictionary advertisementData, NSNumber RSSI)
        {
            string id = peripheral.Identifier.AsString();
            lock (_peripherals) _peripherals[id] = peripheral;
            Found.Writer.TryWrite(new BleHost(id, NameOf(advertisementData), RSSI.Int32Value));
        }

        /// <summary>An iPhone host sends its local name; an Android host puts the name in manufacturer data.</summary>
        private static string NameOf(NSDictionary advertisement)
        {
            if (advertisement[CBAdvertisement.DataManufacturerDataKey] is NSData { Length: > 2 } data)
            {
                byte[] bytes = data.ToArray();
                if ((bytes[0] | bytes[1] << 8) == BleUuids.ManufacturerId) return Encoding.UTF8.GetString(bytes, 2, bytes.Length - 2);
            }
            if (advertisement[CBAdvertisement.DataLocalNameKey] is NSString { Length: > 0 } local) return local.ToString();
            return "AcidBoy";
        }

        public void StopScan()
        {
            if (Manager is { IsScanning: true } manager) manager.StopScan();
        }

        public void Connect(string id)
        {
            CBPeripheral? peripheral;
            lock (_peripherals) _peripherals.TryGetValue(id, out peripheral);
            if (peripheral is null || Manager is not { } manager) throw new IOException("That phone is no longer nearby");
            StopScan();
            _partner = peripheral;
            peripheral.Delegate = _events;
            manager.ConnectPeripheral(peripheral);
        }

        public override void ConnectedPeripheral(CBCentralManager central, CBPeripheral peripheral) =>
            peripheral.DiscoverServices([ServiceUuid]);

        public override void FailedToConnectPeripheral(CBCentralManager central, CBPeripheral peripheral, NSError? error) =>
            Ready.TrySetException(new IOException($"Could not connect over Bluetooth{(error is null ? "" : ": " + error.LocalizedDescription)}"));

        public override void DisconnectedPeripheral(CBCentralManager central, CBPeripheral peripheral, NSError? error)
        {
            Ready.TrySetException(new IOException("The other phone disconnected"));
            Stream?.Complete(new IOException("The Bluetooth connection was lost"));
        }

        private sealed class PeripheralEvents(Central owner) : CBPeripheralDelegate
        {
            private readonly SemaphoreSlim _ready = new(0);
            private CBCharacteristic? _rx;

            public override void DiscoveredService(CBPeripheral peripheral, NSError? error)
            {
                var service = peripheral.Services?.FirstOrDefault(s => s.UUID.Equals(ServiceUuid));
                if (service is null)
                {
                    owner.Ready.TrySetException(new IOException("That phone is not hosting an AcidBoy link"));
                    return;
                }
                peripheral.DiscoverCharacteristics([RxUuid, TxUuid], service);
            }

            public override void DiscoveredCharacteristics(CBPeripheral peripheral, CBService service, NSError? error)
            {
                _rx = service.Characteristics?.FirstOrDefault(c => c.UUID.Equals(RxUuid));
                var tx = service.Characteristics?.FirstOrDefault(c => c.UUID.Equals(TxUuid));
                if (_rx is null || tx is null)
                {
                    owner.Ready.TrySetException(new IOException("That phone is not hosting an AcidBoy link"));
                    return;
                }
                peripheral.SetNotifyValue(true, tx);
            }

            public override void UpdatedNotificationState(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
            {
                if (error is not null || !characteristic.IsNotifying)
                {
                    owner.Ready.TrySetException(new IOException("Could not subscribe over Bluetooth"));
                    return;
                }
                int packet = (int)peripheral.GetMaximumWriteValueLength(CBCharacteristicWriteType.WithoutResponse);
                owner.Stream = new PacketStream(SendAsync, Math.Max(1, packet), owner.Close);
                owner.Ready.TrySetResult();
            }

            public override void UpdatedCharacterteristicValue(CBPeripheral peripheral, CBCharacteristic characteristic, NSError? error)
            {
                if (error is null && characteristic.UUID.Equals(TxUuid) && characteristic.Value is { } value)
                    owner.Stream?.Receive(value.ToArray());
            }

            public override void IsReadyToSendWriteWithoutResponse(CBPeripheral peripheral) => _ready.Release();

            private async ValueTask SendAsync(ReadOnlyMemory<byte> packet, CancellationToken ct)
            {
                if (owner._partner is not { } peripheral || _rx is not { } rx) throw new IOException("Not connected");
                while (!peripheral.CanSendWriteWithoutResponse)
                    if (!await _ready.WaitAsync(TimeSpan.FromSeconds(2), ct)) throw new IOException("Bluetooth stopped sending");
                using var data = NSData.FromArray(packet.ToArray());
                peripheral.WriteValue(data, rx, CBCharacteristicWriteType.WithoutResponse);
            }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            Stream?.Complete();
            Found.Writer.TryComplete();
            if (Manager is { } manager)
            {
                StopScan();
                if (_partner is not null) manager.CancelPeripheralConnection(_partner);
                manager.Delegate = null!;
            }
        }
    }
}
