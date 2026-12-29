using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using Xunit;

namespace RadioEmblema.Tests;

/// <summary>
/// Casos límite de Ogg, MPEG-TS, MP4 y ADTS construidos byte a byte. Se añadieron porque las pruebas de mutación
/// mostraron que cambiar esas ramas del código no hacía fallar ninguna prueba.
/// </summary>
public sealed class EstructuraFormatosTests
{
    // ------------------------------------------------------------------------------------------------ Ogg
    private static byte[] Page(int flags, uint sequence, int[] lacing, byte[] body)
    {
        var page = new byte[27 + lacing.Length + body.Length];
        "OggS"u8.CopyTo(page);
        page[5] = (byte)flags;
        BitConverter.TryWriteBytes(page.AsSpan(18), sequence);
        page[26] = (byte)lacing.Length;
        for (int i = 0; i < lacing.Length; i++)
        {
            page[27 + i] = (byte)lacing[i];
        }

        body.CopyTo(page, 27 + lacing.Length);
        uint crc = 0;
        foreach (byte b in page)
        {
            crc ^= (uint)b << 24;
            for (int k = 0; k < 8; k++)
            {
                crc = (crc & 0x8000_0000) != 0 ? (crc << 1) ^ 0x04C1_1DB7 : crc << 1;
            }
        }

        BitConverter.TryWriteBytes(page.AsSpan(22), crc);
        return page;
    }

    private static byte[] Fill(int length, byte value) => Enumerable.Repeat(value, length).ToArray();

    private static byte[] Join(params byte[][] parts) => parts.SelectMany(static p => p).ToArray();

    private static byte[] OpusHeaders()
    {
        byte[] head = [.. "OpusHead"u8, 1, 2, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0];
        byte[] tags = [.. "OpusTags"u8];
        return Join(Page(2, 0, [head.Length], head), Page(0, 1, [tags.Length], tags));
    }

    private static List<(int Length, byte First)> ReadOgg(OggPacketReader reader, byte[] data)
    {
        var packets = new List<(int, byte)>();
        for (int at = 0; at < data.Length;)
        {
            at += reader.Write(data.AsSpan(at, Math.Min(5_000, data.Length - at)));
            while (reader.TryReadAudioPacket(out ReadOnlySpan<byte> packet))
            {
                packets.Add((packet.Length, packet.Length > 0 ? packet[0] : (byte)0));
            }
        }

        return packets;
    }

    [Fact]
    public void Ogg_PaqueteRepartidoEntrePaginas_SeReconstruye()
    {
        var reader = new OggPacketReader();
        byte[] data = Join(OpusHeaders(),
            Page(0, 2, [255, 255], Fill(510, 7)), Page(1, 3, [255], Fill(255, 7)), Page(1, 4, [10, 20], Join(Fill(10, 7), Fill(20, 8))));
        Assert.Equal([(775, (byte)7), (20, (byte)8)], ReadOgg(reader, data));
        Assert.Equal((OggCodecKind.Opus, 2, 312, 48_000), (reader.Codec, reader.Channels, reader.PreSkip, reader.SampleRate));
    }

    [Fact]
    public void Ogg_PaginaPerdidaEnMitadDeUnPaquete_SoloSeDescartaEsePaquete()
    {
        // Falta la página 3: la 4 continúa un paquete cuyo centro no ha llegado.
        byte[] data = Join(OpusHeaders(), Page(0, 2, [255], Fill(255, 7)), Page(1, 4, [10, 20], Join(Fill(10, 7), Fill(20, 8))));
        Assert.Equal([(20, (byte)8)], ReadOgg(new OggPacketReader(), data));
    }

