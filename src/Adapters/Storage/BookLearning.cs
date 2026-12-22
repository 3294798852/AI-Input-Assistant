using InputAssistant.Core;

namespace InputAssistant.Adapters.Storage;

public sealed partial class MemoryBook
{
    public async Task<bool> Learn(Feedback feedback,Preferences prefs,Func<Preferences> current)
    {
        if (!prefs.Learn || feedback.Epoch!=Revision || prefs!=current()) return false;
        var evidence=await Task.Run(()=>Signals.Extract(feedback,prefs.LearnKinds));
        if (evidence.Length==0 || feedback.Epoch!=Revision || prefs!=current()) return false;
        var update=Learning.Propose(All,evidence,feedback.Session,DateTimeOffset.UtcNow);
        if (update.Put.Length==0) return false;
        await Apply(update.Put,update.Remove);
        return true;
    }

    public Task Undo(Guid session)
    {
        var update=Learning.Undo(All,session);
        return Apply(update.Put,update.Remove);
    }
    public Task Expire()
    {
        var update=Learning.Expire(All,DateTimeOffset.UtcNow);
        return Apply(update.Put,update.Remove);
    }
}
