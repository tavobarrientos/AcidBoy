using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace AcidBoy.Client.Link;

/// <summary>A game found on the local network by <see cref="LinkDiscovery.SearchAsync"/>.</summary>
/// <param name="Address">Where the host answered from.</param>
/// <param name="Port">The TCP port it hosts the link cable on.</param>
/// <param name="Title">The host's game.</param>
/// <param name="SameRom">True if the host runs the same ROM as the searcher (by SHA-1 prefix).</param>
public sealed record DiscoveredHost(IPAddress Address, int Port, string Title, bool SameRom)
{
    /// <summary>The address to give <see cref="NetworkLink.Join"/>.</summary>
    public string Endpoint => Address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{Address}]:{Port}" : $"{Address}:{Port}";
}

/// <summary>
/// Finds link-cable hosts on the local network, so nobody has to type an IP address. Separate from
/// the link protocol, on UDP <see cref="DefaultPort"/>:
/// <list type="bullet">
/// <item>The joiner broadcasts <c>"ACIDBOY?"</c> + version (1 byte).</item>
/// <item>A host still waiting for a partner answers by unicast: <c>"ACIDBOY!"</c> + version, the TCP
/// port (u16 LE), the first 4 bytes of its ROM's SHA-1, the title length (1 byte) and the UTF-8 title.</item>
/// </list>
/// Messages with another version are ignored, so a newer format never confuses an older app.
/// </summary>
public static class LinkDiscovery
{
    public const int DefaultPort = 5739;
    public const byte Version = 1;
    private const int HashPrefix = 4;
    private static readonly byte[] Query = "ACIDBOY?"u8.ToArray();
    private static readonly byte[] Answer = "ACIDBOY!"u8.ToArray();

    /// <summary>
    /// Answers searches while the returned responder is alive. Dispose it once a partner connected.
    /// <paramref name="bindAddress"/> and <paramref name="discoveryPort"/> are for tests (loopback, port 0).
    /// </summary>
    public static LinkDiscoveryResponder Respond(int linkPort, string title, byte[]? romHash,
                                                 IPAddress? bindAddress = null, int discoveryPort = DefaultPort)
    {
        var socket = new UdpClient(AddressFamily.InterNetwork);
        socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        socket.Client.Bind(new IPEndPoint(bindAddress ?? IPAddress.Any, discoveryPort));
        return new LinkDiscoveryResponder(socket, BuildAnswer(linkPort, title, romHash));
    }

    /// <summary>
    /// Broadcasts a search and collects the answers that arrive within <paramref name="duration"/>.
    /// <paramref name="targets"/> defaults to every IPv4 broadcast address of this machine.
    /// </summary>
    public static async Task<IReadOnlyList<DiscoveredHost>> SearchAsync(TimeSpan duration, byte[]? romHash = null,
                                                                       IEnumerable<IPEndPoint>? targets = null,
                                                                       CancellationToken ct = default)
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        var query = new byte[Query.Length + 1];
        Query.CopyTo(query, 0);
        query[^1] = Version;

