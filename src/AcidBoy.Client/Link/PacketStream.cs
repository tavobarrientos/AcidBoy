namespace AcidBoy.Client.Link;

/// <summary>
/// A duplex byte stream over a transport that moves small packets, such as a Bluetooth LE GATT
/// characteristic, so <see cref="NetworkLink"/> runs over it unchanged.
/// <list type="bullet">
/// <item>Writes are queued and a background pump hands them to <c>send</c> in chunks of at most
/// <see cref="MaxPacket"/> bytes, one at a time and in order. The transport completes the returned
/// task once it may send the next chunk.</item>
/// <item>The transport feeds what arrives to <see cref="Receive"/>; <see cref="Read"/> returns it.</item>
/// <item><see cref="Complete"/> ends the stream when the transport disconnects; reads then return 0
/// (or throw an <see cref="IOException"/> with the reason).</item>
/// </list>
/// </summary>
public sealed class PacketStream : Stream
{
    private readonly Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> _send;
    private readonly Action? _disposed;
    private readonly CancellationTokenSource _cancel = new();

    private readonly object _inLock = new(); // an object, not a Lock: reads wait on it with Monitor
    private readonly Queue<byte[]> _incoming = new();
    private int _incomingOffset;
    private bool _completed;
    private Exception? _error;

    private readonly Lock _outLock = new();
    private byte[] _outgoing = new byte[256];
    private int _outgoingLength;
    private readonly SemaphoreSlim _outgoingReady = new(0);
    private readonly Task _pump;
    private int _maxPacket;

    /// <param name="send">Sends one packet; completes when the next one may go.</param>
    /// <param name="maxPacket">The largest packet the transport takes (for BLE: the negotiated MTU minus 3).</param>
    /// <param name="disposed">Called once when the stream is disposed, to disconnect the transport.</param>
    public PacketStream(Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> send, int maxPacket, Action? disposed = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPacket, 1);
        _send = send;
        _maxPacket = maxPacket;
        _disposed = disposed;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>The largest chunk handed to the transport. May change once the MTU is negotiated.</summary>
    public int MaxPacket
    {
        get => Volatile.Read(ref _maxPacket);
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            Volatile.Write(ref _maxPacket, value);
        }
    }

    /// <summary>True once the transport or the owner ended the stream.</summary>
    public bool IsCompleted
    {
        get
        {
            lock (_inLock) return _completed;
        }
    }

    /// <summary>Called by the transport with the bytes of each packet that arrived, in order.</summary>
    public void Receive(ReadOnlySpan<byte> packet)
    {
        if (packet.IsEmpty) return;
        lock (_inLock)
        {
            if (_completed) return;
            _incoming.Enqueue(packet.ToArray());
            Monitor.PulseAll(_inLock);
        }
    }

    /// <summary>Ends the stream: pending reads return what is left, then 0 (or throw if <paramref name="error"/> is set).</summary>
    public void Complete(Exception? error = null)
    {
        lock (_inLock)
        {
            if (_completed) return;
            _completed = true;
            _error = error;
            Monitor.PulseAll(_inLock);
        }
        _cancel.Cancel();
        _outgoingReady.Release();
    }

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty) return 0;
        lock (_inLock)
        {
            while (_incoming.Count == 0)
            {
                if (_completed)
                {
                    if (_error is not null) throw new IOException(_error.Message, _error);
                    return 0;
                }
                Monitor.Wait(_inLock);
            }
            int copied = 0;
            while (copied < buffer.Length && _incoming.TryPeek(out var packet))
            {
                int count = Math.Min(packet.Length - _incomingOffset, buffer.Length - copied);
                packet.AsSpan(_incomingOffset, count).CopyTo(buffer[copied..]);
                copied += count;
                _incomingOffset += count;
                if (_incomingOffset == packet.Length)
                {
                    _incoming.Dequeue();
                    _incomingOffset = 0;
                }
            }
            return copied;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (buffer.IsEmpty) return;
        if (IsCompleted) throw new IOException("The connection was closed");
        lock (_outLock)
        {
            if (_outgoingLength + buffer.Length > _outgoing.Length)
                Array.Resize(ref _outgoing, Math.Max(_outgoing.Length * 2, _outgoingLength + buffer.Length));
            buffer.CopyTo(_outgoing.AsSpan(_outgoingLength));
            _outgoingLength += buffer.Length;
        }
        _outgoingReady.Release();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    private async Task PumpAsync()
    {
        var token = _cancel.Token;
        try
        {
            while (true)
            {
                await _outgoingReady.WaitAsync(token);
                while (true)
                {
                    byte[] chunk;
                    lock (_outLock)
                    {
                        if (_outgoingLength == 0)
                        {
                            if (_draining) return;
                            break;
                        }
                        int count = Math.Min(MaxPacket, _outgoingLength);
                        chunk = _outgoing.AsSpan(0, count).ToArray();
                        _outgoing.AsSpan(count, _outgoingLength - count).CopyTo(_outgoing);
                        _outgoingLength -= count;
                    }
                    await _send(chunk, token);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Complete(ex); // the transport failed: the reader sees it as a lost connection
        }
    }

    public override void Flush() { }
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    private int _disposedFlag;
    private volatile bool _draining;

    /// <summary>Sends what is still queued (such as the link's goodbye), for up to a second, then ends the stream.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposedFlag, 1) == 0)
        {
            _draining = true;
            _outgoingReady.Release();
            try
            {
                _pump.Wait(TimeSpan.FromSeconds(1));
            }
            catch (AggregateException) { }
            Complete();
            _disposed?.Invoke();
        }
        base.Dispose(disposing);
    }
}
