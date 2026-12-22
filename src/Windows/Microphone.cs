using InputAssistant.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace InputAssistant.Windows;

public sealed record InputDevice(string Id, string Name);

public sealed class Microphone : IAudioInput
{
    public static List<InputDevice> Devices()
    {
        List<InputDevice> devices = [new("", "系统默认麦克风")];
        using var list = new MMDeviceEnumerator();
        foreach (var d in list.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            using (d) devices.Add(new(d.ID, d.FriendlyName));
        return devices;
    }

    public async Task Capture(string device, AudioTape target, Action started, CancellationToken stop, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var selected = device.Length > 0 ? devices.GetDevice(device) : null;
            var builder = new WasapiRecorderBuilder().WithSharedMode().WithEventSync()
                .WithFormat(new WaveFormat(target.Rate, 16, 1));
            if (selected != null) builder.WithDevice(selected);
            await using var recorder = builder.Build();
            var done = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stopReg = stop.Register(() => stopRequested.TrySetResult());
            using var cancelReg = cancel.Register(() => stopRequested.TrySetResult());
            AssistantException? problem = null;
            recorder.DataAvailable += (data, flags, position, _) =>
            {
                if (problem != null || cancel.IsCancellationRequested) return;
                try
                {
                    if ((flags & AudioClientBufferFlags.DataDiscontinuity) != 0 && target.Bytes != 0)
                        throw new AssistantException($"采集在 {target.Duration.TotalSeconds:F1} 秒处中断，请检查设备。");
                    if ((flags & AudioClientBufferFlags.Silent) == 0) target.Append(data);
                    else
                    {
                        Span<byte> zeros = stackalloc byte[1024];
                        zeros.Clear();
                        for (int left = data.Length; left > 0; left -= zeros.Length)
                            target.Append(zeros[..Math.Min(zeros.Length, left)]);
                    }
                }
                catch (AssistantException e) { problem = e; stopRequested.TrySetResult(); }
            };
            recorder.RecordingStopped += (_, e) => done.TrySetResult(e.Exception);
            cancel.ThrowIfCancellationRequested();
            if (stop.IsCancellationRequested) return;
            recorder.StartRecording();
            started();
            if (await Task.WhenAny(done.Task, stopRequested.Task).ConfigureAwait(false) == stopRequested.Task)
                recorder.StopRecording();
            var error = await done.Task.ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (problem != null) throw problem;
            if (error != null || !stop.IsCancellationRequested)
                throw new AssistantException("麦克风已断开，未使用残缺的录音。");
        }
        catch (Exception ex) when (ex is not (AssistantException or OperationCanceledException))
        { throw new AssistantException($"麦克风不可用（{ex.HResult:X8}），请检查设备及 Windows 麦克风权限。"); }
    }
}