    [Fact]
    public void Ogg_ContinuacionQueNuncaLlega_NoContaminaElPaqueteSiguiente()
    {
        byte[] data = Join(OpusHeaders(), Page(0, 2, [255], Fill(255, 7)), Page(0, 3, [30], Fill(30, 9)));
        Assert.Equal([(30, (byte)9)], ReadOgg(new OggPacketReader(), data));

        // Igual cuando lo que se abandona era un paquete desmesurado: 257 KiB en páginas de 255 segmentos.
        var pages = new List<byte[]> { OpusHeaders() };
        int[] full = Enumerable.Repeat(255, 255).ToArray();
        for (uint i = 0; i < 5; i++)
        {
            pages.Add(Page(i == 0 ? 0 : 1, 2 + i, full, Fill(255 * 255, 7)));
        }

        pages.Add(Page(0, 7, [30], Fill(30, 9)));
        Assert.Equal([(30, (byte)9)], ReadOgg(new OggPacketReader(), Join([.. pages])));
    }

    [Fact]
    public void Ogg_ContinuacionHuerfana_SeDescarta()
    {
        byte[] data = Join(OpusHeaders(), Page(1, 2, [40, 70], Join(Fill(40, 7), Fill(70, 8))));
        Assert.Equal([(70, (byte)8)], ReadOgg(new OggPacketReader(), data));
    }

    [Fact]
    public void Ogg_BasuraVersionDesconocidaYPaginaVacia_NoCuestanLaPaginaSiguiente()
    {
        byte[] future = Page(0, 9, [5], Fill(5, 3));
        future[4] = 1;
        byte[] data = Join(OpusHeaders(), Fill(300, 1), future, Page(0, 2, [], []), Page(0, 3, [12], Fill(12, 6)));
        Assert.Equal([(12, (byte)6)], ReadOgg(new OggPacketReader(), data));
    }

    [Fact]
    public void Ogg_Vorbis_LeeFormatoYNoEntregaAudioSinLasTresCabeceras()
    {
        byte[] id = [1, .. "vorbis"u8, 0, 0, 0, 0, 2, 0x44, 0xAC, 0, 0, .. new byte[14]];
        byte[] comment = [3, .. "vorbis"u8];
        byte[] setup = [5, .. "vorbis"u8, 1, 2, 3];
        var reader = new OggPacketReader();
        Assert.False(reader.HeadersComplete);
        Assert.Empty(ReadOgg(reader, Join(Page(2, 0, [id.Length], id), Page(0, 1, [comment.Length], comment), Page(0, 2, [9], Fill(9, 8)))));
        Assert.False(reader.HeadersComplete);
        Assert.Equal([(9, (byte)8)], ReadOgg(reader, Join(Page(0, 3, [setup.Length], setup), Page(0, 4, [9], Fill(9, 8)))));
        Assert.True(reader.HeadersComplete);
        Assert.Equal((OggCodecKind.Vorbis, 2, 44_100), (reader.Codec, reader.Channels, reader.SampleRate));
        Assert.Equal(id, reader.IdentificationHeader.ToArray());
        Assert.Equal(setup, reader.SetupHeader.ToArray());

        // 96 kHz ocupa tres bytes.
        id[12] = 0x00;
        id[13] = 0x77;
        id[14] = 0x01;
        ReadOgg(reader, Page(2, 0, [id.Length], id));
        Assert.Equal(96_000, reader.SampleRate);
        Assert.True(reader.StreamRestarted);
    }

    // ------------------------------------------------------------------------------------------------ MPEG-TS
    private static byte[] Packet(int pid, bool start, byte[] payload)
    {
        var p = new byte[188];
        p.AsSpan().Fill(0xFF);
        p[0] = 0x47;
        p[1] = (byte)((start ? 0x40 : 0) | (pid >> 8));
        p[2] = (byte)pid;
        int stuffing = 184 - payload.Length;
        p[3] = (byte)(stuffing > 0 ? 0x30 : 0x10);
        if (stuffing > 0)
        {
            p[4] = (byte)(stuffing - 1);
            if (stuffing > 1)
            {
                p[5] = 0;
            }
        }

        payload.CopyTo(p, 188 - payload.Length);
        return p;
    }

    private static byte[] Section(int table, byte[] body, int pointer = 0)
    {
        int length = body.Length + 9;
        return [(byte)pointer, .. Fill(pointer, 0xFF), (byte)table, (byte)(0xB0 | (length >> 8)), (byte)length, 0, 1, 0xC1, 0, 0, .. body, 0, 0, 0, 0];
    }

