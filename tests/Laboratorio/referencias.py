#!/usr/bin/env python3
"""
Genera tests/RadioEmblema.Tests/Media/referencias.json: resultados calculados con ffmpeg, scipy y Python sobre entradas
fijas, para que las pruebas xUnit comparen con una implementación ajena sin tener que instalarla.
"""
import hashlib
import ipaddress
import json
import pathlib
import random
import re
import subprocess
import unicodedata

import numpy as np
import scipy.signal as sg

MEDIA = pathlib.Path(__file__).resolve().parent.parent / "RadioEmblema.Tests" / "Media"
azar = random.Random(114)
ruido = np.random.default_rng(114)
md5 = lambda b: hashlib.md5(b).hexdigest()


def ff(*a):
    r = subprocess.run(["ffmpeg", "-v", "error", "-y", *map(str, a)], capture_output=True)
    assert r.returncode == 0, r.stderr
    return r.stdout


def paquetes(f, fmt=None):
    r = subprocess.run(["ffprobe", "-v", "error", *(["-f", fmt] if fmt else []), "-show_packets", "-show_data_hash", "md5", "-of", "json", str(f)], capture_output=True, check=True)
    return [p["data_hash"].split(":")[1].lower() for p in json.loads(r.stdout)["packets"]]


def adts(b, normaliza=False):
    b, sal, i = bytearray(b), [], 0
    while i + 7 <= len(b):
        n = ((b[i + 3] & 3) << 11) | (b[i + 4] << 3) | (b[i + 5] >> 5)
        if normaliza:
            b[i + 5], b[i + 6] = (b[i + 5] & 0xE0) | 0x1F, 0xFC
        sal.append(md5(bytes(b[i:i + n])))
        i += n
    return sal


tono = ["-bitexact", "-f", "lavfi", "-i", "aevalsrc=0.2*sin(880*t)|0.2*sin(1760*t+t*t*99):s=48000:d=1.2"]
ff(*tono, "-c:a", "libmp3lame", "-b:a", "48k", "-f", "mpegts", MEDIA / "ref_mp3.ts")
ff(*tono, "-c:a", "mp2", "-b:a", "96k", "-pes_payload_size", 300, "-f", "mpegts", MEDIA / "ref_mp2.ts")
ff(*tono, "-c:a", "libopus", "-b:a", "48k", "-page_duration", 200000, "-f", "ogg", MEDIA / "ref_opus.ogg")
ff(*tono, "-c:a", "libvorbis", "-q:a", 2, "-page_duration", 100000, "-f", "ogg", MEDIA / "ref_vorbis.ogg")

ref = {"ts": {}, "tramas": {}, "ogg": {}}
ref["ts"]["hls_seg0.ts"] = adts(ff("-i", MEDIA / "hls_seg0.ts", "-c", "copy", "-f", "adts", "-"))
for n in ("ref_mp3.ts", "ref_mp2.ts"):
    f = pathlib.Path("/tmp/ref.mp3")
    ff("-i", MEDIA / n, "-c", "copy", *(["-write_xing", 0, "-id3v2_version", 0] if "mp3" in n else []), "-f", "mp3" if "mp3" in n else "mp2", f)
    ref["ts"][n] = paquetes(f, "mp3")
junto = pathlib.Path("/tmp/ref.mp4")
junto.write_bytes(b"".join((MEDIA / f"fmp4_{x}").read_bytes() for x in ("init.mp4", "seg0.m4s", "seg1.m4s", "seg2.m4s", "seg3.m4s")))
ref["mp4"] = adts(ff("-i", junto, "-c", "copy", "-f", "adts", "-"), True)
for n in ("mp3_44k_estereo.mp3", "mp3_22k_mono.mp3", "mp2_48k_estereo.mp2"):
    ref["tramas"][n] = paquetes(MEDIA / n, "mp3")
ref["tramas"]["aac_44k_estereo.aac"] = adts((MEDIA / "aac_44k_estereo.aac").read_bytes())
for n in ("ref_opus.ogg", "ref_vorbis.ogg"):
    ref["ogg"][n] = paquetes(MEDIA / n)

r = lambda v: [float(f"{x:.9g}") for x in np.asarray(v).ravel()]
VENT = {"Rectangular": "boxcar", "Hann": "hann", "Hamming": "hamming", "Blackman": "blackman", "BlackmanHarris": "blackmanharris"}
ref["ventanas"] = {k: r(sg.get_window(v, 17, fftbins=False)) for k, v in VENT.items()}
ref["fir"] = [{"n": n, "corte": c, "fs": fs, "ventana": v, "h": r(sg.firwin(n, c, window=VENT[v], fs=fs))} for n, c, fs, v in ((31, 15500, 190000, "Blackman"), (24, 4500, 47500, "Hann"), (9, 1000, 8000, "BlackmanHarris"))]
x = np.round(ruido.standard_normal(400), 4)
ref["x"] = r(x)
ref["diezmar"] = [{"factor": f, "n": n, "corte": c, "fs": 48000, "y": r(sg.lfilter(sg.firwin(n, c, window="blackman", fs=48000), 1, x)[f - 1::f])} for f, n, c in ((1, 5, 9000), (3, 31, 7000), (4, 12, 5000))]
ref["biquad"] = []
for tipo, f, fs, q in (("bajo", 4500, 47500, .70710678), ("alto", 900, 48000, 1.3), ("banda", 19000, 190000, 25)):
    w = 2 * np.pi * f / fs
    al, c = np.sin(w) / 2 / q, np.cos(w)
    b = {"bajo": [(1 - c) / 2, 1 - c, (1 - c) / 2], "alto": [(1 + c) / 2, -1 - c, (1 + c) / 2], "banda": [al, 0, -al]}[tipo]
    ref["biquad"].append({"tipo": tipo, "f": f, "fs": fs, "q": q, "y": r(sg.lfilter(b, [1 + al, -2 * c, 1 - al], x))})
