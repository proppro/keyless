using Keyless.Core;

namespace Keyless.Tests;

public sealed class PcmQueueTests
{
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
