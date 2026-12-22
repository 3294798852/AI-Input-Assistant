using System.Text;
using System.Text.Json;
using InputAssistant.Core;

namespace InputAssistant.Adapters.Speech;

internal sealed class Realtime(SpeechJob job, IProgress<string>? caption) : StreamProtocol(job,caption)
{
    private readonly Dictionary<string,string> finished = [];
    private readonly HashSet<string> failed = [];
    private readonly Dictionary<string,StringBuilder> pending = [];
    private string? committed;
    public override bool ServerFirst => true;
    public override Packet Start()
    {
        var transcription = new Dictionary<string,string> { ["model"] = Job.Plan.Model.Model };
        if (Job.Plan.Model.Language.Length > 0) transcription["language"] = Job.Plan.Model.Language;
        if (Job.Terms.Length > 0) transcription["prompt"] = string.Join("、",Job.Terms);
        return Packet.Json(new { type = "session.update", session = new { type = "transcription", audio = new
            { input = new { format = new { type = "audio/pcm", rate = Job.Rate }, transcription, turn_detection = (object?)null } } } });
    }
    public override void Handshake(JsonElement data, bool initial)
    {
        if (data.GetProperty("type").GetString() != (initial ? "session.created" : "session.updated"))
            throw new AssistantException("实时转写服务没有确认会话参数。");
    }
    public override Packet Frame(ReadOnlyMemory<byte> pcm, bool last) =>
        Packet.Json(new {type="input_audio_buffer.append", audio = Convert.ToBase64String(pcm.Span)});
    public override Packet End() => Packet.Json(new {type="input_audio_buffer.commit"});

    public override string? Receive(JsonElement data)
    {
        string? type = data.GetProperty("type").GetString();
        if (type == "error") throw new AssistantException("实时转写服务返回错误。");
        if (type is not ("input_audio_buffer.committed" or "conversation.item.input_audio_transcription.delta" or
            "conversation.item.input_audio_transcription.failed" or "conversation.item.input_audio_transcription.completed"))
            return null;
        var id = data.GetProperty("item_id").GetString();
        if (string.IsNullOrWhiteSpace(id)) throw Incomplete();
        if (type == "input_audio_buffer.committed")
        {
            if (committed != null && committed != id) throw Incomplete();
            committed = id;
        }
        else if (type == "conversation.item.input_audio_transcription.failed") failed.Add(id);
        else if (type == "conversation.item.input_audio_transcription.delta")
        {
            if (!pending.TryGetValue(id, out var text)) pending[id] = text = new();
            text.Append(data.GetProperty("delta").GetString());
            if (committed == id || committed == null && pending.Count == 1) Caption?.Report(text.ToString());
        }
        else
        {
            var final = data.GetProperty("transcript").GetString() ?? "";
            if (finished.TryGetValue(id, out var prior) && prior != final) throw Incomplete();
            finished[id] = final;
        }
        if (committed == null) return null;
        if (failed.Contains(committed)) throw Incomplete();
        return finished.GetValueOrDefault(committed);
    }
}
