using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json;
using InputAssistant.Core;

namespace InputAssistant.Adapters.Speech;

internal readonly record struct Packet(ReadOnlyMemory<byte> Data, WebSocketMessageType Kind)
{
    public static Packet Json(object obj) => new(JsonSerializer.SerializeToUtf8Bytes(obj), WebSocketMessageType.Text);
    public static Packet Binary(ReadOnlyMemory<byte> data) => new(data, WebSocketMessageType.Binary);
}

internal abstract class StreamProtocol(SpeechJob job, IProgress<string>? caption)
{
    protected readonly SpeechJob Job = job;
    protected readonly IProgress<string>? Caption = caption;
    public virtual void Headers(ClientWebSocketOptions options) { }
    public abstract Packet Start();
    public virtual bool ServerFirst => false;
    public virtual bool WaitForReady => true;
    public virtual bool LastAudioFlag => false;
    public virtual Packet Frame(ReadOnlyMemory<byte> pcm, bool last) => Packet.Binary(pcm);
    public abstract Packet End();
    public virtual void Handshake(JsonElement data, bool initial) { }
    public virtual JsonDocument Parse(Packet message)
    {
        if (message.Kind != WebSocketMessageType.Text) throw new JsonException();
        return JsonDocument.Parse(message.Data);
    }
    public abstract string? Receive(JsonElement data);
    protected static AssistantException Incomplete() => new("服务未返回完整的语音终稿，未提交。");
}

internal static class StreamSession
{
    public static Task<string> Run(Transport transport, SpeechJob job, AudioTape audio, IProgress<string>? caption,
        CancellationToken cancel) =>
        Transport.Timed(job.Plan.Model, ct => Duplex(transport,job,audio,caption,ct),cancel,boundDuration:false);

    private static async Task<string> Duplex(Transport transport, SpeechJob job, AudioTape audio, IProgress<string>? caption,
        CancellationToken cancel)
    {
        StreamProtocol wire = job.Plan.Model.Protocol switch
        {
            Protocol.Realtime => new Realtime(job, caption),
            Protocol.BailianStream => new Bailian(job, caption),
            Protocol.DoubaoStream => new Doubao(job, caption),
            _ => throw new AssistantException("未选择流式转写服务。")
        };
        using var socket = new ClientWebSocket();
        wire.Headers(socket.Options);
        var timeout = TimeSpan.FromSeconds(job.Plan.Model.TimeoutSeconds);
        using var session = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var token = session.Token;
        session.CancelAfter(timeout);
        await transport.Connect(job.Plan, socket, token).ConfigureAwait(false);

        async Task<JsonDocument> Receive()
        {
            var bytes = new ArrayBufferWriter<byte>();
            ValueWebSocketReceiveResult seen;
            do
            {
                seen = await socket.ReceiveAsync(bytes.GetMemory(4096), token).ConfigureAwait(false);
                if (seen.MessageType == WebSocketMessageType.Close)
                    throw new AssistantException("实时转写在定稿前断开，已保留原位置。");
                bytes.Advance(seen.Count);
            } while (!seen.EndOfMessage);
            return wire.Parse(new(bytes.WrittenMemory,seen.MessageType));
        }

        async Task Send(Packet packet) =>
            await socket.SendAsync(packet.Data, packet.Kind, true, token).ConfigureAwait(false);

        if (wire.ServerFirst)
        {
            using var hello = await Receive().ConfigureAwait(false);
            wire.Handshake(hello.RootElement, true);
        }
        await Send(wire.Start()).ConfigureAwait(false);
        if (wire.WaitForReady)
        {
            using var ready = await Receive().ConfigureAwait(false);
            wire.Handshake(ready.RootElement, false);
        }
        session.CancelAfter(Timeout.Infinite);
        bool closing = false;

        async Task Upload()
        {
            ReadOnlyMemory<byte> previous = default;
            await foreach (var frame in audio.Read(token).ConfigureAwait(false))
            {
                var next = wire.LastAudioFlag ? previous : frame;
                previous = frame;
                if (next.IsEmpty) continue;
                session.CancelAfter(timeout);
                await Send(wire.Frame(next, false)).ConfigureAwait(false);
                session.CancelAfter(Timeout.Infinite);
            }
            Volatile.Write(ref closing, true);
            session.CancelAfter(timeout);
            await Send(wire.LastAudioFlag ? wire.Frame(previous,true) : wire.End()).ConfigureAwait(false);
        }

        async Task<string> Download()
        {
            while (true)
            {
                using var response = await Receive().ConfigureAwait(false);
                string? final = wire.Receive(response.RootElement);
                if (final == null) continue;
                if (!Volatile.Read(ref closing)) throw new AssistantException("服务提前结束，尚未发送完整录音。");
                return final;
            }
        }
        var receive = Download();
        var send = Upload();
        try
        {
            var first = await Task.WhenAny(receive,send).ConfigureAwait(false);
            await first.ConfigureAwait(false);
            await send.ConfigureAwait(false);
            return await receive.ConfigureAwait(false);
        }
        finally
        {
            session.Cancel();
            // Complete both consumers before pooled audio can be released.
            await Task.WhenAll(receive,send).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
