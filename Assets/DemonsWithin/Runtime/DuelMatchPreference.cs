using UnityEngine;

namespace DemonsWithin
{
    internal static class DuelMatchPreference
    {
        private const string Key = "DuelEqualDamage";

        internal static bool EqualDamage
        {
            get => !Application.isBatchMode && PlayerPrefs.GetInt(Key, 0) == 1;
            set => PlayerPrefs.SetInt(Key, value ? 1 : 0);
        }
    }
}
