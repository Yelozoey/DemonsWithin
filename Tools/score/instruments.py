"""Offline instruments for the Blood Moon stage. All source waves start here.

Requires Python 3.11+, numpy and scipy. No sample files or online services.
"""
from math import pi

import numpy as np
from scipy import signal

RATE = 48000
TAU = 2 * pi
rng = np.random.default_rng(1216)


def reset(seed):
    rng.bit_generator.state = np.random.PCG64(seed).state


def line(seconds):
    return np.arange(round(seconds * RATE), dtype=np.float64) / RATE


def db(val):
    return 20 * np.log10(np.maximum(1e-9, val))


def rms(x):
    return np.sqrt((x*x).mean())


def note(key):
    return 440 * 2 ** ((key - 69) / 12)


def env(t, seconds, attack=.0015, release=.015):
    return np.sin(1.5707963 * np.clip(t / attack, 0, 1))**2 * np.clip((seconds - t) / release, 0, 1)


def filter_band(x, low, high, order=2):
    if not low:
        mode, cutoff = 'low', high
    elif not high:
        mode, cutoff = 'high', low
    else:
        mode, cutoff = 'band', [low, high]
    sos = signal.butter(order, cutoff, mode, fs=RATE, output='sos')
    return signal.sosfilt(sos, x, axis=0)


def noise(t, low, high):
    z = filter_band(rng.standard_normal(len(t)), low, high)
    return z / max(1e-8, rms(z))


def irregular(t, smooth):
    return np.interp(t, np.arange(0, t[-1]+smooth*2, smooth),
                     rng.normal(size=len(np.arange(0, t[-1]+smooth*2, smooth))))


def resonance(x, frequency, quality):
    b, a = signal.iirpeak(frequency, quality, fs=RATE)
    return signal.lfilter(b, a, x)


def fall(t, base, extra, speed):
    return TAU * (base*t + extra/speed * (1 - np.exp(-speed*t)))


def drum(seconds, pitch, sharp=1.0):
    """Falling membrane with rim modes, stick click and the wood under the skin."""
    t = line(seconds)
    body = np.zeros_like(t)
    for multiple, gain, decay in [(1, .92, 5), (1.576, .43, 8), (2.14, .245, 13),
                                  (2.35, .163, 14), (3.62, .17, 21), (5.34, .11, 30)]:
        phase = fall(t, multiple*pitch, pitch*(.43*multiple+.48), 39)
        body += gain * np.sin(phase + rng.uniform(-.5,.5)) * np.exp(-t*decay*(pitch/58)**.48)
    stick = noise(t, 540, 2850) * .37*np.exp(-t*86) + noise(t, 138, 370) * .28*np.exp(-t*27)
    stick += noise(t, 3000, 9000) * .14 * np.exp(-t*165)
    return np.tanh(body*1.16+sharp*stick) * env(t, seconds, .0007, .09)


def bowl(key, seconds=4, glass=.45):
    """Struck inharmonic metal, with slowly beating partials."""
    t = line(seconds)
    f = note(key)
    y = np.zeros_like(t)
    for multiple, amp in [(1,1), (2.012, .39), (2.697, .32), (4.051,.21),
                          (5.19,.105), (6.87,.15), (9.72,.09), (12.03,.06)]:
        if multiple * f > 17500:
            break
        phase = TAU*multiple*f*t
        y += amp * np.exp(-t*(.98+multiple*.58/seconds)) * (
            np.sin(phase) + .41*np.sin(phase + TAU*rng.uniform(.5,2.75)*t))
    click = noise(t, 1800, 7100)*.23*np.exp(-t*123)
    return env(t, seconds, .00085, .22) * (.6*y + glass*click)


def silk(key, seconds=2.8, bend=0, hardness=.7):
    """Plucked silk string. Pick position, stretch, sound box and finger pressure."""
    t = line(seconds)
    f = note(key)
    bend_time = .19 + rng.uniform(-.032,.032)
    slide = bend*np.clip((t - bend_time)/.135, 0, 1)
    slide += .15*np.exp(-40*t)+.033*np.sin(31*t)*np.clip(t/.2,0,1)
    phase = (TAU*f/RATE)*np.cumsum(np.exp2(slide/12))
    pick = rng.uniform(.115, .186)
    string = np.zeros_like(t)
    for n in range(1, min(24, int(16000 / f))):
        stiffness = 1 + n*n*.000049
        gain = np.sin(pick*pi*n) / n**(1.51-.36*hardness)
        damping = 1.67 + n**1.39*.344*(1.18-.48*hardness)
        string += gain * np.sin(n * stiffness * phase) * np.exp(-t*damping)
    tick = noise(t, 2700, 7700)*.065*np.exp(-t*84)
    tick += noise(t, 530, 1420)*.22*np.exp(-t*34)
    sound = string + tick
    for centre, gain in [(221,.48),(417,.36),(890,.51),(1470,.29)]:
        sound += gain * resonance(string+tick, centre, 7)
    return env(t, seconds, .0009, min(.19, seconds*.22))*sound


