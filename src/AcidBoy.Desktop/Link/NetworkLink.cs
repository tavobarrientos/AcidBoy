using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using AcidBoy.Core;
using AcidBoy.Core.Link;

namespace AcidBoy.Desktop.Link;

internal enum LinkState { Connecting, Connected, Closed }

/// <summary>
/// Link cable over TCP between two AcidBoy instances (same PC, LAN, or internet with a forwarded port).
/// <para>
/// <b>Lockstep:</b> each side counts the dots it has emulated since the cable was plugged in
/// (<see cref="LocalTime"/>) and reports it to the partner after every slice. A side may only run
/// while it is less than <see cref="MaxLead"/> ahead of the partner, so the two consoles never
/// drift apart by more than that.
/// </para>
/// <para>
/// <b>Transfers:</b> the master's byte is sent when its transfer starts. The partner applies it
/// (<see cref="Serial.ReceiveFromMaster"/>) as soon as it arrives and answers with its own byte;
/// if that reply is not back when the master's 8 bits are done, the master pauses
/// (<see cref="Serial.WaitingForLink"/>) until it is.
/// </para>
/// All methods except the background connect/read work are called from the main thread.
/// </summary>
internal sealed class NetworkLink : ISerialLink, IDisposable
{
    public const int DefaultPort = 5738;
    public const int ProtocolVersion = 1;

    /// <summary>Emulated time between sync messages.</summary>
    public const int SliceDots = 70224 / 8;

    private enum Message : byte { Hello = 1, Time = 2, Transfer = 3, Reply = 4, Bye = 5 }

    private readonly ConcurrentQueue<(Message Type, long Value, string? Text)> _inbox = new();
    private readonly SemaphoreSlim _arrived = new(0);
    private readonly CancellationTokenSource _cancel = new();
    private readonly string _title;
    private TcpListener? _listener;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private Serial? _serial;
    private volatile LinkState _state = LinkState.Connecting;
    private volatile string? _error;
    private bool _closedHandled;

    private NetworkLink(string title, string description, int port)
    {
        _title = title;
        Description = description;
        Port = port;
    }

    /// <summary>True for the side that waits for the other player.</summary>
    public bool IsHost => _listener is not null;

    /// <summary>The port hosted on or connected to.</summary>
    public int Port { get; private set; }

    public LinkState State => _state;

    /// <summary>Why the link closed (null if it was closed normally).</summary>
    public string? Error => _error;

    /// <summary>"Hosting on port 5738" / "Joining 192.168.1.5:5738".</summary>
    public string Description { get; private set; }

    /// <summary>The partner's game title, once the handshake completed.</summary>
    public string? PeerTitle { get; private set; }

    /// <summary>How far ahead of the partner this side may run, in dots.</summary>
    public long MaxLead { get; set; } = 70224 / 2;

    /// <summary>Dots emulated by this side since the connection was made.</summary>
    public long LocalTime { get; private set; }

    /// <summary>The partner's last reported <see cref="LocalTime"/>.</summary>
    public long PeerTime { get; private set; }

    /// <summary>True if the last <see cref="Run"/> could not finish because it waited for the partner.</summary>
    public bool Stalled { get; private set; }

    /// <summary>Raised once, on the main thread (from <see cref="Poll"/>), when the connection ends.</summary>
    public event Action<NetworkLink>? Closed;

    /// <summary>Waits for a player to connect on <paramref name="port"/> (all interfaces, IPv4 and IPv6).</summary>
    public static NetworkLink Host(int port, string title, IPAddress? bindAddress = null)
    {
        var link = new NetworkLink(title, $"Hosting on port {port}", port);
        TcpListener listener;
        if (bindAddress is not null)
        {
            listener = new TcpListener(bindAddress, port);
            listener.Start();
        }
        else try
        {
            listener = new TcpListener(IPAddress.IPv6Any, port);
            listener.Server.DualMode = true;
            listener.Start();
        }
        catch (SocketException)
        {
            listener = new TcpListener(IPAddress.Any, port); // no IPv6 on this machine
            listener.Start();
        }
        link._listener = listener;
        link.Port = ((IPEndPoint)listener.LocalEndpoint).Port; // resolves port 0 (tests)
        link.Description = $"Hosting on port {link.Port}";
        link.Start(async ct =>
        {
            var client = await listener.AcceptTcpClientAsync(ct);
            listener.Stop();
            return client;
        });
        return link;
    }

