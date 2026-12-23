namespace InputAssistant.Core;

public enum Access { Unavailable, Forbidden, ReadOnly, Caret, Selection }

public sealed record Target(Guid Id, string App, Access Access, string Text = "", string Hint = "", bool PreviewOnly = false)
{
    public bool Writable => Access is Access.Caret or Access.Selection;
    public static Target NoTarget(string reason, Access access = Access.Unavailable) =>
        new(Guid.Empty, "", access, Hint: reason);
}

public interface ITargetAccess
{
    Task<Target> CaptureAsync();
    Task<bool> IsCurrentAsync(Target target);
}

public enum UserAction { Dictate, Edit, Cancel, Snippet, DirectSnippet, AcceptSnippet }
