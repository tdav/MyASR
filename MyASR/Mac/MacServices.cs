using System.Runtime.InteropServices;
using MyASR.Audio;
using MyASR.Hotkeys;

namespace MyASR;

internal sealed class MacMicCapture : ILiveMicCapture
{
    private delegate void Device(string id, string name);
    private delegate void Samples(nint buffer, int count);
    private delegate void Permission(int granted);
    [DllImport("MyASRMac")] private static extern void devices(Device callback);
    [DllImport("MyASRMac")] private static extern void authorize(Permission callback);
    [DllImport("MyASRMac")] private static extern nint startAudio(string uid, Samples callback);
    [DllImport("MyASRMac")] private static extern void stopAudio(nint handle);

    private readonly RecordingBuffer buffer = new();
    private readonly Samples samples;
    private Permission? permission;
    private nint handle;
    private volatile float level = -120;
    public MacMicCapture() => samples = Receive;
    public Task<bool> RequestAccess()
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        permission = granted => result.TrySetResult(granted != 0);
        authorize(permission);
        return result.Task;
    }
    public double CurrentRmsDb => level;
    public int CapturedSampleCount => buffer.SampleCount;
    public float[] ReadSamples(int start, int count) => buffer.ReadSamples(start, count);
    public IReadOnlyList<DeviceInfo> EnumerateDevices()
    {
        var list = new List<DeviceInfo>();
        devices((id, name) => list.Add(new(id, name)));
        return list;
    }
    private void Receive(nint pointer, int count)
    {
        if (count <= 0) return;
        var packet = new float[count];
        Marshal.Copy(pointer, packet, 0, count);
        double energy = 0;
        foreach (var x in packet) energy += x * x;
        level = (float)(10 * Math.Log10(Math.Max(energy / count, 1e-12)));
        buffer.Append(packet);
    }
    public void Start(string deviceId)
    {
        if (handle != 0) throw new InvalidOperationException();
        buffer.Clear();
        handle = startAudio(deviceId, samples);
        if (handle == 0) throw new IOException("Микрофон недоступен. Проверьте подключение и разрешения macOS.");
    }
    public float[] StopAndDrain()
    {
        Dispose();
        return buffer.Drain();
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref handle, 0) is var previous && previous != 0) stopAudio(previous);
        level = -120;
    }
}

internal sealed class MacHotkeys : IHotkeyManager
{
    [DllImport("MyASRMac")] private static extern int installKey(uint key, uint mods, Action callback);
    [DllImport("MyASRMac")] private static extern void removeKey();
    public event Action? Pressed;
    private readonly Action callback;
    public MacHotkeys() => callback = () => Pressed?.Invoke();
    public bool Register(nint window, int id, uint modifiers, uint vk)
    {
        ReadOnlySpan<byte> letters = [0, 11, 8, 2, 14, 3, 5, 4, 34, 38, 40, 37, 46, 45, 31, 35, 12, 15, 1, 17, 32, 9, 13, 7, 16, 6];
        ReadOnlySpan<byte> functions = [122, 120, 99, 118, 96, 97, 98, 100, 101, 109, 103, 111];
        ReadOnlySpan<byte> digits = [29, 18, 19, 20, 21, 23, 22, 26, 28, 25];
        int code = vk switch
        {
            >= 65 and <= 90 => letters[(int)vk - 65],
            >= 48 and <= 57 => digits[(int)vk - 48],
            >= 112 and <= 123 => functions[(int)vk - 112],
            32 => 49,
            13 => 36,
            9 => 48,
            27 => 53,
            46 => 117,
            36 => 115,
            35 => 119,
            33 => 116,
            34 => 121,
            _ => -1
        };
        return code >= 0 && installKey((uint)code, modifiers, callback) != 0;
    }
    public void Dispose() => removeKey();
}