        var found = new List<DiscoveredHost>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(duration);
        var sendTargets = (targets ?? BroadcastTargets()).ToList();
        // Sent twice: a single UDP datagram on Wi-Fi is easily lost.
        for (int attempt = 0; attempt < 2 && !timeout.IsCancellationRequested; attempt++)
        {
            foreach (var target in sendTargets)
            {
                try
                {
                    await socket.SendAsync(query, target, timeout.Token);
                }
                catch (SocketException) { } // an interface without a route; the others may still work
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
            }
            await ReceiveAsync(socket, found, romHash, attempt == 0 ? TimeSpan.FromMilliseconds(250) : Timeout.InfiniteTimeSpan, timeout.Token);
        }
        ct.ThrowIfCancellationRequested();
        return found;
    }

    private static async Task ReceiveAsync(UdpClient socket, List<DiscoveredHost> found, byte[]? romHash, TimeSpan window, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (window != Timeout.InfiniteTimeSpan) stop.CancelAfter(window);
        while (true)
        {
            UdpReceiveResult result;
            try
            {
                result = await socket.ReceiveAsync(stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                continue; // e.g. ICMP "port unreachable" from a target with no responder
            }
            if (ParseAnswer(result.Buffer, result.RemoteEndPoint.Address, romHash) is { } host &&
                !found.Exists(h => h.Address.Equals(host.Address) && h.Port == host.Port))
                found.Add(host);
        }
    }

    internal static bool IsQuery(ReadOnlySpan<byte> data) =>
        data.Length == Query.Length + 1 && data.StartsWith(Query) && data[^1] == Version;

    internal static byte[] BuildAnswer(int linkPort, string title, byte[]? romHash)
    {
        byte[] text = Encoding.UTF8.GetBytes(title);
        if (text.Length > 255) text = text[..255];
        var answer = new byte[Answer.Length + 1 + 2 + HashPrefix + 1 + text.Length];
        int at = 0;
        Answer.CopyTo(answer, at);
        at += Answer.Length;
        answer[at++] = Version;
        BinaryPrimitives.WriteUInt16LittleEndian(answer.AsSpan(at), (ushort)linkPort);
        at += 2;
        romHash?.AsSpan(0, Math.Min(romHash.Length, HashPrefix)).CopyTo(answer.AsSpan(at));
        at += HashPrefix;
        answer[at++] = (byte)text.Length;
        text.CopyTo(answer, at);
        return answer;
    }

    internal static DiscoveredHost? ParseAnswer(ReadOnlySpan<byte> data, IPAddress from, byte[]? romHash)
    {
        int header = Answer.Length + 1 + 2 + HashPrefix + 1;
        if (data.Length < header || !data.StartsWith(Answer) || data[Answer.Length] != Version) return null;
        int at = Answer.Length + 1;
        int port = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
        at += 2;
        var hash = data.Slice(at, HashPrefix);
        at += HashPrefix;
        int length = data[at++];
        if (port == 0 || data.Length < at + length) return null;
        string title = Encoding.UTF8.GetString(data.Slice(at, length));
        bool sameRom = romHash is { Length: >= HashPrefix } && hash.ContainsAnyExcept((byte)0) && hash.SequenceEqual(romHash.AsSpan(0, HashPrefix));
        if (from.IsIPv4MappedToIPv6) from = from.MapToIPv4();
        return new DiscoveredHost(from, port, title, sameRom);
    }

    /// <summary>The directed broadcast address of every IPv4 interface that is up, plus 255.255.255.255.</summary>
    public static IReadOnlyList<IPEndPoint> BroadcastTargets(int port = DefaultPort)
    {
        var targets = new List<IPEndPoint> { new(IPAddress.Broadcast, port) };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null) continue;
                    byte[] address = unicast.Address.GetAddressBytes();
                    byte[] mask = unicast.IPv4Mask.GetAddressBytes();
                    if (mask.Length != 4 || mask.All(b => b == 0)) continue;
                    for (int i = 0; i < 4; i++) address[i] |= (byte)~mask[i];
                    var target = new IPEndPoint(new IPAddress(address), port);
                    if (!targets.Contains(target)) targets.Add(target);
                }
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or NotImplementedException) { }
        return targets;
    }
}

/// <summary>Answers <see cref="LinkDiscovery"/> searches until disposed.</summary>
public sealed class LinkDiscoveryResponder : IDisposable
{
    private readonly UdpClient _socket;
    private readonly byte[] _answer;
    private readonly CancellationTokenSource _cancel = new();

    internal LinkDiscoveryResponder(UdpClient socket, byte[] answer)
    {
        _socket = socket;
        _answer = answer;
        LocalPort = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
        _ = Task.Run(LoopAsync);
    }

    /// <summary>The UDP port it listens on (resolves port 0 in tests).</summary>
    public int LocalPort { get; }

    private async Task LoopAsync()
    {
        while (!_cancel.IsCancellationRequested)
        {
            try
            {
                var request = await _socket.ReceiveAsync(_cancel.Token);
                if (LinkDiscovery.IsQuery(request.Buffer))
                    await _socket.SendAsync(_answer, request.RemoteEndPoint, _cancel.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // A searcher that went away (ICMP port unreachable): keep answering the others.
            }
        }
    }

    public void Dispose()
    {
        _cancel.Cancel();
        _socket.Dispose();
    }
}
