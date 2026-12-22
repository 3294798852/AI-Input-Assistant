using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace InputAssistant.Core.Tests;

[TestClass]
public class TargetTests
{
    [TestMethod]
    public void OnlySingleEditableTargetsAllowWriting()
    {
        foreach (var mode in Enum.GetValues<Access>())
            Assert.AreEqual(mode is Access.Caret or Access.Selection, new Target(Guid.NewGuid(), "demo", mode).Writable);
    }
}
