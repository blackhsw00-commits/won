# bgm_boss.py - 보스 스테이지(11/18/25번) 배경음 (140BPM, C minor, 공격적)
# 필요: python3, numpy, scipy / 출력: out/bgm_boss.wav (mp3 변환은 ffmpeg 사용)
import os
import numpy as np
from scipy.signal import butter, lfilter
from scipy.io import wavfile

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "out")
os.makedirs(OUT, exist_ok=True)

SR = 44100

def lp(x, fc, order=2):
    b, a = butter(order, min(fc, SR * 0.45) / (SR / 2), btype="low")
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
    na = max(int(a * SR), 1)
    nr = int(r * SR)
    nd = int(d * SR)
    e[:na] = np.linspace(0, 1, na)
    nd = min(nd, max(n - na - nr, 0))
    if nd > 0:
        e[na:na + nd] = np.linspace(1, s, nd)
    sus_end = max(n - nr, na + nd)
    e[na + nd:sus_end] = s
    if nr > 0 and n - nr >= 0:
        e[sus_end:] = np.linspace(s, 0, n - sus_end)
    return e

def delay(x, time_s, fb, mix):
    d = int(time_s * SR)
    out = x.copy()
    buf = x.copy()
    for _ in range(5):
        buf = np.roll(buf, d) * fb
        out += buf * mix
    return out

def reverb(x, rng, secs=1.8, mix=0.22):
    n = int(secs * SR)
    ir = rng.standard_normal(n) * np.exp(-np.arange(n) / SR * 3.2)
    ir = lp(ir, 5000)
    X = np.fft.rfft(x, len(x))
    H = np.fft.rfft(ir, len(x))
    wet = np.fft.irfft(X * H, len(x))
    wet /= np.max(np.abs(wet)) + 1e-9
    wet *= np.max(np.abs(x)) * 0.8
    return x * (1 - mix) + wet * mix

