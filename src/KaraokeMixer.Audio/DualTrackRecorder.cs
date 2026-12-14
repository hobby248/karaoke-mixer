using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace KaraokeMixer.Audio;

/// <summary>One queue and clock for both PCM tracks. Never blocks an audio render callback.</summary>
public sealed class DualTrackRecorder : IDisposable
{
    private readonly Channel<(byte[] Data, int Bytes)> queue = Channel.CreateBounded<(byte[], int)>(new BoundedChannelOptions(128) { SingleReader = true, SingleWriter = true });
    private readonly FileStream mixed, dry;
    private readonly string pending;
    private readonly Task writer;
    private long bytesWritten;
    private Exception? failure;
    private int stopped;
    public string Prefix { get; }
    public TimeSpan Duration => TimeSpan.FromSeconds(Interlocked.Read(ref bytesWritten) / (AudioFormat.Rate * 4d));
    public Exception? Failure => Volatile.Read(ref failure);
    public event Action<Exception>? Failed;

    public DualTrackRecorder(string folder)
    {
        Directory.CreateDirectory(folder);
        Prefix = Path.Combine(Path.GetFullPath(folder), DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        pending = Prefix + ".recording.json";
        mixed = Open(Prefix + "-mix.wav");
        try { dry = Open(Prefix + "-mic.wav"); }
        catch { mixed.Dispose(); throw; }
        try
        {
            using(var marker = new FileStream(pending+".tmp",FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
            {JsonSerializer.Serialize(marker,new { Format = 1, Mix = Path.GetFileName(Prefix) + "-mix.wav", Mic = Path.GetFileName(Prefix) + "-mic.wav" });marker.Flush(true);}
            File.Move(pending+".tmp",pending);
        }
        catch { mixed.Dispose(); dry.Dispose(); throw; }
        writer = Task.Run(WriteLoopAsync);
    }
    private static FileStream Open(string path)
    {
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 65536);
        try { Header(stream, 0); stream.Flush(true); return stream; } catch { stream.Dispose(); throw; }
    }
    public void Enqueue(float[] mix, int offset, float[] microphone, int count)
    {
        if (Volatile.Read(ref stopped) != 0 || Failure != null) return;
        byte[] block = ArrayPool<byte>.Shared.Rent(count * 4);
        Encode(mix, offset, microphone, count, block);
        if (!queue.Writer.TryWrite((block, count * 2)))
        { ArrayPool<byte>.Shared.Return(block); Fail(new IOException("磁碟寫入跟不上錄音，兩軌已停止。已寫入的檔案可復原。")); }
    }
    internal static void Encode(float[] mix, int offset, float[] microphone, int count, byte[] block)
    {
        for (int i = 0; i < count; i++)
        {
            short a = Pcm(mix[offset + i]), b = Pcm(microphone[i]);
            block[i * 2] = (byte)a; block[i * 2 + 1] = (byte)(a >> 8);
            block[count * 2 + i * 2] = (byte)b; block[count * 2 + i * 2 + 1] = (byte)(b >> 8);
        }
    }
    private static short Pcm(float x) => (short)Math.Round(Math.Clamp(float.IsFinite(x) ? x : 0, -1, 1) * 32767);
    private void Fail(Exception error)
    {
        if (Interlocked.CompareExchange(ref failure, error, null) != null) return;
        queue.Writer.TryComplete();
        Failed?.Invoke(error);
    }
    private async Task WriteLoopAsync()
    {
        try
        {
            long checkpoint = 0;
            await foreach (var block in queue.Reader.ReadAllAsync())
            {
                try
                {
                    if (bytesWritten + block.Bytes > uint.MaxValue - 44L) throw new IOException("WAV 已達容量上限，請開始新的錄音。");
                    mixed.Write(block.Data, 0, block.Bytes); dry.Write(block.Data, block.Bytes, block.Bytes);
                    Interlocked.Add(ref bytesWritten, block.Bytes);
                    if (bytesWritten - checkpoint >= AudioFormat.Rate * 4)
                    { Checkpoint(); checkpoint = bytesWritten; }
                }
                finally { ArrayPool<byte>.Shared.Return(block.Data); }
            }
            Checkpoint();
        }
        catch (Exception error) { Fail(error); }
        finally
        {
            while (queue.Reader.TryRead(out var block)) ArrayPool<byte>.Shared.Return(block.Data);
            try { mixed.Dispose(); } catch (Exception error) { Fail(error); }
            try { dry.Dispose(); } catch (Exception error) { Fail(error); }
            if (Failure == null) { try { File.Delete(pending); } catch (Exception error) { Fail(error); } }
        }
    }
    private void Checkpoint()
    {
        Header(mixed, checked((uint)bytesWritten)); Header(dry, checked((uint)bytesWritten));
        mixed.Flush(true); dry.Flush(true);
    }
    private static void Header(FileStream stream, uint length)
    {
        stream.Position = 0;
        using var binary = new BinaryWriter(stream, Encoding.ASCII, true);
        binary.Write(Encoding.ASCII.GetBytes("RIFF")); binary.Write(length + 36); binary.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        binary.Write(16); binary.Write((short)1); binary.Write((short)2); binary.Write(AudioFormat.Rate);
        binary.Write(AudioFormat.Rate * 4); binary.Write((short)4); binary.Write((short)16); binary.Write(Encoding.ASCII.GetBytes("data")); binary.Write(length);
        stream.Position = 44L + length;
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref stopped, 1) == 0) queue.Writer.TryComplete();
        writer.GetAwaiter().GetResult();
        if (Failure is { } error) throw new IOException("錄音未完整完成。保留兩軌供復原：" + Prefix, error);
    }
    public static int Recover(string folder)
    {
        if (!Directory.Exists(folder)) return 0;
        int count = 0;
        var errors = new List<Exception>();
        foreach (string marker in Directory.EnumerateFiles(folder, "*.recording.json"))
        {
            try
            {
            using var doc = JsonDocument.Parse(File.ReadAllText(marker));
            if (doc.RootElement.GetProperty("Format").GetInt32() != 1) continue;
            string prefix = marker[..^".recording.json".Length];
            string a = prefix + "-mix.wav", b = prefix + "-mic.wav";
            if (!File.Exists(a) || !File.Exists(b)) continue;
            using var first = new FileStream(a, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            using var second = new FileStream(b, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            foreach (var file in new[] { first, second })
            {
                byte[] header = new byte[44]; file.ReadExactly(header);
                if (Encoding.ASCII.GetString(header, 0, 4) != "RIFF" || Encoding.ASCII.GetString(header, 8, 8) != "WAVEfmt " || BitConverter.ToInt32(header, 16) != 16 || BitConverter.ToInt16(header,20) != 1 || BitConverter.ToInt16(header,22) != 2 || BitConverter.ToInt32(header,24) != AudioFormat.Rate || BitConverter.ToInt16(header,34) != 16 || Encoding.ASCII.GetString(header,36,4) != "data") throw new InvalidDataException("待復原 WAV 格式與錄音格式不符，原檔未變更。");
            }
            long length = Math.Min(first.Length, second.Length) - 44;
            if (length < 0 || length > uint.MaxValue - 44L) continue;
            length -= length % 4;
            // Preserve any unmatched tail before aligning the recovered pair.
            string suffix = File.Exists(a + ".recovery-backup") || File.Exists(b + ".recovery-backup") ? ".recovery-backup-" + Guid.NewGuid().ToString("N") : ".recovery-backup";
            File.Copy(a, a + suffix, false); File.Copy(b, b + suffix, false);
            first.SetLength(44 + length); second.SetLength(44 + length);
            Header(first, (uint)length); Header(second, (uint)length); first.Flush(true); second.Flush(true);
            File.Delete(marker); count++;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException) {errors.Add(error);}
        }
        if(errors.Count>0) throw new IOException($"已復原 {count} 組；另有 {errors.Count} 組無法修復，原檔保留。",new AggregateException(errors));
        return count;
    }
}
