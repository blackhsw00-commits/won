# bgm_tracks.py - 층 단계 2~4, 튜토리얼 4곡, 시작 화면, 스테이지 선택, 100번 최종 보스 배경음
# 필요: python3, numpy, scipy / 출력: out/*.wav (mp3 변환은 ffmpeg 사용)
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
    na = min(max(int(a * SR), 1), n)
    nr = int(r * SR)
    nd = int(d * SR)
    e[:na] = np.linspace(0, 1, na)
    nd = min(nd, max(n - na - nr, 0))
    if nd > 0:
        e[na:na + nd] = np.linspace(1, s, nd)
    sus_end = max(n - nr, na + nd)
    e[na + nd:sus_end] = s
    if sus_end < n:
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

def reverb(x, rng, secs, mix):
    n = int(secs * SR)
    ir = rng.standard_normal(n) * np.exp(-np.arange(n) / SR * (3.2 * 1.8 / secs))
    ir = lp(ir, 5000)
    X = np.fft.rfft(x, len(x))
    H = np.fft.rfft(ir, len(x))
    wet = np.fft.irfft(X * H, len(x))
    wet /= np.max(np.abs(wet)) + 1e-9
    wet *= np.max(np.abs(x)) * 0.8
    return x * (1 - mix) + wet * mix

ENV = {'saw': (0.002, 0.07, 0.2, 0.07), 'bell': (0.001, 0.5, 0.05, 0.25),
       'square': (0.002, 0.05, 0.35, 0.04), 'super': (0.004, 0.1, 0.3, 0.1),
       'sine': (0.03, 0.3, 0.7, 0.3), 'epiano': (0.002, 0.4, 0.15, 0.2)}
LENM = {'saw': 1.6, 'bell': 4.0, 'square': 1.2, 'super': 1.8, 'sine': 2.0, 'epiano': 3.0}
FILT = ('saw', 'square', 'super')

def tone(kind, f, n, rng):
    t = np.arange(n) / SR
    if kind == 'saw':
        x = saw(f, n) * 0.6 + np.sign(np.sin(2 * np.pi * f * t)) * 0.2
    elif kind == 'bell':
        x = np.sin(2 * np.pi * f * t + 2.2 * np.exp(-t * 6) * np.sin(2 * np.pi * f * 2 * t))
    elif kind == 'square':
        x = np.where((t * f) % 1 < 0.35, 1.0, -1.0)
    elif kind == 'super':
        x = sum(saw(f * (1 + d * 0.01), n, rng.random()) for d in (-0.25, -0.12, 0, 0.12, 0.25)) / 5
    elif kind == 'sine':
        x = np.sin(2 * np.pi * f * t + 0.12 * np.sin(2 * np.pi * 5.5 * t))
    else:  # epiano
        x = np.sin(2 * np.pi * f * t + 1.5 * np.exp(-t * 5) * np.sin(2 * np.pi * f * t)) \
            + 0.3 * np.sin(4 * np.pi * f * t) * np.exp(-t * 3)
    return x / (np.max(np.abs(x)) + 1e-9)

def snare(rng, gain):
    ns = int(0.2 * SR)
    ts = np.arange(ns) / SR
    sn = hp(rng.standard_normal(ns), 1500) * np.exp(-ts * 18) * gain
    sn += np.sin(2 * np.pi * 190 * ts) * np.exp(-ts * 22) * 0.12
    return sn

def kick(gain, decay=11):
    nk = int(0.25 * SR)
    tk = np.arange(nk) / SR
    fk = 48 + 120 * np.exp(-tk * 30)
    return np.sin(2 * np.pi * np.cumsum(fk) / SR) * np.exp(-tk * decay) * gain

