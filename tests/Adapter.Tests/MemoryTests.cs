using InputAssistant.Adapters.Storage;
using InputAssistant.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace InputAssistant.Adapter.Tests;

[TestClass]
public sealed class MemoryTests
{
    private static readonly MemoryContext Project = new("A","browser");
    private static readonly MemoryScope Scope = Project.Narrowest;

    [TestMethod]
    public async Task M01M02B08B09ExplicitMemoryGrantsSurviveRestartWithoutLeaking()
    {
        string folder = Path.Combine(Path.GetTempPath(),"InputAssistant-"+Guid.NewGuid().ToString("N"));
        var first = new Connection(Guid.NewGuid(),"https://one.invalid/v1");
        var other = first with { Id=Guid.NewGuid(), Address="https://two.invalid/v1" };
        var config = new ModelConfig(Guid.NewGuid(),"m",first.Id,Protocol.Chat,"deployment") {AllowInput=true, AllowTerms=true};
        var text = Plan.Create(config,first,false);
        var voice = Plan.Create(config with {Protocol=Protocol.Transcriptions,ConnectionId=other.Id},other,false);
        var entry = new Entry(Guid.NewGuid(),MemoryKind.Term,Scope,"蓝途软件") {Aliases=["蓝图软件"], Receivers=[first.Id],SpeechHint=true};
        var settings = new Preferences { ShareMemory=true };
        try
        {
            using (var db = new LocalStore(folder))
            {
                var start = new MemoryBook(db);
                await start.Save(entry);
                await start.Save(entry with {Id=Guid.NewGuid(), Scope=new(ScopeKind.Project,"B"), Key="蓝图科技"});
                await start.Save(entry with {Id=Guid.NewGuid(), Scope=new(ScopeKind.Global,""), Key="蓝图应用", SpeechHint=false});
            }
            using var reopened = new LocalStore(folder);
            var book = new MemoryBook(reopened);
            await book.Load();
            var scope = book.Index(Project);
            var refs = scope.Lookup("蓝图软件已发布。城市蓝图不变。");
            Assert.AreEqual("蓝途软件",refs.Hits.Single().Item.Key);
            Assert.AreEqual("蓝途软件",refs.ForEditor(text,settings).Single().Value);
            Assert.IsEmpty(refs.ForEditor(text,settings with{ ShareMemory=false }));
            Assert.IsEmpty(refs.ForEditor(Plan.Create(config with {ConnectionId=other.Id},other,false),settings));
            Assert.IsEmpty(scope.ForSpeech(voice,settings));
            Assert.IsEmpty(scope.Lookup("一张蓝图").Hits);
            Assert.AreEqual("蓝图科技",book.Index(Project with {Project="B"}).Lookup("蓝图软件").Hits.Single().Item.Key);
            await book.Save(entry with {Receivers=[other.Id]});
            Assert.AreEqual("蓝途软件",book.Index(Project).ForSpeech(voice,settings).Single());
            await book.Remove(entry.Id);
            Assert.AreEqual("蓝图应用",book.Index(Project).Lookup("蓝图软件").Hits.Single().Item.Key);
        }
        finally
        {
            File.Delete(Path.Combine(folder,"workspace.db"));
            Directory.Delete(folder);
        }
    }

    [TestMethod]
    public void M03M04M05ExplicitOverridesScopeAndSnippetChoice()
    {
        var choices = Definitions.Local("以后在蓝途项目里，API 保持大写，周报先给结论",Scope);
        Assert.AreEqual(2,choices.Length);
        Assert.AreEqual("蓝途",choices[1].Scope.Name);
        var book = new MemoryIndex([..choices,
            new Entry(Guid.NewGuid(), MemoryKind.Snippet, new(ScopeKind.Global,""),"签名"){Value="私人片段"},
            new Entry(Guid.NewGuid(),MemoryKind.Term,new(ScopeKind.Global,""),"蓝途"){Aliases=["蓝图"],Exclude=["城市蓝图"]}],
            Project with {Project="蓝途"});
        Assert.IsEmpty(book.Lookup("API 签名 城市蓝图","这次展开 API").Hits);
        Assert.IsEmpty(book.Lookup("apiary 签名 城市蓝图").Hits);
        Assert.AreEqual(2,book.Lookup("本周周报中的 api").Hits.Length);
        var words = Definitions.Local("项目叫蓝途，常听成蓝图，别名是兰图，周报先给结论，容易听成其他",Scope);
        CollectionAssert.AreEqual(new[]{"蓝图","兰图"},words[0].Aliases);
        Assert.IsEmpty(words[1].Aliases);
        var definitions = Definitions.Parse("""[{"kind":"fact","key":"枫桥","value":"客户端项目"}]""",Scope);
        Assert.AreEqual("客户端项目",definitions.Single().Value);
        Assert.IsEmpty(definitions[0].Receivers);
    }
}
