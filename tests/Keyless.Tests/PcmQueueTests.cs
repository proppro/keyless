using Keyless.Core;

namespace Keyless.Tests;

public sealed class PcmQueueTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(17)]
    [InlineData(320)]
    [InlineData(641)]
    public async Task UnalignedPcmMatchesReferenceAndClearsAfterRead(int samples)
    {
        var bytes = new byte[samples * 2 + 1];
        new Random(42).NextBytes(bytes);
        var expected = new float[samples];
        float power = 0;
        for (int i = 0; i < samples; i++)
        {
            short value = (short)(((bytes[2 * i + 1] << 8) | bytes[2 * i]) / 8 - 4096);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2 * i), value);
            expected[i] = value / 32768f;
            power += expected[i] * expected[i];
        }
        float rms = 10 * MathF.Log10(Math.Max(1e-9f, power / samples));
        var queue = new PcmQueue();
        var level = queue.Push(bytes);
        queue.Complete();
        Assert.InRange(Math.Abs(level - Math.Clamp((rms + 58f) / 46f, 0, 1)), 0, .00001f);
        await using var reader = queue.Read().GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        var decoded = reader.Current;
        Assert.Equal(expected, decoded);
        Assert.False(await reader.MoveNextAsync());
        Assert.All(decoded, value => Assert.Equal(0f, value));
    }

    [Fact]
    public async Task PreservesPcmAndShortFinalFrameWithoutReusingLiveBuffers()
    {
        var queue = new PcmQueue();
        Assert.Equal(0, queue.Push([]));
        queue.Push([0, 128, 255, 127]);
        await using var reader = queue.Read().GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        var first = reader.Current;
        queue.Push([0, 64, 0, 192]);
        Assert.Equal([-1f, 32767 / 32768f], first);
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal([.5f, -.5f], reader.Current);
        Assert.Equal([0f, 0f], first);
        queue.Push([0, 32]);
        queue.Complete();
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal([.25f], reader.Current);
        Assert.False(await reader.MoveNextAsync());
    }

    [Fact]
    public async Task ReusesOnlyAfterAdvanceAndClearsOnCancellation()
    {
        var queue = new PcmQueue();
        using var cancel = new CancellationTokenSource();
        await using var reader = queue.Read(cancel.Token).GetAsyncEnumerator();
        queue.Push([0, 64]);
        Assert.True(await reader.MoveNextAsync());
        var buffer = reader.Current;
        var pending = reader.MoveNextAsync();
        Assert.Equal(0, buffer[0]);
        queue.Push([0, 32]);
        Assert.True(await pending);
        Assert.Same(buffer, reader.Current);
        Assert.Equal(.25f, buffer[0]);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await reader.MoveNextAsync());
        Assert.Equal(0, buffer[0]);
        queue.DiscardPending();
    }

    [Fact]
    public async Task BoundedQueueReportsOverrunInsteadOfSilentlyLosingSamples()
    {
        var queue = new PcmQueue();
        for (int i = 0; i < 251; i++) queue.Push([0, 0]);
        int count = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var frame in queue.Read()) count += frame.Length;
        });
        Assert.Equal(250, count);
    }

    [Fact]
    public async Task FiveMinutesOfPacedAudioUseTwoBuffersWithOneFrameQueued()
    {
        const int frames = 5 * 60 * 25;
        var queue = new PcmQueue();
        var bytes = new byte[640 * 2];
        await using var reader = queue.Read().GetAsyncEnumerator();
        var buffers = new HashSet<float[]>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < frames; i++)
        {
            // Feed one future frame while the worker still owns the previous one.
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(bytes, (short)i);
            queue.Push(bytes);
            if (i > 0) Assert.Equal((i - 1) / 32768f, reader.Current[0]);
            Assert.True(await reader.MoveNextAsync());
            Assert.Equal(640, reader.Current.Length);
            Assert.Equal(i / 32768f, reader.Current[0]);
            buffers.Add(reader.Current);
        }
        queue.Complete();
        Assert.False(await reader.MoveNextAsync());
        Assert.Equal(2, buffers.Count);
        Assert.All(buffers, buffer => Assert.All(buffer, sample => Assert.Equal(0, sample)));
    }

    [Fact]
    public async Task FramesSurviveProducerConsumerOverlap()
    {
        var queue = new PcmQueue();
        var producer = Task.Run(async () =>
        {
            for (byte i = 0; i < 200; i++)
            {
                queue.Push([i, 0]);
                await Task.Yield();
            }
            queue.Complete();
        });
        int next = 0;
        await foreach (var frame in queue.Read())
        {
            await Task.Yield();
            Assert.Equal(next++ / 32768f, frame[0]);
        }
        await producer;
        Assert.Equal(200, next);
    }
}
