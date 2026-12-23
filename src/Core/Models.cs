using System.Text.RegularExpressions;

namespace InputAssistant.Core;

public enum Lane { Text, Speech, Translation }
public enum Protocol
{
    Chat, Responses, Messages, CustomText, Gguf,
    Transcriptions, CustomSpeech, Realtime, BailianStream, DoubaoStream, Zipformer,
    DeepL, CustomTranslation
}
public enum Auth { None, Bearer, Header, DoubaoLegacy, DeepL }
public enum OutputShape { Text, Json, Schema }

public sealed class AssistantException(string message) : Exception(message);

public sealed record Connection(Guid Id, string Address, bool Exact = false, Auth Auth = Auth.None,
    string Header = "", Guid? Credential = null, string AuxiliaryId = "")
{
    public bool AllowPlaintext { get; init; }
    public static bool NeedsPlaintextConsent(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && !uri.IsLoopback && uri.Scheme is "http" or "ws";
    public bool SameReceiver(Connection next) => Address == next.Address && Exact == next.Exact &&
        AllowPlaintext == next.AllowPlaintext &&
        Auth == next.Auth && Header == next.Header && AuxiliaryId == next.AuxiliaryId;

    public Uri Resolve(Protocol protocol)
    {
        if (!Uri.TryCreate(Address.Trim(), UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0 || Regex.IsMatch(uri.Query, @"(?i)(?:[?&])(?:key|token|api[-_]?key|access_token|authorization)="))
            throw new AssistantException("请填写有效的服务地址，密钥请单独保存。");
        bool stream = protocol.Streaming();
        if (uri.Scheme != (stream ? "wss" : "https"))
        {
            if (uri.Scheme != (stream ? "ws" : "http"))
                throw new AssistantException(stream ? "实时服务请填写 WSS 或 WS 地址。" : "请填写 HTTPS 或 HTTP 地址。");
            if (!uri.IsLoopback && !AllowPlaintext)
                throw new AssistantException("建议使用加密连接。自建明文服务须单独确认风险。");
        }
        if (Auth == Auth.Header && (!Regex.IsMatch(Header, "^[A-Za-z0-9_-]+$") ||
            Header.ToUpperInvariant() is "HOST" or "CONTENT-LENGTH" or "TRANSFER-ENCODING" or "CONNECTION" or "COOKIE"))
            throw new AssistantException("请填写有效的认证请求头名。");
        if (Auth == Auth.DoubaoLegacy && (protocol != Protocol.DoubaoStream || string.IsNullOrWhiteSpace(AuxiliaryId)))
            throw new AssistantException("双头认证需要豆包应用 ID。");
        if ((Auth == Auth.DeepL) != (protocol == Protocol.DeepL))
            throw new AssistantException("DeepL 翻译请使用专用密钥认证。");
        string path = Exact ? "" : protocol switch
        {
            Protocol.Chat => "/chat/completions",
            Protocol.Responses => "/responses",
            Protocol.Messages => "/messages",
            Protocol.Transcriptions => "/audio/transcriptions",
            Protocol.Realtime => "/realtime",
            _ => ""
        };
        if (path.Length == 0) return uri;
        var builder = new UriBuilder(uri) { Path = uri.AbsolutePath.TrimEnd('/') + path };
        return builder.Uri;
    }
}

public sealed record Mapping
{
    public string Task { get; init; } = "task";
    public string Source { get; init; } = "source";
    public string Instruction { get; init; } = "instruction";
    public string Audio { get; init; } = "audio";
    public string Result { get; init; } = "/text";
    public string Error { get; init; } = "/error";
    public string Status { get; init; } = "";
    public string Success { get; init; } = "ok";
    public string Model { get; init; } = "model";
    public string Hints { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? From { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? To { get; init; }
}

public sealed record Verification(DateTimeOffset Time, long Milliseconds, string Mode);

public sealed record ModelConfig(Guid Id, string Name, Guid ConnectionId, Protocol Protocol, string Model)
{
    public bool AllowInput { get; init; }
    public bool AllowTranscript { get; init; }
    public bool AllowTerms { get; init; }
    public bool AllowContext { get; init; }
    public OutputShape Output { get; init; }
    public Mapping Fields { get; init; } = new();
    public int TimeoutSeconds { get; init; } = 90;
    public int OutputLimit { get; init; }
    public int InputByteLimit { get; init; }
    public string Runtime { get; init; } = "";
    public string Resource { get; init; } = "";
    public string Language { get; init; } = "zh";
    public string Version { get; init; } = "2023-06-01";
    public Verification? Tested { get; init; }
}

public static class ProtocolRules
{
    public static Lane Lane(this Protocol p) => p switch
    {
        Protocol.Chat or Protocol.Responses or Protocol.Messages or Protocol.CustomText or Protocol.Gguf => Core.Lane.Text,
        Protocol.DeepL or Protocol.CustomTranslation => Core.Lane.Translation,
        _ => Core.Lane.Speech
    };
    public static bool Managed(this Protocol p) => p is Protocol.Gguf or Protocol.Zipformer;
    public static bool Streaming(this Protocol p) => p is Protocol.Realtime or Protocol.DoubaoStream or Protocol.BailianStream;
}

public sealed record Plan(ModelConfig Model, Connection Connection, Uri? Endpoint)
{
    public string Receiver => Endpoint == null ? "本机模型" : (Endpoint.IsLoopback ? "本机服务" : Endpoint.Host);
    public static Plan Create(ModelConfig m, Connection c, bool offline)
    {
        if (m.ConnectionId != c.Id) throw new AssistantException("模型与接收方不匹配。");
        if (string.IsNullOrWhiteSpace(m.Name)) throw new AssistantException("请输入方案名称。");
        if (m.TimeoutSeconds < 1 || m.TimeoutSeconds > int.MaxValue / 1000 ||
            m.OutputLimit < 0 || m.InputByteLimit < 0)
            throw new AssistantException("超时需为正整数，容量不能为负数。");
        if (offline && !m.Protocol.Managed()) throw new AssistantException("仅本机模式只允许直接载入模型文件。");
        if (!m.Protocol.Managed() && !m.AllowInput) throw new AssistantException("请先授权此接收方处理本次输入。");
        if (m.Protocol.Lane()!=Lane.Translation && m.Protocol is not (Protocol.CustomText or Protocol.CustomSpeech or Protocol.DoubaoStream)
            && string.IsNullOrWhiteSpace(m.Model)) throw new AssistantException("请填写模型、部署名或模型文件路径。");
        if (m.Protocol == Protocol.Gguf && string.IsNullOrWhiteSpace(m.Runtime))
            throw new AssistantException("请选择本机 llama-server.exe。");
        if (m.Protocol == Protocol.DoubaoStream && string.IsNullOrWhiteSpace(m.Resource))
            throw new AssistantException("请填写语音资源 ID。");
        if (m.Protocol is Protocol.CustomSpeech or Protocol.CustomText or Protocol.CustomTranslation)
        {
            var f = m.Fields;
            string[] required = m.Protocol switch
            {
                Protocol.CustomSpeech => [f.Audio],
                Protocol.CustomTranslation => [f.Source, f.From ?? "", f.To ?? ""],
                _ => [f.Task, f.Source, f.Instruction]
            };
            string[] names = m.Protocol == Protocol.CustomTranslation ? required :
                [.. required, .. new[] { f.Model, f.Hints }.Where(x => x.Length > 0)];
            if (names.Any(x => !Regex.IsMatch(x, @"^[\w.-]+$")) || names.Distinct().Count() != names.Length ||
                !f.Result.StartsWith('/') || new[] { f.Error, f.Status }.Any(x => x.Length > 0 && !x.StartsWith('/')))
                throw new AssistantException("自定义字段应彼此不同，响应路径应为 / 开头的 JSON Pointer。");
        }
        return new(m, c, m.Protocol.Managed() ? null : c.Resolve(m.Protocol));
    }
}

public enum BarTheme { System, Light, Dark }
public enum BarSize { Small, Medium, Large }

public sealed record Preferences
{
    public Connection[] Connections { get; init; } = [];
    public ModelConfig[] Models { get; init; } = [];
    public Guid? Editor { get; init; }
    public Guid? Recognizer { get; init; }
    public Guid? Translator { get; init; }
    public TranslationOptions Translation { get; init; } = new();
    public bool Offline { get; init; }
    public string Project { get; init; } = "";
    public string[] Projects { get; init; } = [];
    public Dictionary<string,string> AppProjects { get; init; } = new();
    public bool ShareMemory { get; init; }
    public MemoryKind[] LearnKinds { get; init; } = [MemoryKind.Term,MemoryKind.Style,MemoryKind.Fact];
    public MemoryContext Context(string app) => new(Project.Length > 0 ? Project :
        AppProjects.GetValueOrDefault(app.ToUpperInvariant(),"") ,app);
    public bool Learn { get; init; }
    public bool ObserveCorrections { get; init; }
    public bool HoldToSpeak { get; init; }
    public bool Preview { get; init; }
    public bool InlineIntroduced { get; init; }
    public bool CleanSpeech { get; init; } = true;
    public string Device { get; init; } = "";
    public char EditKey { get; init; } = 'E';
    public char SpeakKey { get; init; } = 'D';
    public char? TranslateKey { get; init; } = 'T';
    public char? SnippetKey { get; init; } = 'S';
    public bool ShowToolbar { get; init; } = true;
    public BarTheme ToolbarTheme { get; init; } = BarTheme.System;
    public BarSize ToolbarSize { get; init; } = BarSize.Small;
    public bool ToolbarIconsOnly { get; init; }
    public bool SuggestSnippets { get; init; } = true;
    public bool AllowTemporaryPaste { get; init; }
    public int FirstCandidateKey { get; init; } = 1;
    public string[] HiddenToolbarApps { get; init; } = [];
    public string[] NoSuggestionApps { get; init; } = [];
    public Guid? Active(Lane lane) => lane switch
    {
        Lane.Text => Editor, Lane.Speech => Recognizer, Lane.Translation => Translator,
        _ => throw new ArgumentOutOfRangeException(nameof(lane))
    };
    public Preferences Select(Lane lane, Guid? id) => lane switch
    {
        Lane.Text => this with { Editor=id },
        Lane.Speech => this with { Recognizer=id },
        Lane.Translation => this with { Translator=id, Translation=Translation with { UseTextModel=false } },
        _ => throw new ArgumentOutOfRangeException(nameof(lane))
    };
    public Plan? Resolve(Lane lane)
    {
        if (lane==Lane.Translation && Translation.UseTextModel) lane=Lane.Text;
        if (Active(lane) is not Guid id) return null;
        var m = Models.SingleOrDefault(x => x.Id == id && x.Protocol.Lane() == lane);
        var c = Connections.SingleOrDefault(x => x.Id == m?.ConnectionId);
        if (m == null || c == null) throw new AssistantException("方案引用的模型或接收方已移除。");
        return Plan.Create(m, c, Offline);
    }
    public Preferences Remove(Guid id)
    {
        var models = Models.Where(x => x.Id != id).ToArray();
        return this with { Models = models, Connections = Connections.Where(c => models.Any(m => m.ConnectionId == c.Id)).ToArray(),
            Editor = Editor == id ? null : Editor, Recognizer = Recognizer == id ? null : Recognizer,
            Translator = Translator == id ? null : Translator };
    }
    public Preferences SaveModel(ModelConfig model, Connection connection)
    {
        var old = Connections.SingleOrDefault(c => c.Id == connection.Id);
        if (old != null && !old.SameReceiver(connection))
            throw new AssistantException("目的地或鉴权方式变更，请新建连接并重新授权。");
        var models = Models.Where(x => x.Id != model.Id).Append(model).ToArray();
        return (this with { Models = models, Connections = Connections.Where(c => c.Id != connection.Id &&
            models.Any(m => m.ConnectionId == c.Id)).Append(connection).ToArray() }).Select(model.Protocol.Lane(), model.Id);
    }
}

public interface ICredentials
{
    string Get(Guid id);
    void Put(Guid id, string secret);
    void Delete(Guid id);
}
