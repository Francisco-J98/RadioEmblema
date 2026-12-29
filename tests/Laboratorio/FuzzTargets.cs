using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.Json;
using RadioEmblema.Audio.DSP;
using RadioEmblema.Audio.Streaming;
using RadioEmblema.Core.Events;
using RadioEmblema.Core.Interfaces;
using RadioEmblema.Core.Models;
using RadioEmblema.Core.Utilities;
using RadioEmblema.Data;
using RadioEmblema.Hardware;
using RadioEmblema.Hardware.Android;

namespace RadioEmblema.Laboratorio;

/// <summary>Objetivo de fuzzing: procesa una entrada arbitraria y lanza una excepción si se incumple una propiedad.</summary>
/// <param name="data">Entrada del fuzzer.</param>
public delegate void FuzzTarget(ReadOnlySpan<byte> data);

/// <summary>
/// Objetivos de fuzzing de todo lo que la app lee de fuera (red, disco y canal de Android). Cada uno comprueba dos cosas:
/// que solo aparecen las excepciones documentadas y que el resultado cumple un oráculo (modelo de referencia ingenuo,
/// invariancia al troceado de la entrada o ida y vuelta).
/// </summary>
public static class FuzzTargets
{
    private static readonly Dictionary<string, FuzzTarget> Targets = new(StringComparer.Ordinal)
    {
        ["mp4"] = Mp4,
        ["ts"] = TransportStream,
        ["ogg"] = Ogg,
        ["tramas-mp3"] = d => Frames(d, StreamCodec.Mp3),
        ["tramas-aac"] = d => Frames(d, StreamCodec.Aac),
        ["icy"] = Icy,
        ["hls"] = Hls,
        ["catalogo"] = Catalog,
        ["radiobrowser"] = RadioBrowser,
        ["ajustes"] = Settings,
        ["control"] = Control,
        ["rds"] = Rds,
        ["dec-mp3"] = d => Decoder(d, StreamCodec.Mp3),
        ["dec-aac"] = d => Decoder(d, StreamCodec.Aac),
        ["texto"] = Text,
    };

    public static IEnumerable<string> Names => Targets.Keys;

