using System.IO;
using System.Text;

namespace Cinevo;

internal sealed class TvConverter(string runtime)
{
    private const int Seconds = 8;
    private readonly SemaphoreSlim slot = new(1);
    private (string Path, DateTime Modified, long Duration) probe;
    private (string Path, DateTime Modified, int Index, byte[] Data)? recent;


    // VLC may mux audio from the keyframe preceding a seek. Keep the transport
    // tables and start the discontinuous segment at the first video PES packet.
    private static byte[] TrimPreroll(byte[] data)
    {
        const int packet = 188;
        var firstPayload = -1;
        for (int i = 0; i + packet <= data.Length; i += packet)
        {
            if (data[i] != 0x47 || (data[i+1] & 0x40) == 0) continue;
            var start = i + 4 + ((data[i+3] & 0x20) == 0 ? 0 : data[i+4] + 1);
            if (start + 4 > i + packet || data[start] != 0 || data[start+1] != 0 || data[start+2] != 1) continue;
            if (firstPayload < 0) firstPayload = i;
            if ((data[start+3] & 0xf0) != 0xe0) continue;
            if (i - firstPayload < packet * 12) return data;
            Buffer.BlockCopy(data,i,data,firstPayload,data.Length-i);
            Array.Resize(ref data,firstPayload + data.Length-i);
            return data;
        }
        throw new InvalidDataException("O vídeo não pôde ser convertido para a TV.");
    }

    public async Task<byte[]?> ConvertAsync(string path, int? index, CancellationToken token)
    {
        if (!File.Exists(path) || index < 0) return null;
        await slot.WaitAsync(token);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(40));
            var cancel = timeout.Token;
            var modified = File.GetLastWriteTimeUtc(path);
            if (probe.Path != path || probe.Modified != modified)
            {
                using var player = new VlcEngine(runtime, headless:true);
                player.Open(path, IntPtr.Zero);
                while (player.Length <= 0 && player.State is not (5 or 6 or 7))
                    await Task.Delay(50,cancel);
                if (player.Length is <= 0 or > 1000000000) return null;
                probe = (path,modified,player.Length);
            }
            if (index == null)
            {
                var list = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:9\n#EXT-X-MEDIA-SEQUENCE:0\n#EXT-X-PLAYLIST-TYPE:VOD\n");
                for (var i = 0; i * Seconds * 1000L < probe.Duration; i++)
                {
                    if (i > 0) list.Append("#EXT-X-DISCONTINUITY\n");
                    double length = Math.Min(Seconds,probe.Duration / 1000d - i * Seconds);
                    list.Append(FormattableString.Invariant($"#EXTINF:{length:0.000},\n{i}.ts\n"));
                }
                return Encoding.UTF8.GetBytes(list.Append("#EXT-X-ENDLIST\n").ToString());
            }
            var start = (long)index.Value * Seconds;
            if (start * 1000 >= probe.Duration) return null;
            if (recent is {} cached && cached.Path == path && cached.Modified == modified && cached.Index == index)
                return cached.Data;

            var output = Path.Combine(Path.GetTempPath(), $"cinevo-tv-{Guid.NewGuid():N}.ts");
            try
            {
                using (var encoder = new VlcEngine(runtime,headless:true))
                {
                    var file = output.Replace('\\','/');
                    if (file.Contains('"')) return null;
                    encoder.Open(path, IntPtr.Zero, ":start-time=" + start, ":stop-time=" + (start + Seconds),
                        ":no-sout-all", ":no-sout-keep", ":no-spu", ":sout-file-no-overwrite",
                        ":sout=#transcode{vcodec=h264,venc=x264{preset=veryfast,tune=zerolatency,keyint=48},vb=2800,maxwidth=1280,maxheight=720,acodec=mp4a,ab=160,channels=2,samplerate=48000}:std{access=file,mux=ts,dst=\"" + file + "\"}");
                    while (encoder.State is not (5 or 6 or 7)) await Task.Delay(40,cancel);
                    if (encoder.State == 7) return null;
                }
                if (!File.Exists(output) || new FileInfo(output).Length is < 188 or > 16777216) return null;
                var data = TrimPreroll(await File.ReadAllBytesAsync(output,cancel));
                recent = (path,modified,index.Value,data);
                return data;
            }
            finally { File.Delete(output); }
        }
        finally { slot.Release(); }
    }
}
