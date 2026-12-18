"""《照影》, original adaptive score for Demons Within.
32 four-beat bars in D, 112.5 BPM. Every tail wraps around the bar line.
"""
from argparse import ArgumentParser
from functools import lru_cache
from pathlib import Path
import subprocess

import numpy as np
from scipy.io import wavfile
from instruments import (RATE, TAU, bowl, bow, db, drum, env, filter_band, hall, line, master,
                         noise, note, pcm, reed, reset, rms, rng, silk, space)

SPB = 25600
BEAT = SPB / RATE
N = 32 * 4 * SPB
ROOTS = [38,38,34,36, 38,41,36,33, 38,34,41,36, 38,34,31,33,
         34,36,38,38, 34,36,31,33, 38,38,34,36, 38,41,36,33]
VOICING = {31:(43,50,58), 33:(45,52,55), 34:(46,53,57), 36:(48,55,62),
           38:(50,57,65), 41:(41,48,57)}
STEMS = ('Mist','Drums','Chase','Reflection')


class Part:
    def __init__(self):
        self.stereo = np.zeros((N,2), dtype=np.float32)

    def add(self, beat, wave, gain, pan=0, jitter=.0):
        offset = round((beat+rng.uniform(-jitter,jitter))*SPB) % N
        x = wave[:,None] * (np.sqrt([1-pan,1+pan])*gain)
        end = min(offset+len(x), N)
        self.stereo[offset:end] += x[:end-offset]
        if offset + len(x) > N:
            self.stereo[:offset+len(x)-N] += x[end-offset:]

    def play(self, beat, key, gain, pan, bend=0, hard=.78):
        tone = pluck(key,bend,hard,int(rng.integers(0,2)))
        self.add(beat, tone, gain,pan,.012)
        self.add(beat+.75, tone, gain*.121,-pan,.013)
        self.add(beat+1.5,tone, gain*.062,pan,.014)

    def render(self, reverb, level, depth=2.73):
        z = space(self.stereo, hall(depth), reverb,loop=True)
        # Remove infrasonics, also warming the filter with the end of the previous loop.
        filtered = filter_band(np.concatenate((z[-RATE:],z)),31,16820,2)[RATE:]
        return master(filtered, level,.721)


@lru_cache(maxsize=128)
def pluck(key, bend, hard, variant):
    return silk(key, 2.32, bend, hard)


def fog(key):
    t = line(BEAT*5.3)
    f = note(key)
    amp = env(t,t[-1],.67,.78)
    phase = TAU*f*t
    return (.52*np.sin(phase) + .37*np.sin(phase*1.003) +
            .22*np.sin(2*phase) + .11*np.sin(3*phase + .51) +
            .065*noise(t,95,285)) * amp

