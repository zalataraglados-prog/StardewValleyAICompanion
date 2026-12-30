using System.Threading.Channels;

namespace StardewAI.DemonstrationRecorder;

internal sealed class AsyncJsonlSink
{
    private readonly Channel<Func<long, string>> channel = Channel.CreateUnbounded<Func<long, string>>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
    private readonly Task writerTask;

    public AsyncJsonlSink(string path)
    {
        writerTask = WriteLoopAsync(path);
    }

    public void Enqueue(Func<long, string> format)
    {
        if (!channel.Writer.TryWrite(format))
            throw new InvalidOperationException("Demonstration event channel is closed.");
    }

    public async Task CompleteAsync()
    {
        channel.Writer.TryComplete();
        await writerTask.ConfigureAwait(false);
    }

    private async Task WriteLoopAsync(string path)
    {
        await using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var writer = new StreamWriter(stream);
        var pending = 0;
        // Only the single reader knows the order in which events will reach the file.
        long sequence = 0;
        await foreach (var format in channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            await writer.WriteLineAsync(format(++sequence)).ConfigureAwait(false);
            pending++;
            if (pending >= 64)
            {
                await writer.FlushAsync().ConfigureAwait(false);
                pending = 0;
            }
        }
        await writer.FlushAsync().ConfigureAwait(false);
    }
}
