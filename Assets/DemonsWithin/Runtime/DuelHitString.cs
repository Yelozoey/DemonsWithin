using UnityEngine;

namespace DemonsWithin
{
    // Measures connected hits rather than presses. One action can have several hit windows,
    // so every window of a single move must use the same multiplier before damage splitting.
    internal sealed class DuelHitString
    {
        private int version = -1, airLinks;
        private bool hasLift;
        internal int Hits { get; private set; }
        internal int Damage { get; private set; }
        internal int Best { get; private set; }
        internal int PeakDamage { get; private set; }
        internal int LastStep { get; private set; }
        internal bool Air => hasLift;
        internal float Scale { get; private set; } = 1f;

        internal void Reset()
        {
            Stop();
            Best = PeakDamage = 0;
        }

        internal void Stop()
        {
            Hits = LastStep = Damage = airLinks = 0;
            Scale = 1f;
            version = -1;
            hasLift = false;
        }

        internal void BeginHit(int step, DuelFighter attacker, DuelActionAsset move, float dt)
        {
            if (version == attacker.ActionVersion) return;
            bool dive = move.Action == DuelAction.AirDive;
            bool air = move.Space == ActionSpace.Air || dive;
            bool gap = (step - LastStep) * dt > (air ? 1.65f : 1.1f);
            if (gap || (air ? !hasLift : attacker.ComboLength <= 1)) Stop();
            version = attacker.ActionVersion;
            if (move.Space == ActionSpace.GroundLaunch)
            {
                hasLift = true;
                airLinks = 0;
                Scale = 1f;
            }
            else if (hasLift && air)
            {
                airLinks++;
                Scale = dive ? .58f : airLinks switch { 1 => .82f, 2 => .64f, _ => .50f };
            }
            else
            {
                hasLift = false;
                Scale = 1f;
            }
        }

        internal void Record(int step, int lost)
        {
            Hits++;
            LastStep = step;
            Damage += lost;
            Best = Mathf.Max(Best, Hits);
            PeakDamage = Mathf.Max(PeakDamage, Damage);
        }

        internal int ForAction(int amount) => amount <= 0 ? 0 : Mathf.Max(1, Mathf.RoundToInt(amount * Scale));
    }
}