    private static List<byte[]> Demux(params byte[][] packets)
    {
        var demuxer = new MpegTsDemuxer();
        CompressedFrameSplitter? splitter = null;
        demuxer.Process(Join(packets), ref splitter, static codec => new CompressedFrameSplitter(codec));
        var frames = new List<byte[]>();
        while (splitter is not null && splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
        {
            frames.Add(frame.ToArray());
        }

        return frames;
    }

    private static byte[] Adts(int length, bool crc = false)
    {
        var frame = new byte[length];
        frame[0] = 0xFF;
        frame[1] = (byte)(crc ? 0xF0 : 0xF1);
        frame[2] = 0x50;
        frame[3] = (byte)(0x80 | (length >> 11));
        frame[4] = (byte)(length >> 3);
        frame[5] = (byte)(((length & 7) << 5) | 0x1F);
        frame[6] = 0xFC;
        return frame;
    }

    private static byte[] Pes(int headerData, byte[] payload) => [0, 0, 1, 0xC0, 0, 0, 0x80, 0, (byte)headerData, .. new byte[headerData], .. payload];

    [Fact]
    public void Ts_ProgramaDeRedYPistaDeVideoAntesDelAudio_EncuentraElAudio()
    {
        // PAT: programa 0 (red) y después el de verdad. PMT: descriptores de programa, un vídeo con descriptores y el audio.
        byte[] pat = Section(0, [0, 0, 0xE0, 0x10, 0, 1, 0xE1, 0x00], pointer: 3);
        byte[] pmt = Section(2, [0xE1, 0x01, 0xF0, 0x03, 5, 1, 0, 0x1B, 0xE1, 0x01, 0xF0, 0x04, 1, 2, 3, 4, 0x0F, 0xE1, 0x02, 0xF0, 0x00]);
        byte[] a = Adts(60), b = Adts(80);
        List<byte[]> frames = Demux(Packet(0, true, pat), Packet(0x100, true, pmt), Packet(0x101, true, Pes(0, Adts(50))),
            Packet(0x102, true, Pes(5, Join(a, b[..30]))), Packet(0x102, false, b[30..]), Packet(0x102, true, Pes(0, a)));
        Assert.Equal([60, 80, 60], frames.Select(static f => f.Length));
        Assert.Equal(b, frames[1]);
    }

    [Fact]
    public void Ts_DescriptoresDeMasDe255Bytes_NoSeConfundenConUnaPista()
    {
        // esInfoLength = 0x100: la tabla acaba ahí y lo que parece otra pista son descriptores.
        byte[] pat = Section(0, [0, 1, 0xE1, 0x00]);
        byte[] pmt = Section(2, [0xE1, 0x01, 0xF0, 0, 0x1B, 0xE1, 0x01, 0xF1, 0x00, 0x0F, 0xE1, 0x02, 0xF0, 0x00]);
        Assert.Empty(Demux(Packet(0, true, pat), Packet(0x100, true, pmt), Packet(0x102, true, Pes(0, Join(Adts(60), Adts(60))))));
    }

    [Fact]
    public void Ts_LaSumaDeControlNoSeLeeComoPista()
    {
        byte[] pat = Section(0, [0, 1, 0xE1, 0x00]);
        byte[] pmt = Section(2, [0xE1, 0x01, 0xF0, 0, 0x1B, 0xE1, 0x01, 0xF0, 0x00]);
        byte[] fake = [0x0F, 0xE1, 0x02, 0xF0]; // En el sitio del CRC, seguido de un cero.
        fake.CopyTo(pmt, pmt.Length - 4);
        Assert.Empty(Demux(Packet(0, true, pat), Packet(0x100, true, [.. pmt, 0]), Packet(0x102, true, Pes(0, Join(Adts(60), Adts(60))))));
    }

    [Fact]
    public void Ts_SeReconoceSoloSiLaSincroniaSeRepite()
    {
        byte[] good = Join(Packet(0, true, [0]), Packet(0, true, [0]));
        Assert.True(MpegTsDemuxer.LooksLikeTransportStream(good));
        Assert.True(MpegTsDemuxer.LooksLikeTransportStream(good.AsSpan(0, 200)));
        Assert.False(MpegTsDemuxer.LooksLikeTransportStream(good.AsSpan(1, 200)));
        Assert.False(MpegTsDemuxer.LooksLikeTransportStream(default));
        good[188] = 0;
        Assert.False(MpegTsDemuxer.LooksLikeTransportStream(good));
        good[188] = 0x47;
        good[0] = 0;
        Assert.False(MpegTsDemuxer.LooksLikeTransportStream(good));
    }

    // ------------------------------------------------------------------------------------------------ MP4
    private static byte[] Be(params uint[] values) =>
        values.SelectMany(static v => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }).ToArray();

