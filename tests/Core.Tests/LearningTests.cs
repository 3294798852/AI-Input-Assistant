using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace InputAssistant.Core.Tests;

[TestClass]
public sealed class LearningTests
{
    private static readonly MemoryContext Project = new("编辑器","app");
    private static readonly DateTimeOffset Now=DateTimeOffset.Parse("2026-12-22T00:00:00Z");
    private static Observation[] Observe(string before,string after,Authorship author=Authorship.Keyboard,bool generated=false)
        => Signals.Extract(new(Guid.NewGuid(),Project,before,after,generated ? "原文" : before,generated,
            [new(0,after.Length,author)],[],0), [MemoryKind.Term, MemoryKind.Style, MemoryKind.Fact]);

    [TestMethod]
    public void OnlyExplicitKeyboardCorrectionsCountAsDirectedTerms()
    {
        var session=new InputSession(Guid.NewGuid(),UserAction.Edit,new(Guid.NewGuid(),"app",Access.Selection),
            new Preferences { Learn=true,Project="编辑器" },0);
        Observation[] From(string command,RequirementOrigin origin) => Signals.Extract(
            session.Evidence("请打开蓝图软件","请打开蓝途软件",Authorship.Model,[new(command,origin)])!,[MemoryKind.Term]);
        const string correction="把蓝图软件改为蓝途软件";
        Assert.AreEqual("蓝途软件",From(correction,RequirementOrigin.Keyboard).Single().Value);
        Assert.IsEmpty(From("润色",RequirementOrigin.Keyboard));
        Assert.IsEmpty(From("不要"+correction,RequirementOrigin.Keyboard));
        Assert.IsEmpty(From(correction,RequirementOrigin.Paste));
        Assert.IsEmpty(From(correction,RequirementOrigin.Voice));
        Assert.IsNull(session.Evidence("蓝图软件","蓝途软件",Authorship.Memory,[]));
    }

    [TestMethod]
    public void M06M11SameSessionReplayReversalAndHoldout()
    {
        var first=Observe("请打开蓝图软件","请打开蓝途软件");
        Assert.AreEqual("蓝图软件",first.Single().Trigger);
        var id=Guid.NewGuid();
        var one=Learning.Propose([],first,id,Now);
        Assert.AreEqual(EntryState.Observing,one.Put.Single().State);
        Assert.IsEmpty(Learning.Propose(one.Put,first,id,Now).Put);
        var second=Observe("更新蓝图软件配置","更新蓝途软件配置");
        var id2=Guid.NewGuid();
        var active=Learning.Propose(one.Put,second,id2,Now).Put.Single();
        Assert.AreEqual(EntryState.Active,active.State);
        var index=new MemoryIndex([active],Project);
        Assert.AreEqual("蓝途软件",index.Lookup("检查蓝图软件的订阅状态").Hits.Single().Item.Key);
        Assert.IsEmpty(index.Lookup("这是城市发展的蓝图").Hits);
        Assert.IsEmpty(new MemoryIndex([active],Project with { Project="隔离" }).Lookup("蓝图软件").Hits);
        Assert.AreEqual(EntryState.Observing,Learning.Undo([active],id2).Put.Single().State);
        var opposite=Observe("使用蓝途软件","使用蓝图软件");
        Assert.AreEqual(EntryState.Review,Learning.Propose([active],opposite,Guid.NewGuid(),Now).Put.Single().State);
        Assert.IsEmpty(Learning.Propose([active with { Source=Provenance.Adopted }],second,Guid.NewGuid(),Now).Put);
        Assert.AreEqual(EntryState.Review,Learning.Expire([active],Now.AddDays(91)).Put.Single().State);
        Assert.AreEqual(1,Learning.Expire(one.Put,Now.AddDays(31)).Remove.Length);
    }

