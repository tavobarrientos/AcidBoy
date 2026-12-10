using AcidBoy.Client;

namespace AcidBoy.Tests.Client;

public sealed class AudioRingBufferTests
{
    [Fact]
    public void Reads_Give_The_Samples_Written_In_Order_Across_The_Wrap()
    {
        const int Capacity = 64;
        var buffer = new AudioRingBuffer(Capacity);
        var model = new Queue<float>();
        var random = new Random(1234);
        float next = 1;

        for (int round = 0; round < 2000; round++)
        {
            if (random.Next(2) == 0)
            {
                var samples = new float[random.Next(0, 40)];
                for (int i = 0; i < samples.Length; i++) samples[i] = next++;
                buffer.Write(samples);
                // Whatever doesn't fit is dropped, in whole stereo frames.
                int kept = Math.Min(Capacity - model.Count, samples.Length) & ~1;
                for (int i = 0; i < kept; i++) model.Enqueue(samples[i]);
            }
            else
            {
                var read = new float[random.Next(0, 40)];
                Array.Fill(read, -1f);
                buffer.Read(read);
                for (int i = 0; i < read.Length; i++)
                    Assert.Equal(model.Count > 0 ? model.Dequeue() : 0f, read[i]); // silence on underrun
            }
            Assert.Equal(model.Count / 2, buffer.AvailableFrames);
        }
    }

    [Fact]
    public void Clear_Empties_The_Buffer()
    {
        var buffer = new AudioRingBuffer(8);
        buffer.Write([1, 2, 3, 4, 5, 6]);
        buffer.Clear();
        Assert.Equal(0, buffer.AvailableFrames);
        buffer.Write([7, 8]);
        var read = new float[4];
        buffer.Read(read);
        Assert.Equal([7f, 8f, 0f, 0f], read);
    }
}