    private static byte[] Box(string type, params byte[][] children)
    {
        byte[] body = Join(children);
        return Join(Be((uint)body.Length + 8), Encoding.ASCII.GetBytes(type), body);
    }

    private static byte[] Descriptor(byte tag, params byte[] body) => [tag, 0x80, 0x80, (byte)body.Length, .. body];

    private static byte[] Init(byte objectType, byte[] asc, byte[]? esFields = null, bool version1 = false, string entry = "mp4a")
    {
        byte[] config = Descriptor(4, [objectType, .. new byte[12], .. Descriptor(5, asc)]);
        byte[] es = Descriptor(3, [.. esFields ?? [0, 1, 0], .. config]);
        byte[] tkhd = version1 ? Join([1, 0, 0, 0], new byte[16], Be(7)) : Join(new byte[4], new byte[8], Be(7));
        byte[] stsd = Join(new byte[4], Be(1), Box(entry, new byte[28], Box("esds", new byte[4], es)));
        return Box("moov", Box("trak", Box("tkhd", tkhd), Box("mdia", Box("hdlr", new byte[8], "soun"u8.ToArray()),
            Box("minf", Box("stbl", Box("stsd", stsd))))));
    }

    private static readonly byte[] AacLc48Stereo = [0x11, 0x90];

    private static byte[] Segment(uint track, uint tfhdFlags, uint[] tfhdFields, uint trunFlags, uint count, uint[] trunFields, byte[] data)
    {
        byte[] moof = Box("moof", Box("traf", Box("tfhd", Be(tfhdFlags, track), Be(tfhdFields)), Box("trun", Be(trunFlags, count), Be(trunFields))));
        return Join(Box("styp", new byte[4]), moof, Box("mdat", data));
    }