def mist():
    part = Part()
    bases = {k:fog(k) for k in sorted(set(ROOTS))}
    # Lines left unoccupied by the zithers feature a soft bamboo reed.
    for bar, root in enumerate(ROOTS):
        part.add(bar*4-1,bases[root],.265)
        if bar%4 == 0:
            for i, key in enumerate((50,57)):
                t = line(BEAT*18.55)
                wind = (noise(t,76,630)*.56 + noise(t,1280,4080)*.16)
                low = np.sin(t*TAU*note(key)*rng.uniform(.999,1.002))
                part.add(bar*4-2.4, (low*.53+wind)*env(t,t[-1],1.6,1.85),.108,.71-i*1.42)
        if bar%2 == 0:
            c = VOICING[root]
            for i,key in enumerate(c[:2]):
                part.play(bar*4+i*.064,key,.48-i*.098,-.42+i*.154,0,.46)
    # Breath and silence alternate with the principal "question" on D-A-C.
    for bar, phrase in [
        (0,[(.48,62), (1.28,69), (2.56,72,-2), (3.23,69), (5.1,65), (6.68,62)]),
        (2,[(.54,65), (1.26,69), (1.96,67), (4.1,62), (5.0,60)]),
        (4,[(.18,62), (.92,69), (1.71,72,2), (3.47,69), (5.06,65), (6.79,69)]),
        (10,[(2.0,65), (2.86,69), (3.53,72), (4.1,74), (5.27,72,-2)]),
        (12,[(.64,62), (1.28,69), (2.26,72,2), (3.61,69), (4.15,65)]),
        (16,[(.05,65), (2,62), (4.05,60), (6.71,55)]),
        (18,[(1.11,57), (2.43,62), (2.92,65), (3.73,64,-2), (6,57)]),
        (24,[(.49,62), (1.27,69), (2.56,72,-2), (3.28,69), (5.12,65), (6.68,62)]),
        (26,[(.42,65), (1.19,69), (2,67),(4.1,62), (5.21,60)]),
        (28,[(.36,62), (1.15,69), (1.85,72,2), (4.1,77), (5.03,74), (6.6,69)]),
        (30,[(.14,67), (1.14,65), (2.04,62), (4.0,64), (5.37,61,1)])
    ]:
        for i,(beat,key,*bend) in enumerate(phrase):
            part.play(4*bar+beat,key,.39-.031*(i%3),.28-.13*(i%2),bend[0] if bend else 0,.62)
    for beat,k,length,bend in [
        (25,69,1.65,0),(26.62,67,1.35,-.049),(28.06,64,2.77,0),
        (32,62,2.83,.111),(35,69,1.15,0),(36.5,65,2.88,0),
        (54,62,1.66,0),(56,58,1.14,0),(57.28,62,1.86,-.081),(60,57,3.62,.026),
        (80.25,69,1.86,0),(82,72,2,.12),(84.2,74,3.51,-.06),(88,70,1.49,0),
        (89.48,69,1.107,0),(90.5,67,1.37,0),(92,64,2.68,0)
    ]:
        solo = reed(k, BEAT*length,bend)
        part.add(beat,solo,.13,-.14)
        part.add(beat+.75,solo,.022,.61)
    for b,k in [(0,50),(16,74),(32,50),(64,53),(75,81),(96,62),(120,72)]:
        part.add(b,bowl(k,4.2),.13 if k<60 else .046,.3)
    return part.render(.43, -21.6,3.35)


def drums():
    part = Part()
    big = [drum(1.53,f,.94) for f in [48,51,61,65]]
    side = [drum(.81,f,1.22) for f in [81,103,127,112]]
    t = line(.435)
    ticks = [(noise(t,1650,7200)*.224+noise(t,310,760)*.48+
              np.sin(fall*t*TAU)*.42)*np.exp(-t*54)*env(t,t[-1],.0012)
             for fall in [386,469,632]]
    hiss = noise(t,3400,9590)*env(t,t[-1],.011,.055)*np.exp(-t*24)
    for bar in range(32):
        start = 4*bar
        a = [1,.77,.94,1,.98,.78,.92,1.02][bar%8]
        p = [-.38,.43,.18,-.26]
        phrase = [
          [(0,1),(1.48,.55),(2.96,.86)], [(0,.72),(2.03,.94)],
          [(0,1),(1.48,.71),(2.98,.87)], [(.02,.78),(1.71,.47),(2.025,.86),(3.5,.5)],
          [(0,.98),(1.5,.54),(2.99,.79)], [(0,.78),(2.04,.94),(2.76,.38)],
          [(0,1),(1.52,.64),(3,.88)], [(0,.89),(1,.55),(2,.88)]
        ][bar%8]
        for k,(beat,level) in enumerate(phrase):
            idx = (bar+k)%4
            part.add(start+beat,big[idx],a*level,p[idx]*.29,.01)
            part.add(start+beat+.035,side[(idx+1)%4],a*level*.39,p[idx],.012)
        for i in range(8):
            at = start+i/2
            if i%2 == 1:
                part.add(at,hiss,.042,.48,.022)
            if i in ((2,5) if bar%2==0 else (1,3,7)):
                part.add(at,ticks[i%3],.154 if i!=7 else .117,-.38,.02)
                part.add(at+.056,ticks[(i+1)%3],.064,.31,.01)
            if i in (2,5,7) or bar%4==3 and i==3:
                n = (bar+i)%4
                part.add(at,side[n],a*.285,p[n],.02)
                part.add(at+.046,side[(n+2)%4],.147,-p[n],.014)
        if bar%8==7:
            for j in range(7):
                part.add(start+2.5+j/5,side[j%4],.21+.038*j,p[j%4]*1.51,.018)
        if bar%4==0:
            t = line(2.91)
            shimmer = (noise(t,734,7633)*.134 + noise(t,4800,13980)*.084)
            shimmer *= env(t,2.91,.021,.78)*np.exp(-t*1.91)
            part.add(start-1.13,shimmer[0:int(BEAT*RATE*1.13)][::-1],.63,-.64)
            part.add(start,shimmer,.81,.58)
    return part.render(.248,-19.7,2.05)