a = (1 / 47500) / (50e-6 + 1 / 47500)
ref["unpolo"] = r(sg.lfilter([a], [1, a - 1], x))
ref["continua"] = r(sg.lfilter([1, -1], [1, -.995], x))

# Remuestreo: Hermite de 4 puntos (Catmull-Rom) evaluado con álgebra exacta sobre la señal con tres ceros delante.
def hermite(x, paso):
    z, pos, y = np.concatenate([[0, 0, 0], x]), 1.0, []
    M = .5 * np.array([[0, 2, 0, 0], [-1, 0, 1, 0], [2, -5, 4, -1], [-1, 3, -3, 1]])
    while int(pos) + 2 < len(z):
        i = int(pos)
        t = pos - i
        y.append(np.array([1, t, t * t, t ** 3]) @ M @ z[i - 1:i + 3])
        pos += paso
    return y


ref["remuestreo"] = [{"de": a, "a": b, "y": r(hermite(x, a / b))} for a, b in ((44100, 48000), (48000, 22050), (47500, 48000))]


def bloque(w, d):
    g = [int(c) for c in "10110111001"]
    v = [int(c) for c in f"{w:016b}"] + [0] * 10
    for i in range(16):
        if v[i]:
            for k in range(11):
                v[i + k] ^= g[k]
    return (w << 10) | (int("".join(map(str, v[16:])), 2) ^ d)


ref["rds_bloques"] = [[w, t, bloque(w, d)] for w in [0, 1, 0xFFFF, 0x8000] + [azar.getrandbits(16) for _ in range(12)] for t, d in enumerate((0x0FC, 0x198, 0x168, 0x1B4, 0x350))]
ips = ["127.0.0.1", "10.1.2.3", "9.255.255.255", "11.0.0.0", "192.168.1.1", "192.167.1.1", "192.169.0.1", "172.15.255.255", "172.16.0.1", "172.31.255.255", "172.32.0.1", "100.63.255.255", "100.64.0.1", "100.127.255.255", "100.128.0.1", "169.254.1.1", "169.253.1.1", "8.8.8.8", "0.0.0.0", "223.255.255.254", "224.0.0.1", "240.0.0.1", "255.255.255.255", "::1", "::", "fe80::1", "fc00::1", "fd12::1", "2001:4860:4860::8888", "2606:4700::1", "ff02::1", "::ffff:192.168.1.1", "::ffff:8.8.8.8", "2002:c0a8:101::1", "2002:808:808::1", "2001:db8::1", "2001::1", "192.0.0.1", "192.0.2.1", "192.0.1.1", "192.1.0.1", "198.51.100.1", "198.51.101.1", "198.52.100.1", "203.0.113.1", "203.0.114.1", "203.1.113.1"]
ref["ip"] = []
for c in ips:
    ip = ipaddress.ip_address(c)
    ip = getattr(ip, "ipv4_mapped", None) or getattr(ip, "sixtofour", None) or ip
    ref["ip"].append([c, ip.is_global and not ip.is_multicast])
# NAT64: Python no mira la IPv4 de dentro, así que se calcula con ella.
for v4 in ("192.168.1.1", "8.8.8.8", "10.0.0.1"):
    ref["ip"].append(["64:ff9b::" + v4, ipaddress.ip_address(v4).is_global])

letras = "abcXYZ019áéíóúàèìòùäëïöüâêîôûãõñçÁÉÍÓÚÀÈÌÒÙÄËÏÖÜÂÊÎÔÛÃÕÑÇªº·'’-_.,/()&  "
ref["texto"] = []
for s in [letras] + ["".join(azar.choice(letras) for _ in range(azar.randint(0, 25))) for _ in range(60)]:
    t = unicodedata.normalize("NFKD", re.sub("[·'’]", "", s)).encode("ascii", "ignore").decode().lower()
    ref["texto"].append([s, " ".join(re.sub("[^a-z0-9]", " ", t).split())])


def lum(c):
    v = [x / 255 for x in c]
    v = [x / 12.92 if x <= .04045 else ((x + .055) / 1.055) ** 2.4 for x in v]
    return .2126 * v[0] + .7152 * v[1] + .0722 * v[2]


ref["contraste"] = []
for _ in range(40):
    a, b = ([azar.randint(0, 255) for _ in range(3)] for _ in "ab")
    p, q = sorted((lum(a), lum(b)))
    ref["contraste"].append(["#%02x%02x%02x" % tuple(a), "#%02x%02x%02x" % tuple(b), (q + .05) / (p + .05)])
(MEDIA / "referencias.json").write_text(json.dumps(ref, ensure_ascii=False, separators=(",", ":")), "utf-8")
print({k: len(v) for k, v in ref.items()})
