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
        internal float Latency { get; private set; }
        internal float Age => observed == null ? 0f : elapsed;
        internal int Repeats { get; private set; }
        internal int Start { get; private set; }
        internal bool Recognized => observed != null && elapsed + .0001f >= Latency;
        internal bool Thrust => Recognized && observed.IsThrust;

        internal void Reset()
        {
            Timing.Reset();
            observed = previousOpener = null;
            serial = streak = Start = Repeats = 0;
            version = -1;
            elapsed = sinceOpener = gap = previousGap = tell = Latency = 0f;
            resolved = false;
        }

        internal void Tick(DuelFighter target, DuelFighter self, int step, float dt, bool learn)
        {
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
            bool opener = target.IsGroundOpener;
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
            if (version == attackVersion && result != StrikeResult.None) resolved = true;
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