def render(name, bpm, bars, prog, seed, hat16=False, bass16=False, boss=False,
           arp_gain=0.07, lead_oct=0, four_floor=True, pad_cut=1400):
    rng = np.random.default_rng(seed)
    beat = 60.0 / bpm
    bar_len = 4 * beat
    total = int(bars * bar_len * SR)
    pad = np.zeros(total); bass = np.zeros(total); arp = np.zeros(total)
    lead = np.zeros(total); drums = np.zeros(total)

    for bar in range(bars):
        chord, root = prog[(bar // 2) % len(prog)]
        t0 = bar * bar_len
        n = int(bar_len * SR)
        p = np.zeros(n)
        for note in chord:
            f = midi(note + 12)
            for det in (-0.12, 0.0, 0.12):
                p += saw(f * (1 + det * 0.01), n, rng.random())
        p = lp(p, pad_cut) * env(n, 0.5, 0.5, 0.8, 0.6) * (0.06 if boss else 0.05)
        add(pad, t0, p)

        steps = 16 if bass16 else 8
        for i in range(steps):
            bt = t0 + i * bar_len / steps
            nn = int(bar_len / steps * SR * 0.9)
            f = midi(root)
            b = saw(f, nn) + 0.5 * np.sin(2 * np.pi * f * np.arange(nn) / SR)
            if boss:
                b = np.tanh(b * 3.0)
            b = lp(b, 380 + 260 * (i % 2) + (300 if boss else 0)) * env(nn, 0.004, 0.09, 0.6, 0.04)
            add(bass, bt, b, 0.20 if not boss else 0.22)

        pattern = [0, 1, 2, 1, 2, 1, 0, 1] if not boss else [0, 2, 1, 2, 3, 2, 1, 2]
        notes = chord + [chord[0] + 12]
        for i in range(16):
            bt = t0 + i * beat / 4
            nn = int(beat / 4 * SR * 1.6)
            note = notes[pattern[i % 8] % len(notes)] + 12
            f = midi(note)
            a = saw(f, nn) * 0.6 + np.sign(np.sin(2 * np.pi * f * np.arange(nn) / SR)) * 0.2
            cutoff = 1200 + 2400 * (0.5 + 0.5 * np.sin(2 * np.pi * (bar * 16 + i) / 64))
            a = lp(a, cutoff) * env(nn, 0.002, 0.07, 0.2, 0.07)
            add(arp, bt, a, arp_gain)

        for b_i in range(4):
            bt = t0 + b_i * beat
            if four_floor or b_i % 2 == 0:
                nk = int(0.25 * SR)
                tk = np.arange(nk) / SR
                fk = 48 + 120 * np.exp(-tk * 30)
                k = np.sin(2 * np.pi * np.cumsum(fk) / SR) * np.exp(-tk * 11) * (0.62 if boss else 0.55)
                add(drums, bt, k)
            hat_pos = (0.25, 0.5, 0.75) if hat16 else (0.5,)
            for sub in hat_pos:
                ht = bt + sub * beat
                nh = int(0.045 * SR)
                h = hp(rng.standard_normal(nh), 7500) * np.exp(-np.arange(nh) / SR * 75) * (0.07 if sub != 0.5 else 0.11)
                add(drums, ht, h)
            if b_i in (1, 3):
                ns = int(0.2 * SR)
                ts = np.arange(ns) / SR
                sn = hp(rng.standard_normal(ns), 1500) * np.exp(-ts * 18) * (0.26 if boss else 0.22)
                sn += np.sin(2 * np.pi * 190 * ts) * np.exp(-ts * 22) * 0.12
                add(drums, bt, sn)
        if boss and bar % 8 == 7:
            for j in range(8):
                bt = t0 + (2 + j * 0.25) * beat
                ns = int(0.1 * SR)
                ts = np.arange(ns) / SR
                sn = hp(rng.standard_normal(ns), 1500) * np.exp(-ts * 25) * 0.18
                add(drums, bt, sn)

    pos_choices = [0, 1.5, 2.5, 3] if not boss else [0, 0.75, 1.5, 2.25, 3]
    prev = None
    for bar in range(bars):
        if (bar % 8) < 4:
            continue
        chord, _ = prog[(bar // 2) % len(prog)]
        pool = [c + 12 * k for c in chord for k in (1, 2)]
        pool += [chord[0] + 14 + 12]
        pool = sorted(set(pool))
        for pos in pos_choices:
            if prev is None:
                note = pool[len(pool) // 2]
            else:
                idx = min(range(len(pool)), key=lambda i: abs(pool[i] - prev))
                idx = int(np.clip(idx + rng.integers(-2, 3), 0, len(pool) - 1))
                note = pool[idx]
            prev = note
            bt = bar * bar_len + pos * beat
            nn = int(beat * 1.4 * SR)
            f = midi(note + lead_oct)
            l = saw(f, nn) * 0.5 + saw(f * 1.005, nn) * 0.5
            if boss:
                l = np.tanh(l * 2.2)
            l = lp(l, 3400) * env(nn, 0.003, 0.25, 0.15, 0.2)
            add(lead, bt, l, 0.10 if not boss else 0.11)

    arp_d = delay(arp, beat * 0.75, 0.5, 0.6)
    lead_d = delay(lead, beat * 0.75, 0.55, 0.7)
    mono = pad + bass + arp_d + lead_d + drums
    mono = reverb(mono, rng, 1.8, 0.2)

    pump = np.ones(total)
    for bar in range(bars):
        for b_i in range(4):
            s = int((bar * bar_len + b_i * beat) * SR)
            n = int(0.28 * SR)
            e = min(s + n, total)
            pump[s:e] = np.minimum(pump[s:e], np.linspace(0.5 if boss else 0.55, 1.0, e - s))
    mono = mono * (0.6 + 0.4 * pump)

    L = mono.copy()
    R = np.roll(mono, int(0.011 * SR))
    sl = lp(arp_d, 6000)
    L = L + 0.15 * sl
    R = R - 0.15 * np.roll(sl, int(0.004 * SR))
    st = np.stack([L, R], axis=1)
    st = st / np.max(np.abs(st)) * 0.85
    wavfile.write(os.path.join(OUT, name + ".wav"), SR, (st * 32767).astype(np.int16))
    print(name, round(total / SR, 1), "sec")

# Boss: C minor, aggressive
render("bgm_boss", 140, 24,
       [([60, 63, 67], 36), ([56, 60, 63], 32), ([58, 62, 65], 34), ([55, 59, 62], 31)],
       seed=77, hat16=True, bass16=True, boss=True, arp_gain=0.085, pad_cut=2200)
