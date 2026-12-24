namespace InputAssistant.Core;

public enum WriteState { Applied, NotWritten, Unknown }

public sealed record Receipt(Guid TargetId, WriteState State, string Detail)
{
    public bool Success => State == WriteState.Applied;
}

public interface ICommitter
{
    Task<Receipt> CommitAsync(Target target, string text, CancellationToken cancellation = default);
    Task<Receipt> UndoAsync(CancellationToken cancellation = default);
    Task<Target> SelectLastAsync(CancellationToken cancellation = default);
}
