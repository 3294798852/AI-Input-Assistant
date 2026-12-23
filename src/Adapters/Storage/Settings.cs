using InputAssistant.Core;

namespace InputAssistant.Adapters.Storage;

public sealed class Settings(LocalStore store, ICredentials keys)
{
    private long revision;
    public Preferences Current { get; private set; } = new() { InlineIntroduced=true };
    public event Action<Preferences,Preferences>? Changed;
    public async Task Load()
    {
        var record = (await store.Read<Preferences>("settings")).SingleOrDefault();
        Current = record?.Value ?? new() { InlineIntroduced=true };
        if (!Current.InlineIntroduced && (Current.SnippetKey==Current.EditKey || Current.SnippetKey==Current.SpeakKey))
            Current=Current with { SnippetKey=null };
        revision = record?.Revision ?? 0;
    }

    public async Task Save(Preferences before, Preferences next, Guid? newKey = null, string? secret = null)
    {
        if (!ReferenceEquals(Current,before)) throw new AssistantException("设置已变化，请重新打开。");
        if (next.EditKey == next.SpeakKey || next.SnippetKey == next.SpeakKey || next.SnippetKey == next.EditKey)
            throw new AssistantException("改写、听写和常用语请设置为不同快捷键。");
        var oldKeys = before.Connections.Select(c => c.Credential).OfType<Guid>().ToHashSet();
        var nextKeys = next.Connections.Select(c => c.Credential).OfType<Guid>().ToHashSet();
        foreach (var c in next.Connections)
        {
            var old = before.Connections.FirstOrDefault(x => x.Id == c.Id);
            if ((old != null && !old.SameReceiver(c)) ||
                (c.Credential != null && c.Credential != newKey && old?.Credential != c.Credential))
                throw new AssistantException("不能将既有凭据转交给另一个接收方。");
        }
        if (newKey is Guid id)
        {
            if (oldKeys.Contains(id) || !nextKeys.Contains(id)) throw new AssistantException("新凭据与连接不匹配。");
            keys.Put(id, secret ?? "");
        }
        try { await store.Write(new Change("settings", Guid.Empty, revision, next)); }
        catch
        {
            if (newKey != null) keys.Delete(newKey.Value);
            throw;
        }
        revision++;
        Current = next;
        Changed?.Invoke(before, next);
        foreach (Guid expired in oldKeys.Except(nextKeys)) keys.Delete(expired);
    }
}
