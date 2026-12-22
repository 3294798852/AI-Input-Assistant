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
            using var body = await JsonDocument.ParseAsync(context.Request.Body);
            var messages = body.RootElement.GetProperty("messages");
            using var task = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
            var input = task.RootElement;
            if (input.GetProperty("source").GetString() != "项目暂定周二交付 v2.1。" ||
                input.GetProperty("instruction").GetString() != "把周二改为周四，其余原样保留。")
            { context.Response.StatusCode = 400; return; }
            await context.Response.WriteAsJsonAsync(new { choices = new[] {
                new { finish_reason = "stop", message = new { content = "项目暂定周四交付 v2.1。" } } } });
        });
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
