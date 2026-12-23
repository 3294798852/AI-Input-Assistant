using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Net.WebSockets;
using System.Text.Json;
using InputAssistant.Adapters;
using InputAssistant.Adapters.Storage;
using InputAssistant.Adapters.Speech;
using InputAssistant.Core;
using InputAssistant.Desktop;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InputAssistant.HostChecks;

internal sealed class SyntheticInput : IAudioInput
{
    internal int Starts;
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task Capture(string device, AudioTape tape, Action started, CancellationToken stop, CancellationToken cancel)
    {
        byte[] bytes = Services.Synthetic(tape.Rate);
        started();
        tape.Append(bytes.AsSpan(0,bytes.Length-310));
        Interlocked.Increment(ref Starts);
        Started.TrySetResult();
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = stop.Register(()=>end.TrySetResult());
        await end.Task.WaitAsync(cancel);
        tape.Append(bytes.AsSpan(bytes.Length-310));
    }
}

internal static partial class Program
{
    private static async Task<int> SpeechChecks()
    {
        await using var controlled = await Controlled.Start();
        using var transport = new Transport(new WindowsCredentials());
        using var backend = new SpeechBackend(transport);
        foreach (var protocol in new[] { Protocol.Transcriptions, Protocol.CustomSpeech, Protocol.BailianStream,
                     Protocol.Realtime, Protocol.DoubaoStream })
        {
            var job = new SpeechJob(controlled.Speech(protocol),["不应外发"]);
            using var tape = new AudioTape(job);
            byte[] signals = Services.Synthetic(job.Rate);
            tape.Append(signals.AsSpan(0,526));
            var task = backend.Recognize(job,tape,null,default);
            tape.Append(signals.AsSpan(526));
            tape.Finish();
            var result = await task;
            Check(result.Text == Controlled.Phrase && Math.Abs(result.Duration.TotalSeconds - 3.22)<.00001,
                "B03 B04 B05 V02 V03 " + protocol + " " + signals.Length + " bytes");
        }
        var noTail = new SpeechJob(controlled.Speech(Protocol.BailianStream,"/incomplete"),[]);
        using var interrupted = new AudioTape(noTail);
        interrupted.Append([1,1]);
        interrupted.Finish();
        try { await backend.Recognize(noTail,interrupted,null,default); return 2; }
        catch (AssistantException e) { Check(e.Message.Contains("完整"),"V04 no final sentence"); }
        using var silence = new AudioTape(noTail);
        silence.Append(new byte[3200]);
        silence.Finish();
        try { silence.Check(); return 3; }
        catch (AssistantException) { Check(true,"V04 silence"); }
        return 0;
    }
}

