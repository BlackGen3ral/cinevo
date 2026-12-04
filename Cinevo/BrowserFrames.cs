using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace Cinevo;

// One frame is kept ready for the local player. A slow browser skips old frames.
internal sealed class BrowserFrames : IDisposable
{
    private readonly object gate = new();
    private readonly Channel<bool> ready = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite
    });
    private IntPtr allocation;
    private IntPtr pixels;
    private byte[] frame = [];
    private int ySize, uvSize;
    private long lastFrame;
    private int reading;
    private bool finished;

    internal uint Setup(IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, IntPtr pitches, IntPtr lines)
    {
        if (width == 0 || height == 0) return 0;
        var scale = Math.Min(1d, Math.Min(1920d / width, 1080d / height));
        width = Math.Max(2u, ((uint)(width * scale)) & ~1u);
        height = Math.Max(2u, ((uint)(height * scale)) & ~1u);
        static int Align(uint value) => (int)((value + 31u) & ~31u);
        int yPitch = Align(width), uvPitch = Align(width / 2);
        int yLines = Align(height), uvLines = Align(height / 2);
        lock (gate)
        {
            Free();
            ySize = yPitch * yLines;
            uvSize = uvPitch * uvLines;
            try
            {
                allocation = Marshal.AllocHGlobal(ySize + 2 * uvSize + 31);
                pixels = new IntPtr((allocation.ToInt64() + 31) & ~31L);
                frame = new byte[24 + ySize + 2 * uvSize];
            }
            catch (OutOfMemoryException) { Free(); return 0; }
            var dimensions = new[] { (int)width, (int)height, yPitch, uvPitch, yLines, uvLines };
            for (var i = 0; i < dimensions.Length; i++)
                BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(i * 4, 4), dimensions[i]);
        }
        Marshal.Copy(new byte[] { (byte)'I', (byte)'4', (byte)'2', (byte)'0' }, 0, chroma, 4);
        Marshal.WriteInt32(pitches, 0, yPitch);
        Marshal.WriteInt32(pitches, 4, uvPitch);
        Marshal.WriteInt32(pitches, 8, uvPitch);
        Marshal.WriteInt32(lines, 0, yLines);
        Marshal.WriteInt32(lines, 4, uvLines);
        Marshal.WriteInt32(lines, 8, uvLines);
        return 1;
    }

    internal IntPtr Lock(IntPtr opaque, IntPtr planes)
    {
        Marshal.WriteIntPtr(planes, pixels);
        Marshal.WriteIntPtr(planes, IntPtr.Size, pixels + ySize);
        Marshal.WriteIntPtr(planes, 2 * IntPtr.Size, pixels + ySize + uvSize);
        return IntPtr.Zero;
    }

    internal void Display(IntPtr opaque, IntPtr picture)
    {
        var now = Environment.TickCount64;
        if (now - lastFrame < 30) return;
        lock (gate)
        {
            if (finished || pixels == IntPtr.Zero) return;
            Marshal.Copy(pixels, frame, 24, frame.Length - 24);
            lastFrame = now;
        }
        ready.Writer.TryWrite(true);
    }

    internal void Cleanup(IntPtr opaque)
    {
        lock (gate) Free();
    }

    private void Free()
    {
        Marshal.FreeHGlobal(allocation);
        allocation = pixels = IntPtr.Zero;
    }

    internal bool BeginReading() => Interlocked.CompareExchange(ref reading, 1, 0) == 0;

    internal async Task WriteAsync(Stream output, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(24 + 1920 * 1088 + 2 * 960 * 544 + 32768);
        try
        {
            while (await ready.Reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                if (!ready.Reader.TryRead(out _)) continue;
                int length;
                lock (gate)
                {
                    if (finished) break;
                    length = frame.Length;
                    frame.AsSpan().CopyTo(buffer);
                }
                if (length == 0) continue;
                await output.WriteAsync(buffer.AsMemory(0, length), token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            Volatile.Write(ref reading, 0);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            finished = true;
            Free();
            frame = [];
        }
        ready.Writer.TryComplete();
    }
}
