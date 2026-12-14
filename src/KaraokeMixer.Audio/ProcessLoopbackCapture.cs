using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wasapi.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace KaraokeMixer.Audio;

/// <summary>WASAPI process-tree capture, based on Microsoft's ApplicationLoopback sample.</summary>
public sealed class ProcessLoopbackCapture(int processId) : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? worker;
    private int disposed;
    public WaveFormat WaveFormat { get; } = new(48000, 16, 2);
    public event Action<byte[], int>? DataAvailable;
    public event Action<Exception>? Failed;

    public Task StartAsync()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            throw new PlatformNotSupportedException("瀏覽器音訊擷取需要 Windows build 20348 以上，建議 Windows 11。");
        if (worker != null) throw new InvalidOperationException("擷取已啟動。");
        worker = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return started.Task;
    }

    private void Run()
    {
        try
        {
            using var client = Activate(processId);
            client.Initialize(AudioClientShareMode.Shared,
                AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm,
                0, 0, WaveFormat, Guid.Empty);
            using var ready = new AutoResetEvent(false);
            client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
            var capture = client.AudioCaptureClient;
            byte[] bytes = new byte[Math.Max(client.BufferSize * WaveFormat.BlockAlign, 4096)];
            client.Start();
            started.TrySetResult();
            try
            {
                WaitHandle[] waits = [stop.Token.WaitHandle, ready];
                while (!stop.IsCancellationRequested)
                {
                    if (WaitHandle.WaitAny(waits, 100) == 0) break;
                    while (!stop.IsCancellationRequested && capture.GetNextPacketSize() > 0)
                    {
                        IntPtr data = capture.GetBuffer(out int frames, out var flags);
                        try
                        {
                            int length = frames * WaveFormat.BlockAlign;
                            if (bytes.Length < length) bytes = new byte[length];
                            if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(bytes, 0, length);
                            else Marshal.Copy(data, bytes, 0, length);
                            DataAvailable?.Invoke(bytes, length);
                        }
                        finally { capture.ReleaseBuffer(frames); }
                    }
                }
            }
            finally { client.Stop(); }
        }
        catch (Exception error)
        {
            started.TrySetException(error);
            if (!stop.IsCancellationRequested) Failed?.Invoke(error);
        }
    }

    private static AudioClient Activate(int pid)
    {
        var callback = new ActivationCompletion();
        IntPtr parameters = Marshal.AllocHGlobal(12);
        IntPtr variant = Marshal.AllocHGlobal(Marshal.SizeOf<BlobVariant>());
        IActivateAudioInterfaceAsyncOperation? operation = null;
        bool cleanupDeferred = false;
        try
        {
            Marshal.WriteInt32(parameters, 0, 1); // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
            Marshal.WriteInt32(parameters, 4, pid);
            Marshal.WriteInt32(parameters, 8, 0); // INCLUDE_TARGET_PROCESS_TREE
            Marshal.StructureToPtr(new BlobVariant { Type = 65, Blob = new Blob { Size = 12, Data = parameters } }, variant, false);
            Guid iid = typeof(IAudioClient).GUID;
            Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, variant, callback, out operation));
            if (!callback.Result.Task.Wait(TimeSpan.FromSeconds(12)))
            {
                // The OS may still call back. Retain native inputs and the operation until it does.
                cleanupDeferred = true;
                var retainedOperation = operation;
                _ = callback.Result.Task.ContinueWith(task =>
                {
                    if (task.IsCompletedSuccessfully) Marshal.ReleaseComObject(task.Result);
                    else _ = task.Exception;
                    Marshal.FreeHGlobal(variant);
                    Marshal.FreeHGlobal(parameters);
                    if (retainedOperation != null) Marshal.ReleaseComObject(retainedOperation);
                    GC.KeepAlive(callback);
                }, TaskScheduler.Default);
                throw new TimeoutException("Windows 未回應程式音訊擷取。請關閉後重開瀏覽器，再重試。");
            }
            return new AudioClient((IAudioClient)callback.Result.Task.GetAwaiter().GetResult());
        }
        finally
        {
            if (!cleanupDeferred)
            {
                Marshal.FreeHGlobal(variant);
                Marshal.FreeHGlobal(parameters);
                if (operation != null) Marshal.ReleaseComObject(operation);
            }
            GC.KeepAlive(callback);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        worker?.GetAwaiter().GetResult();
        stop.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)] private struct BlobVariant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public Blob Blob;
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(string deviceInterfacePath, ref Guid iid, IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler, out IActivateAudioInterfaceAsyncOperation activationOperation);

    [ComVisible(true), Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAgileObject { }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class ActivationCompletion : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public TaskCompletionSource<object> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            try
            {
                operation.GetActivateResult(out int result, out object activated);
                if (result < 0)
                {
                    if (activated != null) Marshal.ReleaseComObject(activated);
                    Marshal.ThrowExceptionForHR(result);
                }
                Result.TrySetResult(activated ?? throw new InvalidOperationException("Windows 未傳回音訊介面。"));
            }
            catch (Exception error) { Result.TrySetException(error); }
        }
    }
}
