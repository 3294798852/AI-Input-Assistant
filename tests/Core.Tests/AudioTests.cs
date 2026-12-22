using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace InputAssistant.Core.Tests;

[TestClass]
public sealed class AudioTests
{
    [TestMethod]
    public void V02V04MeterCoversWholeFramesAndFinalFractionWithoutChangingTheWave()
    {
        var c = new Connection(Guid.NewGuid(),"http://127.0.0.1/test",true);
        var m = new ModelConfig(Guid.NewGuid(),"试音",c.Id,Protocol.CustomSpeech,"") {AllowInput=true};
        var job = new SpeechJob(Plan.Create(m,c,false),[]);
        using var tape = new AudioTape(job);
        var frame = new byte[3200];
        frame[1] = 128;
        tape.Append(frame);
        Assert.AreEqual(32768,tape.Peak);
        Assert.AreEqual(TimeSpan.FromMilliseconds(100),tape.Duration);
        tape.Append([4,0]);
        tape.Finish();
        Assert.AreEqual(4,tape.Peak);
        Assert.AreEqual(3202,tape.Bytes);
        Assert.AreEqual((byte)128,tape.Saved().First().Span[1]);
        using var silence = new AudioTape(job);
        silence.Append([0,0]);
        silence.Finish();
        Assert.ThrowsExactly<AssistantException>(silence.Check);
    }
}
