using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json;
using InputAssistant.Adapters;
using InputAssistant.Adapters.Speech;
using InputAssistant.Adapters.Storage;
using InputAssistant.Adapters.Text;
using InputAssistant.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    // A child with the same command-line contract as the local host, with no model or cloud calls.
    private static async Task<int> LocalFixture(string[] args)
    {
        string Arg(string name) => args[Array.IndexOf(args,name)+1];
        string? key=Environment.GetEnvironmentVariable("LLAMA_API_KEY");
        if (Arg("--host")!="127.0.0.1" || !args.Contains("--no-webui") || string.IsNullOrWhiteSpace(key) ||
            Path.GetFileName(Arg("--model"))!="synthetic.gguf") return 2;
        var builder=WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o=>o.Listen(IPAddress.Loopback,int.Parse(Arg("--port"))));
        await using var server=builder.Build();
        server.MapGet("/health",()=>Results.Ok());
        server.MapPost("/v1/chat/completions",async (HttpContext c)=>
        {
            if (c.Request.Headers.Authorization!="Bearer "+key) return Results.Unauthorized();
            using var request=await JsonDocument.ParseAsync(c.Request.Body);
            if (request.RootElement.GetProperty("model").GetString()!="input-assistant") return Results.BadRequest();
            return Results.Json(new{choices=new[]{new{finish_reason="stop",message=new{content="受控进程 "+Environment.ProcessId}}}});
        });
        await server.RunAsync();
        return 0;
    }

    private static async Task<int> Lifecycle()
    {
        string path=Path.Combine(Path.GetTempPath(),"InputAssistant-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        string model=Path.Combine(path,"synthetic.gguf");
        await File.WriteAllTextAsync(model,"Controlled host fixture only");
        using var transport=new Transport(new WindowsCredentials());
        using var local=new LocalRuntime();
        var editor=new TextBackend(transport,local);
        var c=new Connection(Guid.NewGuid(),"");
        var config=new ModelConfig(Guid.NewGuid(),"fixture",c.Id,Protocol.Gguf,model)
        { Runtime=Path.Combine(AppContext.BaseDirectory,"InputAssistant.HostChecks.exe"), TimeoutSeconds=20 };
        var request=new Draft("请列出三种原因，先别改代码").Prepare(EditKind.Clean,new("",RequirementOrigin.Shortcut));
        try
        {
            var plan=Plan.Create(config,c,true);
            var start=Stopwatch.StartNew();
            string first=(await editor.Edit(plan,request,default)).Text;
            long cold=start.ElapsedMilliseconds;
            start.Restart();
            var second=await editor.Edit(plan,request,default);
            Check(first==second.Text && first.StartsWith("受控进程 ",StringComparison.Ordinal),
                $"B10 fixture only · reusable offline process cold {cold} ms, hot {start.ElapsedMilliseconds} ms");
            using var child=Process.GetProcessById(int.Parse(first.Split(' ')[1]));
            await local.Release();
            Check(child.HasExited,"B11 released only our child");
            File.Delete(model);
            try { await editor.Edit(plan,request,default); return 2; }
            catch (AssistantException err) { Check(err.Message.Contains("GGUF"),"B11 missing model rejected before use"); }
        }
        finally
        {
            if (File.Exists(model)) File.Delete(model);
            Directory.Delete(path);
        }

        await using var endpoint=await Controlled.Start();
        using var speech=new SpeechBackend(transport);
        var job=new SpeechJob(endpoint.Speech(Protocol.CustomSpeech),[]);
        using var process=Process.GetCurrentProcess();
        int handles=0;
        long memory=0;
        var times=new List<double>();
        for (int i=0;i<12;i++)
        {
            var source=new SyntheticInput();
            await using (var turn=new SpeechTurn(job,source,"",speech,()=>{},null))
            {
                await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                if (i%2==0)
                {
                    turn.Cancel();
                    try { await turn.Result; return 3; }
                    catch (OperationCanceledException) { }
                    catch (AssistantException) when (turn.Result.IsFaulted) { }
                }
                else
                {
                    var start=Stopwatch.StartNew();
                    turn.Stop();
                    if ((await turn.Result).Text!=Controlled.Phrase) return 4;
                    if (i>1) times.Add(start.Elapsed.TotalMilliseconds);
                }
            }
            if (i is 3 or 11)
            {
                process.Refresh();
                if (i==3) { handles=process.HandleCount; memory=process.WorkingSet64; }
                else Console.WriteLine($"D06 alternating capture/cancel · handles {handles}→{process.HandleCount}, working set {memory/1048576.0:F1}→{process.WorkingSet64/1048576.0:F1} MiB");
            }
        }
        Console.WriteLine($"B12 stop-to-final loopback n={times.Count}, median {times.Order().ElementAt(times.Count/2):F1} ms, max {times.Max():F1} ms");
        return 0;
    }
}
