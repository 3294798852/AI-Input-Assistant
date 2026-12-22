using InputAssistant.Adapters.Storage;
using InputAssistant.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace InputAssistant.Adapter.Tests;

[TestClass]
public sealed class BookLearningTests
{
    [TestMethod]
    public async Task M11M12D04RestartForgetBlockAndManualTakeover()
    {
        string folder=Path.Combine(Path.GetTempPath(),"InputAssistant-"+Guid.NewGuid().ToString("N"));
        var prefs=new Preferences{Learn=true,Project="甲"};
        Feedback Correction(long revision) => new(Guid.NewGuid(),prefs.Context("app"),"蓝图软件","蓝途软件",
            "蓝图软件",false,[new(0,1,Authorship.Voice),new(1,2,Authorship.Keyboard),new(2,4,Authorship.Voice)],[],revision);
        Guid id;
        try
        {
            using (var initial=new LocalStore(folder))
            {
                var first=new MemoryBook(initial);
                await first.Load();
                var f=Correction(first.Revision);
                Assert.IsTrue(await first.Learn(f,prefs,()=>prefs));
                Assert.IsFalse(await first.Learn(f,prefs,()=>prefs));
                id=first.All.Single().Id;
            }
            using var again=new LocalStore(folder);
            var book=new MemoryBook(again);
            await book.Load();
            var next=Correction(book.Revision);
            Assert.IsFalse(await book.Learn(next,prefs,()=>prefs with {Learn=false}));
            Assert.IsTrue(await book.Learn(next,prefs,()=>prefs));
            var learned=book.All.Single();
            Assert.AreEqual(EntryState.Active,learned.State);
            var stale=Correction(book.Revision);
            await book.Save(learned with {Key="蓝途工作台"});
            Assert.IsFalse(await book.Learn(stale,prefs,()=>prefs));
            await book.Undo(next.Session);
            Assert.AreEqual("蓝途工作台",book.All.Single().Key);
            await book.Block(book.All.Single());
            Assert.IsFalse(await book.Learn(Correction(book.Revision),prefs,()=>prefs));
            await book.Remove(id);
            Assert.IsFalse(await book.Learn(stale,prefs,()=>prefs));
            Assert.IsEmpty(book.All);
            Assert.IsTrue(await book.Learn(Correction(book.Revision),prefs,()=>prefs));
        }
        finally
        {
            File.Delete(Path.Combine(folder,"workspace.db"));
            Directory.Delete(folder);
        }
    }
}
