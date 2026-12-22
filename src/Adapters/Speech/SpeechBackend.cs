using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using InputAssistant.Core;

namespace InputAssistant.Adapters.Speech;

public sealed class SpeechBackend(Transport transport) : ISpeechBackend, IDisposable
{
    private readonly Zipformer local = new();

    public async Task<Transcription> Recognize(SpeechJob input, AudioTape tape, IProgress<string>? captions,
        CancellationToken cancel)
    {
        var model = input.Plan.Model;
        var job = model.AllowTerms ? input : input with { Terms = [] };
        if (!tape.Streamed)
        {
            await tape.Completion.WaitAsync(cancel).ConfigureAwait(false);
            tape.Check();
        }
        string result;
        if (model.Protocol == Protocol.Zipformer)
            result = await local.Decode(job, tape, captions, cancel).ConfigureAwait(false);
        else if (model.Protocol.Streaming())
            result = await StreamSession.Run(transport, job, tape, captions, cancel).ConfigureAwait(false);
        else if (model.Protocol is Protocol.Transcriptions or Protocol.CustomSpeech)
            result = await Transport.Timed(model, token => Upload(job,tape,token), cancel).ConfigureAwait(false);
        else throw new AssistantException("请选择语音识别方案。");
        tape.Check();
        if (string.IsNullOrWhiteSpace(result) || result.Contains('\0')) throw new AssistantException("识别没有有效终稿。");
        return new(result, tape.Duration);
    }

    private async Task<string> Upload(SpeechJob job, AudioTape tape, CancellationToken ct)
    {
        var model = job.Plan.Model;
        bool custom = model.Protocol == Protocol.CustomSpeech;
        var f = model.Fields;
        using var form = new MultipartFormDataContent();
        var file = new WavePart(tape);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, custom ? f.Audio : "file", "speech.wav");
        if (model.Model.Length > 0 && (!custom || f.Model.Length > 0))
            form.Add(new StringContent(model.Model), custom ? f.Model : "model");
        if (!custom && model.Language.Length > 0) form.Add(new StringContent(model.Language), "language");
        if (job.Terms.Length > 0 && (!custom || f.Hints.Length > 0))
            form.Add(new StringContent(string.Join("、", job.Terms)), custom ? f.Hints : "prompt");
        using var doc = await transport.Post(job.Plan, form, ct).ConfigureAwait(false);
        return Transport.Mapped(doc.RootElement, custom ? f : new Mapping());
    }

    private sealed class WavePart(AudioTape tape) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = tape.Bytes + 44; return true; }
        protected override Task SerializeToStreamAsync(Stream target, TransportContext? context)
            => SerializeToStreamAsync(target, context, default);
        protected override async Task SerializeToStreamAsync(Stream target, TransportContext? context, CancellationToken ct)
        {
            await target.WriteAsync(tape.WaveHeader(), ct).ConfigureAwait(false);
            foreach (var frame in tape.Saved()) await target.WriteAsync(frame,ct).ConfigureAwait(false);
        }
    }
    public Task Release() => local.Release();
    public void Dispose() => local.Dispose();
}