def reed(key, seconds, bend=.0):
    """Breath, attack scoop, pitch vibrato, reed edge and open tube."""
    t = line(seconds)
    f = note(key)
    p = (1-.042*np.exp(-t*25)) * (1 + .0041*np.sin(TAU*5.04*t)*np.clip((t-.1)*4,0,1))
    p += .0007*irregular(t,.045) + .0008*noise(t,50,180)
    p += bend*np.clip((t/seconds-.68)*6,0,1)
    phi = np.cumsum(p)*(f*TAU/RATE)
    y = np.sin(phi) + .238*np.sin(phi*2+.54) + .178*np.sin(phi*3+.6) + .047*np.sin(phi*5)
    breath = noise(t, 390, 4400) * (.084+.18*np.exp(-t*18))
    breath += .043 * noise(t, 3700, 9600)
    amp = env(t,seconds,.091,.2) * (.85+.059*irregular(t,.08)+.04*np.sin(TAU*5.5*t))
    return amp * (y+breath)


def bow(key, seconds, intensity=.42, size=3, attack=.19):
    """Small bowed section with separate drift, bridge and hair noise for each player."""
    t = line(seconds)
    y = np.zeros_like(t)
    f = note(key)
    for _ in range(size):
        freq = f * rng.uniform(.9958, 1.0042)
        v = np.sin(TAU*t*rng.uniform(4.11, 5.68)+rng.uniform(-pi,pi))
        freq = freq * (1 + v*.004 + irregular(t,.17)*.0012 + noise(t,30,280)*.0007)
        phase = np.cumsum(freq)*TAU/RATE + rng.uniform(0,TAU)
        saw = np.zeros_like(t)
        for n in range(1, min(16, int(11200/f))):
            saw += (np.cos(phase*n+.13*np.sin(n)) / n**(1.52-.41*intensity))
        y += saw * (1 + .09*irregular(t,.095)) / np.sqrt(size)
    y += (noise(t, 1300, 4900)*.021+noise(t,90,180)*.05)*intensity
    resonant = (resonance(y,283,3) + resonance(y,598,4)*.47 +
                resonance(y,1090,3)*.52 + resonance(y,2400,2)*.38)
    y = filter_band(y + resonant*.34,48,1800+intensity*4050)
    return env(t, seconds, attack, min(.33,seconds*.52))*y


def hall(falloff=2.15):
    """Decorrelated stereo impulse for stone galleries around the arena."""
    t = line(falloff*1.16)
    stereo = []
    for side in range(2):
        ir = np.zeros_like(t)
        for low, high, amp, ratio in [(80,430,.91,1.14),(430,2350,.83,.82),(2350,7650,.48,.54)]:
            q = noise(t,low,high) * np.exp(-6.91*t/(falloff*ratio))
            ir += q * amp
        ir *= np.clip((t-.031)/.062,0,1)
        ir /= np.linalg.norm(ir)
        for dt, g in [(.021+.012*(1-side),.32),(.051+.007*side,-.26),(.076+.028*side,.185),(.145,.101)]:
            ir[int(dt*RATE)] += g
        stereo.append(ir)
    return np.column_stack(stereo)


def space(x, ir, send, loop=False):
    stereo = x.ndim > 1
    dry = x if stereo else np.column_stack((x,x))
    mono = np.mean(x,axis=1) if stereo else x
    z = signal.oaconvolve(mono[:,None], ir, mode='full', axes=0) * send
    end = len(mono)
    z[:end] += dry
    if loop:
        z[:len(z)-end] += z[end:]
        z = z[:end]
    return z


def master(x, aim=-20, ceiling=.86):
    y = x * 10**(aim/20) / max(1e-6,rms(x))
    return np.tanh(y/ceiling)*ceiling


def pcm(x):
    return np.rint(np.clip(x,-1,1)*32765).astype('<i2')

