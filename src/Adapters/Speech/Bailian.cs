using System.Text.Json;
using InputAssistant.Core;

namespace InputAssistant.Adapters.Speech;

internal sealed class Bailian(SpeechJob job, IProgress<string>? caption) : StreamProtocol(job, caption)
{
    internal string Id { get; } = Guid.NewGuid().ToString("N");
    private readonly SortedDictionary<int,(string Text, bool Done)> sentences = [];
    private object Header(string action) => new { action, task_id=Id, streaming="duplex" };
    public override Packet Start()
    {
        Dictionary<string,object> options = new() { ["format"]="pcm", ["sample_rate"]=Job.Rate };
        if (Job.Terms.Length > 0) options["vocabulary"] = Job.Terms.Distinct().ToDictionary(x=>x,_=>3);
        if (Job.Plan.Model.Language.Length > 0) options["language_hints"] = new[] { Job.Plan.Model.Language };
        return Packet.Json(new { header=Header("run-task"), payload = new { task_group="audio", task="asr",
            function="recognition",model=Job.Plan.Model.Model,parameters=options,input=new{} } });
    }
    public override Packet End() => Packet.Json(new {header=Header("finish-task"), payload = new{input=new{}}});
    private string? Event(JsonElement data)
    {
        var header = data.GetProperty("header");
        if (header.GetProperty("task_id").GetString() != Id) throw Incomplete();
        return header.GetProperty("event").GetString();
    }
    public override void Handshake(JsonElement data, bool initial)
    {
        if (Event(data) != "task-started") throw new AssistantException("百炼未开启任务，请检查模型与认证。");
    }
    public override string? Receive(JsonElement data)
    {
        switch (Event(data))
        {
            case "task-failed": throw new AssistantException("百炼任务失败，未收到完整终稿。");
            case "task-finished":
                if (sentences.Count == 0 || sentences.First().Key != 1 || sentences.Last().Key != sentences.Count ||
                    sentences.Values.Any(x => !x.Done)) throw Incomplete();
                return string.Concat(sentences.Values.Select(x => x.Text));
            case "result-generated":
                var sentence = data.GetProperty("payload").GetProperty("output").GetProperty("sentence");
                if (sentence.TryGetProperty("heartbeat",out var pulse) && pulse.GetBoolean()) return null;
                int id = sentence.GetProperty("sentence_id").GetInt32();
                var text = sentence.GetProperty("text").GetString() ?? "";
                bool done = sentence.GetProperty("sentence_end").GetBoolean();
                if (id <= 0) throw Incomplete();
                if (sentences.TryGetValue(id,out var prior) && prior.Done)
                {
                    if (done && prior.Text != text) throw Incomplete();
                    return null;
                }
                sentences[id] = (text, done);
                Caption?.Report(string.Concat(sentences.Values.Select(x=>x.Text)));
                return null;
            default: return null;
        }
    }
}
