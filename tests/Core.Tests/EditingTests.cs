using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace InputAssistant.Core.Tests;

[TestClass]
public sealed class EditingTests
{
    [TestMethod]
    public void GraphemesAndLineBreaksCanBeRestoredWithoutChangingTheRest()
    {
        var changes = Differences.Between("A👩‍💻e\u0301\r\n第二句。还在。", "A👩‍🔬é\n第二条。还在。");
        string s = "A👩‍🔬é\n第二条。还在。";
        foreach (var change in changes.Reverse()) s = change.Restore(s);
        Assert.AreEqual("A👩‍💻e\u0301\r\n第二句。还在。", s);
        Assert.AreEqual("👩‍💻e\u0301\r\n", changes[0].Before);
        Assert.AreEqual("句",changes[1].Before);
    }

    [TestMethod]
    [DataRow("不是不做，只是这周不要上线", "这周要上线", "不要")]
    [DataRow("甲付 300 元，乙付 500 元，总额不超过 800 元", "甲付 500 元，乙付 300 元，总额不超过 800 元", "归属")]
    [DataRow(@"Node.js v2.1 的 API 超时 500 ms，路径 D:\项目\测试", @"node.js v2.2 的 API 超时 500 s，路径 D:\项目\示例", @"D:\项目\测试")]
    [DataRow("周二，不，改周四", "周四", "改口")]
    [DataRow("周二给方案，周四上线", "周四上线", "周二")]
    [DataRow("周二给方案，周四上线", "周四给方案，周二上线", "归属")]
    public void I03To06WarningsKeepTheEvidence(string s, string changed, string marker)
    {
        var request = new Draft(s).Prepare(EditKind.Clean, new("", RequirementOrigin.Keyboard));
        var proof = Intent.Check(request, new(changed, [], []));
        Assert.IsTrue(proof.Warnings.Any(w => w.Contains(marker)));
    }

    [TestMethod]
    public void I01And07KeepClearCommandsAndSurfaceEarlierChangesOnACut()
    {
        Assert.IsFalse(Intent.NeedsCleaning("请列出三种原因，先别改代码。"));
        Assert.IsTrue(Intent.NeedsCleaning("重试改成三次，等下，先别改代码。"));
        const string original = "项目暂定周二交付 v2.1。";
        var edit = new Draft("项目暂定周四交付 v2.1。").Prepare(EditKind.Edit,new("缩短",RequirementOrigin.Keyboard));
        var answer = new Candidate("暂定周四交付 v2.1。",[],[]);
        var result = Intent.Check(edit,answer,original);
        Assert.IsTrue(result.Warnings.Any(x=>x.Contains("周二")));
        Assert.AreEqual(original,result.Original);
        Assert.IsFalse(result.Changes.Any(x=>x.Before.Contains('二')));
        Assert.IsTrue(Differences.Between(result.Original!,answer.Text).Any(x=>x.Before.Contains('二')));
    }

    [TestMethod]
    public void ExplicitDateEditDoesNotRaiseUnrelatedVersionWarning()
    {
        var edit = new Draft("项目暂定周二交付 v2.1。").Prepare(EditKind.Edit,
            new("把周二改为周四，其余原样保留。",RequirementOrigin.Keyboard));
        var review = Intent.Check(edit, new("项目暂定周四交付 v2.1。",[],[]));
        Assert.AreEqual("按要求修改　周二 → 周四", review.Warnings.Single());
        Assert.IsFalse(review.NeedsConfirmation);
        var denied=edit with { Instructions=[new("不要把周二改为周四。",RequirementOrigin.Voice)] };
        Assert.IsTrue(Intent.Check(denied,new("项目暂定周四交付 v2.1。",[],[])).NeedsConfirmation);
    }

    [TestMethod]
    public void SpeechFillersAreDifferentFromChangedFactsOrLostNegation()
    {
        const string source="嗯，明天下午三点开会，材料我来发。";
        var request=new Draft(source).Prepare(EditKind.Clean,new("",RequirementOrigin.Shortcut));
        Assert.IsFalse(Intent.Check(request,new(source[2..],[],[])).NeedsConfirmation);
        Assert.IsTrue(Intent.Check(request,new(source[2..].Replace("三点","四点"),[],[])).NeedsConfirmation);
        var scope=new Draft("先不要改代码。").Prepare(EditKind.Edit,new("精简",RequirementOrigin.Keyboard));
        Assert.IsTrue(Intent.Check(scope,new("改代码。",[],[])).NeedsConfirmation);
        var polite=new Draft("请你先帮我把可能出错的原因都分析一下，先不要改代码。")
            .Prepare(EditKind.Edit,new("精简，保留限制",RequirementOrigin.Keyboard));
        Assert.IsFalse(Intent.Check(polite,new("分析可能的错误原因，不要改代码。",[],[])).NeedsConfirmation);
        var lost=Intent.Check(polite,new("分析可能的错误原因。",[],[]));
        Assert.Contains("不要改代码",lost.Warnings.Single());
        Assert.Contains("一",Intent.Facts("保留一份备份。"));
    }

    [TestMethod]
    public void I07And08VersionsKeepAuthorizedChangesAndRejectLateResults()
    {
        var draft = new Draft();
        draft.Manual("暂定周二交付 v2.1，待测试");
        var first = draft.Prepare(EditKind.Edit, new("改周四，版本不变", RequirementOrigin.Keyboard));
        int version = draft.Revision;
        var answer = new Candidate("暂定周四交付 v2.1，待测试", [], []);
        Assert.IsTrue(draft.Accept(version, first, answer, Intent.Check(first, answer)));
        draft.Manual("暂定周四交付 v2.1，待回归测试");
        var second = draft.Prepare(EditKind.Edit, new("更短", RequirementOrigin.Voice));
        Assert.AreEqual(2,second.Instructions.Length);
        Assert.IsTrue(second.Protected.Contains("v2.1") && second.Protected.Contains("周四"));
        Assert.IsFalse(draft.Accept(version, first, answer, Intent.Check(first, answer)));
        draft.Back();
        Assert.AreEqual(answer.Text,draft.Current.Text);
        draft.Reset();
        Assert.AreEqual(0,draft.Current.Instructions.Length);
    }
}