    /// <summary>Connects to a host given as "name", "name:port", "1.2.3.4:port" or "[::1]:port".</summary>
    public static NetworkLink Join(string address, string title)
    {
        var (host, port) = ParseAddress(address);
        var link = new NetworkLink(title, $"Joining {host}:{port}", port);
        link.Start(async ct =>
        {
            var client = new TcpClient(); // picks IPv4 or IPv6 from the resolved address
            try
            {
                await client.ConnectAsync(host, port, ct);
            }
            catch
            {
                client.Dispose();
                throw;
            }
            return client;
        });
        return link;
    }

    public static (string Host, int Port) ParseAddress(string address)
    {
        address = address.Trim();
        if (address.Length == 0) throw new FormatException("Enter an address");
        if (address.StartsWith('['))
        {
            int close = address.IndexOf(']');
            if (close < 0) throw new FormatException("Missing ']' in IPv6 address");
            string host = address[1..close];
            string rest = address[(close + 1)..];
            return (host, rest.StartsWith(':') ? ParsePort(rest[1..]) : DefaultPort);
        }
        int colon = address.LastIndexOf(':');
        if (colon > 0 && address.IndexOf(':') == colon) // one colon: host:port (several = bare IPv6)
            return (address[..colon], ParsePort(address[(colon + 1)..]));
        return (address, DefaultPort);
    }

    private static int ParsePort(string text) =>
        int.TryParse(text, out int port) && port is > 0 and < 65536 ? port : throw new FormatException($"Invalid port '{text}'");

