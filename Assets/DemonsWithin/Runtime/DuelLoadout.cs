using System;
using UnityEngine;

namespace DemonsWithin
{
    [Serializable]
    public sealed class DuelJumpMotion
    {
        public AnimationClip Clip;
        [Min(.01f)] public float Duration;
        [HideInInspector] public Vector3[] Samples;

        public bool IsValid => Clip != null && Duration > 0f && Samples is { Length: > 1 };

        public Vector3 PositionAt(float seconds)
        {
            Vector3 position = SignedPositionAt(seconds);
            position.y = Mathf.Max(0f, position.y);
            return position;
        }

        internal Vector3 SignedPositionAt(float seconds)
        {
            float sample = Mathf.Clamp01(seconds / Duration) * (Samples.Length - 1);
            int index = Mathf.Min((int)sample, Samples.Length - 2);
            return Vector3.LerpUnclamped(Samples[index], Samples[index + 1], sample - index);
        }
    }

    [Serializable]
    public sealed class DuelAirMoves
    {
        public DuelActionAsset NeutralLaunch, ForwardLaunch, SideLaunch, BackLaunch;
        public DuelActionAsset Quick, Delayed, Finisher, Landing;
        public DuelActionAsset Dive, DiveLanding;
        public DuelJumpMotion Jump;
        public AnimationClip FallLoop, Hit;
        public DuelJumpMotion[] LaunchRoots;

        internal DuelJumpMotion LaunchRoot(DuelActionAsset action)
        {
            if (LaunchRoots == null || action == null || action.Space != ActionSpace.GroundLaunch ||
                action.Motions.Count != 1 || action.Motions[0].Frame != 0) return null;
            var clip = action.Motions[0].Clip;
            foreach (var root in LaunchRoots)
                if (root != null && root.Clip == clip && root.IsValid &&
                    Mathf.Abs(root.Duration - clip.length) < .0001f) return root;
            return null;
        }

        public DuelActionAsset Launch(Vector2 input)
        {
            if (input.sqrMagnitude < .12f)
                return NeutralLaunch;
            if (Mathf.Abs(input.x) > Mathf.Abs(input.y))
                return SideLaunch != null ? SideLaunch : NeutralLaunch;
            DuelActionAsset directional = input.y > 0f ? ForwardLaunch : BackLaunch;
            return directional != null ? directional : NeutralLaunch;
        }
    }

    [Serializable]
    public sealed class DuelStyle
    {
        public string Name;
        public DuelActionAsset Ground, Launch;
    }

    [Serializable]
    public sealed class DuelDodgeMoves
    {
        public DuelActionAsset[] Fight, PreciseRear, Avoid, Slide, Long;
        public DuelActionAsset Neutral, PreciseNeutral;
        public DuelActionAsset StepLeft, StepRight;

        internal DuelActionAsset Step(int cardinal) =>
            cardinal == 1 ? StepRight : cardinal == 3 ? StepLeft : null;
    }

    [CreateAssetMenu(menuName = "Demons Within/Loadout")]
    public sealed class DuelLoadout : ScriptableObject
    {
        public const float DefaultAttackRootMotionMultiplier = 3f;

        public DuelAnimationProfile Animation;
        public DuelCombo Combo;
        public DuelCombo AdditionalCombos;
        public DuelCombo StyleChains;
        public DuelStyle[] Styles;
        public DuelDodgeMoves Dodges;
        public DuelActionAsset[] Actions;
        public DuelAirMoves Air;
        public AnimationClip[] DirectionalHits;
        public AnimationClip FrontDownHit;
        [Min(0f), Tooltip("Scales attack root translation before collision and Motion Warping.")]
        public float AttackRootMotionMultiplier = DefaultAttackRootMotionMultiplier;

        public static DuelLoadout Default => Resources.Load<DuelLoadout>("LucyDuelLoadout");

        public DuelActionAsset Find(DuelAction action) =>
            Array.Find(Actions, asset => asset != null && asset.Action == action);

        internal AnimationClip HitFrom(Vector3 local)
        {
            if (DirectionalHits == null || DirectionalHits.Length != 8)
                return null;
            int heading = DuelAnimationProfile.Heading(new Vector2(local.x, local.z));
            if (local.y > .55f && local.z > 0f && (heading is 0 or 1 or 7) && FrontDownHit != null)
                return FrontDownHit;
            return DirectionalHits[heading];
        }
    }
}
