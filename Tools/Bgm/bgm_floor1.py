# bgm_floor1.py - 1층 단계 배경음 (100BPM, A minor 계열, 신스웨이브 루프)
# 필요: python3, numpy, scipy / 출력: out/bgm_floor1.wav (mp3 변환은 ffmpeg 사용)
import os
import numpy as np
from scipy.signal import butter, lfilter
from scipy.io import wavfile

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "out")
os.makedirs(OUT, exist_ok=True)

SR = 44100
BPM = 100
BEAT = 60.0 / BPM
BARS = 16
TOTAL = int(BARS * 4 * BEAT * SR)
rng = np.random.default_rng(7)

def lp(x, fc, order=2):
    b, a = butter(order, fc / (SR / 2), btype="low")
    return lfilter(b, a, x)

def hp(x, fc, order=2):
    b, a = butter(order, fc / (SR / 2), btype="high")
    return lfilter(b, a, x)

def midi(n):
    return 440.0 * 2 ** ((n - 69) / 12)

def saw(f, n, phase=0.0):
    t = (np.arange(n) / SR) * f + phase
    return 2 * (t % 1.0) - 1

def add(buf, start, sig, gain=1.0):
    s = int(start * SR)
    e = min(s + len(sig), len(buf))
    if s < len(buf) and e > s:
        buf[s:e] += sig[: e - s] * gain

def env(n, a, d, s, r):
    e = np.ones(n)
    na, nd, nr = int(a * SR), int(d * SR), int(r * SR)
    na = max(na, 1)
    e[:na] = np.linspace(0, 1, na)
    nd = min(nd, max(n - na - nr, 0))
    if nd > 0:
        e[na:na + nd] = np.linspace(1, s, nd)
    sus_end = max(n - nr, na + nd)
    e[na + nd:sus_end] = s
    if nr > 0 and n - nr >= 0:
        e[sus_end:] = np.linspace(s, 0, n - sus_end)
    return e

prog = [
    ([57, 60, 64], 33),   # Am
    ([53, 57, 60], 29),   # F
    ([48, 52, 55], 36),   # C
    ([55, 59, 62], 31),   # G
]
bar_len = 4 * BEAT

pad = np.zeros(TOTAL)
bass = np.zeros(TOTAL)
arp = np.zeros(TOTAL)
lead = np.zeros(TOTAL)
drums = np.zeros(TOTAL)

