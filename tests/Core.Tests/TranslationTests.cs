using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace InputAssistant.Core.Tests;

[TestClass]
public class TranslationTests
{
    [TestMethod]
    [DataRow("今天在 QQ 里开会 https://example.org/v1/help","zh","en")]
    [DataRow("Please check the API before 10:30.","en","zh")]
    [DataRow("How do you write 谢谢 in English?","en","zh")]
    public void ChoosesDirectionFromProse(string text,string from,string to)
    {
        var job=new TranslationJob(text,new());
        Assert.AreEqual(from,job.From);
        Assert.AreEqual(to,job.To);
        var request=job.AsEdit();
        Assert.AreEqual(EditKind.Translate,request.Task);
        Assert.AreEqual(0,request.Hints.Length);
        Assert.IsFalse(request.Protected.Contains("Please"));
    }

    [TestMethod]
    public void OnlyNonlinguisticChangesOrDoubtsNeedReview()
    {
        var job=new TranslationJob(" \tDo not publish v2.1 at 10:30.\r\n",new());
        var (text,review)=job.Finish(new(" 请不要在 10:30 发布 v2.1。 ",[],[]));
        Assert.AreEqual(" \t请不要在 10:30 发布 v2.1。\r\n",text);
        Assert.IsFalse(review.NeedsConfirmation);
        Assert.IsTrue(job.Finish(new("请在 10:30 发布 v2.1。",[],[])).Review.NeedsConfirmation);
        Assert.IsTrue(job.Finish(new("请不要在 11:30 发布 v2.1。",[],[])).Review.NeedsConfirmation);
        var link=new TranslationJob("请访问 https://example.org/help",new());
        Assert.IsTrue(link.Finish(new("Visit https://other.test/help",[],[])).Review.NeedsConfirmation);
        Assert.ThrowsExactly<AssistantException>(()=>job.Finish(new(" ",[],[])));
    }

    [TestMethod]
    public void ExplicitLanguageAndPlanNeverSilentlySwitchProviders()
    {
        var options=new TranslationOptions {ChineseEnglish=false,From="auto",To="ja",Guidance="保持敬语。"};
        var job=new TranslationJob("欢迎。",options);
        StringAssert.Contains(job.Instruction,"日语");
        StringAssert.Contains(job.Instruction,"保持敬语");
        Assert.ThrowsExactly<AssistantException>(()=>(options with {From="ja"}).Validate());
        var c=new Connection(Guid.NewGuid(),"https://text.invalid");
        var text=new ModelConfig(Guid.NewGuid(),"文字",c.Id,Protocol.Chat,"test"){AllowInput=true};
        var prefs=new Preferences {Translation=options,Learn=true}.SaveModel(text,c);
        Assert.AreEqual(text,prefs.Resolve(Lane.Translation)!.Model);
        var api=new Connection(Guid.NewGuid(),"https://translate.invalid/v2/translate",true,Auth.DeepL);
        var model=new ModelConfig(Guid.NewGuid(),"翻译",api.Id,Protocol.DeepL,""){AllowInput=true};
        prefs=prefs.SaveModel(model,api);
        Assert.AreEqual(model,prefs.Resolve(Lane.Translation)!.Model);
        Assert.AreEqual(text,prefs.Resolve(Lane.Text)!.Model);
        Assert.IsNull(prefs.Remove(model.Id).Resolve(Lane.Translation));
        Assert.ThrowsExactly<AssistantException>(()=>(prefs with {Offline=true}).Resolve(Lane.Translation));
        Assert.ThrowsExactly<AssistantException>(()=>Plan.Create(model with {AllowInput=false},api,false));
        var session=new InputSession(Guid.NewGuid(),UserAction.Translate,new(Guid.NewGuid(),"edit",Access.Selection,"用户"),prefs,0);
        Assert.IsNull(session.Evidence("用户","user",Authorship.Model,[]));
    }
}
