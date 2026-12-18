"""Build short, mono combat cues with a close transient and a distant return."""
import argparse
from pathlib import Path
import numpy as np
from scipy.io import wavfile

from instruments import (RATE, TAU, bowl, db, drum, env, fall, filter_band, hall, line, noise,
                         note, pcm, reset, resonance, rms, rng, silk, space)


def add(dst, t, src, amount=1):
    start = round(t*RATE)
    count = min(len(dst)-start,len(src))
    dst[start:start+count] += amount * src[:count]


def crack(t, weight=1, snap=1):
    """Front strike, short wood modes, slap, cloth and two displaced micro-transients."""
    pick = (noise(t,1320,5760)*.55 + noise(t,4100,11300)*.38) * np.exp(-t*119)*snap
    impact = (.68*noise(t,218,750) + .23*noise(t,790,1680)) * np.exp(-t*48)*weight
    for hz in [392,718,1468]:
        pick += .32 * np.sin(TAU*hz*t)*np.exp(-t*69)
    y = (pick+impact)*env(t,t[-1],.00038,.018)
    for time, level in [(.004,.56),(.013,.32),(.024,.16)]:
        add(y, time*rng.uniform(.82,1.18), y*.5, level)
    return np.tanh(y)


def air(length, f1, f2, centre=.48, grain=.38):
    """A sweep made with overlapping banks of bandpass noise and cloth."""
    t = line(length)
    p = t/length
    r = np.zeros_like(t)
    for frac in np.linspace(0,1,7):
        cutoff = f1*(f2/f1)**frac
        band = noise(t, max(48,cutoff*.6), cutoff*1.65)
        r += np.exp(-((p-frac)*6.4)**2)*band
    r *= .34
    r += grain*(noise(t, 1500, 5800)*.29 + noise(t,750,1000)*.17)
    r *= np.exp(-((p-centre)/.24)**2)
    return r*env(t,length,length*.17,length*.26)


def fist(kind):
    length, pitch, body, snap, gritty = {
        'tap': (.47,104,.63,1.14,.15), 'heavy': (.72,63,.88,.95,.21),
        'rise': (.87,76,.85,1.09,.15), 'dive': (1.1,52,.98,1.08,.36),
        'heel': (.59,82,.78,1.18,.18), 'finish': (1.61,50,.98,1.05,.28)
    }[kind]
    t = line(length)
    wave = np.zeros_like(t)
    add(wave, .001, crack(t,1,snap),1.11)
    add(wave, .003, drum(length,pitch,1.18)*np.exp(-t*15),body*.69)
    add(wave, .019, crack(t*.85), .525)
    add(wave,.022, noise(t,574,6170)*np.exp(-t*27)*env(t,length,.009),gritty+.13)
    add(wave,.015, noise(t,58,182)*np.exp(-t*17)*env(t,length,.012),body*.67)
    wave += .78*np.sin(fall(t,pitch*.8,314,70))*np.exp(-t*22)
    wave += .23*noise(t,280,1200)*np.exp(-t*26)
    if kind == 'rise':
        add(wave,.012,air(.46,150,3180,.34,.79),.53)
        wave += .13*np.sin(TAU*(168*t+371*t*t))*np.exp(-t*10)
        add(wave,.024,bowl(78,.74),.064)
    if kind == 'heel':
        add(wave,.005,air(.21,520,142,.33),.74)
        add(wave,.016,crack(t,.85,1.13),.41)
    if kind in ('finish','dive'):
        wave += .87*np.sin(fall(t,41,78,27))*np.exp(-t*6.51)
        add(wave,.031,noise(t,55,202)*np.exp(-t*8.1)*env(t,length,.036),.46)
        add(wave,.068,drum(.82,84,.57),.325)
        for i in range(21):
            freq = rng.uniform(590,4450)
            chips = .28*np.sin(TAU*t*freq)*np.exp(-t*58) + .91*noise(t,1550,7410)*np.exp(-t*130)
            add(wave,.018 + (.72 if kind=='finish' else .39)*rng.random()**2,
                chips*env(t,length,.00045),rng.uniform(.017,.136))
        if kind=='finish':
            add(wave,.065,bowl(38,1.58),.33)
            add(wave,.152,bowl(69,1.35),.11)
            add(wave,.275,air(1.24,185,460,.28),.285)
    return np.tanh(wave*.93)*env(t,length,.0005,.16)


