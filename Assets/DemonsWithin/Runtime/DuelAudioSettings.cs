using UnityEngine;

namespace DemonsWithin
{
    // AudioListener owns the master. Score and short sounds always use separate sources.
    internal static class DuelAudioSettings
    {
        internal static float Music { get; private set; } = .72f;
        internal static float Effects { get; private set; } = .92f;

        internal static void SetLevel(int channel, float amount)
        {
            float value = Mathf.Clamp01(amount);
            switch (channel)
            {
                case 0: AudioListener.volume = value; PlayerPrefs.SetFloat("MasterVolume", value); break;
                case 1: Music = value; PlayerPrefs.SetFloat("DuelMusic", value); break;
                case 2: Effects = value; PlayerPrefs.SetFloat("DuelEffects", value); break;
            }
        }

        internal static void Restore()
        {
            AudioListener.volume = Mathf.Clamp01(PlayerPrefs.GetFloat("MasterVolume", 1f));
            Music = Mathf.Clamp01(PlayerPrefs.GetFloat("DuelMusic", .72f));
            Effects = Mathf.Clamp01(PlayerPrefs.GetFloat("DuelEffects", .92f));
        }

        internal static void Draw(Rect row, GUIStyle label, float spacing = 32f)
        {
            float v = Slider(row, label, "总音量", "MasterVolume", AudioListener.volume);
            if (AudioListener.volume != v) AudioListener.volume = v;
            row.y += spacing;
            Music = Slider(row, label, "配乐", "DuelMusic", Music);
            row.y += spacing;
            Effects = Slider(row, label, "音效", "DuelEffects", Effects);
        }

        private static float Slider(Rect row, GUIStyle label, string text, string key, float current)
        {
            GUI.Label(new Rect(row.x, row.y, 106, row.height), $"{text}  {current*100f:0}%", label);
            var rect = new Rect(row.x+112, row.center.y-5, row.width-112, 18);
            float next = GUI.HorizontalSlider(rect, current, 0f, 1f);
            if (next != current) PlayerPrefs.SetFloat(key, next);
            return next;
        }
    }
}