internal sealed partial class Controlled
{
    internal const string Phrase = "这是一张城市发展的蓝图。";
    internal string CustomTranscript { get; set; } = Phrase;
    internal Plan Speech(Protocol p,string extra="")
    {
        var addr = p.Streaming() ? Address.Replace("http://","ws://") : Address;
        var c = new Connection(Guid.NewGuid(),addr+"/asr/"+p+extra,true);
        var model = new ModelConfig(Guid.NewGuid(),p.ToString(),c.Id,p,"controlled")
            { AllowInput=true, TimeoutSeconds=8, Resource="synthetic", Fields=new(){Audio="sound", Result="/data/text", Hints="words"} };
        return Plan.Create(model,c,false);
    }
    private void AttachSpeech()
    {
        server.UseWebSockets();
        server.MapPost("/asr/{kind}",async (HttpContext c,string kind) =>
        {
            var form = await c.Request.ReadFormAsync();
            bool custom = kind == nameof(Protocol.CustomSpeech);
            var file = form.Files[custom ? "sound" : "file"];
            if (form.Count != 1 || form["model"] != "controlled" || file == null || form.Files.Count != 1)
            { c.Response.StatusCode = 400; return; }
            using var wav = new MemoryStream();
            await file.CopyToAsync(wav);
            byte[] bytes = wav.ToArray();
            if (!bytes.AsSpan(0,4).SequenceEqual("RIFF"u8) || BitConverter.ToInt32(bytes,40) != bytes.Length-44 ||
                !bytes.AsSpan(44).SequenceEqual(Services.Synthetic(16000))) { c.Response.StatusCode=422; return; }
            if (custom) await c.Response.WriteAsJsonAsync(new{data=new{text=CustomTranscript}});
            else await c.Response.WriteAsJsonAsync(new{text=Phrase});
        });
        server.MapGet("/asr/{kind}/{fault?}",async (HttpContext c,string kind,string? fault) =>
        {
            using var ws = await c.WebSockets.AcceptWebSocketAsync();
            using var pcm = new MemoryStream();
            var ct = c.RequestAborted;
            Task Reply(object o) => ws.SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(o)),WebSocketMessageType.Text,true,ct);
            async Task<byte[]> Next()
            {
                byte[] data = new byte[8192];
                int length = 0;
                ValueWebSocketReceiveResult response;
                do
                {
                    response = await ws.ReceiveAsync(data.AsMemory(length),ct);
                    if (response.MessageType == WebSocketMessageType.Close) throw new IOException();
                    length += response.Count;
                } while (!response.EndOfMessage);
                return data[..length];
            }
            async Task<JsonElement> Json() => JsonSerializer.Deserialize<JsonElement>(await Next());
            if (kind == nameof(Protocol.Realtime))
            {
                await Reply(new{type="session.created"});
                var hello = (await Json()).GetProperty("session").GetProperty("audio").GetProperty("input");
                if (hello.GetProperty("format").GetProperty("rate").GetInt32()!=24000 ||
                    hello.GetProperty("transcription").TryGetProperty("prompt",out _)) return;
                await Reply(new{type="session.updated"});
                while (true)
                {
                    var frame = await Json();
                    if (frame.GetProperty("type").GetString()=="input_audio_buffer.commit") break;
                    pcm.Write(frame.GetProperty("audio").GetBytesFromBase64());
                }
                if (!Good(24000)) return;
                const string complete = "conversation.item.input_audio_transcription.completed";
                await Reply(new{type=complete,item_id="unrelated",transcript="忽略"});
                await Reply(new{type=complete,item_id="correct",transcript=Phrase});
                await Reply(new{type="input_audio_buffer.committed",item_id="correct"});
            }
            else if (kind == nameof(Protocol.BailianStream))
            {
                var start = await Json();
                var id = start.GetProperty("header").GetProperty("task_id").GetString();
                if (start.GetProperty("payload").GetProperty("parameters").TryGetProperty("vocabulary",out _)) return;
                object Header(string action) => new {task_id=id, @event=action};
                Task Sentence(int i,string text,bool final) => Reply(new{header=Header("result-generated"),
                    payload=new{output=new{sentence=new{sentence_id=i,text,sentence_end=final}}}});
                await Reply(new{header=Header("task-started")});
                while (true)
                {
                    var packet = await Next();
                    if (packet[0]=='{' && JsonSerializer.Deserialize<JsonElement>(packet).GetProperty("header")
                        .GetProperty("action").GetString()=="finish-task") break;
                    pcm.Write(packet);
                }
                if (fault == null && !Good(16000)) return;
                await Sentence(1,"这",false);
                await Sentence(1,"这是",false);
                await Sentence(2,"城市发展的蓝图。",true);
                await Sentence(2,"城市发展的蓝图。",true);
                await Sentence(1,"这是一张",fault == null);
                await Reply(new{header=Header("task-finished")});
            }
            else
            {
                if (c.Request.Headers["X-Api-Resource-Id"]!="synthetic") return;
                await Next();
                while (true)
                {
                    byte[] packet = await Next();
                    if (BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(4)) != packet.Length-8) return;
                    using var compressed = new MemoryStream(packet,8,packet.Length-8);
                    using var zip = new GZipStream(compressed, CompressionMode.Decompress);
                    zip.CopyTo(pcm);
                    if (packet[1] == 0x22) break;
                }
                if (!Good(16000)) return;
                async Task Answer(int sequence,string text)
                {
                    var body = JsonSerializer.SerializeToUtf8Bytes(new {result=new{text}});
                    byte[] wire = new byte[body.Length+12];
                    wire[0]=0x11;wire[1]=sequence<0 ? (byte)0x93 : (byte)0x91;wire[2]=0x10;
                    BinaryPrimitives.WriteInt32BigEndian(wire.AsSpan(4),sequence);
                    BinaryPrimitives.WriteInt32BigEndian(wire.AsSpan(8),body.Length);
                    body.CopyTo(wire,12);
                    await ws.SendAsync(wire.AsMemory(),WebSocketMessageType.Binary,true,ct);
                }
                await Answer(2,"这是");
                await Answer(1,"这");
                await Answer(-3,Phrase);
            }
            bool Good(int rate) => pcm.GetBuffer().AsSpan(0,(int)pcm.Length).SequenceEqual(Services.Synthetic(rate));
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"ok",ct);
        });
    }
}
