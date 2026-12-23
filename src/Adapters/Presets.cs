using InputAssistant.Core;

namespace InputAssistant.Adapters;

public sealed record Preset(string Title, Protocol Protocol, string Address = "", Auth Auth = Auth.None,
    string Header = "", string Model = "", bool Exact = false, string Resource = "", string Result = "/text")
{
    public static readonly Preset[] All =
    [
        new("自定义 · Chat Completions", Protocol.Chat, Auth: Auth.Bearer),
        new("自定义 · JSON 映射", Protocol.CustomText, Exact:true, Result:"/result/draft"),
        new("本机 · GGUF 文件", Protocol.Gguf),
        new("本机服务 · Ollama", Protocol.Chat, "http://127.0.0.1:11434/v1"),
        new("本机服务 · LM Studio", Protocol.Chat, "http://127.0.0.1:1234/v1"),
        new("OpenAI · Chat", Protocol.Chat, "https://api.openai.com/v1", Auth.Bearer),
        new("OpenAI · Responses", Protocol.Responses, "https://api.openai.com/v1", Auth.Bearer),
        new("Claude · Messages", Protocol.Messages, "https://api.anthropic.com/v1", Auth.Header, "x-api-key"),
        new("DeepSeek", Protocol.Chat, "https://api.deepseek.com/v1", Auth.Bearer),
        new("阿里云百炼 · 北京", Protocol.Chat, "https://{WorkspaceId}.cn-beijing.maas.aliyuncs.com/compatible-mode/v1", Auth.Bearer),
        new("火山方舟", Protocol.Chat, "https://ark.cn-beijing.volces.com/api/v3", Auth.Bearer),
        new("Gemini · Chat", Protocol.Chat, "https://generativelanguage.googleapis.com/v1beta/openai", Auth.Bearer),
        new("Azure OpenAI v1", Protocol.Chat, "https://{resource}.openai.azure.com/openai/v1", Auth.Header, "api-key"),
        new("自定义 · 音频文件", Protocol.CustomSpeech, Exact:true, Result:"/data/text"),
        new("本机 · Zipformer 文件夹", Protocol.Zipformer),
        new("本机服务 · whisper.cpp", Protocol.CustomSpeech, "http://127.0.0.1:8080/inference", Exact:true),
        new("OpenAI 兼容 · 文件转写", Protocol.Transcriptions, "https://api.openai.com/v1", Auth.Bearer,
            Model:"whisper-1"),
        new("OpenAI · Realtime", Protocol.Realtime, "wss://api.openai.com/v1/realtime?intent=transcription", Auth.Bearer,
            Model:"gpt-live-transcribe", Exact:true),
        new("阿里云百炼 · 实时转写", Protocol.BailianStream, "wss://{WorkspaceId}.cn-beijing.maas.aliyuncs.com/api-ws/v1/inference",
            Auth.Bearer, Model:"qwen-audio-3.1-asr-flash-streaming", Exact:true),
        new("豆包语音 · 流式 v3", Protocol.DoubaoStream, "wss://openspeech.bytedance.com/api/v3/sauc/bigmodel_async",
            Auth.Header, "X-Api-Key", "bigmodel", true, "volc.bigasr.sauc.duration"),
        new("DeepL · Free", Protocol.DeepL, "https://api-free.deepl.com/v2/translate", Auth.DeepL, Exact:true),
        new("DeepL · Pro", Protocol.DeepL, "https://api.deepl.com/v2/translate", Auth.DeepL, Exact:true),
        new("自定义 · 翻译 JSON", Protocol.CustomTranslation, Exact:true, Result:"/translatedText")
    ];
}
