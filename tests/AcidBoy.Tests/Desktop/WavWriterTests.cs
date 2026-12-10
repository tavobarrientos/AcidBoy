using System.Buffers.Binary;
using System.Text;
using AcidBoy.Desktop;

namespace AcidBoy.Tests.Desktop;

public sealed class WavWriterTests
{
    [Fact]
    public void The_Header_Describes_16_Bit_Stereo_Pcm_And_The_Data_Follows()
    {
        var stream = new MemoryStream();
        using (var wav = new WavWriter(stream, 32000))
        {
            wav.Write([0f, 0.5f, -1f, 2f]);
            wav.Write([-0.25f, 0f]);
            Assert.Equal(3, wav.Frames);
            Assert.Equal(2f, wav.Peak);
            Assert.Equal(1, wav.Clipped);
        }
        byte[] bytes = stream.ToArray();

        Assert.Equal(44 + 12, bytes.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(36u + 12, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(bytes, 8, 8));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(20))); // PCM
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(22)));
        Assert.Equal(32000u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24)));
        Assert.Equal(128000u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(28)));
        Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(32)));
        Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(34)));
        Assert.Equal("data", Encoding.ASCII.GetString(bytes, 36, 4));
        Assert.Equal(12u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(40)));

        short[] samples = new short[6];
        for (int i = 0; i < 6; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44 + 2 * i));
        Assert.Equal(new short[] { 0, 16384, -32767, 32767, -8192, 0 }, samples);
    }

    [Fact]
    public void Rms_Is_Over_Every_Sample()
    {
        using var wav = new WavWriter(new MemoryStream(), 48000);
        Assert.Equal(0, wav.Rms);
        wav.Write([0.5f, -0.5f, 0.5f, -0.5f]);
        Assert.Equal(0.5, wav.Rms, 6);
    }

    [Fact]
    public void Wav_Needs_Headless()
    {
        Assert.Throws<ArgumentException>(() => Options.Parse(["game.gba", "--wav", "out.wav"]));
        Assert.Equal("out.wav", Options.Parse(["game.gba", "--headless", "--wav", "out.wav"]).WavPath);
        Assert.Equal("out.wav", Options.Parse(["game.gba", "--wav", "out.wav", "--benchmark"]).WavPath);
    }
}