    private static List<int> Extract(byte[] init, byte[] segment)
    {
        FragmentedMp4Reader reader = FragmentedMp4Reader.Open(init);
        var output = new byte[reader.MeasureOutput(segment)];
        Assert.Equal(output.Length, reader.Extract(segment, output));
        var splitter = new CompressedFrameSplitter(StreamCodec.Aac);
        splitter.Write(output);
        var lengths = new List<int>();
        while (splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
        {
            lengths.Add(frame.Length - 7);
        }

        return lengths;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Mp4_CamposOpcionales_SeSaltanEnSuSitio(bool version1)
    {
        byte[] init = Init(0x40, AacLc48Stereo, version1: version1);

        // tfhd con índice de descripción, duración y tamaño por defecto; muestras sin tamaño propio.
        Assert.Equal([300, 300], Extract(init, Segment(7, 0x1A, [1, 1024, 300], 0, 2, [], new byte[600])));

        // trun con primer indicador y, por muestra, duración, tamaño, indicadores y desfase.
        Assert.Equal([100, 1200], Extract(init, Segment(7, 0, [], 0xF04, 2, [9, 1024, 100, 5, 6, 1024, 1200, 5, 6], new byte[1300])));

        // Otra pista: no se extrae nada.
        Assert.Empty(Extract(init, Segment(8, 0x10, [300], 0, 2, [], new byte[600])));
    }

    [Fact]
    public void Mp4_CamposDelDescriptorEs_SeSaltanEnSuSitio()
    {
        // streamDependence, URL de 3 bytes y OCR.
        byte[] init = Init(0x40, AacLc48Stereo, [0, 1, 0xE0, 0, 0, 3, 1, 2, 3, 0, 0]);
        Assert.Equal([50, 50], Extract(init, Segment(7, 0x10, [50], 0, 2, [], new byte[100])));
    }

    [Fact]
    public void Mp4_CajaConTamanoDe64Bits_SeLee()
    {
        byte[] init = Init(0x40, AacLc48Stereo);
        byte[] large = Join(Be(1), "moov"u8.ToArray(), Be(0, (uint)init.Length + 8), init[8..]);
        Assert.Equal([50, 50], Extract(large, Segment(7, 0x10, [50], 0, 2, [], new byte[100])));
        Assert.Throws<RadioEmblemaException>(() => FragmentedMp4Reader.Open(Join(Be(1), "moov"u8.ToArray(), Be(0))));
    }

    [Theory]
    [InlineData(0x40, new byte[] { 0x01, 0x90 }, "perfil")] // Tipo de objeto 0.
    [InlineData(0x40, new byte[] { 0x29, 0x90 }, null)] // Tipo 5 (SBR): su base es AAC-LC.
    [InlineData(0x40, new byte[] { 0x31, 0x90 }, "perfil")] // Tipo 6.
    [InlineData(0x40, new byte[] { 0x16, 0x90 }, "perfil")] // Índice de frecuencia 13.
    [InlineData(0x40, new byte[] { 0x11, 0x80 }, "perfil")] // Cero canales.
    [InlineData(0x40, new byte[] { 0x11, 0xC0 }, "perfil")] // Ocho canales.
    [InlineData(0x40, new byte[] { 0x11 }, "AudioSpecificConfig")]
    [InlineData(0xA5, new byte[] { 0x11, 0x90 }, "códec")] // AC-3.
    [InlineData(0x67, new byte[] { 0x11, 0x90 }, null)] // MPEG-2 AAC-LC.
    public void Mp4_ConfiguracionDeAudio_SeAceptaSoloLaQueSePuedeReproducir(byte objectType, byte[] asc, string? error)
    {
        byte[] init = Init(objectType, asc);
        if (error is null)
        {
            Assert.Equal(StreamCodec.Aac, FragmentedMp4Reader.Open(init).Codec);
            return;
        }

        RadioEmblemaException ex = Assert.Throws<RadioEmblemaException>(() => FragmentedMp4Reader.Open(init));
        Assert.Contains(error, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Mp4_CifradaODeOtroCodec_LoExplica()
    {
        Assert.Contains("cifrada", Assert.Throws<RadioEmblemaException>(() => FragmentedMp4Reader.Open(Init(0x40, AacLc48Stereo, entry: "enca"))).Message, StringComparison.Ordinal);
        Assert.Contains("códec", Assert.Throws<RadioEmblemaException>(() => FragmentedMp4Reader.Open(Init(0x40, AacLc48Stereo, entry: "fLaC"))).Message, StringComparison.Ordinal);
        Assert.Equal(StreamCodec.Mp3, FragmentedMp4Reader.Open(Init(0x6B, AacLc48Stereo)).Codec);
    }

    // ------------------------------------------------------------------------------------------------ ADTS
    [Fact]
    public void Adts_ConCrc_LaCabeceraOcupaNueveBytes()
    {
        var splitter = new CompressedFrameSplitter(StreamCodec.Aac);
        splitter.Write(Join(Adts(9, crc: true), Adts(9, crc: true), Adts(500, crc: true), Adts(500, crc: true)));
        var lengths = new List<int>();
        while (splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
        {
            lengths.Add(frame.Length);
        }

        Assert.Equal([9, 9, 500, 500], lengths);

        // Una trama con CRC no puede medir 8 bytes: no cabe ni la cabecera.
        splitter = new CompressedFrameSplitter(StreamCodec.Aac);
        splitter.Write(Join(Adts(8, crc: true), Adts(8, crc: true), Adts(8, crc: true)));
        Assert.False(splitter.TryReadFrame(out _));
    }
}
