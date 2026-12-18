using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelFighter
    {
        private DuelJumpMotion launchRoot;
        private float launchScale;
        private Vector3 launchForward;
        private float launchRoom, launchBudget;
        private const float TakeoffPlant = .22f;

        // RootT is a trajectory in humanoid units. Use the displacement of the
        // whole takeoff step, including its lateral plant, along the committed
        // heading. Walking in a curve must not buy extra range. Hit stop and
        // varying numbers of animator evaluations cannot advance this clock.
        private float LaunchStride(DuelActionAsset move, float frame)
        {
            ActionMotion motion = move.Motions[0];
            float sample = Mathf.Clamp(frame, 0f, move.HitStart) / Mathf.Max(1, move.MotionEnd(0));
            Vector3 start = launchRoot.PositionAt(motion.ClipTime(0f));
            return (launchRoot.PositionAt(motion.ClipTime(sample)) - start).magnitude;
        }

        private Vector3 TakeoffStep(DuelActionAsset move, DuelFighter target, float frame, float next)
        {
            if (frame >= move.HitStart || blockedLift) return Vector3.zero;
            if (frame <= 0f)
            {
                launchForward = transform.forward;
                launchScale = VisualRootScale() * move.RootTranslationScale(Loadout.AttackRootMotionMultiplier);
                launchBudget = float.PositiveInfinity;
                launchRoom = 0f;
                if (target != null)
                {
                    Vector3 to = Planar(target.transform.position - transform.position);
                    if (Vector3.Dot(launchForward, to.normalized) >= .75f)
                    {
                        launchRoom = Mathf.Max(.79f, CapsuleRadius + target.CapsuleRadius + .08f);
                        float room = Mathf.Max(0f, Vector3.Dot(launchForward, to) - launchRoom);
                        // Keep a small part of a crowded step available during
                        // the plant. A tiny retreat needn't pin both feet in place.
                        launchBudget = room + TakeoffPlant;
                    }
                }
            }
            float advance = Mathf.Max(0f, LaunchStride(move, next) - LaunchStride(move, frame)) * launchScale;
            if (launchRoom > 0f && target != null)
            {
                // Discard blocked travel on every tick. No banked motion, yaw
                // adjustment or added displacement beyond the authored curve.
                float clearance = Vector3.Dot(launchForward, target.transform.position - transform.position) - launchRoom;
                advance = Mathf.Min(advance, Mathf.Min(launchBudget, Mathf.Max(0f, clearance)));
                launchBudget -= advance;
            }
            return launchForward * advance;
        }
    }
}
