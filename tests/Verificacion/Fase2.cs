using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RadioEmblema.Audio.DSP;
using RadioEmblema.Audio.Engine;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Data;

static class Fase2
{
    static int fails;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "OK   " : "FALLO ") + what); if (!ok) fails++; }
    static long Alloc(Action a) { a(); long b = GC.GetAllocatedBytesForCurrentThread(); a(); return GC.GetAllocatedBytesForCurrentThread() - b; }

    static double Goertzel(ReadOnlySpan<float> x, int stride, int offset, double freq, double fs)
    {
        double w = 2 * Math.PI * freq / fs, c = 2 * Math.Cos(w), s1 = 0, s2 = 0;
        for (int i = offset; i < x.Length; i += stride) { double s0 = x[i] + c * s1 - s2; s2 = s1; s1 = s0; }
        return s1 * s1 + s2 * s2 - c * s1 * s2;
    }

    public static async Task<int> RunAsync()
    {
        Utilities();
        Parsers();
        EngineTest();
        FmTest();
        AmTest();
        RadioBrowserTest();
        await InternetSourceTests();
        return fails;
    }

    static void Utilities()
    {
        // Remuestreador 44,1 → 48 kHz por bloques irregulares.
        var rs = new StreamingResampler(1, 44_100, 48_000);
        var input = new float[44_100]; for (int i = 0; i < input.Length; i++) input[i] = MathF.Sin(2 * MathF.PI * 1000 * i / 44_100f);
        var output = new List<float>(); var rnd = new Random(1); int pos = 0; var buf = new float[4096];
        while (pos < input.Length) { int n = Math.Min(rnd.Next(1, 700), input.Length - pos); int p = rs.Process(input.AsSpan(pos, n), buf); output.AddRange(buf.Take(p)); pos += n; }
        var o = output.ToArray();
        double e1k = Goertzel(o.AsSpan(1000), 1, 0, 1000, 48_000), etot = o.Skip(1000).Sum(v => (double)v * v) * (o.Length - 1000) / 2;
        Check(Math.Abs(o.Length - 48_000) < 5, $"Remuestreador: {o.Length} tramas a 48 kHz por 44 100 de entrada");
        Check(e1k / etot > 0.99, $"Remuestreador: pureza del tono {e1k / etot:F4}");
        var rs2 = new StreamingResampler(2, 47_500, 48_000); var inp2 = new float[2000]; var out2 = new float[2048];
        int need = rs2.InputFramesFor(960); int prod = rs2.Process(inp2.AsSpan(0, need * 2), out2.AsSpan(0, 1920));
        Check(prod == 960, $"InputFramesFor exacto ({need} → {prod})");
        Check(Alloc(() => { int k = rs2.InputFramesFor(960); rs2.Process(inp2.AsSpan(0, k * 2), out2); }) == 0, "Remuestreador Zero-GC");

        // Decimador FIR.
        var dec = new FirDecimator(4, 63, 5_000, 48_000); var dcIn = new float[4800]; Array.Fill(dcIn, 1f); var dcOut = new float[1300];
        int dn = dec.Process(dcIn, dcOut); Check(dn == 1200 && Math.Abs(dcOut[dn - 1] - 1f) < 1e-3, "Decimador FIR: /4 y ganancia DC 1");
        var hf = new float[4800]; for (int i = 0; i < hf.Length; i++) hf[i] = MathF.Sin(2 * MathF.PI * 15_000 * i / 48_000f);
        dec.Reset(); dn = dec.Process(hf, dcOut); Check(DspMath.Peak(dcOut.AsSpan(100, dn - 100)) < 0.01f, "Decimador FIR: rechaza 15 kHz (antialias)");
        Check(Alloc(() => dec.Process(hf, dcOut)) == 0, "Decimador Zero-GC");

        var bp = BackoffPolicy.Streaming; var d1 = bp.NextDelay(); var d2 = bp.NextDelay(); for (int i = 0; i < 20; i++) bp.NextDelay();
        var dmax = bp.NextDelay(); Check(d1.TotalMilliseconds is >= 400 and <= 600 && d2 > d1 * 1.3 && dmax.TotalSeconds <= 36, $"Backoff {d1.TotalMilliseconds:F0} ms → {d2.TotalMilliseconds:F0} ms → máx {dmax.TotalSeconds:F1} s");
    }

    static byte[] Mp3Frame(Random rnd)
    {
        var f = new byte[417]; rnd.NextBytes(f); f[0] = 0xFF; f[1] = 0xFB; f[2] = 0x90; f[3] = 0x40; return f;
    }

    static byte[] AdtsFrame(Random rnd, int payload = 200)
    {
        int len = 7 + payload; var f = new byte[len]; rnd.NextBytes(f);
        f[0] = 0xFF; f[1] = 0xF1; f[2] = 0x50; f[3] = (byte)(0x80 | ((len >> 11) & 3)); f[4] = (byte)((len >> 3) & 0xFF); f[5] = (byte)(((len & 7) << 5) | 0x1F); f[6] = 0xFC; return f;
    }

    static uint[] OggCrcTable = Enumerable.Range(0, 256).Select(i => { uint r = (uint)i << 24; for (int j = 0; j < 8; j++) r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1; return r; }).ToArray();

    static byte[] OggPage(byte flags, int seq, List<byte[]> segmentsData, bool lastContinues = false)
    {
        // segmentsData: paquetes (o trozos) a empaquetar; si lastContinues, el último no se cierra.
        var lacing = new List<byte>(); var body = new List<byte>();
        for (int p = 0; p < segmentsData.Count; p++)
        {
            var pk = segmentsData[p]; int len = pk.Length;
            while (len >= 255) { lacing.Add(255); len -= 255; }
            if (!(lastContinues && p == segmentsData.Count - 1)) lacing.Add((byte)len);
            body.AddRange(pk);
        }
        var page = new List<byte>(); page.AddRange(Encoding.ASCII.GetBytes("OggS")); page.Add(0); page.Add(flags);
        page.AddRange(new byte[8]); page.AddRange(BitConverter.GetBytes(1234)); page.AddRange(BitConverter.GetBytes(seq)); page.AddRange(new byte[4]);
        page.Add((byte)lacing.Count); page.AddRange(lacing); page.AddRange(body);
        var arr = page.ToArray(); uint crc = 0; foreach (byte b in arr) crc = (crc << 8) ^ OggCrcTable[((crc >> 24) & 0xFF) ^ b];
        BitConverter.GetBytes(crc).CopyTo(arr, 22); return arr;
    }

    static List<byte[]> TsPackets(int pid, byte[] payload, bool pusi, ref int cc)
    {
        var list = new List<byte[]>(); int off = 0; bool first = true;
        while (off < payload.Length)
        {
            var p = new byte[188]; p[0] = 0x47; p[1] = (byte)(((first && pusi) ? 0x40 : 0) | ((pid >> 8) & 0x1F)); p[2] = (byte)pid;
            int remain = payload.Length - off;
            if (remain >= 184) { p[3] = (byte)(0x10 | (cc++ & 0xF)); Array.Copy(payload, off, p, 4, 184); off += 184; }
            else
            {
                p[3] = (byte)(0x30 | (cc++ & 0xF)); int afLen = 183 - remain; p[4] = (byte)afLen;
                if (afLen > 0) { p[5] = 0; for (int i = 6; i < 5 + afLen; i++) p[i] = 0xFF; }
                Array.Copy(payload, off, p, 5 + afLen, remain); off += remain;
            }
            list.Add(p); first = false;
        }
        return list;
    }

    public static byte[] BuildTsSegment(List<byte[]> adtsFrames, ref int ccPat, ref int ccPmt, ref int ccAud)
    {
        var pat = new byte[] { 0, 0x00, 0xB0, 13, 0, 1, 0xC1, 0, 0, 0, 1, 0xE1, 0x00, 0, 0, 0, 0 };
        var pmt = new byte[] { 0, 0x02, 0xB0, 18, 0, 1, 0xC1, 0, 0, 0xE1, 0x01, 0xF0, 0x00, 0x0F, 0xE1, 0x01, 0xF0, 0x00, 0, 0, 0, 0 };
        var ms = new MemoryStream();
        foreach (var p in TsPackets(0, pat.Concat(Enumerable.Repeat((byte)0xFF, 184 - pat.Length)).ToArray(), true, ref ccPat)) ms.Write(p);
        foreach (var p in TsPackets(0x100, pmt.Concat(Enumerable.Repeat((byte)0xFF, 184 - pmt.Length)).ToArray(), true, ref ccPmt)) ms.Write(p);
        foreach (var fr in adtsFrames.Chunk(4))
        {
            var es = fr.SelectMany(x => x).ToArray();
            var pes = new byte[] { 0, 0, 1, 0xC0, 0, 0, 0x80, 0x80, 5, 0x21, 0, 1, 0, 1 }.Concat(es).ToArray();
            foreach (var p in TsPackets(0x101, pes, true, ref ccAud)) ms.Write(p);
        }
        return ms.ToArray();
    }

    static void Parsers()
    {
        var rnd = new Random(7);
        // MP3 con ID3 y basura intermedia, por trozos.
        var stream = new MemoryStream();
        stream.Write(new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0, 0, 0, 20 }); stream.Write(new byte[20]);
        for (int i = 0; i < 20; i++) { stream.Write(Mp3Frame(rnd)); if (i == 5) { var g = new byte[37]; rnd.NextBytes(g); stream.Write(g); } }
        var mp3 = stream.ToArray(); var sp = new CompressedFrameSplitter(StreamCodec.Mp3); int frames = 0, rate = 0;
        for (int off = 0; off < mp3.Length; off += 100) { sp.Write(mp3.AsSpan(off, Math.Min(100, mp3.Length - off))); while (sp.TryReadFrame(out var fr)) { frames++; rate = sp.LastSampleRate; if (fr.Length != 417) frames += 1000; } }
        Check(frames == 20 && rate == 44_100, $"Separador MP3: {frames}/20 tramas, ID3 y basura saltados");
        var hdrOk = MpegAudioHeader.TryParse(new byte[] { 0xFF, 0xFB, 0x90, 0x40 }, out var mh);
        Check(hdrOk && mh.FrameLength == 417 && mh.BitrateKbps == 128 && mh.Channels == 2, "Cabecera MPEG-1 Layer III 128 kbit/s");

        var adts = new MemoryStream(); for (int i = 0; i < 15; i++) adts.Write(AdtsFrame(rnd));
        var sa = new CompressedFrameSplitter(StreamCodec.Aac); var aBytes = adts.ToArray(); int af = 0;
        for (int off = 0; off < aBytes.Length; off += 333) { sa.Write(aBytes.AsSpan(off, Math.Min(333, aBytes.Length - off))); while (sa.TryReadFrame(out _)) af++; }
        Check(af == 15 && sa.LastSampleRate == 44_100 && sa.LastChannels == 2, $"Separador AAC ADTS: {af}/15 tramas");
        Check(InternetRadioSource.SniffCodec(aBytes) == StreamCodec.Aac && InternetRadioSource.SniffCodec(mp3.AsSpan(30)) == StreamCodec.Mp3 && InternetRadioSource.SniffCodec("OggS...."u8) == StreamCodec.Ogg, "Detección de códec por contenido");

        // Ogg Vorbis.
        var id = new byte[30]; id[0] = 1; Encoding.ASCII.GetBytes("vorbis").CopyTo(id, 1); id[11] = 2; BitConverter.GetBytes(44_100).CopyTo(id, 12);
        var comment = new byte[40]; comment[0] = 3; Encoding.ASCII.GetBytes("vorbis").CopyTo(comment, 1);
        var setup = new byte[300]; setup[0] = 5; Encoding.ASCII.GetBytes("vorbis").CopyTo(setup, 1);
        var a1 = new byte[100]; var a2 = new byte[600]; var a3 = new byte[300]; a1[0] = 0x10; a2[0] = 0x20; a3[0] = 0x30;
        var oggStream = new MemoryStream();
        oggStream.Write(OggPage(0x02, 0, new() { id }));
        oggStream.Write(OggPage(0, 1, new() { comment, setup }));
        oggStream.Write(OggPage(0, 2, new() { a1, a2, a3[..255] }, lastContinues: true));
        oggStream.Write(OggPage(0x01, 3, new() { a3[255..] }));
        var oggBytes = oggStream.ToArray();
        var or = new OggPacketReader(); var sizes = new List<int>();
        for (int off = 0; off < oggBytes.Length; off += 77) { or.Write(oggBytes.AsSpan(off, Math.Min(77, oggBytes.Length - off))); while (or.TryReadAudioPacket(out var pk)) sizes.Add(pk.Length); }
        Check(or.HeadersComplete && or.Codec == OggCodecKind.Vorbis && or.SampleRate == 44_100 && or.Channels == 2 && or.SetupHeader.Length == 300, "Ogg: cabeceras Vorbis (csd-0/csd-1) detectadas");
        Check(sizes.SequenceEqual(new[] { 100, 600, 300 }), $"Ogg: paquetes reensamblados [{string.Join(",", sizes)}] (incluido uno partido entre páginas)");
        var corrupt = OggPage(0, 4, new() { new byte[10] }); corrupt[30] ^= 0xFF; or.Write(corrupt); Check(!or.TryReadAudioPacket(out _), "Ogg: página con CRC incorrecto descartada");
        // Continuación huérfana (página 6 sin la 5): su primer paquete se descarta; el siguiente completo se entrega.
        var orphan = OggPage(0x01, 6, new() { new byte[40], new byte[70] }); var orSizes = new List<int>(); or.Write(orphan); while (or.TryReadAudioPacket(out var pk2)) orSizes.Add(pk2.Length);
        Check(orSizes.SequenceEqual(new[] { 70 }), $"Ogg: continuación huérfana descartada [{string.Join(",", orSizes)}]");

        // MPEG-TS.
        var adtsFrames = Enumerable.Range(0, 12).Select(_ => AdtsFrame(rnd, 300)).ToList(); int c1 = 0, c2 = 0, c3 = 0;
        var ts = BuildTsSegment(adtsFrames, ref c1, ref c2, ref c3);
        var demux = new MpegTsDemuxer(); CompressedFrameSplitter? tsSplit = null; int tsFrames = 0;
        for (int off = 0; off < ts.Length; off += 1000) { demux.Process(ts.AsSpan(off, Math.Min(1000, ts.Length - off)), ref tsSplit, c => new CompressedFrameSplitter(c)); while (tsSplit != null && tsSplit.TryReadFrame(out var f)) { if (f.Length == 307) tsFrames++; } }
        Check(MpegTsDemuxer.LooksLikeTransportStream(ts) && demux.AudioCodec == StreamCodec.Aac && tsFrames == 12, $"MPEG-TS: PAT/PMT/PES → {tsFrames}/12 tramas ADTS");

        // HLS.
        var master = HlsPlaylist.Parse("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=64000,CODECS=\"mp4a.40.5\"\nlow/index.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=128000,CODECS=\"mp4a.40.2,mp4a.40.5\"\nmid/index.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=320000\nhigh/index.m3u8\n", new Uri("https://x.es/radio/master.m3u8"));
        Check(master.IsMaster && master.Variants.Count == 3 && master.SelectVariant(256_000).AbsoluteUri == "https://x.es/radio/mid/index.m3u8" && master.Variants[1].Codecs == "mp4a.40.2,mp4a.40.5", "HLS: lista maestra y selección de variante (128 kbit/s)");
        var media = HlsPlaylist.Parse("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:6\n#EXT-X-MEDIA-SEQUENCE:1500\n#EXT-X-KEY:METHOD=AES-128,URI=\"key.bin\",IV=0x000102030405060708090A0B0C0D0E0F\n#EXTINF:6.0,\nseg1500.ts\n#EXTINF:5.9,\nseg1501.ts\n#EXT-X-KEY:METHOD=NONE\n#EXTINF:6.1,\n/abs/seg1502.aac\n", new Uri("https://x.es/radio/mid/index.m3u8"));
        Check(!media.IsMaster && media.Segments.Count == 3 && media.Segments[1].Sequence == 1501 && media.Segments[0].KeyUri!.AbsoluteUri == "https://x.es/radio/mid/key.bin" && media.Segments[0].KeyIv![15] == 0x0F && media.Segments[2].KeyUri == null && media.Segments[2].Uri.AbsoluteUri == "https://x.es/abs/seg1502.aac" && media.TargetDuration == 6 && !media.IsEnded, "HLS: lista de medios, secuencias, AES-128 e IV");
        Check(HlsPlaylist.Parse("#EXTM3U\n#EXT-X-MAP:URI=\"init.mp4\"\n#EXTINF:4,\na.m4s\n#EXT-X-ENDLIST", new Uri("https://x.es/a.m3u8")).UsesFragmentedMp4, "HLS: fMP4 detectado (EXT-X-MAP)");

        // ICY.
        var audio = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray(); var icyStream = new MemoryStream();
        var meta = Encoding.UTF8.GetBytes("StreamTitle='Canción de prueba – Artista';StreamUrl='';"); int metaBlocks = (meta.Length + 15) / 16;
        icyStream.Write(audio, 0, 16); icyStream.WriteByte((byte)metaBlocks); icyStream.Write(meta); icyStream.Write(new byte[metaBlocks * 16 - meta.Length]);
        icyStream.Write(audio, 16, 16); icyStream.WriteByte(0); icyStream.Write(audio, 32, 16); icyStream.WriteByte(0); icyStream.Write(audio, 48, 16);
        var icy = new IcyMetadataFilter(16); var icyBytes = icyStream.ToArray(); var outAudio = new List<byte>();
        for (int off = 0; off < icyBytes.Length; off += 7) { var chunk = icyBytes.AsSpan(off, Math.Min(7, icyBytes.Length - off)).ToArray(); int n = icy.Filter(chunk); outAudio.AddRange(chunk.Take(n)); }
        Check(outAudio.SequenceEqual(audio) && icy.Title == "Canción de prueba – Artista" && icy.TitleChanged, $"ICY: audio limpio y título «{icy.Title}»");
    }

    sealed class SineSource : IBufferedRadioSource
    {
        double ph; public int Rate = 44_100;
        public SourceKind Kind => SourceKind.Internet; public PlaybackState State => PlaybackState.Reproduciendo; public int SampleRate => Rate; public int Channels => 2;
        public float BufferFillRatio => 0.35f; public float TargetFillRatio => 0.35f;
        public bool CanTune(in TuneRequest r) => true; public Task StartAsync(TuneRequest r, CancellationToken c) => Task.CompletedTask; public Task StopAsync(CancellationToken c) => Task.CompletedTask;
        public int ReadSamples(Span<float> d) { for (int i = 0; i + 1 < d.Length; i += 2) { float s = 0.5f * MathF.Sin((float)ph); d[i] = s; d[i + 1] = s; ph += 2 * Math.PI * 1000 / Rate; } return d.Length & ~1; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    static void EngineTest()
    {
        var engine = new AudioEngine { Volume = 1f }; var src = new SineSource(); engine.SetSource(src);
        var outBuf = new float[960 * 2]; var all = new List<float>();
        for (int i = 0; i < 100; i++) { engine.Render(outBuf, 2, 48_000); if (i >= 10) all.AddRange(outBuf); }
        var arr = all.ToArray(); double e1k = Goertzel(arr, 2, 0, 1000, 48_000), etot = arr.Where((v, i) => i % 2 == 0).Sum(v => (double)v * v) * (arr.Length / 2) / 2;
        Check(e1k / etot > 0.98 && DspMath.Peak(arr) > 0.4f, $"AudioEngine: 44,1 → 48 kHz, tono limpio ({e1k / etot:F3}), pico {DspMath.Peak(arr):F2}");
        Check(Alloc(() => engine.Render(outBuf, 2, 48_000)) == 0, "AudioEngine.Render Zero-GC (incluida publicación de niveles)");
        engine.Muted = true; for (int i = 0; i < 5; i++) engine.Render(outBuf, 2, 48_000); Check(DspMath.Peak(outBuf) < 1e-4f, "Silencio con rampa");
        engine.Muted = false; engine.SetSource(null); engine.Render(outBuf, 2, 48_000); Check(DspMath.Peak(outBuf) == 0f, "Sin fuente: silencio");
        EventBus.DispatchPending();
    }

    // ---------- Generador FM + RDS ----------
    static List<bool> RdsBits(string ps, byte[] rt)
    {
        ushort pi = 0xE211; var groups = new List<ushort[]>();
        for (int seg = 0; seg < 4; seg++) groups.Add(new ushort[] { pi, (ushort)((0 << 12) | (10 << 5) | seg), 0xE0CD, (ushort)((ps[seg * 2] << 8) | ps[seg * 2 + 1]) });
        var rtp = rt.Concat(new byte[] { 0x0D }).ToList(); while (rtp.Count % 4 != 0) rtp.Add((byte)' ');
        for (int seg = 0; seg < rtp.Count / 4; seg++) groups.Add(new ushort[] { pi, (ushort)((2 << 12) | (10 << 5) | seg), (ushort)((rtp[seg * 4] << 8) | rtp[seg * 4 + 1]), (ushort)((rtp[seg * 4 + 2] << 8) | rtp[seg * 4 + 3]) });
        var bits = new List<bool>();
        for (int rep = 0; rep < 60; rep++) foreach (var g in groups) for (int b = 0; b < 4; b++) { uint block = RdsDecoder.EncodeBlock(g[b], b); for (int k = 25; k >= 0; k--) bits.Add(((block >> k) & 1) != 0); }
        return bits;
    }

    /// IQ u8 sintético de un transmisor FM estéreo (L 1 kHz, R 2,5 kHz) con RDS: PS «RADIO 1», RT «Buenos días», PI E211.
    public static byte[] SyntheticFmIq(double seconds)
    {
        const int fs = DspConstants.IqSampleRate; int total = (int)(fs * seconds);
        var bits = RdsBits("RADIO 1 ", Encoding.Latin1.GetBytes("Buenos d").Concat(new byte[] { 0x84 }).Concat(Encoding.Latin1.GetBytes("as")).ToArray());
        var diff = new bool[bits.Count]; bool prev = false; for (int i = 0; i < bits.Count; i++) { prev ^= bits[i]; diff[i] = prev; }
        var iq = new byte[total * 2]; double phase = 0, psi0 = 0.7; var rnd = new Random(3);
        for (int n = 0; n < total; n++)
        {
            double t = n / (double)fs, psi = 2 * Math.PI * 19_000 * t + psi0;
            double l = 0.5 * Math.Sin(2 * Math.PI * 1000 * t), r = 0.5 * Math.Sin(2 * Math.PI * 2500 * t);
            long chip = (long)(t * 2375); int bitIdx = (int)(chip / 2) % diff.Length; bool firstHalf = chip % 2 == 0;
            double rds = diff[bitIdx] ? (firstHalf ? 1 : -1) : (firstHalf ? -1 : 1);
            double mpx = 0.85 * ((l + r) / 2 + (l - r) / 2 * Math.Sin(2 * psi)) + 0.09 * Math.Sin(psi) + 0.045 * rds * Math.Sin(3 * psi);
            phase += 2 * Math.PI * 75_000 * mpx / fs;
            double i_ = 0.6 * Math.Cos(phase) + (rnd.NextDouble() - 0.5) * 0.02, q_ = 0.6 * Math.Sin(phase) + (rnd.NextDouble() - 0.5) * 0.02;
            iq[2 * n] = (byte)Math.Clamp(Math.Round(127.5 + 127 * i_), 0, 255); iq[2 * n + 1] = (byte)Math.Clamp(Math.Round(127.5 + 127 * q_), 0, 255);
        }
        return iq;
    }

    static void FmTest()
    {
        Check(RdsDecoder.Syndrome(RdsDecoder.EncodeBlock(0xE211, 0)) == 0x0FC && RdsDecoder.Syndrome(RdsDecoder.EncodeBlock(0x1234, 3)) == 0x1B4, "RDS: palabras de comprobación y síndromes A/D");
        const int fs = DspConstants.IqSampleRate; const double seconds = 4.0;
        var iq = SyntheticFmIq(seconds);
        var rdsDec = new RdsDecoder(); var fm = new FmDemodulator(DemodulationMode.Wfm, rdsDec);
        var fIq = new float[32768]; var audio = new float[8192]; var collected = new List<float>(); int processed = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int off = 0; off < iq.Length; off += 32768)
        {
            int n = Math.Min(32768, iq.Length - off); DspMath.ConvertIqUInt8ToFloat(iq.AsSpan(off, n), fIq);
            int produced = fm.Process(fIq.AsSpan(0, n), audio); processed += n / 2;
            if (processed > fs * 2) collected.AddRange(audio.Take(produced));
        }
        sw.Stop();
        var a = collected.ToArray(); double fsA = DspConstants.AudioSampleRate;
        double l1 = Goertzel(a, 2, 0, 1000, fsA), l25 = Goertzel(a, 2, 0, 2500, fsA), r1 = Goertzel(a, 2, 1, 1000, fsA), r25 = Goertzel(a, 2, 1, 2500, fsA);
        double sepL = 10 * Math.Log10(l1 / l25), sepR = 10 * Math.Log10(r25 / r1);
        Console.WriteLine($"   FM: {seconds} s de IQ demodulados en {sw.ElapsedMilliseconds} ms ({seconds * 1000 / sw.ElapsedMilliseconds:F1}× tiempo real)");
        Check(fm.IsStereo, "FM: piloto de 19 kHz enganchado → estéreo");
        Check(sepL > 20 && sepR > 20, $"FM: separación estéreo L {sepL:F1} dB, R {sepR:F1} dB");
        Check(rdsDec.IsSynchronized && rdsDec.ProgramService == "RADIO 1", $"RDS: PS «{rdsDec.ProgramService}», {rdsDec.GroupsDecoded} grupos");
        Check(rdsDec.RadioText == "Buenos días", $"RDS: RadioText «{rdsDec.RadioText}» (con tilde de la tabla RDS)");
        Check(rdsDec.ProgramIdentification == 0xE211, $"RDS: PI {rdsDec.ProgramIdentification:X4}");
        Check(fm.Metrics.SnrDb > 10, $"FM: SNR estimada {fm.Metrics.SnrDb:F1} dB, nivel {fm.Metrics.LevelDbfs:F1} dBFS");
        DspMath.ConvertIqUInt8ToFloat(iq.AsSpan(0, 32768), fIq);
        Check(Alloc(() => fm.Process(fIq, audio)) == 0, "FM + RDS Zero-GC por bloque");
        var nfm = new FmDemodulator(DemodulationMode.Nfm); Check(nfm.Process(fIq, audio) > 0 && Alloc(() => nfm.Process(fIq, audio)) == 0, "NFM: procesa y Zero-GC");
        EventBus.DispatchPending();
    }

    static void AmTest()
    {
        const int fs = DspConstants.IqSampleRate; int total = fs; var iq = new byte[total * 2];
        for (int n = 0; n < total; n++)
        {
            double t = n / (double)fs, env = 0.3 * (1 + 0.6 * Math.Sin(2 * Math.PI * 1000 * t)), ph = 2 * Math.PI * 2000 * t;
            iq[2 * n] = (byte)Math.Round(127.5 + 127 * env * Math.Cos(ph)); iq[2 * n + 1] = (byte)Math.Round(127.5 + 127 * env * Math.Sin(ph));
        }
        var am = new AmDemodulator(); var f = new float[32768]; var o = new float[4096]; var col = new List<float>();
        for (int off = 0; off < iq.Length; off += 32768) { int n = Math.Min(32768, iq.Length - off); DspMath.ConvertIqUInt8ToFloat(iq.AsSpan(off, n), f); int p = am.Process(f.AsSpan(0, n), o); if (off > iq.Length / 2) col.AddRange(o.Take(p)); }
        var a = col.ToArray(); double e1 = Goertzel(a, 2, 0, 1000, DspConstants.AudioSampleRate), e2 = Goertzel(a, 2, 0, 2000, DspConstants.AudioSampleRate);
        Check(10 * Math.Log10(e1 / e2) > 30 && DspMath.Peak(a) > 0.2f, $"AM: tono de 1 kHz recuperado ({10 * Math.Log10(e1 / e2):F0} dB sobre 2 kHz), pico {DspMath.Peak(a):F2}");
        Check(Alloc(() => am.Process(f, o)) == 0, "AM Zero-GC");
    }

    static void RadioBrowserTest()
    {
        var json = """
        [{"stationuuid":"9617A958-0601-11e8-ae97-52543be04c81","name":"Ràdio Test Cat","url_resolved":"https://a.cat/live.mp3","countrycode":"ES","state":"Catalonia","codec":"MP3","bitrate":128,"lastcheckok":1,"tags":"news,catala"},
         {"stationuuid":"11111111-2222-3333-4444-555555555555","name":"Onda Sevilla","url_resolved":"https://b.es/s.aac","countrycode":"ES","state":"Sevilla","codec":"AAC+","bitrate":"64","lastcheckok":1,"tags":"flamenco"},
         {"stationuuid":"aaaaaaaa-2222-3333-4444-555555555555","name":"Sin estado","url_resolved":"http://c.es/x","countrycode":"ES","state":"","codec":"MP3","hls":0,"lastcheckok":1},
         {"stationuuid":"bbbbbbbb-2222-3333-4444-555555555555","name":"Caída","url_resolved":"http://d.es/x","countrycode":"ES","lastcheckok":0},
         {"stationuuid":"cccccccc-2222-3333-4444-555555555555","name":"Francesa","url_resolved":"http://e.fr/x","countrycode":"FR","lastcheckok":1},
         {"stationuuid":"dddddddd-2222-3333-4444-555555555555","name":"FTP","url_resolved":"ftp://f.es/x","countrycode":"ES","lastcheckok":1}]
        """;
        var list = System.Text.Json.JsonSerializer.Deserialize(json, RadioBrowserJsonContext.Default.ListRadioBrowserStation)!;
        var st = StationSyncService.Convert(list);
        Check(st.Length == 3, $"Radio-Browser: {st.Length}/3 emisoras válidas (descartadas caída, extranjera y no web)");
        var cat = st.First(s => s.Name.StartsWith("Ràdio")); var sev = st.First(s => s.Name == "Onda Sevilla"); var none = st.First(s => s.Name == "Sin estado");
        Check(cat.Scope == CoverageScope.Autonomico && cat.Communities.Contains(AutonomousCommunity.Cataluna) && cat.Provinces.Contains(Province.Girona) && (cat.Genres & StationGenre.LenguaCooficial) != 0 && (cat.Genres & StationGenre.Informativa) != 0, "Radio-Browser: «Catalonia» → autonómica CT con géneros");
        Check(sev.Provinces.Contains(Province.Sevilla) && sev.Communities.Contains(AutonomousCommunity.Andalucia) && sev.Streams[0].Codec == StreamCodec.Aac && sev.Streams[0].BitrateKbps == 64, "Radio-Browser: «Sevilla» → provincia 41, AAC+");
        Check(none.Provinces.IsEmpty && cat.Id == "rb-9617a958-0601-11e8-ae97-52543be04c81", "Radio-Browser: sin estado → «sin ubicar»; id normalizado");

        var repo = new SpainStationsRepo(); repo.LoadEmbedded(File.ReadAllBytes(RepoPaths.Of("assets/data/spain_stations.json")));
        var remoteCanal = new Station("rb-canal-sur", "Canal Sur Radio", CoverageScope.Local, CommunitySet.Empty, ProvinceSet.Empty, StationGenre.Ninguno,
            System.Collections.Immutable.ImmutableArray.Create(new StreamEndpoint(new Uri("https://canal.example/live.mp3"), StreamCodec.Mp3, 128)), default, null, null);
        int changed = repo.Merge(st.Add(remoteCanal), CatalogOrigin.Remoto);
        repo.TryGetById("canal-sur-radio", out var cs);
        Check(changed == 4 && cs!.HasInternetStream && cs.Scope == CoverageScope.Autonomico && repo.Count == 75, $"Fusión: 3 nuevas + Canal Sur adopta flujo remoto conservando su clasificación ({changed})");
        var gz = StationCatalogWriter.SerializeCompressed(repo.All.ToArray(), "prueba");
        var back = StationCatalogParser.Parse(gz);
        Check(back.Stations.Length == repo.Count && back.Warnings.IsEmpty && back.Stations.First(s => s.Id == "cadena-ser").Frequencies.Length == repo.All.ToArray().First(s => s.Id == "cadena-ser").Frequencies.Length, $"Caché: ida y vuelta {back.Stations.Length} emisoras, {gz.Length / 1024} KiB comprimidos, sin avisos");
        Span<int> res = stackalloc int[200]; int sinUbicar = repo.Filter(new StationQuery(province: Province.Soria), res);
        Check(repo.Search("sin estado", StationQuery.All, res) == 1, "Emisora sin ubicar encontrable por búsqueda");
        EventBus.DispatchPending();
    }

    // ---------- Fuente por Internet contra un servidor HTTP local ----------
    sealed class FakeDecoder : IAudioDecoder
    {
        readonly Queue<float> _q = new(); double _ph; readonly StreamCodec _codec;
        public FakeDecoder(StreamCodec codec, int rate, int ch) { _codec = codec; OutputFormat = new PcmFormat(rate, 2); }
        public PcmFormat OutputFormat { get; }
        public bool SubmitFrame(ReadOnlySpan<byte> au, long pts)
        {
            int samples = _codec == StreamCodec.Mp3 ? 1152 : 1024;
            for (int i = 0; i < samples; i++) { float s = 0.3f * MathF.Sin((float)_ph); _q.Enqueue(s); _q.Enqueue(s); _ph += 2 * Math.PI * 440 / OutputFormat.SampleRate; }
            return true;
        }
        public int DrainPcm(Span<float> d) { int n = 0; while (n < d.Length && _q.Count > 0) d[n++] = _q.Dequeue(); return n; }
        public void Flush() => _q.Clear();
        public void Dispose() { }
    }

    static async Task InternetSourceTests()
    {
        int port; using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
        var listener = new HttpListener(); listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        int mp3Requests = 0; var rnd = new Random(11); var started = DateTime.UtcNow; int c1 = 0, c2 = 0, c3 = 0;
        var serverCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                HttpListenerContext ctx; try { ctx = await listener.GetContextAsync(); } catch { return; }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        string path = ctx.Request.Url!.AbsolutePath;
                        if (path == "/radio.m3u") { var b = Encoding.UTF8.GetBytes($"#EXTM3U\n#EXTINF:-1,Prueba\nhttp://127.0.0.1:{port}/live.mp3\n"); ctx.Response.ContentType = "audio/x-mpegurl"; await ctx.Response.OutputStream.WriteAsync(b); ctx.Response.Close(); return; }
                        if (path == "/live.mp3")
                        {
                            Interlocked.Increment(ref mp3Requests);
                            ctx.Response.ContentType = "audio/mpeg"; ctx.Response.SendChunked = true;
                            bool icy = ctx.Request.Headers["Icy-MetaData"] == "1"; const int metaint = 4096;
                            if (icy) ctx.Response.Headers["icy-metaint"] = metaint.ToString();
                            var body = new MemoryStream(); for (int i = 0; i < 260; i++) body.Write(Mp3Frame(rnd)); // ≈ 6,8 s de audio
                            var raw = body.ToArray(); var outS = new MemoryStream(); int sent = 0; bool first = true;
                            while (sent < raw.Length)
                            {
                                int n = Math.Min(metaint, raw.Length - sent); outS.Write(raw, sent, n); sent += n;
                                if (icy && n == metaint) { if (first) { var m = Encoding.UTF8.GetBytes("StreamTitle='Prueba ICY';"); int blocks = (m.Length + 15) / 16; outS.WriteByte((byte)blocks); outS.Write(m); outS.Write(new byte[blocks * 16 - m.Length]); first = false; } else outS.WriteByte(0); }
                            }
                            var all = outS.ToArray();
                            for (int off = 0; off < all.Length; off += 8192) { await ctx.Response.OutputStream.WriteAsync(all.AsMemory(off, Math.Min(8192, all.Length - off))); await Task.Delay(40); }
                            ctx.Response.Close(); return; // El servidor corta: la fuente debe reconectar.
                        }
                        if (path == "/hls/master.m3u8") { var b = Encoding.UTF8.GetBytes("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=96000,CODECS=\"mp4a.40.2\"\naudio/index.m3u8\n"); ctx.Response.ContentType = "application/vnd.apple.mpegurl"; await ctx.Response.OutputStream.WriteAsync(b); ctx.Response.Close(); return; }
                        if (path == "/hls/audio/index.m3u8")
                        {
                            long seq = 100 + (long)((DateTime.UtcNow - started).TotalSeconds / 2);
                            var sb = new StringBuilder("#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXT-X-MEDIA-SEQUENCE:" + seq + "\n");
                            for (long k = seq; k < seq + 4; k++) sb.Append("#EXTINF:2.0,\nseg").Append(k).Append(".ts\n");
                            var b = Encoding.UTF8.GetBytes(sb.ToString()); ctx.Response.ContentType = "application/vnd.apple.mpegurl"; await ctx.Response.OutputStream.WriteAsync(b); ctx.Response.Close(); return;
                        }
                        if (path.StartsWith("/hls/audio/seg"))
                        {
                            byte[] seg; lock (rnd) { var frames = Enumerable.Range(0, 86).Select(_ => AdtsFrame(rnd, 250)).ToList(); seg = BuildTsSegment(frames, ref c1, ref c2, ref c3); }
                            ctx.Response.ContentType = "video/mp2t"; await ctx.Response.OutputStream.WriteAsync(seg); ctx.Response.Close(); return;
                        }
                        ctx.Response.StatusCode = 404; ctx.Response.Close();
                    }
                    catch { try { ctx.Response.Abort(); } catch { } }
                });
            }
        });

        var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
        AudioDecoderFactory factory = (codec, rate, ch, csd0, csd1, pre) => new FakeDecoder(codec, rate, ch);
        var titles = new List<string?>(); var states = new List<PlaybackState>();
        using var s1 = EventBus.Subscribe<NowPlayingEvent>((in NowPlayingEvent e) => titles.Add(e.Title));
        using var s2 = EventBus.Subscribe<PlaybackStateChangedEvent>((in PlaybackStateChangedEvent e) => { if (e.Source == SourceKind.Internet) states.Add(e.Current); });

        // 1) Progresivo MP3 vía lista .m3u, con ICY y reconexión.
        var station = new Station("prueba-local", "Prueba local", CoverageScope.Nacional, CommunitySet.All, ProvinceSet.All, StationGenre.Generalista,
            System.Collections.Immutable.ImmutableArray.Create(new StreamEndpoint(new Uri($"http://127.0.0.1:{port}/radio.m3u"), StreamCodec.Desconocido, 128)), default, null, null);
        var src = new InternetRadioSource(http, factory);
        await src.StartAsync(TuneRequest.ForStation(station), CancellationToken.None);
        var engine = new AudioEngine { Volume = 1f }; engine.SetSource(src);
        var outBuf = new float[960 * 2]; float peak = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(20); EventBus.DispatchPending();
            if (src.State == PlaybackState.Reproduciendo) { engine.Render(outBuf, 2, 48_000); peak = Math.Max(peak, DspMath.Peak(outBuf)); }
            if (mp3Requests >= 2 && peak > 0.1f) break;
        }
        EventBus.DispatchPending();
        Check(states.Contains(PlaybackState.Almacenando) && states.Contains(PlaybackState.Reproduciendo), $"Internet MP3: Conectando → Almacenando → Reproduciendo ({string.Join(" → ", states.Distinct())})");
        Check(peak > 0.1f, $"Internet MP3: audio decodificado llega a la salida (pico {peak:F2})");
        Check(titles.Contains("Prueba ICY"), "Internet MP3: título ICY publicado");
        Check(mp3Requests >= 2, $"Internet MP3: reconexión automática tras corte del servidor ({mp3Requests} conexiones)");
        await src.StopAsync(CancellationToken.None);
        Check(src.State == PlaybackState.Detenido, "Internet: detener");

        // 2) HLS con lista maestra y segmentos MPEG-TS con AAC.
        var hlsStation = new Station("prueba-hls", "Prueba HLS", CoverageScope.Nacional, CommunitySet.All, ProvinceSet.All, StationGenre.Generalista,
            System.Collections.Immutable.ImmutableArray.Create(new StreamEndpoint(new Uri($"http://127.0.0.1:{port}/hls/master.m3u8"), StreamCodec.Hls, 96)), default, null, null);
        states.Clear();
        var hls = new InternetRadioSource(http, factory);
        await hls.StartAsync(TuneRequest.ForStation(hlsStation), CancellationToken.None);
        engine.SetSource(hls); peak = 0; sw.Restart();
        while (sw.Elapsed < TimeSpan.FromSeconds(10) && peak < 0.1f) { await Task.Delay(20); EventBus.DispatchPending(); if (hls.State == PlaybackState.Reproduciendo) { engine.Render(outBuf, 2, 48_000); peak = Math.Max(peak, DspMath.Peak(outBuf)); } }
        Check(hls.State == PlaybackState.Reproduciendo && peak > 0.1f, $"Internet HLS: maestra → variante → TS/AAC → audio (pico {peak:F2}, frecuencia {hls.SampleRate} Hz)");
        await hls.DisposeAsync();

        // 3) Servidor inexistente: reintentos sin bloquear y parada limpia.
        var dead = new Station("prueba-caida", "Caída", CoverageScope.Nacional, CommunitySet.All, ProvinceSet.All, StationGenre.Generalista,
            System.Collections.Immutable.ImmutableArray.Create(new StreamEndpoint(new Uri($"http://127.0.0.1:{port}/no-existe.mp3"), StreamCodec.Mp3, 128)), default, null, null);
        states.Clear(); var ds = new InternetRadioSource(http, factory); await ds.StartAsync(TuneRequest.ForStation(dead), CancellationToken.None);
        await Task.Delay(1500); EventBus.DispatchPending();
        Check(states.Contains(PlaybackState.Reconectando), "Internet: servidor con error → Reconectando con espera exponencial");
        var stopSw = System.Diagnostics.Stopwatch.StartNew(); await ds.StopAsync(CancellationToken.None);
        Check(stopSw.ElapsedMilliseconds < 1000 && ds.State == PlaybackState.Detenido, $"Internet: parada durante la espera en {stopSw.ElapsedMilliseconds} ms");
        serverCts.Cancel(); listener.Stop();
        EventBus.DispatchPending();
    }
}
