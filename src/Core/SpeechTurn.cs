namespace InputAssistant.Core;

public sealed class SpeechTurn : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly CancellationTokenSource cancel = new();
    private bool detached;
    public AudioTape Audio { get; }
    public Task<Transcription> Result { get; }

    public SpeechTurn(SpeechJob job, IAudioInput source, string device, ISpeechBackend backend,
        Action started, IProgress<string>? captions)
    {
        Audio = new(job);
        Result = Task.Run(async () =>
        {
            var recording = Record(source, device, started);
            try
            {
                var value = await backend.Recognize(job, Audio, captions, cancel.Token).ConfigureAwait(false);
                cancel.Token.ThrowIfCancellationRequested();
                Audio.Check();
                if (string.IsNullOrWhiteSpace(value.Text)) throw new AssistantException("没有得到有效转写。");
                return value;
            }
            finally
            {
                if (!recording.IsCompleted) cancel.Cancel();
                await recording.ConfigureAwait(false);
            }
        });
    }

    private async Task Record(IAudioInput input, string device, Action started)
    {
        AssistantException? error = null;
        try { await input.Capture(device, Audio, started, stop.Token, cancel.Token).ConfigureAwait(false); }
        catch (AssistantException e) { error = e; }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        { error = new AssistantException("听写已取消。"); }
        finally { Audio.Finish(error); }
    }
    public void Stop() => stop.Cancel();
    public void Cancel() => cancel.Cancel();
    public AudioTape TakeRecording()
    {
        if (!Result.IsCompletedSuccessfully || detached) throw new InvalidOperationException();
        detached = true;
        return Audio;
    }
    public async ValueTask DisposeAsync()
    {
        Cancel();
        try { await Result.ConfigureAwait(false); }
        catch (Exception e) when (e is AssistantException or OperationCanceledException) { }
        finally { if (!detached) Audio.Dispose(); stop.Dispose(); cancel.Dispose(); }
    }
}
