using System.Text;
using InputAssistant.Adapters.Storage;
using InputAssistant.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace InputAssistant.Adapter.Tests;

[TestClass]
public sealed class StorageTests
{
    [TestMethod]
    public async Task InlineMigrationKeepsLegacyChoicesAndReleasesCollidingShortcut()
    {
        string folder=Path.Combine(Path.GetTempPath(),"InputAssistant-"+Guid.NewGuid().ToString("N"));
        try
        {
            using var store=new LocalStore(folder);
            var settings=new Settings(store,new WindowsCredentials());
            await settings.Load();
            Assert.IsFalse(settings.Current.Preview);
            Assert.IsTrue(settings.Current.InlineIntroduced);
            var id=Guid.NewGuid();
            await store.Write(new Change("settings",Guid.Empty,0,new
                { Preview=true,EditKey='S',SpeakKey='Y',Offline=true,Project="项目" }),
                new Change("memory",id,0,new {Id=id,Kind=MemoryKind.Snippet,Key="旧名称",Value="  旧正文  ",
                    Scope=new MemoryScope(ScopeKind.Global,"")}));
            await settings.Load();
            var old=settings.Current;
            Assert.IsTrue(old.Preview && !old.InlineIntroduced && old.Offline);
            Assert.AreEqual('S',old.EditKey);
            Assert.IsNull(old.SnippetKey);
            Assert.IsNull(old.TranslateKey);
            Assert.AreEqual('Y',old.SpeakKey);
            Assert.IsTrue(old.Translation.UseTextModel && old.Translation.ChineseEnglish);
            Assert.AreEqual("项目",old.Project);
            var book=new MemoryBook(store);
            await book.Load();
            var phrase=book.Snippets.Active.Single();
            Assert.AreEqual(id,phrase.Id);
            Assert.AreEqual("  旧正文  ",phrase.Value);
            Assert.IsTrue(phrase.SuggestInline);
            Assert.IsNull(phrase.ShortcutDigit);
            await Assert.ThrowsExactlyAsync<AssistantException>(()=>settings.Save(old,old with { SnippetKey='Y' }));
            await Assert.ThrowsExactlyAsync<AssistantException>(()=>settings.Save(old,old with { TranslateKey='S' }));
            await settings.Save(old,old with { SnippetKey='F',InlineIntroduced=true,Preview=false });
            await settings.Load();
            Assert.AreEqual('F',settings.Current.SnippetKey);
            Assert.IsTrue(settings.Current.InlineIntroduced && !settings.Current.Preview && settings.Current.Offline);
        }
        finally
        {
            File.Delete(Path.Combine(folder,"workspace.db"));
            Directory.Delete(folder);
        }
    }

    [TestMethod]
    public async Task B01B09D03D05ProtectedRestartTransactionAndKeyScope()
    {
        string folder = Path.Combine(Path.GetTempPath(),"InputAssistant-"+Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder,"workspace.db");
        var marker = "test-private-"+Guid.NewGuid().ToString("N");
        var key = Guid.NewGuid();
        var keys = new WindowsCredentials();
        try
        {
            var c = new Connection(Guid.NewGuid(),"https://one.invalid/v1",false,Auth.Bearer,"",key);
            var m = new ModelConfig(Guid.NewGuid(),marker,c.Id,Protocol.Chat,"m") {AllowInput=true};
            using (var first = new LocalStore(folder))
            {
                var settings = new Settings(first,keys);
                await settings.Load();
                await settings.Save(settings.Current, settings.Current.SaveModel(m,c), key, marker);
                Assert.AreEqual(marker,keys.Get(key));
                await Assert.ThrowsExactlyAsync<AssistantException>(()=>first.Write(
                    new Change("settings",Guid.Empty,1,new Preferences()),
                    new Change("settings",Guid.Empty,1,new Preferences())));
            }
            Assert.IsFalse(Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)).Contains(marker,StringComparison.Ordinal));
            using var reopened = new LocalStore(folder);
            var check = new Settings(reopened,keys);
            await check.Load();
            Assert.AreEqual(marker,check.Current.Resolve(Lane.Text)?.Model.Name);
            Assert.IsNull(check.Current.Resolve(Lane.Speech));
            var wrong = c with { Id=Guid.NewGuid(), Address="https://two.invalid" };
            await Assert.ThrowsExactlyAsync<AssistantException>(()=>check.Save(check.Current,
                check.Current.SaveModel(m with {ConnectionId=wrong.Id},wrong)));
            await check.Save(check.Current,check.Current.Remove(m.Id));
            Assert.ThrowsExactly<AssistantException>(()=>keys.Get(key));
        }
        finally
        {
            keys.Delete(key);
            if (File.Exists(file)) File.Delete(file);
            if (Directory.Exists(folder)) Directory.Delete(folder);
        }
    }
}
