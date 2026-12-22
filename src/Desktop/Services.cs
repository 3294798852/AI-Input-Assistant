using System;
using System.Threading;
using System.Threading.Tasks;
using InputAssistant.Adapters;
using InputAssistant.Adapters.Storage;
using InputAssistant.Adapters.Text;
using InputAssistant.Core;

namespace InputAssistant.Desktop;

internal sealed partial class Services : IDisposable
{
    private readonly LocalStore store;
    private readonly LocalRuntime local = new();
    private readonly Transport transport;
    public Settings Settings { get; }
    public Preferences Options => Settings.Current;
    public ITextBackend Editor { get; }
    public Services(string? directory = null)
    {
        store = new LocalStore(directory);
        var credentials = new WindowsCredentials();
        Settings = new Settings(store, credentials);
        transport = new Transport(credentials);
        Editor = new TextBackend(transport, local);
        Settings.Changed += (before, next) =>
        {
            if (before.Editor != next.Editor || before.Models != next.Models) _ = local.Release();
        };
    }

    public async Task<string> Probe(Plan plan, CancellationToken token)
    {
        if (plan.Model.Protocol.Lane() == Lane.Speech)
            throw new AssistantException("语音测试需先载入测试音频。");
        var request = new Draft("项目暂定周二交付 v2.1。").Prepare(EditKind.Edit,
            new("把周二改为周四，其余原样保留。", RequirementOrigin.Shortcut));
        var result = await Editor.Edit(plan, request, token);
        if (result.Text != "项目暂定周四交付 v2.1。")
            throw new AssistantException("服务可达，例句未按要求完成。返回稿为“" + result.Text + "”");
        return result.Text;
    }

    public void Dispose()
    {
        local.Dispose();
        transport.Dispose();
        store.Dispose();
    }
}