for bar in range(BARS):
    chord, root = prog[(bar // 2) % 4]
    t0 = bar * bar_len
    n = int(bar_len * SR)
    p = np.zeros(n)
    for note in chord:
        f = midi(note + 12)
        for det in (-0.12, 0.0, 0.12):
            p += saw(f * (1 + det * 0.01), n, rng.random())
    p = lp(p, 1400) * env(n, 0.6, 0.5, 0.8, 0.8) * 0.05
    add(pad, t0, p)

    for i in range(8):
        bt = t0 + i * BEAT / 2
        nn = int(BEAT / 2 * SR * 0.9)
        f = midi(root)
        b = saw(f, nn) + 0.5 * np.sin(2 * np.pi * f * np.arange(nn) / SR)
        b = lp(b, 420 + 200 * (i % 2)) * env(nn, 0.005, 0.1, 0.6, 0.05) * 0.22
        add(bass, bt, b)

    pattern = [0, 1, 2, 1, 2, 1, 0, 1]
    notes = chord + [chord[0] + 12]
    for i in range(16):
        bt = t0 + i * BEAT / 4
        nn = int(BEAT / 4 * SR * 1.6)
        note = notes[pattern[i % 8] % len(notes)] + 12
        f = midi(note)
        a = saw(f, nn) * 0.6 + np.sign(np.sin(2 * np.pi * f * np.arange(nn) / SR)) * 0.2
        cutoff = 1200 + 2200 * (0.5 + 0.5 * np.sin(2 * np.pi * (bar * 16 + i) / 64))
        a = lp(a, cutoff) * env(nn, 0.002, 0.08, 0.2, 0.08) * 0.07
        add(arp, bt, a)

    for beat in range(4):
        bt = t0 + beat * BEAT
        nk = int(0.25 * SR)
        tk = np.arange(nk) / SR
        fk = 50 + 110 * np.exp(-tk * 28)
        k = np.sin(2 * np.pi * np.cumsum(fk) / SR) * np.exp(-tk * 12) * 0.55
        add(drums, bt, k)
        for sub in (0.5,):
            ht = bt + sub * BEAT
            nh = int(0.05 * SR)
            h = hp(rng.standard_normal(nh), 7000) * np.exp(-np.arange(nh) / SR * 70) * 0.10
            add(drums, ht, h)
        if beat in (1, 3):
            ns = int(0.2 * SR)
            ts = np.arange(ns) / SR
            sn = hp(rng.standard_normal(ns), 1500) * np.exp(-ts * 18) * 0.22
            sn += np.sin(2 * np.pi * 190 * ts) * np.exp(-ts * 22) * 0.12
            add(drums, bt, sn)

melody = {
    4: [(0, 76), (1.5, 74), (2.5, 72), (3, 71)],
    5: [(0, 72), (1.5, 69), (2.5, 72), (3, 74)],
    6: [(0, 76), (1.5, 79), (2.5, 76), (3, 74)],
    7: [(0, 74), (1, 71), (2, 67), (3.5, 71)],
    12: [(0, 81), (1.5, 79), (2.5, 76), (3, 74)],
    13: [(0, 77), (1.5, 76), (2.5, 72), (3, 76)],
    14: [(0, 79), (1.5, 83), (2.5, 81), (3, 79)],
    15: [(0, 76), (1, 74), (2, 71), (3.5, 69)],
}
for bar, notes in melody.items():
    for pos, note in notes:
        bt = bar * bar_len + pos * BEAT
        nn = int(BEAT * 1.4 * SR)
        f = midi(note)
        l = saw(f, nn) * 0.5 + saw(f * 1.005, nn) * 0.5
        l = lp(l, 3200) * env(nn, 0.003, 0.25, 0.15, 0.2) * 0.10
        add(lead, bt, l)

def delay(x, time_s, fb, mix):
    d = int(time_s * SR)
    out = x.copy()
    buf = x.copy()
    for _ in range(5):
        buf = np.roll(buf, d) * fb
        out += buf * mix
    return out

arp_d = delay(arp, BEAT * 0.75, 0.5, 0.6)
lead_d = delay(lead, BEAT * 0.75, 0.55, 0.7)

def reverb(x, secs=1.8, mix=0.25):
    n = int(secs * SR)
    ir = rng.standard_normal(n) * np.exp(-np.arange(n) / SR * 3.2)
    ir = lp(ir, 5000)
    X = np.fft.rfft(x, len(x))
    H = np.fft.rfft(ir, len(x))
    wet = np.fft.irfft(X * H, len(x))
    wet /= np.max(np.abs(wet)) + 1e-9
    wet *= np.max(np.abs(x)) * 0.8
    return x * (1 - mix) + wet * mix

mix_mono = pad + bass + arp_d + lead_d + drums
mix_mono = reverb(mix_mono, 1.8, 0.22)

pump = np.ones(TOTAL)
for bar in range(BARS):
    for beat in range(4):
        s = int((bar * bar_len + beat * BEAT) * SR)
        n = int(0.28 * SR)
        e = min(s + n, TOTAL)
        pump[s:e] = np.minimum(pump[s:e], np.linspace(0.55, 1.0, e - s))
final_mono = mix_mono * (0.6 + 0.4 * pump)

L = final_mono.copy()
R = np.roll(final_mono, int(0.011 * SR))
sl = lp(arp_d, 6000)
L = L + 0.15 * sl
R = R - 0.15 * np.roll(sl, int(0.004 * SR))
stereo = np.stack([L, R], axis=1)

peak = np.max(np.abs(stereo))
stereo = stereo / peak * 0.85
wavfile.write(os.path.join(OUT, "bgm_floor1.wav"), SR, (stereo * 32767).astype(np.int16))
print("bgm_floor1", TOTAL / SR, "sec")
