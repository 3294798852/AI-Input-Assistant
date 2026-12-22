using System.Runtime.InteropServices;
using InputAssistant.Core;
using SherpaOnnx;

namespace InputAssistant.Adapters.Speech;

internal sealed class Zipformer : IDisposable
{
    private readonly SemaphoreSlim gate = new(1,1);
    private nint model;
    private string? folder;

    private void Load(string path)
    {
        if (folder == path && model != 0) return;
        if (!Directory.Exists(path)) throw new AssistantException("找不到 Zipformer 模型文件夹。");
        string Select(string stem)
        {
            string[] files = Directory.GetFiles(path, stem + "*.onnx");
            if (files.Length == 0) throw new AssistantException($"模型文件夹缺少 {stem}*.onnx。");
            if (files.Length == 1) return files[0];
            string[] quantized = files.Where(f => f.EndsWith(".int8.onnx",StringComparison.OrdinalIgnoreCase)).ToArray();
            if (quantized.Length == 1) return quantized[0];
            throw new AssistantException($"存在多组 {stem}，请选择只含一组模型的文件夹。");
        }
        var config = new OnlineRecognizerConfig();
        config.FeatConfig.SampleRate = 16000;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Transducer.Encoder = Select("encoder");
        config.ModelConfig.Transducer.Decoder = Select("decoder");
        config.ModelConfig.Transducer.Joiner = Select("joiner");
        config.ModelConfig.Tokens = Path.Combine(path,"tokens.txt");
        if (!File.Exists(config.ModelConfig.Tokens)) throw new AssistantException("缺少 tokens.txt。");
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2,1,4);
        config.DecodingMethod = "greedy_search";
        config.EnableEndpoint = 0;
        Unload();
        model = SherpaOnnxCreateOnlineRecognizer(ref config);
        if (model == 0) throw new AssistantException("无法载入 Zipformer，请核对流式模型与词表。");
        folder = path;
    }

    public async Task<string> Decode(SpeechJob job, AudioTape tape, IProgress<string>? captions, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Load(job.Plan.Model.Model);
            token.ThrowIfCancellationRequested();
            nint ptr = SherpaOnnxCreateOnlineStream(model);
            if (ptr == 0) throw new AssistantException("本机语音流创建失败。");
            using var stream = new OnlineStream(ptr);
            var block = new float[tape.Rate / 10];
            string last = "";
            void Drain()
            {
                while (SherpaOnnxIsOnlineStreamReady(model, ptr) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    SherpaOnnxDecodeOnlineStream(model,ptr);
                }
            }
            await foreach (var audio in tape.Read(token).ConfigureAwait(false))
            {
                var pcm = MemoryMarshal.Cast<byte,short>(audio.Span);
                float[] samples = pcm.Length == block.Length ? block : new float[pcm.Length];
                for (int i = 0; i < samples.Length; ++i) samples[i] = pcm[i] / 32768f;
                stream.AcceptWaveform(tape.Rate, samples);
                Drain();
                if (captions == null) continue;
                var text = Result(ptr);
                if (text != last) { last = text; captions.Report(text); }
            }
            // Supply endpoint context for the streaming encoder. These zeros are never saved or uploaded.
            stream.AcceptWaveform(tape.Rate, new float[tape.Rate * 2 / 3]);
            stream.InputFinished();
            Drain();
            return Result(ptr);
        }
        catch (Exception e) when (e is BadImageFormatException or DllNotFoundException or EntryPointNotFoundException)
        { throw new AssistantException("缺少兼容的 Windows x64 sherpa-onnx 或 ONNX Runtime。"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new AssistantException("本机模型文件无法读取。"); }
        finally { gate.Release(); }
    }

    private string Result(nint ptr)
    {
        var result = SherpaOnnxGetOnlineStreamResult(model, ptr);
        if (result == 0) throw new AssistantException("本机识别器未返回结果。");
        try { return new OnlineRecognizerResult(result).Text; }
        finally { SherpaOnnxDestroyOnlineRecognizerResult(result); }
    }
    private void Unload()
    {
        if (model == 0) return;
        SherpaOnnxDestroyOnlineRecognizer(model);
        model = 0;
        folder = null;
    }
    public async Task Release()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try { Unload(); } finally { gate.Release(); }
    }
    public void Dispose() { gate.Wait(); try { Unload(); } finally { gate.Release(); } }

    // The shipped .NET wrapper does not expose recognizer initialization failure.
    // Check its native handle before creating a stream, using the package's exact config layout.
    private const string Library = "sherpa-onnx-c-api";
    [DllImport(Library)] private static extern nint SherpaOnnxCreateOnlineRecognizer(ref OnlineRecognizerConfig config);
    [DllImport(Library)] private static extern void SherpaOnnxDestroyOnlineRecognizer(nint model);
    [DllImport(Library)] private static extern nint SherpaOnnxCreateOnlineStream(nint model);
    [DllImport(Library)] private static extern int SherpaOnnxIsOnlineStreamReady(nint model,nint stream);
    [DllImport(Library)] private static extern void SherpaOnnxDecodeOnlineStream(nint model,nint stream);
    [DllImport(Library)] private static extern nint SherpaOnnxGetOnlineStreamResult(nint model,nint stream);
    [DllImport(Library)] private static extern void SherpaOnnxDestroyOnlineRecognizerResult(nint result);
}
