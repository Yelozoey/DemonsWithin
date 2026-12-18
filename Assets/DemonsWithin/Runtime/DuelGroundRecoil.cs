using UnityEngine;

namespace DemonsWithin
{
    // Scale the distance under the actual Animancer reaction curve. A light hit shouldn't
    // inherit the full retreat of a cinematic hit clip. Nothing moves without root motion.
    internal struct DuelGroundRecoil
    {
        private Vector3 outward;
        private float envelope, fraction;
        internal float Distance { get; private set; }

        internal void Begin(Vector3 away, float metres)
        {
            outward = Vector3.ProjectOnPlane(away, Vector3.up).normalized;
            envelope = metres;
            fraction = 1f;
            Distance = 0;
        }

        internal Vector3 Sample(Vector3 root)
        {
            if (envelope <= 0f) return root;
            var flat = Vector3.ProjectOnPlane(root, Vector3.up);
            float length = flat.magnitude;
            if (length < .00001f) return root;
            // Integrate by path length. A frame split into two samples traverses the same
            // amount of the envelope, including the fade at the end of the reaction.
            float next = fraction * Mathf.Exp(-length / .77f);
            float amount = (fraction - next) * envelope;
            fraction = next;
            Vector3 direction = flat / length;
            if (outward.sqrMagnitude > .5f)
            {
                // Preserve a little of the directional hit's side step. Never drag
                // the defender back through the attacking capsule.
                var tangent = Vector3.ProjectOnPlane(direction, outward);
                direction = (outward + tangent * .33f).normalized;
            }
            Distance += amount;
            return direction * amount + Vector3.up * root.y;
        }
    }

    public sealed partial class DuelFighter
    {
        private DuelGroundRecoil recoil;

        internal void ReactOnGround(DuelFighter attacker, DuelActionAsset move, int index)
        {
            if (move.Space != ActionSpace.Ground || isRehearsal || IsAirborne || Phase != FighterPhase.Stagger ||
                CurrentAction?.Action != DuelAction.HitStun || lucyHit != null) return;
            float budget = index + 1 < move.StrikeCount ? .21f :
                attacker.EndsGroundString(move) ? 1.02f :
                move.HitstunForStrike(index) == GroundHitstun.Heavy || move.HeavyImpact ? .64f : .37f;
            recoil.Begin(transform.position - attacker.transform.position, budget);
        }

        private bool EndsGroundString(DuelActionAsset move)
        {
            if (move != Move || ComboLength < 2) return false;
            return !HasContinuation(PrimaryCombo) && !HasContinuation(SecondaryCombo);

            bool HasContinuation(DuelCombo graph)
            {
                if (graph == null) return false;
                foreach (var edge in graph.Links)
                    if (edge.From == move && edge.IsValid && edge.MatchesResult(StrikeResult.Hit) &&
                        edge.To.Space == ActionSpace.Ground) return true;
                return false;
            }
        }
    }
}