    public static FuzzTarget Get(string name) =>
        Targets.TryGetValue(name, out FuzzTarget? t) ? t : throw new ArgumentException("Objetivo desconocido: " + name);

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new PropertyViolationException(message);
        }
    }

    /// <summary>Entrada: 2 bytes con la longitud del segmento inicial, segmento inicial y segmento de medios.</summary>
    private static void Mp4(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            return;
        }

        int initLength = Math.Min(data[0] | (data[1] << 8), data.Length - 2);
        ReadOnlySpan<byte> segment = data[(2 + initLength)..];
        FragmentedMp4Reader reader;
        try
        {
            reader = FragmentedMp4Reader.Open(data.Slice(2, initLength));
        }
        catch (RadioEmblemaException ex) when (ex.Code == ErrorCode.FormatoNoSoportado)
        {
            return;
        }

        int size = reader.MeasureOutput(segment);
        Check(size >= 0 && size <= segment.Length + (7L * FragmentedMp4Reader.MaxSamplesPerSegment), $"Tamaño desproporcionado: {size}");
        byte[] output = new byte[size];
        int written = reader.Extract(segment, output);
        Check(written == size, $"Medido {size}, escrito {written}");
        if (reader.Codec != StreamCodec.Aac)
        {
            return;
        }

        for (int at = 0; at < output.Length;)
        {
            Check(AdtsHeader.TryParse(output.AsSpan(at), out AdtsHeader h), $"Cabecera ADTS no válida en {at}");
            at += h.FrameLength;
            Check(at <= output.Length, "La última trama ADTS se sale del resultado");
        }
    }

    /// <summary>El resultado no puede depender de cómo trocee la red el flujo.</summary>
    private static void TransportStream(ReadOnlySpan<byte> data)
    {
        if (data.Length < 1)
        {
            return;
        }

        int seed = data[0];
        data = data[1..];
        List<byte[]> whole = Demux(data, 0, out StreamCodec codecA);
        List<byte[]> pieces = Demux(data, seed + 1, out StreamCodec codecB);
        Check(codecA == codecB, $"Códec distinto según el troceado: {codecA}/{codecB}");
        CheckSame(whole, pieces, "TS");
    }

    private static List<byte[]> Demux(ReadOnlySpan<byte> data, int seed, out StreamCodec codec)
    {
        var frames = new List<byte[]>();
        var demuxer = new MpegTsDemuxer();
        CompressedFrameSplitter? splitter = null;
        var random = new Random(seed);
        while (!data.IsEmpty)
        {
            // Trozos de hasta 32 paquetes, como InternetRadioSource, para no llenar el separador de tramas.
            int n = Math.Min(seed == 0 ? MpegTsDemuxer.PacketSize : random.Next(1, 500), data.Length);
            demuxer.Process(data[..n], ref splitter, static c => new CompressedFrameSplitter(c));
            data = data[n..];
            while (splitter is not null && splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
            {
                frames.Add(frame.ToArray());
            }
        }

        codec = demuxer.AudioCodec;
        return frames;
    }

    private static void Frames(ReadOnlySpan<byte> data, StreamCodec codec)
    {
        if (data.Length < 1)
        {
            return;
        }

        int seed = data[0];
        data = data[1..];
        List<byte[]> whole = Split(data, codec, int.MaxValue, 0);
        List<byte[]> pieces = Split(data, codec, 700, seed);
        CheckSame(whole, pieces, codec.ToString());
        foreach (byte[] frame in whole)
        {
            int length;
            if (codec == StreamCodec.Mp3)
            {
                Check(MpegAudioHeader.TryParse(frame, out MpegAudioHeader m), "Trama MP3 sin cabecera");
                length = m.FrameLength;
            }
            else
            {
                Check(AdtsHeader.TryParse(frame, out AdtsHeader a), "Trama AAC sin cabecera");
                length = a.FrameLength;
            }

            Check(length == frame.Length, "Longitud de trama incoherente");
        }
    }

    private static List<byte[]> Split(ReadOnlySpan<byte> data, StreamCodec codec, int maxChunk, int seed)
    {
        var frames = new List<byte[]>();
        var splitter = new CompressedFrameSplitter(codec);
        var random = new Random(seed);
        int total = data.Length;
        while (!data.IsEmpty)
        {
            int n = Math.Min(data.Length, maxChunk == int.MaxValue ? maxChunk : random.Next(1, maxChunk));
            int accepted = splitter.Write(data[..n]);
            data = data[accepted..];
            int before = frames.Count;
            while (splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
            {
                frames.Add(frame.ToArray());
            }

            Check(accepted > 0 || frames.Count > before || data.IsEmpty, "El separador está lleno y no avanza");
        }

        Check(splitter.DiscardedBytes + frames.Sum(f => (long)f.Length) <= total, "Se han creado bytes");
        return frames;
    }

    private static void Ogg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 1)
        {
            return;
        }

        int seed = data[0];
        byte[] pages = data[1..].ToArray();
        if (seed < 128)
        {
            FixChecksums(pages); // Sin esto el CRC frenaría al fuzzer en la puerta.
        }

        CheckSame(OggPackets(pages, 0), OggPackets(pages, seed + 1), "Ogg");
    }

    /// <summary>Recalcula el CRC (implementación bit a bit, independiente de la de la app) de cada página completa.</summary>
    private static void FixChecksums(Span<byte> data)
    {
        while (true)
        {
            int at = data.IndexOf("OggS"u8);
            if (at < 0 || data.Length - at < 27)
            {
                return;
            }

            data = data[at..];
            int length = 27 + data[26];
            if (data.Length < length)
            {
                return;
            }

            foreach (byte lacing in data.Slice(27, data[26]))
            {
                length += lacing;
            }

            if (data.Length < length)
            {
                return;
            }

            data.Slice(22, 4).Clear();
            uint crc = 0;
            foreach (byte b in data[..length])
            {
                crc ^= (uint)b << 24;
                for (int i = 0; i < 8; i++)
                {
                    crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
                }
            }

            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(data[22..], crc);
            data = data[length..];
        }
    }

    private static List<byte[]> OggPackets(ReadOnlySpan<byte> data, int seed)
    {
        var packets = new List<byte[]>();
        var reader = new OggPacketReader();
        var random = new Random(seed);
        while (!data.IsEmpty)
        {
            int n = Math.Min(data.Length, seed == 0 ? int.MaxValue : random.Next(1, 5_000));
            int accepted = reader.Write(data[..n]);
            data = data[accepted..];
            int before = packets.Count;
            while (reader.TryReadAudioPacket(out ReadOnlySpan<byte> packet))
            {
                Check(reader.HeadersComplete, "Audio sin cabeceras");
                packets.Add(packet.ToArray());
            }

            if (accepted == 0 && packets.Count == before)
            {
                Check(reader.Write(data[..1]) == 1, "El lector Ogg está lleno y no avanza");
                data = data[1..];
            }
        }

        return packets;
    }

    /// <summary>Compara el filtro con un modelo ingenuo byte a byte.</summary>
    private static void Icy(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3)
        {
            return;
        }

        int interval = data[0] | ((data[1] & 1) << 8);
        int seed = data[2];
        byte[] input = data[3..].ToArray();
        var expected = new List<byte>();
        string? title = null;
        if (interval == 0)
        {
            expected.AddRange(input);
        }
        else
        {
            for (int at = 0; at < input.Length;)
            {
                int audio = Math.Min(interval, input.Length - at);
                expected.AddRange(input.AsSpan(at, audio));
                at += audio;
                if (at >= input.Length)
                {
                    break;
                }

                int meta = input[at++] * 16;
                if (at + meta > input.Length)
                {
                    break;
                }

                title = ReferenceTitle(input.AsSpan(at, meta), title);
                at += meta;
            }
        }

        var filter = new IcyMetadataFilter(interval);
        var actual = new List<byte>();
        var random = new Random(seed);
        for (int at = 0; at < input.Length;)
        {
            int n = Math.Min(input.Length - at, random.Next(1, 400));
            byte[] block = input.AsSpan(at, n).ToArray();
            actual.AddRange(block.AsSpan(0, filter.Filter(block)));
            at += n;
        }

        Check(expected.SequenceEqual(actual), "El audio filtrado no coincide con el modelo");
        Check(title == filter.Title, $"Título «{filter.Title}», se esperaba «{title}»");
    }

    private static string? ReferenceTitle(ReadOnlySpan<byte> meta, string? current)
    {
        string latin = Encoding.Latin1.GetString(meta);
        int start = latin.IndexOf("StreamTitle='", StringComparison.Ordinal);
        if (start < 0)
        {
            return current;
        }

        string rest = latin[(start + 13)..];
        int end = rest.IndexOf("';", StringComparison.Ordinal);
        end = end < 0 ? rest.IndexOf('\0') : end;
        byte[] raw = Encoding.Latin1.GetBytes((end < 0 ? rest : rest[..end]).Trim(' '));
        if (raw.Length == 0)
        {
            return null;
        }

        string utf8 = Encoding.UTF8.GetString(raw);
        return Encoding.UTF8.GetBytes(utf8).AsSpan().SequenceEqual(raw) ? utf8 : Encoding.Latin1.GetString(raw);
    }

    private static void Hls(ReadOnlySpan<byte> data)
    {
        HlsPlaylist list;
        try
        {
            list = HlsPlaylist.Parse(Encoding.UTF8.GetString(data), new Uri("https://emisora.example/ruta/lista.m3u8"));
        }
        catch (FormatException)
        {
            return;
        }

        long previous = long.MinValue;
        foreach (HlsSegment s in list.Segments)
        {
            Check(s.Duration is >= 0 and <= HlsPlaylist.MaxSegmentSeconds, $"Duración {s.Duration}");
            Check(s.Uri.IsAbsoluteUri, "Segmento relativo");
            Check(s.KeyIv is null || s.KeyIv.Length == 16, "IV de longitud incorrecta");
            Check(s.Sequence > previous, $"La secuencia no crece: {previous} → {s.Sequence}");
            previous = s.Sequence;
        }

        Check(double.IsFinite(list.TargetDuration) && list.TargetDuration > 0, $"Duración objetivo {list.TargetDuration}");
        if (list.IsMaster)
        {
            Check(list.SelectVariant(192_000).IsAbsoluteUri, "Variante relativa");
        }
    }

    private static void Catalog(ReadOnlySpan<byte> data)
    {
        StationCatalogParseResult first;
        try
        {
            first = StationCatalogParser.Parse(data);
        }
        catch (StationCatalogException)
        {
            return;
        }

        StationCatalogParseResult second = StationCatalogParser.Parse(StationCatalogWriter.SerializeCompressed(first.Stations, "x"));
        Check(first.Stations.Length == second.Stations.Length, $"Ida y vuelta: {first.Stations.Length} → {second.Stations.Length}: {string.Join(" | ", second.Warnings)}");
        for (int i = 0; i < first.Stations.Length; i++)
        {
            CheckEqual(first.Stations[i], second.Stations[i]);
        }
    }

    private static void CheckEqual(Station a, Station b)
    {
        Check(a.Id == b.Id && a.Name == b.Name && a.Network == b.Network && a.Scope == b.Scope && a.Genres == b.Genres, $"Ida y vuelta de {a.Id}: datos");
        Check(a.Provinces.Equals(b.Provinces) && a.Communities.Equals(b.Communities), $"Ida y vuelta de {a.Id}: cobertura");
        Check(a.Streams.SequenceEqual(b.Streams), $"Ida y vuelta de {a.Id}: direcciones");
        Check(a.Frequencies.SequenceEqual(b.Frequencies), $"Ida y vuelta de {a.Id}: frecuencias");
        Check(a.Website == b.Website, $"Ida y vuelta de {a.Id}: web");
    }

    private static void RadioBrowser(ReadOnlySpan<byte> data)
    {
        List<RadioBrowserStation>? list;
        try
        {
            list = JsonSerializer.Deserialize(data, RadioBrowserJsonContext.Default.ListRadioBrowserStation);
        }
        catch (JsonException)
        {
            return;
        }

        if (list is null)
        {
            return;
        }

        ImmutableArray<Station> stations = StationSyncService.Convert(list);
        StationCatalogParseResult back = StationCatalogParser.Parse(StationCatalogWriter.SerializeCompressed(stations, "x"));
        Check(back.Stations.Length == stations.Length, "La caché pierde emisoras: " + string.Join(" | ", back.Warnings));
        for (int i = 0; i < stations.Length; i++)
        {
            Check(stations[i].Streams.All(s => s.IsCommunity), "Dirección de la comunidad sin marcar");

            // Un códec que Radio-Browser no declara se deduce de la extensión al releer la caché: es lo previsto.
            Station a = stations[i];
            StreamEndpoint s0 = a.Streams[0];
            if (s0.Codec == StreamCodec.Desconocido)
            {
                Check(back.Stations[i].Streams[0] with { Codec = StreamCodec.Desconocido } == s0, "Ida y vuelta: dirección");
                continue;
            }

            CheckEqual(a, back.Stations[i]);
        }
    }

    private static void Settings(ReadOnlySpan<byte> data)
    {
        UserSettings s;
        try
        {
            s = SettingsManager.Parse(data);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return;
        }

        Check(s.Volume is >= 0f and <= 1f, $"Volumen {s.Volume}");
        Check(FrequencyBand.FM.Contains(new Frequency(s.LastFmHz)) && FrequencyBand.AM.Contains(new Frequency(s.LastAmHz)), "Frecuencia fuera de banda");
        Check(s.Favorites.Length <= UserSettings.MaxFavorites && s.Favorites.All(f => Station.IsValidId(f)), "Favoritas no válidas");
        Check(ReferenceEquals(SettingsManager.Sanitize(s), s), "Sanear dos veces cambia el resultado");
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(SettingsManager.ToDocument(s), SettingsJsonContext.Default.SettingsDocument);
        UserSettings back = SettingsManager.Parse(json);
        Check(back with { Favorites = s.Favorites } == s && back.Favorites.SequenceEqual(s.Favorites), $"Ida y vuelta: {s} → {back}");
    }

    private sealed class NullPlugin : IAndroidPlugin
    {
        public bool IsAvailable => true;

        public bool ConnectBridge(string socketName, string tokenHex) => true;

        public void DisconnectBridge()
        {
        }

        public bool IsUsbHostAvailable() => true;

        public void RequestNotificationPermission()
        {
        }
    }

    private static AndroidUsbBridge? _bridge;

    private static void Control(ReadOnlySpan<byte> data)
    {
        // Varias tramas seguidas (tipo, longitud, carga) para alcanzar combinaciones de estado.
        _bridge ??= new AndroidUsbBridge(new NullPlugin());
        IControlMessageHandler handler = _bridge;
        while (data.Length >= 3)
        {
            int length = Math.Min(data[1] | (data[2] << 8), data.Length - 3);
            var reader = new ControlFrameReader((ControlMessageType)data[0], data.Slice(3, length));
            try
            {
                handler.OnMessage(ref reader);
            }
            catch (FormatException)
            {
            }

            data = data[(3 + length)..];
        }

        EventBus.DispatchPending(int.MaxValue);
    }

    private static void Rds(ReadOnlySpan<byte> data)
    {
        var decoder = new RdsGroupDecoder();
        for (; data.Length >= 8; data = data[8..])
        {
            decoder.DecodeGroup((ushort)((data[0] << 8) | data[1]), (ushort)((data[2] << 8) | data[3]), (ushort)((data[4] << 8) | data[5]), (ushort)((data[6] << 8) | data[7]));
            Check(decoder.ProgramService is null or { Length: > 0 and <= 8 }, "PS de longitud imposible");
            Check(decoder.RadioText is null or { Length: > 0 and <= 64 }, "RT de longitud imposible");
            Check((decoder.RadioText + decoder.ProgramService).All(c => !char.IsControl(c)), "Carácter de control en RDS");
        }

        EventBus.DispatchPending(int.MaxValue);
    }

    private static void Decoder(ReadOnlySpan<byte> data, StreamCodec codec)
    {
        var splitter = new CompressedFrameSplitter(codec);
        IAudioDecoder? decoder = null;
        float[] pcm = new float[4096];
        try
        {
            while (!data.IsEmpty)
            {
                data = data[splitter.Write(data)..];
                while (splitter.TryReadFrame(out ReadOnlySpan<byte> frame))
                {
                    decoder ??= ManagedAudioDecoders.Create(codec, splitter.LastSampleRate, splitter.LastChannels);
                    Check(decoder.SubmitFrame(frame, 0), "El decodificador no acepta tramas estando vacío");
                    int n;
                    int total = 0;
                    while ((n = decoder.DrainPcm(pcm)) > 0)
                    {
                        total += n;
                        foreach (float x in pcm.AsSpan(0, n))
                        {
                            Check(float.IsFinite(x), "Muestra no finita");
                        }
                    }

                    Check(total <= 2 * 2 * 2048, $"Demasiado audio para una trama: {total}");
                    Check(decoder.OutputFormat is { Channels: 1 or 2, SampleRate: >= 7_350 and <= 96_000 }, $"Formato {decoder.OutputFormat}");
                }
            }
        }
        catch (RadioEmblemaException ex) when (ex.Code == ErrorCode.FormatoNoSoportado)
        {
        }
        finally
        {
            decoder?.Dispose();
        }
    }

    private static void Text(ReadOnlySpan<byte> data)
    {
        if (data.Length < 1)
        {
            return;
        }

        string text = Encoding.UTF8.GetString(data[1..]);
        string n = TextNormalizer.NormalizeToString(text);
        Check(n == TextNormalizer.NormalizeToString(n), "Normalizar dos veces cambia el texto");
        Check(n.All(c => c is ' ' or (>= 'a' and <= 'z') or (>= '0' and <= '9')) && n.Trim() == n && !n.Contains("  "), "Texto normalizado no válido");
        string[] words = n.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string q = words.Length == 0 ? string.Empty : words[data[0] % words.Length];
        string query = q[..(q.Length - (data[0] >> 5) % Math.Max(1, q.Length))];
        int expected = query.Length == 0 ? 0 : n == query ? 3 : n.StartsWith(query, StringComparison.Ordinal) ? 2 : (" " + n).Contains(" " + query, StringComparison.Ordinal) ? 1 : n.Contains(query, StringComparison.Ordinal) ? 0 : -1;
        Check(TextNormalizer.MatchScore(n, query) == expected, $"Puntuación de «{query}» en «{n}»");
        if (RgbaColor.TryParseHex(text, out RgbaColor color))
        {
            Check(RgbaColor.FromHex(color.ToHex()) == color, "Color: ida y vuelta");
        }

        GeoSpainValidator.TryResolveProvince(text, out _);
        GeoSpainValidator.TryResolveCommunity(text, out _);
        StationSyncService.GenresFromTags(text);
    }

    private static void CheckSame(List<byte[]> a, List<byte[]> b, string what)
    {
        for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            Check(a[i].AsSpan().SequenceEqual(b[i]), $"{what}: la trama {i} depende del troceado ({a[i].Length}/{b[i].Length} bytes)");
        }

        Check(a.Count == b.Count, $"{what}: {a.Count} tramas de una vez y {b.Count} a trozos");
    }
}

/// <summary>Una propiedad comprobada por el fuzzer no se cumple.</summary>
public sealed class PropertyViolationException(string message) : Exception(message);
