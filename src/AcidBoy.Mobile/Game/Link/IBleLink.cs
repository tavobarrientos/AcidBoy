using System.Text;

namespace AcidBoy.Mobile.Game.Link;

/// <summary>A phone found hosting a Bluetooth link: <see cref="Id"/> is the platform's handle for it.</summary>
public sealed record BleHost(string Id, string Name, int Rssi);

/// <summary>
/// The link cable over Bluetooth LE, between any two phones (Android or iOS). The host is a GATT peripheral that
/// advertises <see cref="BleUuids.Service"/>; the joiner is the central that connects to it. Both ends get a
/// <see cref="Stream"/> (a <see cref="AcidBoy.Client.Link.PacketStream"/>) that carries the unchanged
/// <see cref="AcidBoy.Client.Link.NetworkLink"/> protocol:
/// <list type="bullet">
/// <item><see cref="BleUuids.Rx"/>: the joiner writes to the host (write without response).</item>
/// <item><see cref="BleUuids.Tx"/>: the host notifies the joiner.</item>
/// </list>
/// Packets are as large as the negotiated MTU allows, and one is in flight at a time per direction.
/// </summary>
public interface IBleLink
{
    /// <summary>The phone has Bluetooth LE (and, to host, can advertise).</summary>
    bool IsSupported { get; }

    /// <summary>Asks for the permissions and checks Bluetooth is on. Returns why it can't go on, or null.</summary>
    Task<string?> PrepareAsync(bool host);

    /// <summary>Advertises as <paramref name="name"/> and completes once a joiner connected and subscribed.</summary>
    Task<Stream> HostAsync(string name, CancellationToken ct);

    /// <summary>Phones hosting a link, as they are found (the same one may come again with a new signal strength).</summary>
    IAsyncEnumerable<BleHost> ScanAsync(CancellationToken ct);

    /// <summary>Connects to a phone found by <see cref="ScanAsync"/>.</summary>
    Task<Stream> ConnectAsync(BleHost host, CancellationToken ct);
}

public static class BleUuids
{
    public const string Service = "a51db0e0-0001-4c1a-9e6b-2d3c4b5a6f70";
    public const string Rx = "a51db0e0-0002-4c1a-9e6b-2d3c4b5a6f70";
    public const string Tx = "a51db0e0-0003-4c1a-9e6b-2d3c4b5a6f70";
    /// <summary>The standard Client Characteristic Configuration descriptor (turns notifications on).</summary>
    public const string Cccd = "00002902-0000-1000-8000-00805f9b34fb";

    /// <summary>Company id 0xFFFF ("none", for tests and prototypes) in manufacturer data that carries the host's name.</summary>
    public const int ManufacturerId = 0xFFFF;

    /// <summary>The ATT header in each packet; a packet holds MTU minus this.</summary>
    public const int AttHeader = 3;

    /// <summary>Until the MTU is negotiated, packets are the BLE minimum: 23 minus the header.</summary>
    public const int DefaultPacket = 20;

    /// <summary>The MTU asked for: 247 fits one data-length-extended radio packet.</summary>
    public const int RequestedMtu = 247;

    /// <summary>The advertised name: short enough for the scan response (Android: manufacturer data; iOS: the local name).</summary>
    public static string AdvertisedName(string title)
    {
        const int MaxBytes = 20;
        title = title.Trim();
        if (title.Length == 0) title = "AcidBoy";
        while (Encoding.UTF8.GetByteCount(title) > MaxBytes) title = title[..^1];
        return title;
    }
}

public static class BleLinks
{
    public static IBleLink Create() =>
#if ANDROID
        new AcidBoy.Mobile.Droid.AndroidBleLink();
#elif IOS
        new AcidBoy.Mobile.Apple.AppleBleLink();
#else
        new UnsupportedBleLink();
#endif

    private sealed class UnsupportedBleLink : IBleLink
    {
        public bool IsSupported => false;
        public Task<string?> PrepareAsync(bool host) => Task.FromResult<string?>("Bluetooth is not available on this device");
        public Task<Stream> HostAsync(string name, CancellationToken ct) => throw new PlatformNotSupportedException();
        public async IAsyncEnumerable<BleHost> ScanAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield break;
        }
        public Task<Stream> ConnectAsync(BleHost host, CancellationToken ct) => throw new PlatformNotSupportedException();
    }
}
