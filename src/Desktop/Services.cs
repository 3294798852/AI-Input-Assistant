using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InputAssistant.Adapters;
using InputAssistant.Adapters.Storage;
using InputAssistant.Adapters.Speech;
using InputAssistant.Adapters.Text;
using InputAssistant.Core;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

internal sealed partial class Services : IDisposable
{
    private readonly LocalStore store;
    private readonly LocalRuntime local = new();
    private readonly Transport transport;
    public Settings Settings { get; }
    public MemoryBook Book { get; }
    public Preferences Options => Settings.Current;
    public ITextBackend Editor { get; }
    public SpeechBackend Speech { get; }
    public IAudioInput Input { get; init; } = new Microphone();

    internal sealed record Work(Plan Plan,EditRequest Request,References References,string Original);

    internal Work Prepare(Draft draft,EditKind kind,Requirement instruction,Plan plan,MemoryContext context,
        HashSet<Guid>? ignore=null)
    {
        var request=draft.Prepare(kind,instruction);
        var refs=Book.Index(context).Lookup(request.Source,string.Join("\n",request.Instructions.Select(r=>r.Text)),ignore);
        return new(plan,request with { Hints=refs.ForEditor(plan,Options) },refs,draft.Original);
    }

    internal async Task<(Candidate Candidate,Review Review)> Generate(Work work,CancellationToken token)
    {
        var answer=await Editor.Edit(work.Plan,work.Request,token);
        token.ThrowIfCancellationRequested();
        var review=await Task.Run(()=>Intent.Check(work.Request,answer,work.Original),token);
        token.ThrowIfCancellationRequested();
        return (answer,review with { Warnings=[..review.Warnings,..work.References.CheckTerms(answer.Text)] });
    }

    public Services(string? directory = null)
    {
        store = new LocalStore(directory);
        var credentials = new WindowsCredentials();
        Settings = new Settings(store, credentials);
        Book = new MemoryBook(store);
        transport = new Transport(credentials);
        Editor = new TextBackend(transport, local);
        Speech = new SpeechBackend(transport);
        Settings.Changed += (before, next) =>
        {
            if (Changed(Lane.Text)) _ = Task.Run(local.Release);
            if (Changed(Lane.Speech)) _ = Task.Run(Speech.Release);
            bool Changed(Lane lane)
            {
                var oldModel=Array.Find(before.Models,m=>m.Id==before.Active(lane));
                var newModel=Array.Find(next.Models,m=>m.Id==next.Active(lane));
                return oldModel?.Id!=newModel?.Id || oldModel?.Model!=newModel?.Model || oldModel?.Runtime!=newModel?.Runtime;
            }
        };
    }

    internal Task<(string Text,Review Review)> Translate(Plan plan,string source,TranslationOptions options,
        CancellationToken token,Transport? preview=null) => Task.Run(async () =>
    {
        var job=new TranslationJob(source,options);
        var editor=preview==null ? Editor : new TextBackend(preview,local);
        var backend=new TranslationBackend(preview ?? transport,editor);
        token.ThrowIfCancellationRequested();
        var answer=await backend.Translate(plan,job,token);
        token.ThrowIfCancellationRequested();
        return job.Finish(answer);
    },token);

    public async Task<string> Probe(Plan plan, CancellationToken token, string? unsavedKey = null,
        TranslationOptions? translation = null)
    {
        using var preview = unsavedKey == null ? null : Transport.Preview(plan.Connection.Credential!.Value,unsavedKey);
        if (translation!=null)
        {
            var sample=translation.Sample();
            var (text,_)=await Translate(plan,sample,translation,token,preview);
            if (text==sample) throw new AssistantException("服务返回了原句，请检查翻译方向与服务设置。");
            return text;
        }
        if (plan.Model.Protocol.Lane() == Lane.Speech)
        {
            var job = new SpeechJob(plan, []);
            using var tape = new AudioTape(job);
            tape.Append(Synthetic(job.Rate));
            tape.Finish();
            using var speech = preview == null ? null : new SpeechBackend(preview);
            var value = await Task.Run(() => (speech ?? Speech).Recognize(job, tape, null, token),token);
            if (!value.Text.Contains("蓝图",StringComparison.Ordinal))
                throw new AssistantException("已得到转写，但未保留“蓝图”。结果为“" + value.Text + "”");
            return value.Text;
        }
        var request = new Draft("项目暂定周二交付 v2.1。").Prepare(EditKind.Edit,
            new("把周二改为周四，其余原样保留。", RequirementOrigin.Shortcut));
        var editor = preview == null ? Editor : new TextBackend(preview,local);
        var result = await editor.Edit(plan, request, token);
        if (result.Text != "项目暂定周四交付 v2.1。")
            throw new AssistantException("服务可达，例句未按要求完成。返回稿为“" + result.Text + "”");
        return result.Text;
    }

    internal static byte[] Synthetic(int rate)
    {
        using var sample = typeof(Services).Assembly.GetManifestResourceStream("InputAssistant.Sample")!;
        var pcm = new byte[sample.Length];
        sample.ReadExactly(pcm);
        if (rate == 16000) return pcm;
        var input = System.Runtime.InteropServices.MemoryMarshal.Cast<byte,short>(pcm);
        var bytes = new byte[input.Length * 3];
        var output = System.Runtime.InteropServices.MemoryMarshal.Cast<byte,short>(bytes.AsSpan());
        for (int i=0; i<output.Length; i++)
        {
            int k = 2 * i / 3, f = 2 * i % 3;
            output[i] = (short)((input[k]*(3-f)+input[Math.Min(k+1,input.Length-1)]*f)/3);
        }
        return bytes;
    }

    public void Dispose()
    {
        Speech.Dispose();
        local.Dispose();
        transport.Dispose();
        store.Dispose();
    }
}
