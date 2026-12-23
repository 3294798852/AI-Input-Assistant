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
        // Upgrades must not take the new translation key away from an existing action.
        if (Current.TranslateKey is char key && (key==Current.EditKey || key==Current.SpeakKey || key==Current.SnippetKey))
            Current=Current with { TranslateKey=null };
        revision = record?.Revision ?? 0;
    }

    public async Task Save(Preferences before, Preferences next, Guid? newKey = null, string? secret = null)
    {
        if (!ReferenceEquals(Current,before)) throw new AssistantException("设置已变化，请重新打开。");
        char?[] letters=[next.SpeakKey,next.EditKey,next.TranslateKey,next.SnippetKey];
        if (letters.OfType<char>().Distinct().Count()!=letters.Count(k=>k.HasValue))
            throw new AssistantException("听写、改写、翻译和常用语请设置为不同快捷键。");
        if (before.Translation!=next.Translation) next.Translation.Validate();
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
