using System.IO.Pipelines;

namespace AcidBoy.Tests;

/// <summary>One end of an in-memory, full-duplex byte pipe (a stand-in for a relayed connection).</summary>
internal sealed class DuplexStream : Stream
{
    private readonly PipeReader _reader;
    private readonly PipeWriter _writer;
    private readonly Stream _in;
    private readonly Stream _out;

    private DuplexStream(PipeReader reader, PipeWriter writer)
    {
        _reader = reader;
        _writer = writer;
        _in = reader.AsStream(leaveOpen: true);
        _out = writer.AsStream(leaveOpen: true);
    }

    public static (DuplexStream A, DuplexStream B) CreatePair()
    {
        var aToB = new Pipe();
        var bToA = new Pipe();
        return (new DuplexStream(bToA.Reader, aToB.Writer), new DuplexStream(aToB.Reader, bToA.Writer));
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => _in.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => _in.Read(buffer);
    public override void Write(byte[] buffer, int offset, int count) => _out.Write(buffer, offset, count);
    public override void Write(ReadOnlySpan<byte> buffer) => _out.Write(buffer);
    public override void Flush() => _out.Flush();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _writer.Complete();        // the partner reads end-of-stream
            _reader.CancelPendingRead(); // unblocks our own read loop
        }
        base.Dispose(disposing);
    }
}
