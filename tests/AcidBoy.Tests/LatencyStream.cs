using System.Collections.Concurrent;
using System.Diagnostics;

namespace AcidBoy.Tests;

/// <summary>
/// Wraps a stream and delivers every write <see cref="Delay"/> later, in order, like a network with that one-way
/// latency (and unlimited bandwidth). Writes return at once: the bytes wait in a queue that a background thread
/// drains, so the writer never slows down, only the reader sees the delay. Reads pass straight through.
/// </summary>
internal sealed class LatencyStream : Stream
{
    private readonly Stream _inner;
    private readonly BlockingCollection<(long Due, byte[] Data)> _queue = new();
    private readonly Thread _pump;
    private readonly Func<byte[], TimeSpan>? _extraDelay; // a spike for some writes (later ones queue behind it)
    private volatile bool _failed;

    public LatencyStream(Stream inner, TimeSpan delay, Func<byte[], TimeSpan>? extraDelay = null)
    {
        _inner = inner;
        Delay = delay;
        _extraDelay = extraDelay;
        _pump = new Thread(Pump) { IsBackground = true, Name = "LatencyStream" };
        _pump.Start();
    }

    public TimeSpan Delay { get; }

    /// <summary>A pair of <see cref="DuplexStream"/> ends with <paramref name="oneWay"/> of latency in each direction.</summary>
    public static (Stream A, Stream B) CreatePair(TimeSpan oneWay)
    {
        var (a, b) = DuplexStream.CreatePair();
        return (new LatencyStream(a, oneWay), new LatencyStream(b, oneWay));
    }

    private void Pump()
    {
        try
        {
            foreach (var (due, data) in _queue.GetConsumingEnumerable())
            {
                // Sleep until shortly before it is due (sleeps are coarse on Windows), then spin to the exact time.
                long wait = due - Stopwatch.GetTimestamp();
                if (wait > Stopwatch.Frequency / 50)
                    Thread.Sleep(TimeSpan.FromTicks((wait - Stopwatch.Frequency / 50) * TimeSpan.TicksPerSecond / Stopwatch.Frequency));
                while (Stopwatch.GetTimestamp() < due) Thread.Yield();
                _inner.Write(data);
                _inner.Flush();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _failed = true;
        }
        finally
        {
            _inner.Dispose(); // the partner reads end-of-stream once everything queued before the close arrived
        }
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => _inner.Read(buffer);
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (_failed || _queue.IsAddingCompleted) throw new IOException("The stream is closed");
        byte[] data = buffer.ToArray();
        var delay = Delay + (_extraDelay?.Invoke(data) ?? TimeSpan.Zero);
        long due = Stopwatch.GetTimestamp() + (long)(delay.TotalSeconds * Stopwatch.Frequency);
        try
        {
            _queue.Add((due, data));
        }
        catch (InvalidOperationException)
        {
            throw new IOException("The stream is closed");
        }
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _queue.CompleteAdding(); // the pump closes the inner stream after the last delayed write
        base.Dispose(disposing);
    }
}
