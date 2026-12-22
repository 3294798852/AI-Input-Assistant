using System.Text.Json;
using InputAssistant.Core;
using InputAssistant.Desktop;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InputAssistant.HostChecks;

internal sealed partial class Controlled
{
    internal TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool Forwarded;
    internal bool Authorized;
    internal bool ReceivedOnlyAllowed;
    private void AttachBoundaries()
    {
        server.MapPost("/move",(HttpContext ctx)=>
        {
            Authorized=ctx.Request.Headers.Authorization=="Bearer synthetic-probe";
            ctx.Response.Redirect(Address+"/trap",false,true);
        });
        server.MapPost("/trap",()=>{Forwarded=true;return Results.Ok();});
        server.MapPost("/wait",async (HttpContext ctx)=>
        {
            using var request=await JsonDocument.ParseAsync(ctx.Request.Body);
            var data=request.RootElement;
            var words=data.GetProperty("references");
            ReceivedOnlyAllowed=data.GetProperty("source").GetString()=="项目暂定周二交付 v2.1。" &&
                words.GetArrayLength()==1 && words[0].GetProperty("value").GetString()=="获准关系" &&
                !data.GetRawText().Contains("额外背景",StringComparison.Ordinal);
            Started.TrySetResult();
            await Reply.Task.WaitAsync(TimeSpan.FromSeconds(8));
            await ctx.Response.WriteAsJsonAsync(new{text="已过期结果"});
        });
    }
}

internal static partial class Program
{
    private static async Task CheckBoundaries(Services services,App app,Controlled host,string scope)
    {
        Guid id=Guid.NewGuid();
        var c=new Connection(Guid.NewGuid(),host.Address+"/move",true,Auth.Bearer,"",id);
        var m=new ModelConfig(Guid.NewGuid(),"test",c.Id,Protocol.CustomText,"")
            {AllowInput=true,AllowContext=true,Fields=new(){Hints="references"}};
        var before=services.Options;
        var grant=before.SaveModel(m,c) with { Project="甲",ShareMemory=true };
        try
        {
            await services.Settings.Save(before,grant,id,"synthetic-probe");
            try
            {
                await services.Editor.Edit(Plan.Create(m,c,false),new Draft(scope).Prepare(EditKind.Edit,
                    new("整理",RequirementOrigin.Keyboard)),default);
                throw new InvalidOperationException("Unexpected redirect");
            }
            catch (AssistantException ex)
            { Check(ex.Message.Contains("307",StringComparison.Ordinal) && host.Authorized && !host.Forwarded, "B09 HTTP redirect not forwarded"); }
            var receiver = new Connection(Guid.NewGuid(),host.Address+"/wait",true);
            var current = grant.SaveModel(m with {ConnectionId=receiver.Id},receiver);
            await services.Settings.Save(grant,current);
            var item=new Entry(Guid.NewGuid(),MemoryKind.Fact,new(ScopeKind.Project,"甲"),"项目")
                {Value="获准关系",Receivers=[receiver.Id]};
            await services.Book.Save(item);
            await services.Book.Save(item with{Id=Guid.NewGuid(),Key="交付",Value="额外背景",Receivers=[]});
            await services.Book.Save(item with{Id=Guid.NewGuid(),Key="周二",Scope=new(ScopeKind.Project,"乙"),Value="额外背景"});
            await app.OnAction(UserAction.Edit);
            var panel=(DraftWindow)app.MainWindow;
            panel.Instruction.Text="整理";
            Click(panel.Generate);
            await host.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(host.ReceivedOnlyAllowed,"D02 B08 only authorized matching entry delivered");
            await services.Book.Remove(item.Id);
            host.Reply.TrySetResult();
            await Until(()=>!panel.Busy);
            Check(panel.Body.Text==scope && panel.Instruction.Text=="整理" && panel.History.Visibility!=System.Windows.Visibility.Visible,
                "D04 late answer discarded on revocation");
            panel.Close();
        }
        finally
        {
            host.Reply.TrySetResult();
            if (services.Options.Connections.Any(x=>x.Credential==id))
                await services.Settings.Save(services.Options,before);
        }
    }
}
