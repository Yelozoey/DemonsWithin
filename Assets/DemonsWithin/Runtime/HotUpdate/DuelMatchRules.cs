using System;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    internal sealed class DuelMatchRules
    {
        private const float DefaultPlayerDamageMultiplier = 2f;
        [Serializable]
        private sealed class Payload
        {
            public int combatSchema;
            public Settings combat;
        }

        [Serializable]
        private sealed class Settings
        {
            public int maxHealth;
            public float damageMultiplier, playerDamageMultiplier;
            public float maxPosture;
            public float postureRecoveryPerSecond, postureRecoveryDelaySeconds, postureBreakSeconds;
            public float groundComboWindowScale, airOpenerWindowSeconds, airFollowupWindowSeconds;
        }

        internal static readonly DuelMatchRules Default = new(new Settings
        {
            damageMultiplier = 1f,
            maxPosture = DuelFighter.MaxPosture,
            postureRecoveryPerSecond = 20f,
            postureRecoveryDelaySeconds = 1.2f,
            postureBreakSeconds = .75f,
            groundComboWindowScale = 1f,
            airOpenerWindowSeconds = .5f,
            airFollowupWindowSeconds = .5f
        }, "builtin");

        private readonly Settings settings;
        internal string Version { get; }
        internal bool EqualDamage { get; }
        internal float PlayerMultiplier => EqualDamage ? 1f :
            settings.playerDamageMultiplier == 0f ? DefaultPlayerDamageMultiplier : settings.playerDamageMultiplier;

        // The downloaded rules are immutable. A round can opt out of the
        // single-player damage bonus without modifying training or other matches.
        internal DuelMatchRules WithEqualDamage() => EqualDamage ? this :
            new DuelMatchRules(settings, Version + "-equal", true);
        internal float MaxPosture => settings.maxPosture;
        internal float PostureRecovery => settings.postureRecoveryPerSecond;
        internal float PostureRecoveryDelay => settings.postureRecoveryDelaySeconds;
        internal float PostureBreakDuration => settings.postureBreakSeconds;
        internal float GroundComboWindowScale => settings.groundComboWindowScale;
        internal float AirOpenerWindow => settings.airOpenerWindowSeconds;
        internal float AirFollowupWindow => settings.airFollowupWindowSeconds;

#if UNITY_EDITOR
        internal DuelMatchRules WithTestBreakDuration(float seconds)
        {
            var copy = JsonUtility.FromJson<Settings>(JsonUtility.ToJson(settings));
            copy.postureBreakSeconds = seconds;
            return new DuelMatchRules(copy, "break-test", EqualDamage);
        }
#endif

        private DuelMatchRules(Settings settings, string version, bool equal = false)
        {
            this.settings = settings;
            Version = version;
            EqualDamage = equal;
        }

        internal int MaxHealth(int prefabHealth) => settings.maxHealth > 0 ? settings.maxHealth : prefabHealth;
        internal int ScaleDamage(int damage, bool fromPlayer)
        {
            float amount = damage * settings.damageMultiplier;
            if (fromPlayer)
                amount *= PlayerMultiplier;
            return Mathf.RoundToInt(amount);
        }

        internal static DuelMatchRules Load(string json, string version)
        {
            if (json == null)
                return Default;
            var payload = JsonUtility.FromJson<Payload>(json);
            if (payload == null || payload.combatSchema == 0)
                return Default;
            if (payload.combatSchema != 1 || payload.combat == null)
                throw new InvalidDataException("Unsupported combat rules schema.");
            Settings value = payload.combat;
            if (value.maxHealth is < 1 or > 10000 ||
                !InRange(value.damageMultiplier, .1f, 5f) ||
                (value.playerDamageMultiplier != 0f && !InRange(value.playerDamageMultiplier, .1f, 5f)) ||
                !InRange(value.maxPosture, 1f, 1000f) ||
                !InRange(value.postureRecoveryPerSecond, 1f, 500f) ||
                !InRange(value.postureRecoveryDelaySeconds, .1f, 10f) ||
                !InRange(value.postureBreakSeconds, .1f, 5f) ||
                !InRange(value.groundComboWindowScale, .5f, 2f) ||
                !InRange(value.airOpenerWindowSeconds, .1f, 3f) ||
                !InRange(value.airFollowupWindowSeconds, .1f, 2f))
                throw new InvalidDataException("Combat rules contain a missing or out-of-range value.");
            return new DuelMatchRules(value, version);
        }

        private static bool InRange(float value, float min, float max) => value >= min && value <= max;
    }
}
