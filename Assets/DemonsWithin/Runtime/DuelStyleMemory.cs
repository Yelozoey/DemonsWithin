using System;
using UnityEngine;

namespace DemonsWithin
{
    // Store summaries of player demonstrations only. Never persist Unity instance IDs or bot choices.
    internal static class DuelStyleMemory
    {
        private const int Window = 4;
        private static readonly string TestPrefix = "DemonsWithin.Test.Style." + Guid.NewGuid().ToString("N");
        private static string Prefix
        {
            get
            {
#if DEMONS_FILM_CHECK && UNITY_STANDALONE_WIN
                if (DuelFilmCheck.Output != null)
                    return Guid.TryParse(Environment.GetEnvironmentVariable("DEMONS_MEMORY_TEST_ID"), out var id)
                        ? "DemonsWithin.Test.Style." + id.ToString("N") : TestPrefix;
#endif
                return Application.isBatchMode ? TestPrefix : "DemonsWithin.Style.v1";
            }
        }
        internal static string Key(int slot) => Prefix + "." + slot;
        internal static int Selected
        {
            get
            {
                int slot = PlayerPrefs.GetInt(Key(0), 0);
                return slot is >= 1 and <= 3 ? slot : 0;
            }
        }

        internal static string Label(int slot) => slot switch
        {
            1 => "记忆一", 2 => "记忆二", 3 => "记忆三", _ => "仅本局"
        };

        internal static bool Select(int slot) => slot is >= 0 and <= 3 && Write(() => PlayerPrefs.SetInt(Key(0), slot));
        internal static bool Clear(int slot) => slot is >= 1 and <= 3 && Write(() => PlayerPrefs.DeleteKey(Key(slot)));

        private static bool Write(Action change)
        {
            try { change(); PlayerPrefs.Save(); return true; }
            catch (Exception e)
            {
                Debug.LogWarning("Could not save local style: " + e.Message);
                return false;
            }
        }

        [Serializable]
        internal sealed class Entry
        {
            public string asset;
            public DuelTacticMove kind;
            public float rest;
        }

        [Serializable]
        internal sealed class Profile
        {
            public int rounds;
            public Entry[] recent = Array.Empty<Entry>();

            // Recent rounds carry weights 4 / 3 / 2 / 1. Mixed rounds also age old evidence.
            internal Entry Best(out int round)
            {
                round = 0;
                int total = 0;
                for (int i = 0; i < recent.Length; i++) total += Window - i;
                for (int i = 0; i < recent.Length; i++)
                {
                    var entry = recent[i];
                    if (entry.kind == DuelTacticMove.None) continue;
                    if (recent[0].kind != DuelTacticMove.None && !Same(recent[0], entry)) continue;
                    int weight = 0;
                    for (int j = i; j < recent.Length; j++)
                        if (Same(recent[j], entry)) weight += Window - j;
                    if (weight * 2 <= total) continue;
                    round = rounds - i;
                    return entry;
                }
                return null;
            }

            private static bool Same(Entry a, Entry b) => a.asset == b.asset && a.kind == b.kind;
        }

        internal static Profile Load(int slot)
        {
            if (slot is < 1 or > 3 || !PlayerPrefs.HasKey(Key(slot))) return new Profile();
            string raw = PlayerPrefs.GetString(Key(slot));
            if (raw.Length > 8192) return null;
            try
            {
                var p = JsonUtility.FromJson<Profile>(raw);
                if (p?.recent == null || p.rounds is < 1 or > 10000000 ||
                    p.recent.Length != Math.Min(Window, p.rounds)) return null;
                foreach (var e in p.recent)
                    if (e == null || e.asset == null || e.asset.Length > 256 || !float.IsFinite(e.rest) ||
                        e.rest < -1 || e.rest > 2 || !Enum.IsDefined(typeof(DuelTacticMove), e.kind)) return null;
                return p;
            }
            catch (ArgumentException) { return null; }
        }

        internal static bool Save(int slot, DuelImitation observations, DuelFighter player)
        {
            if (slot is < 1 or > 3 || observations.Count < 3) return false;
            var p = Load(slot);
            if (p == null) return false; // Preserve unreadable data until the player explicitly clears this slot.
            var favorite = observations.Favorite;
            var kind = Identify(player, favorite.Asset);
            var entry = new Entry {
                asset = kind == DuelTacticMove.None ? "" : favorite.Asset.name,
                kind = kind, rest = favorite.Rest
            };
            var next = new Entry[Math.Min(Window, p.recent.Length + 1)];
            Array.Copy(p.recent, 0, next, 1, next.Length - 1);
            next[0] = entry;
            p.recent = next;
            p.rounds++;
            return Write(() => PlayerPrefs.SetString(Key(slot), JsonUtility.ToJson(p)));
        }

        internal static DuelTacticMove Identify(DuelFighter player, DuelActionAsset action)
        {
            if (action == null) return DuelTacticMove.None;
            if (action == player.GetMove(DuelAction.Thrust)) return DuelTacticMove.Thrust;
            if (action == player.GetMove(DuelAction.Delayed)) return DuelTacticMove.DelayedStrike;
            if (action == player.GetMove(DuelAction.Quick)) return DuelTacticMove.FastStrike;
            if (action == player.GetMove(DuelAction.BlinkStrike)) return DuelTacticMove.BlinkStrike;
            for (int i = 0; i < player.StyleCount; i++)
            {
                var style = player.Loadout.Styles[i];
                if (style?.Ground == action) return DuelTacticMove.GroundChain;
                if (style?.Launch == action) return DuelTacticMove.AirChain;
            }
            return DuelTacticMove.None;
        }

        internal static DuelImitation.Lesson Recall(int slot, DuelFighter player)
        {
            if (slot == 0) return default;
            var p = Load(slot);
            if (p == null) return default;
            var entry = p.Best(out int round);
            if (entry == null) return default;
            DuelActionAsset asset = entry.kind switch
            {
                DuelTacticMove.Thrust => player.GetMove(DuelAction.Thrust),
                DuelTacticMove.DelayedStrike => player.GetMove(DuelAction.Delayed),
                DuelTacticMove.FastStrike => player.GetMove(DuelAction.Quick),
                DuelTacticMove.BlinkStrike => player.GetMove(DuelAction.BlinkStrike),
                _ => null
            };
            if (entry.kind is DuelTacticMove.GroundChain or DuelTacticMove.AirChain)
            {
                for (int i = 0; i < player.StyleCount; i++)
                {
                    var style = player.Loadout.Styles[i];
                    var candidate = entry.kind == DuelTacticMove.GroundChain ? style?.Ground : style?.Launch;
                    if (candidate == null || candidate.name != entry.asset) continue;
                    if (asset != null && asset != candidate) return default;
                    asset = candidate;
                }
            }
            return asset != null && asset.name == entry.asset
                ? new DuelImitation.Lesson(asset, 0, 0, 0, entry.rest, round) : default;
        }
    }
}