def chase():
    part = Part()
    spic = {}
    chords = {}
    for root in sorted(set(ROOTS)):
        c = VOICING[root]
        chords[root] = [bow(h, BEAT*4.76, .41,3,.39) for h in c[1:]]
        for pitch in (root,root+12,root+7,c[2], c[1]+12):
            spic[pitch] = [bow(pitch,length,.86,3,.044)*np.exp(-line(length)*3.78)
                           for length in [.25,.34]]
    for bar,root in enumerate(ROOTS):
        voice = VOICING[root]
        base = bar*4
        for i,pad in enumerate(chords[root]):
            part.add(base-.51, pad, .131 if i else .178,.38-i*.86,.057)
        notes = [root,root+12,root+7,root,root+12,voice[2],root+7,root+12]
        if bar%2==1:
            notes = [root,root+7,voice[2],root+12,root,root+7,voice[1]+12,root+12]
        for i,key in enumerate(notes):
            gain = (.71,.395,.39,.61,.451,.35,.63,.38)[i]
            if bar%8==7 and i>=6:
                continue
            k = (bar+i)%2
            part.add(base+i*.5,spic[key][k],gain,-.21,.017)
            part.add(base+i*.5+.017,spic[key][1-k],gain*.51,.41,.015)
    for bar in [3,7,11,15,19,23,27,31]:
        t = line(BEAT*2.91)
        swell = (.42*noise(t,49,690)+.11*noise(t,860,4600))*env(t,t[-1],t[-1]*.84,.126)
        part.add(bar*4+1.14,swell,.19,-.37)
    return part.render(.326, -21.3,2.83)


def reflection():
    part = Part()
    for bar,root in enumerate(ROOTS):
        voice = VOICING[root]
        sequence = ([74,69,62,65,64,62], [69,65,62,57,60,62],
                    [voice[2]+12,voice[1]+12,voice[0]+12,voice[1]+12,voice[2]+12,voice[1]+12],
                    [voice[2]+12,voice[1]+12,voice[0]+12,voice[1],voice[0]+12,voice[1]+12])[bar%4]
        for i,key in enumerate(sequence):
            level = [.56,.38,.42,.265,.374,.21][i]
            pan = .32 if i%2 else -.39
            at = bar*4 + [.0,.52,.75,1.5,2.5,3.25][i]
            if bar%8==7 and i>=3:
                continue
            part.play(at,key,level,pan,0,.79)
            if i==0:
                part.add(at,bowl(key,1.24),.136,-pan)
            if i==2 and bar%2==0:
                part.play(at+.75,key-12,.14,pan-.22,2,.73)
    return part.render(.42,-23.1,3.13)


def build(args):
    args.studio.mkdir(parents=True,exist_ok=True)
    args.folder.mkdir(parents=True,exist_ok=True)
    for i,(name,fn) in enumerate(zip(STEMS,[mist,drums,chase,reflection])):
        target = args.studio / (name + '.wav')
        if not args.only or name in args.only:
            reset(2436+i)
            print(name,'render',flush=True)
            mix = fn()
            print(f'{name} {len(mix)} samples, peak {db(np.max(abs(mix))):5.2f}, '
                  f'rms {db(rms(mix)):5.2f}, join {np.max(abs(mix[0]-mix[-1])):.6f}', flush=True)
            wavfile.write(target,RATE,pcm(mix))
            out = args.folder / (name+'.ogg')
            subprocess.run([args.ffmpeg, '-v','error','-y','-i',str(target),'-c:a','libvorbis','-q:a','7',
                            '-map_metadata','-1','-metadata','title='+name,str(out)],check=True)
    full = np.zeros((N,2),dtype=np.float64)
    for name,volume in zip(STEMS,[.49,.46,.37,.215]):
        path = args.studio/(name+'.wav')
        if path.exists():
            full += wavfile.read(path)[1]/32767*volume
    print(f'preview peak {db(np.max(abs(full))):.2f}, rms {db(rms(full)):.2f}')
    wavfile.write(args.studio/'Together.wav',RATE,pcm(full))


if __name__=='__main__':
    p = ArgumentParser()
    p.add_argument('folder',type=Path)
    p.add_argument('studio',type=Path)
    p.add_argument('--ffmpeg',default='ffmpeg')
    p.add_argument('--only',nargs='+',choices=STEMS)
    build(p.parse_args())

