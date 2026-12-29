#!/usr/bin/env python3
"""Genera el corpus inicial del fuzzing (necesita ffmpeg). Uso: semillas.py <carpeta de salida>"""
import json
import pathlib
import struct
import subprocess
import sys

AQUI = pathlib.Path(__file__).resolve().parent
MEDIA = AQUI.parent / "RadioEmblema.Tests" / "Media"
RAIZ = AQUI.parent.parent
SALIDA = pathlib.Path(sys.argv[1])


def guardar(objetivo, nombre, datos):
    carpeta = SALIDA / objetivo
    carpeta.mkdir(parents=True, exist_ok=True)
    (carpeta / nombre).write_bytes(datos if isinstance(datos, bytes) else datos.encode())


def ffmpeg(*args):
    return subprocess.run(["ffmpeg", "-v", "error", "-f", "lavfi", "-i", "sine=440:d=1", *args, "-"], capture_output=True, check=True).stdout


init = (MEDIA / "fmp4_init.mp4").read_bytes()
for i in range(4):
    seg = (MEDIA / f"fmp4_seg{i}.m4s").read_bytes()
    guardar("mp4", f"seg{i}", struct.pack("<H", len(init)) + init + seg[:12000])
guardar("ts", "aac", b"\x05" + (MEDIA / "hls_seg0.ts").read_bytes()[: 188 * 40])
guardar("ts", "mp3", b"\x09" + ffmpeg("-c:a", "libmp3lame", "-b:a", "32k", "-f", "mpegts")[: 188 * 40])
guardar("ts", "mp2", b"\x09" + ffmpeg("-c:a", "mp2", "-b:a", "64k", "-f", "mpegts")[: 188 * 40])
for nombre in ("mp3_44k_estereo.mp3", "mp3_22k_mono.mp3", "mp2_48k_estereo.mp2"):
    datos = (MEDIA / nombre).read_bytes()
    guardar("tramas-mp3", nombre, b"\x07" + datos[:4000])
    guardar("dec-mp3", nombre, datos[:4000])
for br, sr, ch in ((32, 44100, 1), (320, 48000, 2), (8, 8000, 1), (64, 11025, 2), (128, 32000, 2)):
    datos = ffmpeg("-c:a", "libmp3lame", "-b:a", f"{br}k", "-ar", str(sr), "-ac", str(ch), "-f", "mp3")
    guardar("dec-mp3", f"lame{br}_{sr}_{ch}", datos[:4000])
    guardar("tramas-mp3", f"lame{br}_{sr}_{ch}", b"\x03" + datos[:4000])
for nombre in ("aac_44k_estereo.aac", "aac_48k_mono.aac"):
    datos = (MEDIA / nombre).read_bytes()
    guardar("tramas-aac", nombre, b"\x07" + datos[:4000])
    guardar("dec-aac", nombre, datos[:3000])
for br, sr, ch in ((24, 16000, 1), (96, 32000, 2), (64, 22050, 2)):
    datos = ffmpeg("-c:a", "aac", "-b:a", f"{br}k", "-ar", str(sr), "-ac", str(ch), "-f", "adts")
    guardar("dec-aac", f"aac{br}_{sr}_{ch}", datos[:3000])
for codec, ch in (("libvorbis", 2), ("libopus", 1), ("libopus", 2)):
    a = ffmpeg("-c:a", codec, "-ac", str(ch), "-b:a", "32k" if codec == "libopus" else "64k", "-page_duration", "100000", "-f", "ogg")
    guardar("ogg", f"{codec}{ch}", b"\x05" + a[:12000])
    guardar("ogg", f"{codec}{ch}_encadenado", b"\x15" + a[:6000] + a[:6000])
