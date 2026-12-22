using UnityEngine;

namespace DemonsWithin
{
    // Sample the last completed combat step. This clock stops with hit stop, pause and replay.
    // It never sees an input, an input queue, a strike index or the live animation cursor.
    internal sealed class DuelPerception
    {
        internal readonly DuelPoseTiming Timing = new();
        private DuelActionAsset observed, previousOpener;
        private int version = -1, serial, streak;
        private float elapsed, sinceOpener, gap, previousGap, tell;
        private bool resolved;
        // Keep only the first landed contact of each distinct attack. A second
        // impact can teach us to get clear, never a second sample of the opener.
        private struct Impact
        {
            internal DuelActionAsset Move;
            internal int Version, At;
            internal float Delay;
            internal bool Follow;
        }
        private readonly Impact[] recent = new Impact[8];
        private int index, now;
        private float dt;
        private bool opener;
        internal float Latency { get; private set; }
        internal float Age => observed == null ? 0f : elapsed;
        internal int Repeats { get; private set; }
        internal int Start { get; private set; }
        internal bool Recognized => observed != null && elapsed + .0001f >= Latency;
        internal bool Thrust => Recognized && observed.IsThrust;

        internal void Reset()
        {
            Timing.Reset();
            System.Array.Clear(recent, 0, recent.Length);
            index = now = 0;
            dt = 0f;
            opener = false;
            observed = previousOpener = null;
            serial = streak = Start = Repeats = 0;
            version = -1;
            elapsed = sinceOpener = gap = previousGap = tell = Latency = 0f;
            resolved = false;
        }

        internal void Tick(DuelFighter target, DuelFighter self, int step, float dt, bool learn)
        {
            now = step;
            this.dt = dt;
            float footwork = target.Phase == FighterPhase.Dodge && target.ActualVelocity.sqrMagnitude >= .36f
                ? Vector3.Dot(target.transform.forward,target.ActualVelocity.normalized) : float.NaN;
            Timing.Observe(target.Phase,target.ActionVersion,!target.IsAirborne,dt,learn,footwork);
            sinceOpener += dt;
            var attack = target.Move;
            if (attack == null)
            {
                observed = null;
                Start = Repeats = 0;
                elapsed = Latency = 0;
                return;
            }
            if (observed == attack && version == target.ActionVersion)
            {
                elapsed += dt;
                return;
            }

            observed = attack;
            version = target.ActionVersion;
            Start = step - 1;
            elapsed = dt;
            resolved = false;
            var offset = Vector3.ProjectOnPlane(target.transform.position - self.transform.position, Vector3.up);
            float distance = offset.magnitude;
            opener = target.IsGroundOpener;
            bool familiar = learn && opener && previousOpener == attack && sinceOpener <= 5f &&
                Mathf.Abs(distance - gap) < .62f;
            Repeats = familiar ? Mathf.Min(streak, 3) : 0;
            bool rhythmic = Repeats >= 2 && Mathf.Abs(sinceOpener - previousGap) <= .25f;
            if (opener)
            {
                streak = Repeats + 1;
                previousOpener = attack;
                previousGap = sinceOpener;
                sinceOpener = 0f;
                gap = distance;
            }

            // Variation is local to the duel, independent of the graphics rate and Unity's RNG.
            // Familiarity helps after repeated openers, never on the first example.
            int attention = (int)(((uint)(step * 2654435761u + ++serial * 2246822519u) >> 16) % 5u);
            float read = .205f + attention * .016f;
            if (Vector3.Dot(self.transform.forward, offset.normalized) < .45f) read += .105f;
            if (self.Phase is FighterPhase.Recovery or FighterPhase.Stagger) read += .045f;
            if (distance > 2.6f) read += .035f;
            if (Repeats >= 1) read -= .022f;
            if (Repeats >= 2) read -= rhythmic ? .058f : .024f;
            Latency = Mathf.Max(.155f, read);

            // Coarse visual families, not a frame-perfect launch countdown. A heavy preparation
            // can invite a step before the actual defense. The estimate is allowed to be wrong.
            tell = attack.Action == DuelAction.Delayed ? .34f :
                attack.IsThrust || attack.Space == ActionSpace.GroundLaunch ? .22f : .30f;
        }

        internal void Contact(int attackVersion, StrikeResult result)
        {
            if (version != attackVersion || result == StrikeResult.None || observed == null) return;
            bool first = !resolved;
            resolved = true;
            if (result is not (StrikeResult.Hit or StrikeResult.Guarded or StrikeResult.Dodged)) return;
            ref Impact last = ref recent[index];
            if (last.Move != null && now > last.At && (now - last.At) * dt <= .36f &&
                (last.Version == version || !opener))
                last.Follow = true;
            if (!first || observed.Space == ActionSpace.Air) return;
            index = (index + 1) % recent.Length;
            recent[index] = new Impact { Move = observed, Version = version, At = now, Delay = elapsed };
        }

        // Read only after the visual delay. Unknown moves use broad families,
        // never the opponent's animation cursor, hit markers or queued attacks.
        internal bool ReadImpact(DuelFighter player, out float lead, out bool follow)
        {
            lead = 0f;
            follow = false;
            if (!Recognized || resolved || player.ActionVersion != version || player.Move != observed) return false;
            for (int n = 0; n < recent.Length; n++)
            {
                ref Impact item = ref recent[(index - n + recent.Length) % recent.Length];
                if (item.Move != observed || item.Version == version || (now - item.At) * dt > 10f) continue;
                follow = item.Follow;
                lead = item.Delay - elapsed;
                return true;
            }
            if (observed.IsThrust) lead = .20f - elapsed;
            else if (observed.Action == DuelAction.Delayed) lead = .28f - elapsed;
            else if (observed.Space == ActionSpace.GroundLaunch) lead = .18f - elapsed;
            else if (opener && player.StyleCount == 4 && player.Loadout.Styles[0]?.Ground == observed)
                lead = .22f - elapsed;
            else if (opener && player.StyleCount == 4 &&
                (player.Loadout.Styles[2]?.Ground == observed || player.Loadout.Styles[3]?.Ground == observed))
            {
                // Wide turning kicks are dangerous to stay beside. This is a
                // guess from the visible family until a real contact teaches us.
                follow = true;
                lead = (player.Loadout.Styles[3]?.Ground == observed ? .28f : .32f) - elapsed;
            }
            else return false;
            return true;
        }

        internal bool Incoming(DuelFighter target, float distance, out float estimatedLead)
        {
            estimatedLead = float.PositiveInfinity;
            if (!Recognized || resolved || target.ActionVersion != version || target.Move != observed ||
                target.Phase is not (FighterPhase.Windup or FighterPhase.Active) ||
                distance > observed.Reach + .24f) return false;
            estimatedLead = elapsed + .15f < tell ? .24f : .10f;
            return true;
        }
    }
}