def metal(kind):
    duration, key, base, level = {
        'check':(.47,77,194,.36), 'parry':(1.12,81,128,.73),
        'step':(.88,71,104,.50), 'shatter':(1.33,57,72,.46)
    }[kind]
    t = line(duration)
    z = np.zeros_like(t)
    add(z,0,crack(t,1.1,.85),.76)
    add(z,.004,drum(duration,base)*np.exp(-t*22),.61)
    add(z,.006,bowl(key,duration+.08)[:len(t)]*np.exp(-t*12),level*.62)
    for n,freq in enumerate((712,1521,2234,2856,3066,3591,4453,6896)):
        for _ in range(3):
            mode = np.sin(fall(t,freq*rng.uniform(.92,1.08),freq*.021,56))
            z += .172*mode*np.exp(-t*(rng.uniform(15,42)+n*6))
    z += noise(t,2000,8900)*.42*np.exp(-t*49)
    add(z,.012,crack(t,1.02,1.25),.53)
    if kind=='parry':
        add(z,.014,bowl(88,duration)*np.exp(-t*3),.24)
        add(z,.049,air(.57,1900,260),.40)
    if kind=='step':
        add(z,.014,air(.48,360,80,.31),.61)
        add(z,.012,drum(.59,59),.78)
    if kind=='shatter':
        for i in range(33):
            g = line(.245)
            ring = np.sin(TAU*g*rng.uniform(1760,8110)) + .77*noise(g,2400,11800)
            ring *= np.exp(-g*rng.uniform(52,143)) * env(g,.245,.00034,.06)
            add(z,.041 + rng.random()**2*.59, ring, rng.uniform(.036,.164))
        add(z,.066,noise(t,1420,9440)*np.exp(-t*14)*env(t,duration,.003),.46)
        add(z,.064,crack(t,1.05,1.12),.88)
        add(z,.022,drum(.82,45,.91),.91)
    return np.tanh(z*.92)*env(t,duration,.00041,.13)


def wind(kind):
    length, f1, f2, centre = {
        'glove':(.177,1220,187,.28), 'snap':(.208,1950,224,.246),
        'wheel':(.365,355,1290,.34), 'low':(.322,686,112,.46),
        'up':(.29,150,2350,.32), 'down':(.46,2740,88,.37),
        'evade':(.316,1420,180,.34), 'rush':(.466,3900,115,.29),
        'slip':(.644,212,2880,.36), 'jump':(.29,161,740,.38)
    }[kind]
    t = line(length)
    y = air(length,f1,f2,centre,.56)
    if kind in ('wheel','snap','rush'):
        add(y,length*.32,air(length*.58,f2,293,.31),.57)
    if kind in ('slip','rush'):
        add(y,length*.12,bowl(76,length),.078)
    if kind in ('glove','snap','wheel','low'):
        stone = noise(t, 700, 2900) * env(t,length,.004)*np.exp(-t*55)
        add(y,.022,stone,.17)
    return y


def floor(kind):
    length, base, pace = {'sole':(.193,157,66), 'land':(.38,95,39), 'scuff':(.281,192,49)}[kind]
    t = line(length)
    z = (noise(t,230,1390)*.285 + noise(t,2510,6830)*.164)*np.exp(-t*pace)
    z += np.sin(fall(t,base,211,177))*np.exp(-t*pace*.7)*.65
    add(z, .021, crack(t*2)*np.exp(-t*31), .27)
    add(z, .038, noise(t,600,4420)*np.exp(-t*29)*env(t,length,.011), .14)
    if kind == 'land':
        add(z,.014, drum(.33,96,.48),.4)
        add(z,.049, noise(t,140,270)*np.exp(-t*21),.225)
    if kind == 'scuff':
        add(z,.011,air(.192,588,1743,.49),.51)
    return z*env(t,length,.0012,.053)


def seal(kind):
    """Only a confirmed imitation plays the answering pair of notes."""
    notes, duration = {
        'echo':([74,69,62],1.63), 'enter':([50,57,64,65],2.18),
        'won':([50,57,65,69,74],3.5), 'lost':([50,57,64,53,50],3.9),
        'ink':([86], .29), 'mark':([69,74],.55)
    }[kind]
    t = line(duration)
    out = np.zeros_like(t)
    for i,k in enumerate(notes):
        onset = ([0,.182,.457,.78,1.27] if duration>3 else [0,.051,.142,.268])[i]
        add(out,onset,bowl(k,duration),.22 if i else .31)
        add(out,onset,silk(k if duration > 1 else k+2,min(2.7,duration)),.72)
    if duration > 2:
        add(out,0,drum(1.7,52,.54),.74)
        add(out,.096,air(1.76,515,91),.18)
    if kind=='echo':
        add(out,.021,air(.68,118,1270),.18)
    return out*env(t,duration,.00065,min(.67,duration*.4))


def generate(folder):
    folder.mkdir(exist_ok=True,parents=True)
    reset(8701)
    ir = hall(.74)
    for fn, kinds, send, variants in [
        (fist, 'tap heavy rise dive heel finish',.11, 2),
        (metal,'check parry step shatter',.13,2),
        (wind,'glove snap wheel low up down evade rush slip jump',.042,1),
        (floor,'sole land scuff',.055,3), (seal,'echo enter won lost ink mark',.17,1)]:
        for kind in kinds.split():
            for idx in range(variants):
                dry = fn(kind)
                wet = space(dry,ir,send)
                length = min(len(wet), len(dry)+int(.27*RATE))
                mono = wet[:length].mean(axis=1)
                mono = filter_band(mono,30,15800,2)
                mono *= env(line(length/RATE),length/RATE,.00034,.083)
                mono *= .887/np.max(abs(mono))
                wavfile.write(folder/(kind+str(idx)+'.wav'), RATE, pcm(mono))
                print(f'{kind:8} {idx} {len(mono)/RATE:5.2f}s  peak {db(np.max(abs(mono))):5.1f}  '
                      f'body {db(rms(mono[:4800])):6.1f}')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description='Build sparring sounds for Unity')
    parser.add_argument('folder', type=Path)
    generate(parser.parse_args().folder)

