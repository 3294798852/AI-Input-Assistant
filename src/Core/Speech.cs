using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace InputAssistant.Core;

public sealed record Transcription(string Text, TimeSpan Duration);
public sealed record SpeechJob(Plan Plan, string[] Terms)
{
    public int Rate => Plan.Model.Protocol == Protocol.Realtime ? 24000 : 16000;
}

public interface ISpeechBackend
{
    Task<Transcription> Recognize(SpeechJob job, AudioTape tape, IProgress<string>? captions, CancellationToken cancel);
}

public interface IAudioInput
{
    Task Capture(string device, AudioTape target, Action started, CancellationToken stop, CancellationToken cancel);
}

// PCM16 mono. Each frame has one owner. The stream, upload and explicit playback
// borrow the same frames until the turn is closed. The capture callback never awaits a socket.
public sealed class AudioTape : IDisposable
{
    private readonly List<byte[]> frames = [];
    private readonly Channel<ReadOnlyMemory<byte>> ready;
    private readonly TaskCompletionSource complete = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int size;
    private readonly int limit;
    private byte[]? current;
    private int fill;
    private bool signal;
    private int peak;
    public int Peak => Volatile.Read(ref peak);
    private AssistantException? error;
    public int Rate { get; }
    public int Bytes { get; private set; }
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Bytes / (Rate * 2));
    public Task Completion => complete.Task;

    public AudioTape(SpeechJob job)
    {
        Rate = job.Rate;
        size = Rate / 10 * 2; // 100 ms per ordinary transport frame.
        limit = job.Plan.Model.InputByteLimit;
        bool streaming = job.Plan.Model.Protocol.Streaming() || job.Plan.Model.Protocol == Protocol.Zipformer;
        ready = Channel.CreateBounded<ReadOnlyMemory<byte>>(new BoundedChannelOptions(
            streaming ? checked(10 * job.Plan.Model.TimeoutSeconds) : 1)
            { SingleReader = true, SingleWriter = true, AllowSynchronousContinuations = false });
        Streamed = streaming;
    }

    public bool Streamed { get; }

    public void Append(ReadOnlySpan<byte> data)
    {
        if (complete.Task.IsCompleted) throw new InvalidOperationException();
        if ((data.Length & 1) != 0) throw new AssistantException("音频帧不完整。");
        if (data.Length > int.MaxValue - Bytes - 44 || limit > 0 && Bytes + data.Length + (Streamed ? 0 : 44) > limit)
            throw new AssistantException("录音超过此方案的单次容量，已停止，未提交残稿。请分段听写。");
        while (!data.IsEmpty)
        {
            current ??= ArrayPool<byte>.Shared.Rent(size);
            int n = Math.Min(size - fill, data.Length);
            data[..n].CopyTo(current.AsSpan(fill));
            fill += n;
            Bytes += n;
            data = data[n..];
            if (fill == size) Publish();
        }
    }

    private void Publish()
    {
        if (current == null) return;
        var block = current.AsMemory(0, fill);
        int amplitude = 0;
        foreach (short pcm in MemoryMarshal.Cast<byte,short>(block.Span))
            amplitude = Math.Max(amplitude,Math.Abs((int)pcm));
        signal |= amplitude != 0;
        Volatile.Write(ref peak,amplitude);
        frames.Add(current);
        current = null;
        fill = 0;
        if (Streamed && !ready.Writer.TryWrite(block))
            throw new AssistantException($"发送积压超过配置的等待时长，{Duration.TotalSeconds:F1} 秒处已停止。");
    }

    public void Finish(AssistantException? failure = null)
    {
        if (complete.Task.IsCompleted) return;
        error = failure;
        try
        {
            if (error == null) Publish();
            if (!signal) error ??= new AssistantException("没有检测到声音，请检查输入设备。");
        }
        catch (AssistantException e) { error = e; }
        ready.Writer.TryComplete();
        complete.TrySetResult();
    }

    public void Check()
    {
        if (!Completion.IsCompleted) throw new AssistantException("尚未收齐录音。");
        if (error != null) throw error;
    }

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken token)
    {
        if (Streamed)
        {
            await foreach (var frame in ready.Reader.ReadAllAsync(token).ConfigureAwait(false)) yield return frame;
            await Completion.WaitAsync(token).ConfigureAwait(false);
            Check();
        }
        else
        {
            await Completion.WaitAsync(token).ConfigureAwait(false);
            Check();
            foreach (var frame in Saved()) yield return frame;
        }
    }

    public IEnumerable<ReadOnlyMemory<byte>> Saved()
    {
        Check();
        int remaining = Bytes;
        foreach (var frame in frames)
        {
            int n = Math.Min(remaining,size);
            remaining -= n;
            yield return frame.AsMemory(0,n);
        }
    }

    public byte[] WaveHeader()
    {
        Check();
        using var file = new MemoryStream(44);
        using var writer = new BinaryWriter(file);
        writer.Write("RIFF"u8); writer.Write(Bytes + 36); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(Rate);
        writer.Write(Rate * 2); writer.Write((short)2); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(Bytes);
        return file.ToArray();
    }

    public MemoryStream ForPlayback()
    {
        var wav = new MemoryStream(Bytes + 44);
        wav.Write(WaveHeader());
        foreach (var block in Saved()) wav.Write(block.Span);
        wav.Position = 0;
        return wav;
    }

    public void Dispose()
    {
        if (current != null) { ArrayPool<byte>.Shared.Return(current, true); current = null; }
        foreach (var frame in frames) ArrayPool<byte>.Shared.Return(frame, true);
        frames.Clear();
    }
}
