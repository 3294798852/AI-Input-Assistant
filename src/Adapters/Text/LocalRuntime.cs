using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using InputAssistant.Core;

namespace InputAssistant.Adapters.Text;

// Only owns the child started here. A user's pre-existing HTTP service uses a normal Chat profile.
public sealed class LocalRuntime : IDisposable
{
    public const string Bundled = @"runtime\llama-server.exe";
    public static string BundledPath => Path.Combine(AppContext.BaseDirectory, Bundled);
    private readonly SemaphoreSlim gate = new(1);
    private readonly HttpClient health = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    private Process? child;
    private string? key;
    private Uri? endpoint;
    private (string,string) loaded;

    internal async Task<T> Use<T>(ModelConfig model, Func<Uri,string,Task<T>> action, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (child is not { HasExited: false } || loaded != (model.Runtime, model.Model))
            {
                Stop();
                try { await Start(model, token).ConfigureAwait(false); }
                catch { Stop(); throw; }
            }
            return await action(endpoint!, key!).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private async Task Start(ModelConfig config, CancellationToken token)
    {
        string executable = config.Runtime == Bundled ? BundledPath : config.Runtime;
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new AssistantException("找不到本机 llama-server.exe，请在设置中选择运行库。");
        if (!File.Exists(config.Model) || !config.Model.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase))
            throw new AssistantException("未找到 GGUF 模型文件，请重新选择。");
        int port;
        using (var local = new TcpListener(IPAddress.Loopback, 0))
        {
            local.Start();
            port = ((IPEndPoint)local.LocalEndpoint).Port;
        }
        endpoint = new($"http://127.0.0.1:{port}/v1/chat/completions");
        key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)!,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment.Clear();
        foreach (string name in new[] { "SystemRoot","TEMP","TMP","PATH","LOCALAPPDATA","USERPROFILE","DOTNET_ROOT" })
            start.Environment[name] = Environment.GetEnvironmentVariable(name);
        start.Environment["LLAMA_API_KEY"] = key;
        foreach (string item in new[] { "--model", Path.GetFullPath(config.Model), "--alias", "input-assistant",
                     "--offline", "--host", "127.0.0.1", "--port", port.ToString(), "--no-webui", "-ngl", "0" })
            start.ArgumentList.Add(item);
        try { child = Process.Start(start); }
        catch (System.ComponentModel.Win32Exception) { throw new AssistantException("运行库启动失败，请检查文件与依赖。"); }
        if (child == null) throw new AssistantException("运行库没有启动。");
        _ = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        _ = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var ready = new Uri(endpoint, "/health");
        while (!child.HasExited)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var response = await health.GetAsync(ready, token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.OK && !child.HasExited)
                {
                    loaded = (config.Runtime, config.Model);
                    return;
                }
            }
            catch (HttpRequestException) { /* Model loading. */ }
            await Task.Delay(150, token).ConfigureAwait(false);
        }
        throw new AssistantException($"本机服务加载失败（退出码 {child.ExitCode}），请检查模型格式、依赖和内存。");
    }

    private void Stop()
    {
        if (child == null) return;
        try { if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(2000); } }
        catch (InvalidOperationException) { /* Already exited. */ }
        finally { child.Dispose(); child = null; key = null; endpoint = null; }
    }
    public async Task Release()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try { Stop(); } finally { gate.Release(); }
    }
    public void Dispose() { Stop(); health.Dispose(); }
}
