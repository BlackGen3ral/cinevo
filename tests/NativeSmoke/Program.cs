using System.Text;
using Cinevo;
var root = Path.Combine(Path.GetTempPath(), "Cinevo-player-" + Guid.NewGuid());
Directory.CreateDirectory(root);
try
{
    var video = Path.Combine(root, "Vídeo de teste.avi");
    CreateAvi(video);
    var conversion = new TvConverter(args[0]);
    var fixture = args.Length > 1 ? args[1] : video;
    var playlist = await conversion.ConvertAsync(fixture,null,default);
    if (playlist == null || !Encoding.UTF8.GetString(playlist).Contains("1.ts")) throw new Exception("Lista HLS inválida");
    foreach (var segment in args.Length > 1 ? new[]{0,1,4} : new[]{0,1})
    {
        var packet = await conversion.ConvertAsync(fixture,segment,default);
        if (packet == null || packet[0] != 0x47 || packet.Length % 188 != 0) throw new Exception("Conversão TS inválida");

        var part = Path.Combine(root, segment + ".ts");
        File.WriteAllBytes(part,packet);
        using var testPlayer = new VlcEngine(args[0],headless:true);
        testPlayer.Open(part,IntPtr.Zero);
        for (var i=0;i<100 && testPlayer.Time<150 && testPlayer.State!=7;i++) await Task.Delay(40);
        Console.WriteLine($"TV HLS {segment} · {packet.Length} bytes · {testPlayer.Length} ms · áudio {testPlayer.Tracks(true).Count}");
        if (testPlayer.Time < 150 || testPlayer.Length > 9500 || testPlayer.State == 7 || args.Length > 1 && testPlayer.Tracks(true).Count < 2)
            throw new Exception("O trecho convertido não reproduziu corretamente.");
    }
    using (var frames = new BrowserFrames())
    using (var embedded = new VlcEngine(args[0], silent: true))
    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
    {
        embedded.UseBrowserFrames(frames);
        embedded.Open(video, IntPtr.Zero);
        if (!frames.BeginReading()) throw new Exception("O player interno não abriu o fluxo.");
        using var output = new FirstFrameStream(timeout);
        try { await frames.WriteAsync(output, timeout.Token); }
        catch (OperationCanceledException) { }
        var frame = output.ToArray();
        if (frame.Length < 24 || BitConverter.ToInt32(frame, 0) != 160 || BitConverter.ToInt32(frame, 4) != 96 ||
            frame.AsSpan(24).ToArray().Distinct().Count() < 16)
            throw new Exception("O fluxo integrado não entregou um quadro de vídeo válido.");
        Console.WriteLine("PASS: LibVLC enviou um quadro de vídeo real para o player integrado.");
    }
    using var player = new VlcEngine(args[0], true);
    player.Open(video, IntPtr.Zero);
    for (var i = 0; i < 100 && (player.State != 3 || player.Time < 400); i++) { if (player.State == 7) throw new Exception("Falha ao decodificar o AVI"); Thread.Sleep(100); }
    if (player.State != 3 || player.Time < 300 || player.Length < 5000) throw new Exception($"Vídeo não avançou: state={player.State}, time={player.Time}, length={player.Length}");
    _ = player.TrackLanguages();
    player.Pause(true); Thread.Sleep(300); if (player.State != 4) throw new Exception("Pausa não funcionou");
    player.Time = 4000; player.Pause(false); Thread.Sleep(700); if (player.Time < 3900) throw new Exception("Busca na linha do tempo não funcionou");
    Console.WriteLine($"PASS: LibVLC real decodificou AVI em caminho Unicode, reproduziu, pausou e avançou para {player.Time}ms.");
    var preview=VlcEngine.ReadPreview(args[0],video,5000,CancellationToken.None);
    if(preview==null||preview.Pixels.Length!=256*144*4||preview.Milliseconds<4400||(preview.Pixels[0]<80||preview.Pixels[0]>140))throw new Exception("Prévia real após seek não foi decodificada");
    Console.WriteLine("PASS: prévia real em memória, sem áudio, após seek para "+preview.Milliseconds+"ms.");
    var subtitle = Path.Combine(root, "Legenda de teste.srt"); File.WriteAllText(subtitle,"1\n00:00:01,000 --> 00:00:09,000\nCinevo - teste de legenda\n");
    if (player.AddSubtitle(subtitle) != 0) throw new Exception("Legenda externa não foi aceita");
    for (var i=0;i<20 && player.Tracks(false).Count<2;i++) Thread.Sleep(100);
    if (player.Tracks(false).Count<2) throw new Exception("Faixa de legenda não foi enumerada");
    player.SubtitleDelay = 250000;
    if (player.SubtitleDelay != 250000) throw new Exception("Atraso da legenda não foi aplicado");
    player.SubtitleDelay = -500000;
    if (player.SubtitleDelay != -500000) throw new Exception("Adiantamento da legenda não foi aplicado");
    player.SubtitleDelay = 0;
    Console.WriteLine("PASS: legenda SRT externa carregada e enumerada pelo LibVLC.");
    var audio = Path.Combine(root, "Áudio de teste.wav");
    using (var wav = new BinaryWriter(File.Create(audio))) { wav.Write(Encoding.ASCII.GetBytes("RIFF")); wav.Write(36 + 44100 * 2 * 5); wav.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); wav.Write(16); wav.Write((short)1); wav.Write((short)1); wav.Write(44100); wav.Write(88200); wav.Write((short)2); wav.Write((short)16); wav.Write(Encoding.ASCII.GetBytes("data")); wav.Write(44100 * 2 * 5); wav.Write(new byte[44100 * 2 * 5]); }
    player.Open(audio, IntPtr.Zero);
    for (var i=0;i<60 && (player.Time<300 || player.Tracks(true).Count<2);i++) Thread.Sleep(100);
    if (player.State!=3 || player.Tracks(true).Count<2) throw new Exception("Áudio PCM não foi decodificado");
    Console.WriteLine("PASS: LibVLC real reproduziu áudio PCM e enumerou as faixas.");
}
finally { Directory.Delete(root, true); }
static void CreateAvi(string path)
{
    const int width = 160, height = 96, fps = 10, frames = 100, frameSize = width * height * 3;
    using var writer = new BinaryWriter(File.Create(path));
    void Four(string s) => writer.Write(Encoding.ASCII.GetBytes(s));
    long Begin(string type, string? list = null) { Four(type); var pos = writer.BaseStream.Position; writer.Write(0); if (list != null) Four(list); return pos; }
    void End(long pos) { var end = writer.BaseStream.Position; writer.BaseStream.Position = pos; writer.Write((int)(end - pos - 4)); writer.BaseStream.Position = end; }
    var riff = Begin("RIFF", "AVI "); var hdrl = Begin("LIST", "hdrl");
    var avih = Begin("avih"); writer.Write(1000000 / fps); writer.Write(frameSize * fps); writer.Write(0); writer.Write(16); writer.Write(frames); writer.Write(0); writer.Write(1); writer.Write(frameSize); writer.Write(width); writer.Write(height); writer.Write(new byte[16]); End(avih);
    var strl = Begin("LIST", "strl"); var strh = Begin("strh"); Four("vids"); Four("DIB "); writer.Write(0); writer.Write((short)0); writer.Write((short)0); writer.Write(0); writer.Write(1); writer.Write(fps); writer.Write(0); writer.Write(frames); writer.Write(frameSize); writer.Write(-1); writer.Write(0); writer.Write((short)0); writer.Write((short)0); writer.Write((short)width); writer.Write((short)height); End(strh);
    var strf = Begin("strf"); writer.Write(40); writer.Write(width); writer.Write(height); writer.Write((short)1); writer.Write((short)24); writer.Write(0); writer.Write(frameSize); writer.Write(new byte[16]); End(strf); End(strl); End(hdrl);
    var movi = Begin("LIST", "movi"); var moviStart = writer.BaseStream.Position - 4; var indexes = new List<(int Offset,int Size)>();
    for (var frame = 0; frame < frames; frame++) { var offset = (int)(writer.BaseStream.Position - moviStart); var chunk = Begin("00db"); var pixels = new byte[frameSize]; for(var y=0;y<height;y++) for(var x=0;x<width;x++) { var i=(y*width+x)*3; pixels[i]=(byte)(frame*2); pixels[i+1]=(byte)(x*255/width); pixels[i+2]=(byte)(y*255/height); } writer.Write(pixels); End(chunk); indexes.Add((offset,frameSize)); }
    End(movi); var idx = Begin("idx1"); foreach(var item in indexes) { Four("00db"); writer.Write(16); writer.Write(item.Offset); writer.Write(item.Size); } End(idx); End(riff);
}

sealed class FirstFrameStream(CancellationTokenSource stop) : MemoryStream
{
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await base.WriteAsync(buffer, cancellationToken);
        stop.Cancel();
    }
}
