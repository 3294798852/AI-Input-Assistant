using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace InputAssistant.HostChecks;

internal sealed partial class Controlled : IAsyncDisposable
{
    private readonly WebApplication server;
    internal string Address => server.Urls.Single();
    internal int ChatCount;
    internal TaskCompletionSource? ReleaseAnswer { get; set; }
    internal bool RequireTrialKey;
    internal (string Source, string Instruction, string Output) Example { get; set; } =
        ("项目暂定周二交付 v2.1。", "把周二改为周四，其余原样保留。", "项目暂定周四交付 v2.1。");

    private Controlled()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        server = builder.Build();
        AttachSpeech();
        AttachBoundaries();
        server.MapPost("/group/v1/chat/completions", async (HttpContext context) =>
        {
            Interlocked.Increment(ref ChatCount);
            if (RequireTrialKey && context.Request.Headers.Authorization != "Bearer synthetic-trial")
            { context.Response.StatusCode=401; return; }
            using var body = await JsonDocument.ParseAsync(context.Request.Body);
            var messages = body.RootElement.GetProperty("messages");
            using var task = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
            var input = task.RootElement;
            if (input.GetProperty("source").GetString() != Example.Source ||
                input.GetProperty("instruction").GetString() != Example.Instruction)
            { context.Response.StatusCode = 400; return; }
            if (ReleaseAnswer is { } gate) await gate.Task.WaitAsync(context.RequestAborted);
            await context.Response.WriteAsJsonAsync(new { choices = new[] {
                new { finish_reason = "stop", message = new { content = Example.Output } } } });
        });
    }
    // Developer-only fixture. Keep the known replies outside the desktop app.
    internal static async Task<int> Serve()
    {
        await using var fixture = await Start();
        Console.WriteLine($"""
            本机样例服务仅接受固定例句和包内合成音频。关闭控制台后地址失效。
            两项均选“无认证”，模型名填 controlled，勾选本次输入授权。

            文字    自定义 · Chat Completions
            根地址  {fixture.Address}/group/v1

            语音    自定义 · 音频文件
            完整端点  {fixture.Address}/asr/CustomSpeech
            将映射中的 Audio 改为 sound，Result 保持 /data/text。

            在助手中点击“测试当前方案”。按 Enter 停止服务。
            """);
        await Console.In.ReadLineAsync();
        return 0;
    }

    internal static async Task<Controlled> Start()
    {
        var endpoint = new Controlled();
        await endpoint.server.StartAsync();
        return endpoint;
    }
    public async ValueTask DisposeAsync()
    {
        await server.StopAsync();
        await server.DisposeAsync();
    }
}