    [TestMethod]
    public void M07RollingFiveChoices()
    {
        const string paragraph="周报\n完成验证\n等待评审";
        const string bullets="周报\n- 完成验证\n- 等待评审";
        var yes=Observe(paragraph,bullets);
        var no=Observe(bullets,paragraph);
        Assert.AreEqual(MemoryKind.Style,yes.Single().Kind);
        Entry[] entries=[];
        foreach (var choice in new[]{yes,yes,yes})
            entries=Learning.Propose(entries,choice,Guid.NewGuid(),Now).Put;
        Assert.AreEqual(EntryState.Active,entries.Single().State);
        var view = new MemoryIndex(entries,Project);
        var preview = LocalEdits.Preview(paragraph,view.Lookup(paragraph));
        Assert.AreEqual(bullets,preview?.Text.ReplaceLineEndings("\n"));
        entries=Learning.Propose(entries,no,Guid.NewGuid(),Now).Put;
        Assert.AreEqual(EntryState.Review,entries.Single().State);
        entries=Learning.Propose(entries,yes,Guid.NewGuid(),Now).Put;
        Assert.AreEqual(EntryState.Active,entries.Single().State);
        Assert.AreEqual(EntryState.Review,Learning.Propose(entries,no,Guid.NewGuid(),Now).Put.Single().State);
    }

    [TestMethod]
    public void M08M09OwnedRelationsAndConflicts()
    {
        const string fact="枫桥是本项目的客户端模块。";
        var owned=Observe("",fact);
        var e1=Learning.Propose([],owned,Guid.NewGuid(),Now).Put;
        var e2=Learning.Propose(e1,Observe("",fact,Authorship.Voice),Guid.NewGuid(),Now).Put;
        Assert.AreEqual(EntryState.Active,e2.Single().State);
        var conflict=Learning.Propose(e2,Observe("","枫桥是本项目的网关模块。"),Guid.NewGuid(),Now).Put;
        Assert.IsFalse(conflict.Any(e=>e.State==EntryState.Active));
        Assert.IsEmpty(Observe("",fact,Authorship.Paste));
        Assert.IsEmpty(Observe("",fact,Authorship.Model));
        Assert.IsEmpty(Observe("",fact,Authorship.Host));
        Assert.IsEmpty(Observe("","如果枫桥是本项目的客户端模块。"));
        Assert.IsEmpty(Observe("","客户说枫桥是本项目的客户端模块。"));
        Assert.IsEmpty(Observe("","“枫桥是本项目的客户端模块。”"));
        Assert.IsEmpty(Observe("甲付300元","甲付500元"));
        Assert.IsEmpty(Observe("甲付三百元","甲付五百元"));
        Assert.IsEmpty(Observe("","用户表示枫桥是本项目的客户端模块。"));
        Assert.IsEmpty(Observe("打开星联软件","打开星连软件",Authorship.Keyboard,true));
        var marks=new Attribution();
        marks.Reset(fact.Length,Authorship.Model);
        marks.Replace(fact.Length-1,1,1,Authorship.Keyboard);
        Assert.IsFalse(Attribution.Own(marks.Capture(),0,fact.Length));
        Assert.IsTrue(Attribution.Own(marks.Capture(),fact.Length-1,1));
    }

    [TestMethod]
    public void IndependentTerminologyDoesNotDegradeOrdinaryWords()
    {
        var pairs = new[]{("星桥平台","星乔平台","看见星桥"),("灵境引擎","零境引擎","进入灵境"),
            ("云杉公司","云山公司","一棵云杉"),("新城系统","星城系统","新城规划")};
        foreach (var (heard,canonical,ordinary) in pairs)
        {
            var observations=Observe("打开"+heard,"打开"+canonical);
            var first=Learning.Propose([],observations,Guid.NewGuid(),Now);
            var result=Learning.Propose(first.Put,observations,Guid.NewGuid(),Now);
            var view=new MemoryIndex(result.Put,Project);
            string held="检查"+heard+"最新版本";
            Assert.AreEqual(canonical,view.Lookup(held).Hits.Single().Item.Key);
            Assert.AreEqual("检查"+canonical+"最新版本", LocalEdits.Preview(held,view.Lookup(held))?.Text);
            Assert.IsNull(LocalEdits.Preview(ordinary,view.Lookup(ordinary)));
            Assert.IsEmpty(view.Lookup(ordinary).Hits);
        }
    }
}
