using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    // All four stems share a DSP start and loop continuously. A successful read can
    // reveal a separate answering voice without restarting the musical phrase.
    internal sealed partial class DuelSound
    {
        private const string Folder = "DuelSound/";
        private static readonly string[] Stems = { "Mist", "Drums", "Chase", "Reflection" };
        private readonly Dictionary<string,AudioClip> bank = new();
        private readonly AudioSource[] music;
        private readonly Voice[] voices;
        private readonly Camera camera;
        private readonly float[] faders = new float[4];
        private int sequence;
        private float intensity, strings, reflected, dip, ending, endingTimer, echoCooldown;
        private bool finishing;
        private readonly bool menu;

        private struct Voice
        {
            internal AudioSource Speaker;
            internal int Priority;
            internal double Until;
            internal float Level;
        }

        private DuelSound(GameObject owner, Camera view)
        {
            DuelAudioSettings.Restore();
            camera = view;
            menu = view == null;
            var bus = new GameObject(menu ? "Menu audio" : "Blood Moon audio");
            bus.transform.SetParent(owner.transform, false);
            if (menu && Object.FindAnyObjectByType<AudioListener>() == null)
            {
                var ear = new GameObject("Menu listener");
                ear.transform.SetParent(owner.transform, false);
                ear.AddComponent<AudioListener>();
            }
            if (menu)
            {
                foreach (string name in new[] { "Mist", "mark0", "ink0" })
                    bank.Add(name, Resources.Load<AudioClip>(Folder + name));
            }
            else
            {
                foreach (AudioClip clip in Resources.LoadAll<AudioClip>("DuelSound"))
                    bank[clip.name] = clip;
            }
            music = new AudioSource[menu ? 1 : 4];
            voices = new Voice[menu ? 3 : 16];
            for (int i=0; i<voices.Length; ++i)
                voices[i].Speaker = Source(bus, 96);
            for (int i=0; i<music.Length; ++i)
            {
                AudioSource track = music[i] = Source(bus, 32);
                track.loop = true;
                track.volume = 0f;
                if (bank.TryGetValue(Stems[i], out AudioClip clip) && clip != null)
                    track.clip = clip;
                else
                    Debug.LogWarning("Missing duel music stem " + Stems[i]);
            }
            double start = AudioSettings.dspTime + .142;
            foreach (AudioSource track in music)
                if (track.clip != null) track.PlayScheduled(start);
        }

        internal static DuelSound Create(GameObject owner, Camera view = null)
        {
            if (!Application.isPlaying || Application.isBatchMode) return null;
            return new DuelSound(owner, view);
        }

        private static AudioSource Source(GameObject owner, int priority)
        {
            var source = owner.AddComponent<AudioSource>();
            source.priority = priority;
            source.playOnAwake = false;
            source.spatialBlend = 0;
            source.dopplerLevel = 0;
            source.reverbZoneMix = 0;
            return source;
        }

        internal void Clear()
        {
            for (int i=0; i<voices.Length; ++i)
            {
                voices[i].Speaker.Stop();
                voices[i].Until = 0d;
            }
            intensity = strings = reflected = dip = ending = endingTimer = echoCooldown = 0f;
            finishing = false;
            result = null;
            strikeVariation = 0;
            playerSounds = demonSounds = default;
        }

        internal void Enter() => Play("enter0", .238f, 3);
        internal void Select(bool begin = false) => Play(begin ? "mark0" : "ink0", begin ? .19f : .104f, 2);

        internal void Advance(bool quiet, bool fadeOut = false)
        {
            float dt = Mathf.Min(.1f, Time.unscaledDeltaTime);
            float step = quiet ? 0f : dt;
            intensity = Mathf.MoveTowards(intensity, 0f, step*.178f);
            strings = Mathf.MoveTowards(strings, 0f, step*.291f);
            reflected = Mathf.MoveTowards(reflected, 0f, step*.154f);
            dip = Mathf.MoveTowards(dip, 0f, step*3.4f);
            echoCooldown -= step;
            if (finishing)
            {
                endingTimer += step;
                ending = Mathf.Clamp01(endingTimer/.255f);
                if (result != null && endingTimer >= resultDelay)
                {
                    Play(result,.241f,5);
                    result = null;
                }
            }
            float level = (quiet ? .37f : 1f) * (fadeOut ? 0f : 1f);
            Fader(0,level*(menu ? .54f : .47f-.23f*ending), dt);
            if (!menu)
            {
                level *= 1f-ending;
                Fader(1,level*.439f*Mathf.Clamp01(intensity*1.6f),dt);
                Fader(2,level*.355f*Mathf.Clamp01(strings*1.26f),dt);
                Fader(3,level*.357f*Mathf.Clamp01(reflected*1.3f),dt);
            }

            double now = AudioSettings.dspTime;
            for (int i=0; i<voices.Length; ++i)
            {
                ref Voice voice = ref voices[i];
                if (voice.Until > now)
                    voice.Speaker.volume = voice.Level * DuelAudioSettings.Effects;
            }
        }

        private void Fader(int i, float target, float dt)
        {
            float speed = finishing ? 12f : target > faders[i] ? 4.8f : 3.75f;
            faders[i] = Mathf.Lerp(faders[i], target, 1f - Mathf.Exp(-dt*speed));
            music[i].volume = faders[i] * (1f - dip*.51f) * DuelAudioSettings.Music;
        }

        // UI and footsteps cannot steal an impact or a ringing finisher. Pitches
        // vary deterministically, without advancing any simulation random stream.
        private void Play(string name, float gain, int priority, float pan = 0, float pitch = 1f)
        {
            if (DuelAudioSettings.Effects <= 0 || !bank.TryGetValue(name, out var clip) || clip == null)
                return;
            double now = AudioSettings.dspTime;
            int index = -1;
            for (int i=0; i<voices.Length; ++i)
            {
                ref Voice candidate = ref voices[i];
                if (candidate.Until <= now) { index = i; break; }
                if (candidate.Priority > priority) continue;
                if (index < 0 || candidate.Priority < voices[index].Priority ||
                    candidate.Priority == voices[index].Priority && candidate.Until < voices[index].Until)
                    index = i;
            }
            if (index < 0) return;
            ref Voice voice = ref voices[index];
            AudioSource audio = voice.Speaker;
            voice.Priority = priority;
            voice.Level = gain;
            voice.Until = now + clip.length / pitch + .049;
            audio.Stop();
            audio.clip = clip;
            audio.panStereo = pan;
            audio.pitch = pitch;
            audio.volume = DuelAudioSettings.Effects * gain;
            audio.Play();
        }

        private float Pitch(float range)
        {
            sequence = (sequence + 23) % 41;
            return 1f + range * (sequence / 20f - 1f);
        }

        private float Position(Vector3 position)
        {
            if (camera == null) return 0f;
            Vector3 point = camera.WorldToViewportPoint(position + Vector3.up);
            return point.z <= 0 ? 0f : Mathf.Clamp((point.x-.5f)*.86f, -.46f, .46f);
        }
    }
}