def render(name, bpm, bars, prog, seed, arp='saw', arp_div=16, arp_gain=0.07,
           lead='saw', lead_gain=0.10, lead_mode='second_half', lead_pos=(0, 1.5, 2.5, 3),
           lead_len=1.4, lead_env=None, bass='saw', bass_div=8, bass_gain=0.2, bass_len=0.9,
           drums='full', hat16=False, pad_shift=12, pad_gain=0.05, pad_cut=1400,
           pad_att=0.6, pad_rel=0.8, pad_det=(-0.12, 0.0, 0.12), pad_sub=False,
           rv_secs=1.8, rv_mix=0.22, build=False):
    rng = np.random.default_rng(seed)
    beat = 60.0 / bpm
    bar_len = 4 * beat
    total = int(bars * bar_len * SR)
    pad = np.zeros(total); bassb = np.zeros(total); arpb = np.zeros(total)
    leadb = np.zeros(total); dr = np.zeros(total)

    for bar in range(bars):
        chord, root = prog[(bar // 2) % len(prog)]
        t0 = bar * bar_len

        if bar % 2 == 0:
            n = int(2 * bar_len * SR)
            p = np.zeros(n)
            notes_p = list(chord) + ([chord[0] - 12] if pad_sub else [])
            for note in notes_p:
                f = midi(note + pad_shift)
                for det in pad_det:
                    p += saw(f * (1 + det * 0.01), n, rng.random())
            p = lp(p, pad_cut) * env(n, pad_att, 0.5, 0.8, pad_rel) * pad_gain
            add(pad, t0, p)

        if bass != 'none':
            for i in range(bass_div):
                bt = t0 + i * bar_len / bass_div
                nn = int(bar_len / bass_div * SR * bass_len)
                f = midi(root)
                tt = np.arange(nn) / SR
                if bass == 'saw':
                    b = lp(saw(f, nn) + 0.5 * np.sin(2 * np.pi * f * tt), 420 + 200 * (i % 2))
                    b = b * env(nn, 0.004, 0.09, 0.6, 0.04)
                elif bass == 'square':
                    b = lp(tone('square', f, nn, rng), 520 + 150 * (i % 2)) * env(nn, 0.004, 0.08, 0.6, 0.04)
                else:
                    b = (np.sin(2 * np.pi * f * tt) + 0.2 * np.sin(4 * np.pi * f * tt)) * env(nn, 0.02, 0.1, 0.8, 0.1)
                add(bassb, bt, b, bass_gain)

        if arp != 'none':
            pattern = [0, 1, 2, 1, 2, 1, 0, 1]
            notes = list(chord) + [chord[0] + 12]
            for i in range(arp_div):
                bt = t0 + i * bar_len / arp_div
                nn = int(bar_len / arp_div * SR * LENM[arp])
                f = midi(notes[pattern[i % 8] % len(notes)] + 12)
                a = tone(arp, f, nn, rng)
                if arp in FILT:
                    cutoff = 1200 + 2400 * (0.5 + 0.5 * np.sin(2 * np.pi * (bar * arp_div + i) / (arp_div * 4)))
                    a = lp(a, cutoff)
                ea = ENV[arp]
                a = a * env(nn, *ea)
                add(arpb, bt, a, arp_gain)

        for b_i in range(4):
            bt = t0 + b_i * beat
            if drums in ('full', 'clap'):
                add(dr, bt, kick(0.55))
            elif drums == 'rim':
                add(dr, bt, kick(0.42, 13))
            elif drums == 'soft':
                add(dr, bt, kick(0.30, 14))
            if drums in ('full', 'clap', 'rim', 'soft'):
                hat_pos = (0.25, 0.5, 0.75) if hat16 else (0.5,)
                for sub in hat_pos:
                    nh = int(0.045 * SR)
                    lvl = (0.11 if sub == 0.5 else 0.07) * (0.5 if drums in ('soft', 'rim') else 1.0)
                    h = hp(rng.standard_normal(nh), 7500) * np.exp(-np.arange(nh) / SR * 75) * lvl
                    add(dr, bt + sub * beat, h)
            if b_i in (1, 3):
                if drums == 'full':
                    add(dr, bt, snare(rng, 0.22))
                elif drums == 'clap':
                    for off in (0, 0.011, 0.022):
                        nc = int(0.18 * SR)
                        tc = np.arange(nc) / SR
                        c = hp(rng.standard_normal(nc), 1100) * np.exp(-tc * (45 if off < 0.022 else 16)) * 0.16
                        add(dr, bt + off, c)
                elif drums == 'rim':
                    nr_ = int(0.05 * SR)
                    tr = np.arange(nr_) / SR
                    r = (np.sin(2 * np.pi * 880 * tr) * 0.5 + hp(rng.standard_normal(nr_), 3000) * 0.5) * np.exp(-tr * 60) * 0.20
                    add(dr, bt, r)

        if drums == 'epic':
            def hit(gain, dec):
                nk = int(1.2 * SR)
                tk = np.arange(nk) / SR
                fk = 45 + 90 * np.exp(-tk * 18)
                x = np.sin(2 * np.pi * np.cumsum(fk) / SR) * np.exp(-tk * dec) * gain
                x += lp(rng.standard_normal(nk), 400) * np.exp(-tk * 8) * gain * 0.4
                return x
            add(dr, t0, hit(0.6, 3.5))
            add(dr, t0 + 2 * beat, hit(0.35, 6))
            if bar % 8 == 0 and bar > 0:
                nc = int(1.8 * SR)
                tc = np.arange(nc) / SR
                add(dr, t0, hp(rng.standard_normal(nc), 3500) * np.exp(-tc * 2.2) * 0.14)
            if bar % 8 == 7:
                nsw = int(bar_len * SR)
                add(dr, t0, hp(rng.standard_normal(nsw), 4000) * (np.linspace(0, 1, nsw) ** 2) * 0.14)
                for j in range(8):
                    add(dr, t0 + (3 + j * 0.125) * beat, snare(rng, 0.08 + 0.02 * j))

    if lead != 'none':
        prev = None
        for bar in range(bars):
            if lead_mode == 'second_half' and (bar % 8) < 4:
                continue
            if lead_mode == 'late16' and (bar % 16) < 8:
                continue
            chord, _ = prog[(bar // 2) % len(prog)]
            pool = sorted(set([c + 12 * k for c in chord for k in (1, 2)] + [chord[0] + 26]))
            for pos in lead_pos:
                if prev is None:
                    note = pool[len(pool) // 2]
                else:
                    idx = min(range(len(pool)), key=lambda i: abs(pool[i] - prev))
                    idx = int(np.clip(idx + rng.integers(-2, 3), 0, len(pool) - 1))
                    note = pool[idx]
                prev = note
                bt = bar * bar_len + pos * beat
                nn = int(beat * lead_len * SR)
                l = tone(lead, midi(note), nn, rng)
                if lead in FILT:
                    l = lp(l, 3400)
                l = l * env(nn, *(lead_env or ENV[lead]))
                add(leadb, bt, l, lead_gain)

    arp_d = delay(arpb, beat * 0.75, 0.5, 0.6)
    lead_d = delay(leadb, beat * 0.75, 0.55, 0.7)
    mono = pad + bassb + arp_d + lead_d + dr
    mono = reverb(mono, rng, rv_secs, rv_mix)

    if drums in ('full', 'clap'):
        pump = np.ones(total)
        for bar in range(bars):
            for b_i in range(4):
                s = int((bar * bar_len + b_i * beat) * SR)
                e = min(s + int(0.28 * SR), total)
                pump[s:e] = np.minimum(pump[s:e], np.linspace(0.55, 1.0, e - s))
        mono = mono * (0.6 + 0.4 * pump)

    if build:
        xs = np.arange(bars) * bar_len
        vals = 0.72 + 0.28 * ((np.arange(bars) % 16) / 15.0)
        curve = np.interp(np.arange(total) / SR, xs, vals)
        mono = mono * curve

    L = mono.copy()
    R = np.roll(mono, int(0.011 * SR))
    sl = lp(arp_d, 6000)
    L = L + 0.15 * sl
    R = R - 0.15 * np.roll(sl, int(0.004 * SR))
    st = np.stack([L, R], axis=1)
    st = st / np.max(np.abs(st)) * 0.85
    wavfile.write(os.path.join(OUT, name + ".wav"), SR, (st * 32767).astype(np.int16))
    print(name, round(total / SR, 1), "sec")

# ---------- 층 단계 2~4 ----------
render("bgm_floor2", 108, 16,
       [([62, 65, 69], 38), ([58, 62, 65], 34), ([65, 69, 72], 41), ([60, 64, 67], 36)],
       seed=21, arp='bell', arp_gain=0.09, lead='epiano', lead_gain=0.12,
       bass='saw', drums='rim', pad_cut=1600)
render("bgm_floor3", 116, 16,
       [([64, 67, 71], 40), ([60, 64, 67], 36), ([55, 59, 62], 31), ([62, 66, 69], 38)],
       seed=33, arp='square', arp_gain=0.05, lead='square', lead_gain=0.07,
       bass='square', bass_div=16, bass_gain=0.2, drums='clap', hat16=True, pad_cut=1800)
render("bgm_floor4", 124, 16,
       [([66, 69, 73], 42), ([62, 66, 69], 38), ([57, 61, 64], 33), ([64, 68, 71], 40)],
       seed=44, arp='super', arp_gain=0.06, lead='super', lead_gain=0.09,
       bass='saw', bass_div=16, drums='full', hat16=True, pad_cut=2000)

# ---------- 튜토리얼 (잔잔함, 드럼 없음) ----------
tut = dict(arp='bell', arp_div=8, arp_gain=0.07, lead='sine', lead_gain=0.10,
           lead_pos=(0, 2), lead_len=3.0, bass='sine', bass_div=4, bass_gain=0.30, bass_len=0.98,
           drums='none', pad_shift=0, pad_gain=0.06, pad_cut=1200, pad_att=1.0, pad_rel=1.0,
           rv_secs=2.5, rv_mix=0.30)
render("bgm_tutorial_f1", 80, 16,
       [([60, 64, 67], 36), ([57, 60, 64], 33), ([53, 57, 60], 29), ([55, 59, 62], 31)], seed=101, **tut)
render("bgm_tutorial_f2", 82, 16,
       [([62, 66, 69], 38), ([59, 62, 66], 35), ([55, 59, 62], 31), ([57, 61, 64], 33)], seed=102, **tut)
render("bgm_tutorial_f3", 84, 16,
       [([55, 59, 62], 31), ([52, 55, 59], 28), ([60, 64, 67], 36), ([62, 66, 69], 38)], seed=103, **tut)
render("bgm_tutorial_f4", 86, 16,
       [([57, 61, 64], 33), ([54, 57, 61], 30), ([62, 66, 69], 38), ([56, 59, 64], 28)], seed=104, **tut)

# ---------- 시작 화면 ----------
render("bgm_title", 96, 16,
       [([53, 56, 60], 29), ([49, 53, 56], 37), ([56, 60, 63], 32), ([51, 55, 58], 39)],
       seed=201, arp='bell', arp_gain=0.06, lead='epiano', lead_gain=0.11,
       lead_pos=(0, 1.5, 2.5), lead_len=1.8, bass='saw', bass_div=8, bass_gain=0.16,
       drums='soft', pad_cut=1500, pad_att=1.0, pad_rel=1.0, rv_secs=2.5, rv_mix=0.28)

# ---------- 스테이지 선택 ----------
render("bgm_stage_select", 88, 16,
       [([55, 58, 62], 31), ([51, 55, 58], 39), ([58, 62, 65], 34), ([53, 57, 60], 29)],
       seed=301, arp='epiano', arp_div=8, arp_gain=0.07, lead='sine', lead_gain=0.09,
       lead_pos=(0, 2), lead_len=2.5, bass='sine', bass_div=4, bass_gain=0.30, bass_len=0.98,
       drums='rim', pad_shift=0, pad_gain=0.06, pad_cut=1300, pad_att=1.0, pad_rel=1.0,
       rv_secs=2.2, rv_mix=0.25)

# ---------- 100번 최종 보스 (장엄) ----------
render("bgm_final100", 90, 32,
       [([50, 53, 57], 38), ([46, 50, 53], 34), ([55, 58, 62], 31), ([57, 61, 64], 33)],
       seed=999, arp='bell', arp_div=8, arp_gain=0.06, lead='super', lead_gain=0.10,
       lead_mode='late16', lead_pos=(0, 2), lead_len=3.5, lead_env=(0.08, 0.3, 0.7, 0.6),
       bass='saw', bass_div=4, bass_gain=0.25, bass_len=0.98, drums='epic',
       pad_shift=0, pad_gain=0.04, pad_cut=2200, pad_att=1.5, pad_rel=1.5,
       pad_det=(-0.2, -0.1, 0.0, 0.1, 0.2), pad_sub=True, rv_secs=3.5, rv_mix=0.30, build=True)
