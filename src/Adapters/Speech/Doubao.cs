using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.WebSockets;
using System.Text.Json;
using InputAssistant.Core;

namespace InputAssistant.Adapters.Speech;

internal sealed class Doubao(SpeechJob job, IProgress<string>? caption) : StreamProtocol(job,caption)
{
    private int lastSequence;
    private bool finished, stale;
    public override bool WaitForReady => false;
    public override bool LastAudioFlag => true;
    public override void Headers(ClientWebSocketOptions options)
    {
        options.SetRequestHeader("X-Api-Resource-Id",Job.Plan.Model.Resource);
        options.SetRequestHeader("X-Api-Request-Id",Guid.NewGuid().ToString());
        options.SetRequestHeader("X-Api-Sequence","-1");
    }
    public override Packet Start()
    {
        Dictionary<string,object> request = new() { ["model_name"] = "bigmodel", ["result_type"] = "full",
            ["show_utterances"] = true, ["enable_punc"] = true };
        if (Job.Terms.Length > 0)
            request["corpus"] = new { context = JsonSerializer.Serialize(new { hotwords = Job.Terms.Select(word=>new{ word }) }) };
        return Encode(0x10, true, JsonSerializer.SerializeToUtf8Bytes(new
        {
            user = new { uid = Guid.NewGuid().ToString("N") },
            audio = new { format = "pcm", codec = "raw", rate = Job.Rate, bits = 16, channel = 1 }, request
        }));
    }
    public override Packet End() => throw new InvalidOperationException();
    public override Packet Frame(ReadOnlyMemory<byte> pcm, bool last) => Encode(last ? (byte)0x22 : (byte)0x20, false, pcm.Span);

    private static Packet Encode(byte kind, bool json, ReadOnlySpan<byte> data)
    {
        using var bytes = new MemoryStream(data.Length + 64);
        bytes.Write([0x11,kind,json ? (byte)0x11 : (byte)0x01,0,0,0,0,0]);
        using (var zip = new GZipStream(bytes,CompressionLevel.Fastest,true)) zip.Write(data);
        var result = bytes.GetBuffer().AsMemory(0,(int)bytes.Length);
        BinaryPrimitives.WriteInt32BigEndian(result.Span[4..],result.Length-8);
        return Packet.Binary(result);
    }

    public override JsonDocument Parse(Packet packet)
    {
        var bytes = packet.Data.Span;
        if (packet.Kind != WebSocketMessageType.Binary || bytes.Length < 8 || bytes[0] >> 4 != 1)
            throw Incomplete();
        int offset = (bytes[0] & 15) * 4;
        int kind = bytes[1] >> 4, flags = bytes[1] & 15;
        if (offset < 4 || offset > bytes.Length - 4) throw Incomplete();
        if (kind == 15)
            throw new AssistantException($"豆包语音返回错误 {BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..])}。");
        if (kind != 9 || (bytes[2] >> 4) != 1) throw Incomplete();
        finished = (flags & 2) != 0;
        stale = false;
        if ((flags & 1) != 0)
        {
            int seq = BinaryPrimitives.ReadInt32BigEndian(bytes[offset..]);
            if (seq == int.MinValue || seq == 0 || (seq < 0) != finished) throw Incomplete();
            seq = Math.Abs(seq);
            stale = seq < lastSequence || seq == lastSequence && !finished;
            lastSequence = Math.Max(lastSequence,seq);
            offset += 4;
        }
        if (offset > bytes.Length - 4 || BinaryPrimitives.ReadInt32BigEndian(bytes[offset..]) != bytes.Length-offset-4)
            throw Incomplete();
        var payload = packet.Data[(offset+4)..];
        if ((bytes[2] & 15) == 0) return JsonDocument.Parse(payload);
        if ((bytes[2] & 15) != 1) throw Incomplete();
        try
        {
            using var zipped = new MemoryStream(payload.ToArray(),false);
            using var body = new GZipStream(zipped,CompressionMode.Decompress);
            return JsonDocument.Parse(body);
        }
        catch (InvalidDataException) { throw Incomplete(); }
    }
    public override string? Receive(JsonElement data)
    {
        if (stale) return null;
        if (!data.TryGetProperty("result",out var result))
        {
            if (finished) throw Incomplete();
            return null;
        }
        // result_type=full: each payload supersedes the last complete hypothesis.
        string? text = result.GetProperty("text").GetString();
        if (finished) return !string.IsNullOrWhiteSpace(text) ? text : throw Incomplete();
        if (text != null) Caption?.Report(text);
        return null;
    }
}
