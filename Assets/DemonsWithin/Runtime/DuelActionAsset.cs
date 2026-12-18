using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    public enum DuelAction
    {
        None, Quick, Delayed, Thrust, Parry, Mikiri, Dodge,
        QuickFollowup, Guard, HitStun, CounterStun, Knockout, DodgeBack, ComboOpener, AirOpener, BlinkStrike, Jump, AirDive,
        Branch, BranchLeft, BranchRight
    }

    public enum FighterPhase { Ready, Guard, Windup, Active, Recovery, Parry, Mikiri, Dodge, Stagger, Down, Landing, Broken }
    public enum ActionSpace { Ground, GroundLaunch, Air }
    public enum StrikeResult { None, Miss, Hit, Guarded, Parried, Mikiri, Dodged }
    public enum ActionTrack { Event, Audio, Effect }
    public enum ImpactStrength { Automatic, Light, Heavy }

    public readonly struct AttackBox
    {
        public readonly Vector3 Center;
        public readonly Vector3 Size;
        public readonly float Yaw;

        public AttackBox(Vector3 center, Vector3 size, float yaw)
        {
            Center = center;
            Size = Vector3.Max(size, Vector3.one * 0.01f);
            Yaw = yaw;
        }

        public Matrix4x4 LocalMatrix =>
            Matrix4x4.TRS(Center, Quaternion.Euler(0f, Yaw, 0f), Size);

        public bool Intersects(Transform origin, CharacterController target) =>
            IntersectsProjected(origin, target, Vector3.zero);

        internal bool IntersectsProjected(Transform origin, CharacterController target, Vector3 relativeTravel)
            => Test(origin, target, relativeTravel, out _, out _, out _);

        // The launch audit consumes this very test, in the box's axes. A proxy
        // based on centre-to-centre range cannot distinguish a sidestep or a jump.
        internal bool Test(Transform origin, CharacterController target, Vector3 relativeTravel,
            out Vector3 gap, out float radius, out bool behind)
        {
            Vector3 centre = origin.TransformPoint(Center);
            Quaternion rotation = origin.rotation * Quaternion.Euler(0f, Yaw, 0f);
            Vector3 extent = Vector3.Scale(Size, Abs(origin.lossyScale)) * 0.5f;
            Vector3 capsule = Quaternion.Inverse(rotation) *
                (target.transform.TransformPoint(target.center) - centre + relativeTravel);
            Vector3 scale = Abs(target.transform.lossyScale);
            radius = target.radius * Mathf.Max(scale.x, scale.z);
            float segment = Mathf.Max(0f, target.height * scale.y * 0.5f - radius);
            gap = Vector3.Max(Abs(capsule) - extent - Vector3.up * segment, Vector3.zero);
            behind = capsule.z < 0f;
            return gap.sqrMagnitude <= radius * radius;
        }

        private static Vector3 Abs(Vector3 value) =>
            new(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));
    }

    [Serializable]
    public struct StrikeHitBox
    {
        public bool Override;
        public Vector3 Center, Size;
        public float Yaw;
    }

    [Serializable]
    public sealed class ActionMotion
    {
        [Min(0)] public int Frame;
        public AnimationClip Clip;
        [Range(0, 1)] public float ClipIn;
        [Range(0, 1)] public float ClipOut = 1f;
        [Min(0)] public float Fade = 0.08f;

        public float ClipTime(float progress) =>
            Clip.length * Mathf.Lerp(ClipIn, Mathf.Max(ClipIn, ClipOut), progress);
    }

    [Serializable]
    public sealed class DodgeRootPath
    {
        public AnimationClip SourceClip;
        public Vector2[] Samples;
        [Range(0f, 1f)] public float TravelEnd = 1f;
        public bool IsDefined => Samples != null && Samples.Length > 1;

        public Vector3 Evaluate(float fraction)
        {
            float index = Mathf.Clamp01(fraction) * (Samples.Length - 1);
            int before = Mathf.Min((int)index, Samples.Length - 2);
            Vector2 position = Vector2.LerpUnclamped(Samples[before], Samples[before + 1], index - before);
            return new Vector3(position.x, 0f, position.y);
        }
    }

    [Serializable]
    public sealed class ActionCue
    {
        [Min(0)] public int Frame;
        public ActionTrack Track;
        public string Event;
        public AudioClip Audio;
        public GameObject Effect;
        public Vector3 LocalOffset = Vector3.up;
        [Min(0.1f)] public float EffectLifetime = 3f;
    }

    public enum StrikeWind { Auto, Fist, Kick, RisingFist, Heel, Off }
    public enum GroundHitstun { Light, Heavy }

    [CreateAssetMenu(menuName = "Demons Within/Combat Action")]
    public sealed class DuelActionAsset : ScriptableObject
    {
        public DuelAction Action;
        [Range(1, 240)] public int FrameRate = 60;
        [Min(1)] public int Duration = 45;
        public bool Attack;
        [Min(0)] public int HitStart = 20;
        [Min(0)] public int HitEnd = 26;
        public List<Vector2Int> AdditionalHitWindows = new();
        [Tooltip("各段命中停顿取样的动作帧。留空使用该段判定首帧，仅作用于表现。")]
        public List<float> ContactFrames = new();
        public GroundHitstun Hitstun;
        public List<GroundHitstun> AdditionalHitstun = new();
        [Min(0)] public int DefenseStart = 3;
        [Min(0)] public int DefenseEnd = 12;
        [Min(0.1f)] public float Reach = 1.8f;
        [Range(1, 90)] public float HalfAngle = 60f;
        [Min(0)] public int Damage = 17;
        public ImpactStrength Impact;
        public StrikeWind Wind;
        [Min(-1)] public int WindFrame = -1;
        [Min(-1f)] public float HitPressure = -1f;
        [Min(-1f)] public float GuardPressure = -1f;
        public bool CustomHitBox;
        public Vector3 HitBoxCenter = new(0f, 0.95f, 0.9f);
        public Vector3 HitBoxSize = new(1.3f, 1.15f, 1.5f);
        public float HitBoxYaw;
        public List<StrikeHitBox> AdditionalHitBoxes = new();
        [Min(0f)] public float DodgeDistance = 1.08f;
        [Min(0.02f)] public float DodgeTravelSeconds = 0.30f;
        [HideInInspector] public DodgeRootPath DodgePath;
        [Min(0)] public float RootMotionScale = 1f;
        public bool ApplyRootYaw;
        public bool ApplyRootHeight;
        public DuelMotionWarp MotionWarp = new();
        public DuelBlinkApproach Blink = new();
        public bool PassiveReaction;
        public ActionSpace Space;
        public AnimationCurve LaunchHeight;
        public DuelJumpMotion DiveStartRoot;
        [Tooltip("Source root sample indices for the tuck-to-extension impulse.")]
        public Vector2Int DiveReleaseFrames = new(21, 24);
        [Min(0f)] public float AirPoseOffset;
        [HideInInspector] public bool ExtractedAirHeight;
        [Min(0f)] public float TargetLiftSpeed;
        public bool CustomTurnWindow;
        [Min(0)] public int TurnStart;
        [Min(0)] public int TurnEnd;
        [Min(0)] public int DodgeTurnEnd;
        public bool CustomRecoveryCancel;
        [Min(0)] public int RecoveryCancelStart, RecoveryCancelEnd;
        public List<ActionMotion> Motions = new();
        public List<ActionCue> Cues = new();

        public bool IsThrust => Action == DuelAction.Thrust;
        public bool HeavyImpact => Impact == ImpactStrength.Heavy || Impact == ImpactStrength.Automatic &&
            (Action is DuelAction.Delayed or DuelAction.Thrust || Damage >= 26 || name.Contains("Kick"));
        public float PressureOnHit => HitPressure >= 0f ? HitPressure : HeavyImpact ? 20f : 10f;
        public float PressureOnGuard => GuardPressure >= 0f ? GuardPressure : HeavyImpact ? 28f : 16f;
        public int Rate => Mathf.Max(1, FrameRate);
        public int Length => Mathf.Max(1, Duration);
        public int StrikeCount => 1 + (AdditionalHitWindows?.Count ?? 0);
        public int LastHitEnd => StrikeWindow(StrikeCount - 1).y;

        public GroundHitstun HitstunForStrike(int index) => index == 0 ? Hitstun :
            index > 0 && index <= StrikeCount - 1 && index <= (AdditionalHitstun?.Count ?? 0)
                ? AdditionalHitstun[index - 1] : GroundHitstun.Light;

        public static int GroundHitstunFrames(GroundHitstun grade) => grade == GroundHitstun.Heavy ? 24 : 17;

        public Vector2Int StrikeWindow(int index)
        {
            int start = Mathf.Clamp(HitStart, 0, Length);
            int end = Mathf.Clamp(HitEnd, start, Length);
            for (int i = 0; i < index; i++)
            {
                Vector2Int window = AdditionalHitWindows[i];
                start = Mathf.Clamp(window.x, end, Length);
                end = Mathf.Clamp(window.y, start, Length);
            }
            return new Vector2Int(start, end);
        }

        public float ContactFrame(int index)
        {
            Vector2Int window = StrikeWindow(index);
            float frame = ContactFrames != null && index < ContactFrames.Count ? ContactFrames[index] : window.x;
            return Mathf.Clamp(frame, window.x, Mathf.Max(window.x, window.y - 1));
        }

        public bool HasActiveStrike(float frame)
        {
            for (int i = 0; i < StrikeCount; i++)
            {
                Vector2Int window = StrikeWindow(i);
                if (frame >= window.x && frame < window.y)
                    return true;
            }
            return false;
        }
        public int StrikeIndexAt(float frame)
        {
            int index = 0;
            while (index + 1 < StrikeCount && frame >= StrikeWindow(index).y)
                index++;
            return index;
        }

        public int StrikeWindFrame => Mathf.Clamp(WindFrame < 0 ? HitStart - 2 : WindFrame, 0, Length);
        public StrikeWind ResolveWind()
        {
            if (!Attack)
                return StrikeWind.Off;
            if (Wind != StrikeWind.Auto)
                return Wind;

            int index = MotionAt(StrikeWindFrame);
            string clip = index >= 0 ? Motions[index].Clip?.name : null;
            if (clip == null)
                return StrikeWind.Off;
            if (clip.IndexOf("Kick", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return StrikeWind.Kick;
            return Space == ActionSpace.GroundLaunch ? StrikeWind.RisingFist : StrikeWind.Fist;
        }
        public bool IsDodge => Action is DuelAction.Dodge or DuelAction.DodgeBack;
        public float RootTranslationScale(float attackMultiplier) =>
            RootMotionScale * (Attack ? Mathf.Max(0f, attackMultiplier) : 1f);
        public DodgeRootPath ActiveDodgePath => DodgePath is { IsDefined: true } path && Motions.Count == 1 &&
            Motions[0].Frame == 0 && Motions[0].Clip == path.SourceClip ? path : null;
        public bool CanMotionWarp => Attack && Action is not (DuelAction.BlinkStrike or DuelAction.AirDive) &&
            Space is ActionSpace.Ground or ActionSpace.Air && HitStart > 0;
        public bool CanYawWarp => Attack && Action is not (DuelAction.BlinkStrike or DuelAction.AirDive) && HitStart > 0 &&
            Space is ActionSpace.Ground or ActionSpace.Air;
        public Vector2Int RecoveryCancelWindow
        {
            get
            {
                int earliest = LastHitEnd;
                if (CustomRecoveryCancel)
                {
                    int start = Mathf.Clamp(RecoveryCancelStart, earliest, Length);
                    return new Vector2Int(start, Mathf.Clamp(RecoveryCancelEnd, start, Length));
                }

                int lead = Mathf.CeilToInt(Rate * (HeavyImpact ? .16f : .10f));
                int latest = Mathf.Max(earliest, Length - Mathf.CeilToInt(Rate * .10f));
                return new Vector2Int(Mathf.Min(earliest + lead, latest), Length);
            }
        }

        public bool CanCancelRecovery(float frame)
        {
            Vector2Int range = RecoveryCancelWindow;
            return Attack && frame >= range.x && frame < range.y;
        }
        public bool CanSteer => !PassiveReaction && Action is not (DuelAction.HitStun or DuelAction.CounterStun or DuelAction.Knockout);

        public Vector2Int TurnWindow
        {
            get
            {
                if (!CanSteer)
                    return Vector2Int.zero;
                if (CustomTurnWindow)
                {
                    int limit = Attack ? Mathf.Clamp(HitStart, 0, Length) : Length;
                    int start = Mathf.Clamp(TurnStart, 0, limit);
                    return new Vector2Int(start, Mathf.Clamp(TurnEnd, start, limit));
                }
                if (CanYawWarp && MotionWarp != null)
                    return MotionWarp.ConfiguredYawWindow(this);

                int end = Attack ? HitStart : IsDodge ? Mathf.Max(DodgeTurnEnd, Mathf.CeilToInt(Rate * 0.045f))
                    : DefenseStart > 0 ? DefenseStart : Length;
                return new Vector2Int(0, Mathf.Clamp(end, 0, IsDodge ? Length - 1 : Length));
            }
        }

        public bool CanTurnAt(float frame)
        {
            Vector2Int range = TurnWindow;
            return frame >= range.x && frame < range.y;
        }

        public AttackBox HitBox
        {
            get
            {
                if (CustomHitBox)
                    return new AttackBox(HitBoxCenter, HitBoxSize, HitBoxYaw);
                const float back = 0.30f;
                float front = Mathf.Max(back + 0.05f, Reach - 0.32f);
                float halfWidth = Mathf.Clamp(Reach * Mathf.Sin(HalfAngle * Mathf.Deg2Rad) * 0.46f, 0.18f, 0.95f);
                return new AttackBox(new Vector3(0f, 0.95f, (front + back) * 0.5f),
                    new Vector3(halfWidth * 2f, 1.15f, front - back), 0f);
            }
        }

        public AttackBox HitBoxForStrike(int index)
        {
            if (index > 0 && AdditionalHitBoxes != null && index <= AdditionalHitBoxes.Count &&
                AdditionalHitBoxes[index - 1] is { Override: true } box)
                return new AttackBox(box.Center, box.Size, box.Yaw);
            return HitBox;
        }

        public void SetStrikeHitBox(int index, AttackBox box)
        {
            if (index == 0)
            {
                CustomHitBox = true;
                HitBoxCenter = box.Center;
                HitBoxSize = box.Size;
                HitBoxYaw = box.Yaw;
                return;
            }

            AdditionalHitBoxes ??= new();
            while (AdditionalHitBoxes.Count < index)
                AdditionalHitBoxes.Add(default);
            AdditionalHitBoxes[index - 1] = new StrikeHitBox
                { Override = true, Center = box.Center, Size = box.Size, Yaw = box.Yaw };
        }

        public int MotionAt(float frame)
        {
            int result = -1;
            int latest = -1;
            for (int i = 0; i < Motions.Count; i++)
            {
                ActionMotion motion = Motions[i];
                if (motion.Clip != null && motion.Frame <= frame && motion.Frame >= latest)
                {
                    latest = motion.Frame;
                    result = i;
                }
            }

            return result;
        }

        public int MotionEnd(int index)
        {
            int start = Motions[index].Frame;
            int end = Length;
            foreach (ActionMotion motion in Motions)
                if (motion.Clip != null && motion.Frame > start && motion.Frame < end)
                    end = motion.Frame;
            return Mathf.Max(start + 1, end);
        }
    }
}