    /// <summary>This machine's IPv4 addresses, to tell the other player where to connect.</summary>
    public static IReadOnlyList<string> LocalAddresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var address in nic.GetIPProperties().UnicastAddresses)
                    if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                        list.Add(address.Address.ToString());
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }

    private void Start(Func<CancellationToken, Task<TcpClient>> connect)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var client = await connect(_cancel.Token);
                client.NoDelay = true;
                _client = client;
                _stream = client.GetStream();
                _state = LinkState.Connected;
                SendHello();
                ReadLoop(_stream);
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException)
            {
                if (!_cancel.IsCancellationRequested)
                    _error = ex switch
                    {
                        SocketException se => Describe(se),
                        EndOfStreamException => "The other player's connection was lost",
                        _ => ex.Message,
                    };
            }
            finally
            {
                _state = LinkState.Closed;
                _arrived.Release();
            }
        });
    }

    private static string Describe(SocketException ex) => ex.SocketErrorCode switch
    {
        SocketError.ConnectionRefused => "Connection refused (is the other player hosting?)",
        SocketError.TimedOut => "Connection timed out",
        SocketError.HostNotFound or SocketError.NoData => "Host not found",
        SocketError.AddressAlreadyInUse => "That port is already in use",
        _ => ex.Message,
    };

    private void ReadLoop(NetworkStream stream)
    {
        Span<byte> buffer = stackalloc byte[256];
        while (true)
        {
            ReadExactly(stream, buffer[..1]);
            var type = (Message)buffer[0];
            switch (type)
            {
                case Message.Hello:
                {
                    ReadExactly(stream, buffer[..3]);
                    int version = BinaryPrimitives.ReadUInt16LittleEndian(buffer);
                    int length = buffer[2];
                    ReadExactly(stream, buffer[..length]);
                    string title = Encoding.UTF8.GetString(buffer[..length]);
                    if (version != ProtocolVersion)
                        throw new InvalidDataException($"The other player runs an incompatible AcidBoy (link protocol {version}, need {ProtocolVersion})");
                    Enqueue(type, version, title);
                    break;
                }
                case Message.Time:
                    ReadExactly(stream, buffer[..8]);
                    Enqueue(type, BinaryPrimitives.ReadInt64LittleEndian(buffer), null);
                    break;
                case Message.Transfer:
                case Message.Reply:
                    ReadExactly(stream, buffer[..1]);
                    Enqueue(type, buffer[0], null);
                    break;
                case Message.Bye:
                    return;
                default:
                    throw new InvalidDataException($"Unknown link message {(byte)type}");
            }
        }
    }

    private static void ReadExactly(NetworkStream stream, Span<byte> buffer)
    {
        if (buffer.Length == 0) return;
        stream.ReadExactly(buffer); // throws EndOfStreamException (an IOException) when the peer closes
    }

    private void Enqueue(Message type, long value, string? text)
    {
        _inbox.Enqueue((type, value, text));
        _arrived.Release();
    }

    // ------------------------------------------------------------------ main thread

    /// <summary>Plugs the cable into a console (call again after a reset or a new game).</summary>
    public void Attach(GameBoy? gb)
    {
        if (_serial is not null) _serial.Disconnect(this);
        _serial = gb?.Serial;
        // Only plugged in once connected: while connecting, the game runs as if unplugged.
        if (_serial is not null && _state == LinkState.Connected) _serial.Link = this;
    }

    void ISerialLink.TransferStarted(byte data) => Send(Message.Transfer, data);

    /// <summary>Applies everything the partner sent. Call every frame, even while paused or in the menu.</summary>
    public void Poll()
    {
        while (_inbox.TryDequeue(out var message))
        {
            switch (message.Type)
            {
                case Message.Hello:
                    PeerTitle = message.Text;
                    break;
                case Message.Time:
                    PeerTime = Math.Max(PeerTime, message.Value);
                    break;
                case Message.Transfer:
                    // Not attached (no game): an unplugged port reads 0xFF.
                    byte reply = _serial?.ReceiveFromMaster((byte)message.Value) ?? 0xFF;
                    Send(Message.Reply, reply);
                    break;
                case Message.Reply:
                    _serial?.SetReply((byte)message.Value);
                    break;
            }
        }

        if (_state == LinkState.Connected && _serial is not null && _serial.Link != this)
            _serial.Link = this;

        if (_state == LinkState.Closed && !_closedHandled)
        {
            _closedHandled = true;
            _serial?.Disconnect(this);
            Closed?.Invoke(this);
        }
    }

    /// <summary>
    /// Emulates up to <paramref name="dots"/> in lockstep with the partner, waiting at most
    /// <paramref name="waitMs"/> for it. Returns the dots actually run.
    /// </summary>
    public long Run(GameBoy gb, long dots, int waitMs)
    {
        var clock = Stopwatch.StartNew();
        long done = 0;
        Stalled = false;
        while (done < dots)
        {
            Poll();
            if (_state != LinkState.Connected) break;

            long allowed = PeerTime + MaxLead - LocalTime;
            if (gb.Serial.WaitingForLink || allowed <= 0)
            {
                int left = waitMs - (int)clock.ElapsedMilliseconds;
                if (left <= 0)
                {
                    Stalled = true;
                    break;
                }
                _arrived.Wait(left);
                continue;
            }

            long before = gb.Bus.ElapsedDots;
            gb.RunDots(Math.Min(Math.Min(SliceDots, dots - done), allowed));
            long ran = gb.Bus.ElapsedDots - before;
            done += ran;
            LocalTime += ran;
            Send(Message.Time, LocalTime);
        }
        return done;
    }

    private void SendHello()
    {
        byte[] title = Encoding.UTF8.GetBytes(_title);
        if (title.Length > 255) title = title[..255];
        var message = new byte[4 + title.Length];
        message[0] = (byte)Message.Hello;
        BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(1), ProtocolVersion);
        message[3] = (byte)title.Length;
        title.CopyTo(message, 4);
        Write(message);
    }

    private void Send(Message type, long value)
    {
        Span<byte> message = stackalloc byte[9];
        message[0] = (byte)type;
        int length = 1;
        if (type == Message.Time)
        {
            BinaryPrimitives.WriteInt64LittleEndian(message[1..], value);
            length = 9;
        }
        else if (type is Message.Transfer or Message.Reply)
        {
            message[1] = (byte)value;
            length = 2;
        }
        Write(message[..length]);
    }

    private void Write(ReadOnlySpan<byte> message)
    {
        if (_stream is null || _state != LinkState.Connected) return;
        try
        {
            lock (_stream) _stream.Write(message);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _error ??= ex.Message;
            Close();
        }
    }

    private void Close()
    {
        _state = LinkState.Closed;
        _cancel.Cancel();
        _listener?.Stop();
        _client?.Dispose();
        _arrived.Release();
    }

    /// <summary>Says goodbye to the partner and closes the connection.</summary>
    public void Dispose()
    {
        if (_state == LinkState.Connected)
        {
            Send(Message.Bye, 0);
            _cancel.Cancel(); // a normal close is not an error
        }
        Close();
        _serial?.Disconnect(this);
        _serial = null;
    }
}
