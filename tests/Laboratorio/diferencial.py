#!/usr/bin/env python3
"""
Pruebas diferenciales de RadioEmblema: el mismo dato pasa por el código de la app y por una implementación ajena, y se
comparan los resultados.

Uso:       diferencial.py [semilla] [filtro]
Necesita:  ffmpeg/ffprobe, python3 con numpy, scipy y m3u8, y Laboratorio compilado en Release.
"""
import hashlib
import ipaddress
import json
import pathlib
import random
import re
import shutil
import subprocess
import sys
import tempfile
import unicodedata
import urllib.request

import m3u8
import numpy as np
import scipy.signal as sg

AQUI = pathlib.Path(__file__).resolve().parent
SEMILLA = int(sys.argv[1]) if len(sys.argv) > 1 else 20261228
FILTRO = sys.argv[2] if len(sys.argv) > 2 else ""
azar = random.Random(SEMILLA)
ruido = np.random.default_rng(SEMILLA)
TMP = pathlib.Path(tempfile.mkdtemp(prefix="dif-"))
app = subprocess.Popen(["dotnet", str(AQUI / "bin/Release/net10.0/Laboratorio.dll"), "dif"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8")
resultados = []


def orden(*campos):
    app.stdin.write("\t".join(str(c) for c in campos) + "\n")
    app.stdin.flush()
    r = json.loads(app.stdout.readline())
    if isinstance(r, dict) and "error" in r:
        raise AssertionError(r["error"])
    return r


def prueba(nombre, referencia):
    def envoltorio(f):
        if FILTRO and FILTRO not in nombre:
            return f
        fallos, casos, nota = [], 0, ""
        try:
            for caso in f():
                if isinstance(caso, str):
                    nota = "; ".join(filter(None, (nota, caso)))
                    continue
                etiqueta, ok, detalle = caso
                casos += 1
                if not ok:
                    fallos.append(f"{etiqueta}: {detalle}")
        except Exception as ex:  # La app ha lanzado una excepción o la comparación no se ha podido hacer: es un fallo.
            casos += 1
            fallos.append(f"{type(ex).__name__}: {ex}")
        resultados.append((nombre, referencia, casos, len(fallos), nota))
        print(f"{'OK  ' if not fallos else 'FALLO'} {nombre} contra {referencia}: {casos - len(fallos)}/{casos}  {nota}", flush=True)
        for x in fallos[:6]:
            print("      " + str(x)[:300])
        return f
    return envoltorio


def ff(*args, entrada=None):
    r = subprocess.run(["ffmpeg", "-v", "error", "-y", *map(str, args)], input=entrada, capture_output=True)
    assert r.returncode == 0, r.stderr.decode()[-400:]
    return r.stdout


def paquetes(ruta, formato=None):
    """MD5 de cada paquete según ffprobe."""
    r = subprocess.run(["ffprobe", "-v", "error", *(["-f", formato] if formato else []), "-show_packets", "-show_data_hash", "md5", "-of", "json", str(ruta)], capture_output=True, check=True)
    return [p["data_hash"].split(":")[1].lower() for p in json.loads(r.stdout)["packets"]]


def musica(sr, ch, segundos=2.0):
    """Señal con tonos, barrido y algo de ruido, distinta en cada canal."""
    t = np.arange(int(sr * segundos)) / sr
    canales = []
    for _ in range(ch):
        x = sum(azar.uniform(0.02, 0.12) * np.sin(2 * np.pi * azar.uniform(80, sr * 0.2) * t + azar.uniform(0, 6)) for _ in range(5))
        x = x + 0.1 * sg.chirp(t, 100, segundos, sr * 0.25) + 0.01 * ruido.standard_normal(t.size)
        canales.append(x * (0.6 + 0.4 * np.sin(2 * np.pi * azar.uniform(0.5, 3) * t)))
    return np.stack(canales, 1).astype("<f4")


def codificar(destino, sr, ch, *opciones, segundos=2.0):
    ff("-f", "f32le", "-ar", sr, "-ac", ch, "-i", "-", "-map_metadata", "-1", *opciones, destino, entrada=musica(sr, ch, segundos).tobytes())
    return destino


def md5(b):
    return hashlib.md5(b).hexdigest()


def tramas_adts(b):
    salida, i = [], 0
    while i + 7 <= len(b):
        n = ((b[i + 3] & 3) << 11) | (b[i + 4] << 3) | (b[i + 5] >> 5)
        salida.append(md5(b[i:i + n]))
        i += n
    return salida


def snr(ref, x):
    """Relación señal/error en dB tras buscar el mejor desfase (los códecs añaden retardos distintos)."""
    n = min(len(ref), len(x))
    c = sg.correlate(ref[:n], x[:n], method="fft")
    d = int(np.argmax(np.abs(c))) - (n - 1)
    a, b = (ref[d:], x) if d >= 0 else (ref, x[-d:])
    m = min(len(a), len(b))
    a, b = a[2400:m - 2400], b[2400:m - 2400]
    return 10 * np.log10(np.sum(a ** 2) / max(np.sum((a - b) ** 2), 1e-20)), d


def tomar(ruta, ch=1):
    return np.fromfile(ruta, "<f4").reshape(-1, ch).astype(float)


def normaliza_adts(b):
    """Reescribe byte 5 (parte baja) y 6 de cada cabecera con «plenitud variable», como hace la app."""
    b, i = bytearray(b), 0
    while i + 7 <= len(b):
        n = ((b[i + 3] & 3) << 11) | (b[i + 4] << 3) | (b[i + 5] >> 5)
        b[i + 5] = (b[i + 5] & 0xE0) | 0x1F
        b[i + 6] = 0xFC
        i += n
    return bytes(b)


@prueba("Demultiplexor MPEG-TS", "ffmpeg")
def _():
    for i in range(24):
        sr, ch = azar.choice([(44100, 2), (48000, 2), (48000, 1), (32000, 2), (22050, 1)])
        cod = azar.choice(["aac", "libmp3lame", "mp2"]) if sr >= 32000 else azar.choice(["aac", "libmp3lame"])
        ts = TMP / f"{i}.ts"
        extra = azar.choice([[], ["-pat_period", "0.1"], ["-pes_payload_size", "200"], ["-mpegts_start_pid", "0x200"], ["-mpegts_flags", "+resend_headers"], ["-mpegts_service_id", "77"], ["-muxrate", "400k"]])
        codificar(ts, sr, ch, "-c:a", cod, "-b:a", azar.choice(["48k", "64k", "128k"]), *extra)
        fmt = "adts" if cod == "aac" else ("mp2" if cod == "mp2" else "mp3")
        ref = TMP / f"{i}.{fmt}"
        ff("-i", ts, "-c", "copy", *(["-write_xing", "0", "-id3v2_version", "0"] if fmt == "mp3" else []), "-f", fmt, ref)
        esperado = tramas_adts(ref.read_bytes()) if cod == "aac" else paquetes(ref, "mp3")
        r = orden("ts", ts, azar.choice([188 * 32, 1000, 187, 4096]))
        # La última trama puede quedar retenida hasta ver la siguiente cabecera.
        ok = r["tramas"] == esperado or r["tramas"] == esperado[:-1]
        yield f"{cod} {sr}/{ch} {extra}", ok, f"{len(r['tramas'])} tramas, ffmpeg {len(esperado)}; descartados {r['descartados']}"


@prueba("MP4 fragmentado (HLS)", "ffmpeg")
def _():
    for i in range(16):
        d = TMP / f"mp4{i}"
        d.mkdir()
        sr, ch = azar.choice([(44100, 2), (48000, 2), (48000, 1), (24000, 1), (32000, 2)])
        cod = azar.choice(["aac", "aac", "libmp3lame"])
        codificar(d / "l.m3u8", sr, ch, "-c:a", cod, "-b:a", "96k", "-f", "hls", "-hls_segment_type", "fmp4", "-hls_time", azar.choice([1, 2]), "-hls_list_size", 0, "-hls_fmp4_init_filename", "init.mp4", "-hls_segment_filename", d / "s%d.m4s", segundos=5)
        segs = sorted(d.glob("s*.m4s"), key=lambda p: int(p.stem[1:]))
        junto = d / "todo.mp4"
        junto.write_bytes((d / "init.mp4").read_bytes() + b"".join(s.read_bytes() for s in segs))
        # Referencia: ADTS de ffmpeg o paquetes MP3 concatenados.
        if cod == "aac":
            ref = ff("-i", junto, "-c", "copy", "-f", "adts", "-")
        else:
            ref = ff("-i", junto, "-c", "copy", "-write_xing", 0, "-id3v2_version", 0, "-f", "mp3", "-")
        r = orden("mp4", d / "init.mp4", *segs)
        # ffmpeg escribe otros valores en los campos informativos de ADTS (plenitud del búfer), así que se comparan carga y campos útiles.
        if cod == "aac":
            detalle = f"{r['bytes']} bytes, ffmpeg {len(ref)}"
            yield f"{cod} {sr}/{ch}", r["bytes"] == len(ref) and r["codec"] == "Aac" and r["md5"] == md5(normaliza_adts(ref)), detalle
        else:
            yield f"{cod} {sr}/{ch}", r["md5"] == md5(ref) and r["codec"] == "Mp3", f"{r['bytes']} bytes, ffmpeg {len(ref)}"


@prueba("Paquetes Ogg Vorbis/Opus", "ffprobe")
def _():
    for i in range(16):
        cod = azar.choice(["libopus", "libvorbis"])
        sr = 48000 if cod == "libopus" else azar.choice([44100, 48000, 22050])
        ch = azar.choice([1, 2])
        og = codificar(TMP / f"{i}.ogg", sr, ch, "-c:a", cod, *(["-b:a", azar.choice(["64k", "96k"])] if cod == "libopus" else ["-q:a", azar.randint(1, 6)]), "-page_duration", azar.choice([20000, 200000, 1000000]), segundos=3)
        r = orden("ogg", og, azar.choice([500, 1400, 4096, 65536]))
        ref = paquetes(og)
        yield f"{cod} {sr}/{ch}", r["paquetes"] == ref and r["canales"] == ch and r["muestreo"] == sr, f"{len(r['paquetes'])} paquetes, ffprobe {len(ref)}"


@prueba("Separador de tramas MP3/AAC", "ffprobe")
def _():
    for i in range(24):
        cod, ext = azar.choice([("libmp3lame", "mp3"), ("aac", "aac")])
        sr, ch = azar.choice([(44100, 2), (48000, 1), (22050, 2), (16000, 1), (32000, 2)])
        meta = ["-metadata", "title=" + "ñ" * azar.randint(1, 60000), "-id3v2_version", "3"] if ext == "mp3" and i % 2 else []
        f = TMP / f"t{i}.{ext}"
        ff("-f", "f32le", "-ar", sr, "-ac", ch, "-i", "-", *meta, "-c:a", cod, "-b:a", azar.choice(["32k", "64k", "96k"]), "-write_xing", 0, f, entrada=musica(sr, ch).tobytes()) if ext == "mp3" else codificar(f, sr, ch, "-c:a", cod, "-b:a", "64k", "-f", "adts")
        # ffprobe quita la cabecera ADTS de los paquetes: se cuentan tramas y, en MP3, se compara el contenido.
        r = orden("tramas", "mp3" if ext == "mp3" else "aac", f, azar.choice([100, 1400, 8192]))
        ref = paquetes(f) if ext == "mp3" else tramas_adts(f.read_bytes())
        yield f"{cod} {sr}/{ch} etiqueta={bool(meta)}", r["tramas"] in (ref, ref[:-1]) and r["muestreo"] == sr and r["canales"] == ch, f"{len(r['tramas'])}, ffprobe {len(ref)}"


@prueba("Decodificadores MP3, MP2 y AAC (audio muestra a muestra)", "ffmpeg")
def _():
    peor = {}
    for cod, ext, sr, ch, br in [("libmp3lame", "mp3", 44100, 2, "128k"), ("libmp3lame", "mp3", 48000, 2, "320k"), ("libmp3lame", "mp3", 32000, 1, "48k"), ("libmp3lame", "mp3", 22050, 2, "56k"),
                                 ("libmp3lame", "mp3", 16000, 1, "24k"), ("libmp3lame", "mp3", 11025, 1, "16k"), ("libshine", "mp3", 44100, 2, "128k"), ("mp2", "mp2", 48000, 2, "192k"), ("mp2", "mp2", 44100, 1, "96k"), ("mp2", "mp2", 24000, 2, "64k"),
                                 ("aac", "aac", 44100, 2, "128k"), ("aac", "aac", 48000, 2, "64k"), ("aac", "aac", 48000, 1, "64k"), ("aac", "aac", 32000, 2, "96k"), ("aac", "aac", 24000, 1, "32k"), ("aac", "aac", 16000, 2, "48k")]:
        f = codificar(TMP / f"d_{cod}_{sr}_{ch}.{ext}", sr, ch, "-c:a", cod, "-b:a", br, *(["-write_xing", 0] if cod == "libmp3lame" else []), *(["-f", "adts"] if ext == "aac" else []), segundos=3)
        r = orden("decodificar", "aac" if ext == "aac" else "mp3", f, TMP / "pcm")
        ref = np.frombuffer(ff("-i", f, "-f", "f32le", "-"), "<f4").reshape(-1, ch).astype(float)
        propio = tomar(TMP / "pcm", r["canales"])
        dbs = [snr(ref[:, c], propio[:, c])[0] for c in range(ch)]
        peor[ext] = min(peor.get(ext, 999), min(dbs))
        yield f"{cod} {sr}/{ch} {br}", min(dbs) > 60 and r["muestreo"] == sr, f"señal/error {min(dbs):.1f} dB"
    yield "peor señal/error: " + ", ".join(f"{k} {v:.0f} dB" for k, v in peor.items())


@prueba("Listas HLS", "paquete m3u8 de Python")
def _():
    base = "https://emisora.example/a/b/lista.m3u8"
    for i in range(300):
        lin = ["#EXTM3U", "#EXT-X-VERSION:3"]
        if i % 4 == 0:
            for g in range(azar.randint(0, 2)):
                lin.append(f'#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="g{g}",NAME="n, con coma",URI="audio/{g}.m3u8"')
            for v in range(azar.randint(1, 5)):
                a = [f"BANDWIDTH={azar.randint(1, 10**6)}"]
                if azar.random() < .5: a.append('CODECS="mp4a.40.2,avc1.4d"')
                if azar.random() < .5: a.append(f'AUDIO="g{azar.randint(0, 2)}"')
                azar.shuffle(a)
                lin += ["#EXT-X-STREAM-INF:" + ",".join(a), azar.choice([f"v{v}.m3u8", f"/x/{v}.m3u8?t=1&u=2", f"https://otro.example/{v}.m3u8", f"../{v}.m3u8"])]
        else:
            lin += [f"#EXT-X-TARGETDURATION:{azar.randint(1, 12)}"]
            if azar.random() < .8: lin.append(f"#EXT-X-MEDIA-SEQUENCE:{azar.randint(0, 2**40)}")
            if azar.random() < .3: lin.append('#EXT-X-MAP:URI="init.mp4"')
            for s in range(azar.randint(1, 8)):
                if azar.random() < .2:
                    iv = f",IV=0x{azar.getrandbits(128):032x}" if azar.random() < .6 else ""
                    lin.append(azar.choice([f'#EXT-X-KEY:METHOD=AES-128,URI="k{s}.bin?a=1,2"{iv}', "#EXT-X-KEY:METHOD=NONE"]))
                if azar.random() < .2: lin.append("#EXT-X-DISCONTINUITY")
                lin += [f"#EXTINF:{azar.choice([azar.randint(1, 10), round(azar.uniform(.5, 12), 3)])},{azar.choice(['', 'título, con coma'])}", azar.choice([f"s{s}.ts", f"/r/s{s}.ts?x=1", f"http://c.example/{s}.aac"])]
            if azar.random() < .4: lin.append("#EXT-X-ENDLIST")
        texto = azar.choice(["\n", "\r\n"]).join(lin) + "\n"
        f = TMP / "l.m3u8"
        f.write_bytes(texto.encode())
        r, m = orden("hls", f, base), m3u8.loads(texto, uri=base)
        if m.is_variant:
            a = [(v["uri"], v["bw"], v["codecs"], v["audio"]) for v in r["variantes"]]
            b = [(v.absolute_uri, v.stream_info.bandwidth, v.stream_info.codecs, v.stream_info.audio) for v in m.playlists]
            ok = a == b and r["audio"] == {x.group_id: x.absolute_uri for x in m.media}
        else:
            a = [(s["uri"], s["sec"], s["dur"], s["clave"], s["iv"]) for s in r["segmentos"]]
            b = [(s.absolute_uri, (m.media_sequence or 0) + n, s.duration, *((s.key.absolute_uri, s.key.iv[2:] if s.key.iv else None) if s.key and s.key.method != "NONE" else (None, None))) for n, s in enumerate(m.segments)]
            ok = a == b and r["objetivo"] == m.target_duration and r["fin"] == m.is_endlist and r["mapa"] == (m.segment_map[0].absolute_uri if m.segment_map else None)
        yield f"lista {i}", ok, f"{a} != {b}"


VENTANAS = {"Rectangular": "boxcar", "Hann": "hann", "Hamming": "hamming", "Blackman": "blackman", "BlackmanHarris": "blackmanharris"}


@prueba("Diseño de filtros FIR", "scipy.signal.firwin")
def _():
    peor = 0
    for _ in range(100):
        n, sr, v = azar.randint(3, 255), azar.choice([47500., 190000., 380000., 1140000.]), azar.choice(list(VENTANAS))
        fc = round(azar.uniform(0.01, 0.45) * sr)
        e = np.max(np.abs(np.array(orden("fir", n, fc, sr, v)) - sg.firwin(n, fc, window=VENTANAS[v], fs=sr)))
        peor = max(peor, e)
        yield f"{n} {fc}/{sr} {v}", e < 2e-6, e
    yield f"error máximo {peor:.1e}"


@prueba("Diezmadores FIR real y complejo", "scipy.signal.upfirdn")
def _():
    peor = 0
    for i in range(30):
        fac, n, sr = azar.randint(1, 12), azar.choice([31, 63, 64, 95, 127]), 190000
        fc = round(sr / 2 / fac * .8)
        x = ruido.standard_normal(20000).astype("<f4")
        x.tofile(TMP / "x")
        r = orden("diezmar", fac, n, fc, sr, TMP / "x", TMP / "y", azar.choice([997, 4096, 20000]))
        y = tomar(TMP / "y")[:, 0]
        ref = sg.lfilter(sg.firwin(n, fc, window="blackman", fs=sr), 1, x.astype(float))[fac - 1::fac]
        ok = len(y) == len(ref)
        e = np.max(np.abs(y - ref)) if ok else 9
        peor = max(peor, e, r["diferencia"])
        yield f"/{fac} {n}", ok and e < 2e-5 and r["diferencia"] < 1e-5, f"{len(y)}/{len(ref)} error {e}"
    yield f"error máximo {peor:.1e}"


@prueba("Filtros bicuadráticos y desénfasis", "scipy.signal.lfilter")
def _():
    peor = 0
    for _ in range(40):
        tipo, sr, q = azar.choice(["bajo", "alto", "banda"]), azar.choice([47500, 190000]), azar.uniform(.4, 20)
        f = azar.uniform(.01, .45) * sr
        x = ruido.standard_normal(8000).astype("<f4")
        x.tofile(TMP / "x")
        orden("biquad", tipo, f, sr, q, TMP / "x", TMP / "y")
        w = 2 * np.pi * f / sr
        al, c = np.sin(w) / 2 / q, np.cos(w)
        b = {"bajo": [(1 - c) / 2, 1 - c, (1 - c) / 2], "alto": [(1 + c) / 2, -1 - c, (1 + c) / 2], "banda": [al, 0, -al]}[tipo]
        e = np.max(np.abs(tomar(TMP / "y")[:, 0] - sg.lfilter(b, [1 + al, -2 * c, 1 - al], x.astype(float))))
        peor = max(peor, e)
        yield f"{tipo} {f:.0f}/{sr} q{q:.1f}", e < 1e-3, e
    # Desénfasis: la norma define H(f) = 1/sqrt(1+(2πfτ)²); se compara la respuesta analógica hasta 10 kHz.
    n = 1 << 15
    x = np.zeros(n, "<f4"); x[0] = 1
    x.tofile(TMP / "x")
    orden("deenfasis", 50e-6, 47500, TMP / "x", TMP / "y")
    H = np.abs(np.fft.rfft(tomar(TMP / "y")[:, 0]))
    fr = np.fft.rfftfreq(n, 1 / 47500)
    for f in (400, 1000, 3183, 5000, 10000, 15000):
        d = 20 * np.log10(H[np.argmin(np.abs(fr - f))] * np.sqrt(1 + (2 * np.pi * f * 50e-6) ** 2))
        yield f"desénfasis a {f} Hz", abs(d) < 1.1, f"{d:+.2f} dB respecto a la norma"
    yield f"error máximo {peor:.1e}"


@prueba("Arcotangente rápida", "numpy.arctan2")
def _():
    x = np.concatenate([ruido.standard_normal((200000, 2)), [[0, 0], [1, 0], [-1, 0], [0, 1], [0, -1], [1, 1], [-1, -1]]]).astype("<f4")
    x.tofile(TMP / "x")
    orden("atan2", TMP / "x", TMP / "y")
    d = np.abs(tomar(TMP / "y")[:, 0] - np.arctan2(x[:, 0].astype(float), x[:, 1]))
    e = np.max(np.minimum(d, 2 * np.pi - d))
    yield "200 007 puntos", e < 3e-4, e
    yield f"error máximo {e:.1e} rad"


@prueba("Remuestreador", "seno exacto y número de tramas teórico")
def _():
    peor = 999
    for ent, sal in [(44100, 48000), (47500, 48000), (22050, 48000), (48000, 44100), (32000, 48000), (48000, 48000), (24000, 48000), (44100, 192000)]:
        for f in (440, 3000):
            for bloque in (480, 777):
                t = np.arange(ent) / ent
                x = np.stack([.5 * np.sin(2 * np.pi * f * t), .25 * np.cos(2 * np.pi * f * t)], 1).astype("<f4")
                x.tofile(TMP / "x")
                orden("remuestrear", 2, ent, sal, TMP / "x", TMP / "y", bloque)
                y = tomar(TMP / "y", 2)
                # Ajuste por mínimos cuadrados a un seno de la frecuencia exacta: el residuo es todo el error.
                ts = np.arange(len(y)) / sal
                M = np.stack([np.sin(2 * np.pi * f * ts), np.cos(2 * np.pi * f * ts)], 1)[100:-100]
                c, *_ = np.linalg.lstsq(M, y[100:-100], rcond=None)
                err = y[100:-100] - M @ c
                db = 10 * np.log10(np.mean((M @ c) ** 2) / max(np.mean(err ** 2), 1e-20))
                peor = min(peor, db)
                gan = 20 * np.log10(np.hypot(*c[:, 0]) / .5)
                yield f"{ent}→{sal} {f} Hz", abs(len(y) - sal) <= 4 and db > (60 if f < 1000 else 25) and abs(gan) < .6, f"{len(y)} tramas, {db:.0f} dB, ganancia {gan:+.2f} dB"
    yield f"peor señal/error {peor:.0f} dB"


# --- Radio: modulador escrito aparte con numpy, siguiendo las normas ---
FS = 1140000


def iq(ruta, z, nivel=-20, snr_db=None):
    z = z * 10 ** (nivel / 20)
    if snr_db is not None:
        s = np.sqrt(np.mean(np.abs(z) ** 2) / 10 ** (snr_db / 10) / 2)
        z = z + s * (ruido.standard_normal(z.size) + 1j * ruido.standard_normal(z.size))
    v = np.empty(z.size * 2, "<f4")
    v[0::2], v[1::2] = z.real, z.imag
    v.tofile(ruta)


def tono(x, f, sr=47500):
    x = x[len(x) // 2:]
    t = np.arange(len(x)) / sr
    return 2 * abs(np.mean(x * np.exp(-2j * np.pi * f * t) * np.hanning(len(x)) * 2))


def bits_rds(grupos):
    """Codificador RDS según IEC 62106: g(x)=x¹⁰+x⁸+x⁷+x⁵+x⁴+x³+1, por división de polinomios."""
    salida = []
    for bloques in grupos:
        for palabra, desp in zip(bloques, (0x0FC, 0x198, 0x168, 0x1B4)):
            resto = palabra << 10
            for i in range(25, 9, -1):
                if resto >> i & 1:
                    resto ^= 0b10110111001 << (i - 10)
            salida += [((palabra << 10 | (resto ^ desp)) >> i) & 1 for i in range(25, -1, -1)]
    return salida


def fm_estereo(izq, der, segundos, rds=None, desv=75000):
    t = np.arange(int(FS * segundos)) / FS
    l = sum(a * np.sin(2 * np.pi * f * t) for f, a in izq)
    r = sum(a * np.sin(2 * np.pi * f * t) for f, a in der)
    p = 2 * np.pi * 19000 * t
    mpx = .45 * (l + r) + .1 * np.sin(p) + .45 * (l - r) * np.sin(2 * p)
    if rds is not None:
        dif, e = [], 0
        for b in rds:
            e ^= b
            dif.append(e)
        tb = 48 / 57000
        idx = (t / tb).astype(int) % len(dif)
        fase = (t / tb) % 1
        sim = np.where(np.array(dif)[idx] == 1, 1., -1.) * np.where(fase < .5, 1, -1)
        sos = sg.butter(4, 2400, fs=FS, output="sos")
        mpx = mpx + .05 * sg.sosfiltfilt(sos, sim) * np.sin(3 * p)
    return np.exp(2j * np.pi * desv * np.cumsum(mpx) / FS)


@prueba("FM estéreo", "modulador propio en numpy")
def _():
    for nivel, ruidoso in ((-10, None), (-40, None), (-20, 25)):
        iq(TMP / "iq", fm_estereo([(1000, .5)], [(3000, .5)], 3), nivel, ruidoso)
        r = orden("demodular", "wfm", TMP / "iq", TMP / "y")
        y = tomar(TMP / "y", 2)
        # Desénfasis de 50 µs: la app debe atenuarlo como la norma.
        de = lambda f: 1 / np.sqrt(1 + (2 * np.pi * f * 50e-6) ** 2)
        li, ri = tono(y[:, 0], 1000), tono(y[:, 1], 3000)
        sep = 20 * np.log10(min(li / tono(y[:, 1], 1000), ri / tono(y[:, 0], 3000)))
        eq = 20 * np.log10((ri / li) / (de(3000) / de(1000)))
        yield f"nivel {nivel} dBFS, ruido {ruidoso}", r["estereo"] and sep > 25 and abs(eq) < .7, f"estéreo={r['estereo']} separación {sep:.1f} dB, balance {eq:+.2f} dB"
        yield f"separación a {nivel} dBFS: {sep:.0f} dB"
    t = np.arange(FS * 2) / FS
    iq(TMP / "iq", np.exp(2j * np.pi * 75000 * np.cumsum(.9 * .5 * np.sin(2 * np.pi * 1000 * t)) / FS))
    r = orden("demodular", "wfm", TMP / "iq", TMP / "y")
    y = tomar(TMP / "y", 2)
    yield "mono sin piloto", not r["estereo"] and np.max(np.abs(y[:, 0] - y[:, 1])) < 1e-3, r["estereo"]


@prueba("RDS (PS, RadioText y PI)", "codificador propio en Python")
def _():
    for k, (ps, rt, pi) in enumerate([("CAD SER ", "Hoy por Hoy, con las noticias de la mañana", 0xE2C1), ("RNE 1   ", "24 horas\r", 0xE211), ("ROCK FM ", "¡Canción número uno! " * 3, 0xE0A7)]):
        tabla = {"ñ": 0x9A, "ó": 0x86, "ú": 0x88, "¡": 0x8E}
        b = lambda s: bytes(tabla.get(c, ord(c) & 0x7F) for c in s)
        txt = b(rt[:64])
        if len(txt) < 64 and not rt.endswith("\r"): txt += b"\r"
        txt += b" " * (-len(txt) % 4)
        g = []
        for s in range(4):
            g.append((pi, 0x0408 | s, 0xE0E0, int.from_bytes(b(ps)[2 * s:2 * s + 2], "big")))
        for s in range(len(txt) // 4):
            g.append((pi, 0x2400 | s, int.from_bytes(txt[4 * s:4 * s + 2], "big"), int.from_bytes(txt[4 * s + 2:4 * s + 4], "big")))
        # Se repite el ciclo hasta llenar la señal antes de codificar en diferencial, para no introducir errores en la unión.
        iq(TMP / "iq", fm_estereo([(700, .3)], [(1100, .3)], 6, bits_rds(g) * 20), -20, [None, 25, 20][k])
        r = orden("demodular", "wfm", TMP / "iq", TMP / "y")
        yield ps, r["ps"] == ps.rstrip() and r["rt"] == rt[:64].rstrip() and r["pi"] == pi, r
    for _ in range(200):
        w, t = azar.getrandbits(16), azar.randint(0, 3)
        ref = int("".join(map(str, bits_rds([(w, w, w, w)])[26 * t:26 * t + 26])), 2)
        yield f"bloque {w:04x}/{t}", orden("rds-bloque", w, t) == ref, ref


@prueba("AM y FM estrecha", "modulador propio en numpy")
def _():
    t = np.arange(FS * 3) / FS
    for m, nivel in ((.3, -10), (.8, -10), (.5, -50)):
        iq(TMP / "iq", (1 + m * np.sin(2 * np.pi * 1000 * t)) * np.exp(2j * np.pi * 300 * t), nivel)
        orden("demodular", "am", TMP / "iq", TMP / "y")
        y = tomar(TMP / "y", 2)[:, 0]
        a, h = tono(y, 1000), tono(y, 2000)
        yield f"AM {m:.0%} a {nivel} dBFS", h / a < .01 and .5 < a / m < 1.3, f"amplitud/índice {a / m:.2f}, 2.º armónico {h / a:.2%}"
    iq(TMP / "iq", np.exp(2j * np.pi * 5000 * np.cumsum(.6 * np.sin(2 * np.pi * 1000 * t)) / FS))
    orden("demodular", "nfm", TMP / "iq", TMP / "y")
    y = tomar(TMP / "y", 2)[:, 0]
    yield "NFM", tono(y, 2000) / tono(y, 1000) < .01 and abs(tono(y, 1000) - .48) < .03, tono(y, 1000)


@prueba("Tabla de caracteres RDS", "tabla de redsea (github.com/windytan/redsea)")
def _():
    fuente = urllib.request.urlopen("https://raw.githubusercontent.com/windytan/redsea/master/src/text/rdsstring.cc", timeout=20).read().decode()
    bloque = max(re.findall(r"\{((?:\s*(?:u8)?\"(?:[^\"\\]|\\.)*\"\s*,?)+)\s*\}", fuente), key=len)
    ref = re.findall(r"\"((?:[^\"\\]|\\.)*)\"", bloque)
    propia = orden("rds-tabla")
    base = 256 - len(ref)
    omitidos = []
    for i, c in enumerate(ref):
        cod = i + base
        c = c.replace("\\\"", '"').replace("\\\\", "\\")
        if cod < 0x20 or len(c) != 1:
            continue
        if propia[cod] == 32 and c != " ":
            omitidos.append(c)  # Letra sin traducir: la app muestra un espacio. No es una letra equivocada.
            continue
        if cod == 0x8D:
            c = "ß"  # Redsea lo dibuja como beta griega; en los textos es la eszett alemana.
        yield f"0x{cod:02X}", chr(propia[cod]) == c, f"app «{chr(propia[cod])}», redsea «{c}»"
    yield f"{len(omitidos)} caracteres sin traducir: {''.join(omitidos)}"


@prueba("Direcciones públicas y de red local", "ipaddress de Python")
def _():
    casos = ["127.0.0.1", "10.1.2.3", "192.168.1.1", "172.16.0.1", "172.31.255.255", "172.32.0.1", "100.64.0.1", "100.128.0.1", "169.254.1.1", "8.8.8.8", "0.0.0.0", "255.255.255.255", "224.0.0.1", "::1", "::", "fe80::1", "fc00::1", "2001:4860:4860::8888", "ff02::1", "::ffff:192.168.1.1", "::ffff:8.8.8.8", "192.0.2.1", "198.51.100.1", "203.0.113.1", "198.18.0.1", "192.0.0.1", "2001:db8::1", "2001::1"]
    casos += [str(ipaddress.IPv4Address(azar.getrandbits(32))) for _ in range(1500)] + [str(ipaddress.IPv6Address(azar.getrandbits(128))) for _ in range(300)]
    for c in casos:
        ip = ipaddress.ip_address(c)
        v4 = getattr(ip, "ipv4_mapped", None) or getattr(ip, "sixtofour", None)
        ref = (v4 or ip).is_global and not (v4 or ip).is_multicast
        propia = orden("ip", c)
        # La app es más estricta a propósito en IPv6 (solo 2000::/3) y admite 198.18.0.0/15, que usan algunas VPN.
        if ip.version == 6 and not v4 and ip not in ipaddress.ip_network("2000::/3"):
            ref = False
        if ip.version == 4 and ip in ipaddress.ip_network("198.18.0.0/15"):
            ref = True
        yield c, propia == ref, f"app={propia}, Python={ref}"


@prueba("Normalización de texto", "unicodedata de Python")
def _():
    letras = "abcXYZ019áéíóúàèìòùäëïöüâêîôûãõñçÁÉÍÓÚÀÈÌÒÙÄËÏÖÜÂÊÎÔÛÃÕÑÇªº·'’-_.,/()&  "
    for _ in range(1500):
        s = "".join(azar.choice(letras) for _ in range(azar.randint(0, 40)))
        r = unicodedata.normalize("NFKD", re.sub("[·'’]", "", s)).encode("ascii", "ignore").decode().lower()
        r = " ".join(re.sub("[^a-z0-9]", " ", r).split())
        yield s, orden("normalizar", s) == r, r


@prueba("Contraste de color WCAG", "fórmula de la norma en Python")
def _():
    def lum(c):
        v = [x / 255 for x in c]
        v = [x / 12.92 if x <= .04045 else ((x + .055) / 1.055) ** 2.4 for x in v]
        return .2126 * v[0] + .7152 * v[1] + .0722 * v[2]
    for _ in range(500):
        a, b = ([azar.randint(0, 255) for _ in range(3)] for _ in "ab")
        x, y = sorted((lum(a), lum(b)))
        yield (a, b), abs(orden("contraste", "#%02x%02x%02x" % tuple(a), "#%02x%02x%02x" % tuple(b)) - (y + .05) / (x + .05)) < 1e-9, ""


@prueba("Texto y rejilla de frecuencias", "decimal de Python y búsqueda exhaustiva")
def _():
    from decimal import ROUND_HALF_UP, Decimal
    for _ in range(600):
        hz = azar.choice([azar.randint(87500, 108000) * 1000, azar.randint(531, 1602) * 1000, azar.randint(8750, 10800) * 10000])
        if hz < 30_000_000:
            ref = f"{hz // 1000} kHz"
        else:
            d = (Decimal(hz) / 1_000_000).quantize(Decimal("0.01"), ROUND_HALF_UP)
            ref = (str(d) if d * 10 % 1 else str(d.quantize(Decimal("0.1")))).replace(".", ",") + " MHz"
        r = orden("frecuencia", hz)
        yield hz, r == ref, f"{r} / {ref}"
    for _ in range(600):
        mn, paso = azar.randint(0, 1000), azar.randint(1, 50)
        mx, v = mn + azar.randint(0, 2000), azar.randint(-500, 4000)
        c = min(max(v, mn), mx)
        r = orden("rejilla", v, mn, mx, paso)
        yield (v, mn, mx, paso), abs(r - c) == min(abs(x - c) for x in range(mn, mx + 1, paso)) and (r - mn) % paso == 0, r


app.stdin.close()
app.wait()
shutil.rmtree(TMP, ignore_errors=True)
total = sum(r[2] for r in resultados)
malos = sum(r[3] for r in resultados)
print(f"\n{len(resultados)} comparaciones, {total} casos, {malos} diferencias (semilla {SEMILLA})")
(pathlib.Path("/tmp") / "diferencial.json").write_text(json.dumps(resultados, ensure_ascii=False))
sys.exit(1 if malos else 0)