titulo = b"StreamTitle='Artista - Canci\xc3\xb3n';StreamUrl='';"
bloque = titulo + b"\0" * (-len(titulo) % 16)
guardar("icy", "basico", b"\x20\x00\x03" + (b"a" * 32 + bytes([len(bloque) // 16]) + bloque + b"b" * 32 + b"\0") * 3)
guardar("icy", "latin", b"\x08\x00\x09" + b"12345678\x02" + b"StreamTitle='A\xf1o'".ljust(32, b"\0") + b"12345678\0")
guardar("hls", "vod", (MEDIA / "hls_vod.m3u8").read_bytes())
guardar("hls", "fmp4", (MEDIA / "fmp4_vod.m3u8").read_bytes())
guardar("hls", "maestra", '#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",NAME="x",URI="a/b.m3u8"\n#EXT-X-STREAM-INF:BANDWIDTH=64000,CODECS="mp4a.40.2",AUDIO="a"\nv/1.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=128000\nhttps://b.example/2.m3u8\n')
guardar("hls", "clave", '#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXT-X-MEDIA-SEQUENCE:7\n#EXT-X-KEY:METHOD=AES-128,URI="k",IV=0x000102030405060708090a0b0c0d0e0f\n#EXTINF:6.0,t\ns7.ts\n#EXT-X-KEY:METHOD=NONE\n#EXTINF:6,\ns8.ts\n#EXT-X-ENDLIST\n')
catalogo = json.loads((RAIZ / "assets/data/spain_stations.json").read_text("utf-8"))
emisoras = catalogo["emisoras"]
for i in range(0, len(emisoras), max(1, len(emisoras) // 12)):
    guardar("catalogo", f"e{i}", json.dumps({"esquema": 1, "version": "1", "emisoras": emisoras[i:i + 1]}, ensure_ascii=False))
rb = {"stationuuid": "9617a958-0601-11e8-ae97-52543be04c81", "name": "Radio Prueba", "url": "http://a.example/x", "url_resolved": "https://a.example/x.mp3",
      "homepage": "https://a.example/", "tags": "pop,news", "countrycode": "ES", "state": "Sevilla", "codec": "MP3", "bitrate": 128, "hls": 0, "lastcheckok": 1, "geo_lat": 1.5, "geo_long": None}
guardar("radiobrowser", "una", json.dumps([rb]))
guardar("radiobrowser", "dos", json.dumps([rb, dict(rb, stationuuid="a617a958", state="Comunidad de Madrid", codec="AAC+", hls=1)]))
ajustes = {"esquema": 1, "tema": "personalizado", "estetica": "analogica", "banda": "AM", "modo": "usb", "volumen": 0.5, "fm_khz": 98100, "am_khz": 999, "provincia": "28",
           "paleta": {"fondo": "#101010FF", "superficie": "#202020FF", "botones": "#303030FF", "texto": "#FFFFFFFF", "acento": "#FFCC00FF"},
           "favoritas": ["cadena-ser", "cope"], "ultima_emisora": "cadena-ser", "ultima_sincronizacion": "2026-12-28T10:00:00+00:00"}
guardar("ajustes", "completo", json.dumps(ajustes))
guardar("ajustes", "minimo", '{"esquema":1}')


def texto(s):
    b = s.encode()
    return struct.pack("<H", len(b)) + b


ruta = texto("/dev/bus/usb/001/002")
dispositivo = ruta + struct.pack("<HH", 0x0BDA, 0x2838) + texto("Receptor") + b"\x01\x01"
for tipo, carga in ((0x10, b"\x01"), (0x20, struct.pack("<H", 2) + dispositivo * 2), (0x21, dispositivo), (0x22, ruta), (0x23, ruta + b"\x01"),
                    (0x24, struct.pack("<i", 0) + ruta + b"\x01" + struct.pack("<ii", 5, 7) + texto("x") + b"\0"), (0x30, b"\x01\x01"), (0x01, struct.pack("<H", 1) + b"\0" * 16)):
    guardar("control", f"t{tipo:02x}", bytes([tipo]) + struct.pack("<H", len(carga)) + carga)
guardar("rds", "ps", b"".join(struct.pack(">4H", 0xE2C1, s, 0xE0E0, 0x4142 + s) for s in range(4)))
guardar("rds", "rt", b"".join(struct.pack(">4H", 0xE2C1, 0x2000 | s, 0x4142, 0x430D if s == 3 else 0x4344) for s in range(4)))
for i, t in enumerate(("Radio Nacional de España", "#FF8800", "#abc", "Castilla-La Mancha", "  Ràdio  4 · Música'l ", "rock,pop,news")):
    guardar("texto", str(i), b"\x01" + t.encode())
