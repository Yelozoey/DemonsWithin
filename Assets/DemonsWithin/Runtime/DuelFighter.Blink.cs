using System;
using UnityEngine;

namespace DemonsWithin
{
    [Serializable]
    public sealed class DuelBlinkApproach
    {
        [Min(0)] public int VanishFrame;
        [Min(1)] public int ArriveFrame = 6;
        [Min(1)] public int FollowupBufferFrame = 12;
        [Min(0f)] public float MinRange = 1.55f;
        [Min(0f)] public float MaxRange = 3.35f;
        [Min(0f)] public float FreeDistance = 2.2f;
        [Min(0f)] public float StopDistance = .88f;
        [Min(0f)] public float Cooldown = 2.2f;

        internal Vector2Int Window(DuelActionAsset action)
        {
            int hit = Mathf.Min(action.HitStart, action.Length);
            int arriveLimit = Mathf.Max(1, hit - 1);
            int vanish = Mathf.Clamp(VanishFrame, 0, arriveLimit - 1);
            return new(vanish, Mathf.Clamp(ArriveFrame, vanish + 1, arriveLimit));
        }
    }

    internal enum BlinkCue { Depart, Trace, Arrive }

    public sealed partial class DuelFighter
    {
        private const float BlinkHeightTolerance = .45f;
        private float blinkCooldown;
        private bool blinkObstructed, blinkArrived;
        private Vector3 blinkOrigin, blinkHeading;
        private DuelBlinkApproach activeBlink;
        private DuelFighter blinkTarget;

        public float BlinkCooldownRemaining => blinkCooldown;
        internal bool BlinkHidden { get; private set; }
        internal event Action<DuelFighter, BlinkCue, Vector3> BlinkReached;

        private DuelActionAsset BlinkFollowup =>
            (Loadout.StyleChains != null ? Style?.Ground : null) ?? GetMove(DuelAction.Quick);

        internal bool CanBlinkAt(DuelFighter target, float cooldownLead = 0f, float rangeLead = 0f)
        {
            if (IsAirborne || blinkCooldown > cooldownLead || !ValidBlinkTarget(target) ||
                GetMove(DuelAction.BlinkStrike) is not
                    { Attack: true, Space: ActionSpace.Ground, Blink: { } blink, HitStart: >= 3, Length: >= 3 })
                return false;
            float distance = Planar(target.transform.position - transform.position).magnitude;
            return distance >= blink.MinRange && distance <= blink.MaxRange + rangeLead;
        }

        // Tactical feasibility only. Never change the manual move or its
        // hit test to make a prediction come true.
        internal bool CanIntercept(DuelFighter target) =>
            CanBlinkAt(target) && target.Phase != FighterPhase.Guard &&
            BlinkSeparation(target) <= GetMove(DuelAction.BlinkStrike).Reach;

        // Use only completed ground motion. During the blink the target is
        // reacquired at arrival, then free to move until the first hit frame.
        internal float BlinkSeparation(DuelFighter target)
        {
            Vector3 drift = target.ObservedWalk;
            // Respond promptly to acceleration. A brief dip between footfalls
            // must not make a sprinting target look stationary.
            if (drift.sqrMagnitude > .01f && target.ActualVelocity.sqrMagnitude > drift.sqrMagnitude)
                drift = Vector3.Lerp(drift, target.ActualVelocity, .80f);
            return BlinkSeparation(target, drift);
        }

        internal float BlinkSeparation(DuelFighter target, Vector3 drift)
        {
            var move = GetMove(DuelAction.BlinkStrike);
            if (move == null || move.Blink == null || move.Rate <= 0f) return float.PositiveInfinity;
            var blink = move.Blink;
            float stop = BlinkStopDistance(target, blink);
            float arrive = blink.Window(move).y / (float)move.Rate;
            float contact = (float)move.HitStart / move.Rate;
            Vector3 atPortal = Planar(target.transform.position - transform.position) + drift * arrive;
            float before = Mathf.Max(stop, atPortal.magnitude - (blink.MaxRange - stop));
            return (atPortal.normalized * before + drift * Mathf.Max(0f, contact - arrive)).magnitude;
        }

        private bool ValidBlinkTarget(DuelFighter target) => target != null && !target.IsAirborne &&
            target.Phase != FighterPhase.Down &&
            Mathf.Abs(target.transform.position.y - transform.position.y) <= BlinkHeightTolerance;

        private bool TryStartBlink(DuelFighter target, DuelActionAsset attack, bool targeted, bool playerInput)
        {
            if (IsAirborne || blinkCooldown > 0f ||
                attack is not { Attack: true, Space: ActionSpace.Ground, Blink: not null, HitStart: >= 3, Length: >= 3 } ||
                (!playerInput && !CanBlinkAt(target)))
                return false;
            blinkCooldown = attack.Blink.Cooldown;
            styleChain = false;
            BeginAction(attack, FighterPhase.Windup);
            BeginBlink(attack.Blink, targeted ? target : null);
            return true;
        }

        private void BeginBlink(DuelBlinkApproach blink, DuelFighter target)
        {
            activeBlink = blink;
            blinkTarget = ValidBlinkTarget(target) ? target : null;
            blinkHeading = Planar(transform.forward).normalized;
            if (blink.Window(CurrentAction).x == 0)
                DepartBlink();
        }

        private void ResetBlink()
        {
            activeBlink = null;
            blinkTarget = null;
            BlinkHidden = blinkArrived = blinkObstructed = false;
        }

        private void DepartBlink()
        {
            blinkOrigin = transform.position;
            BlinkReached?.Invoke(this, BlinkCue.Depart, blinkOrigin);
            BlinkHidden = true;
        }

        private float BlinkStopDistance(DuelFighter target, DuelBlinkApproach blink) =>
            Mathf.Max(blink.StopDistance, CapsuleRadius + target.CapsuleRadius + .05f);

        private Vector3 BlinkTravel()
        {
            if (blinkTarget == null)
                return blinkHeading * activeBlink.FreeDistance;
            Vector3 separation = Planar(blinkTarget.transform.position - transform.position);
            float gap = BlinkStopDistance(blinkTarget, activeBlink);
            float maxTravel = Mathf.Max(0f, activeBlink.MaxRange - gap);
            return separation.normalized * Mathf.Clamp(separation.magnitude - gap, 0f, maxTravel);
        }

        private bool HasWallBetween(DuelFighter target)
        {
            Vector3 from = CurrentAction != null
                ? transform.position + Vector3.up * CurrentAction.HitBox.Center.y
                : transform.TransformPoint(motor.center);
            Vector3 to = target.transform.TransformPoint(target.motor.center);
            Vector3 ray = to - from;
            float length = ray.magnitude;
            if (length <= .001f)
                return false;
            foreach (var hit in Physics.RaycastAll(from, ray / length, length, Physics.DefaultRaycastLayers,
                         QueryTriggerInteraction.Ignore))
            {
                if (!hit.transform.IsChildOf(transform) && !hit.transform.IsChildOf(target.transform))
                    return true;
            }
            return false;
        }

        private bool DriveBlink(DuelActionAsset attack, bool targeted, float frame, float next, float delta)
        {
            if (!targeted || !ValidBlinkTarget(blinkTarget))
                blinkTarget = null;
            if (blinkArrived)
                return false;

            var window = activeBlink.Window(attack);
            bool Crosses(int cue) => frame + FrameTolerance < cue && next + FrameTolerance >= cue;
            if (frame < window.x && blinkTarget != null)
            {
                Vector3 direction = Planar(blinkTarget.transform.position - transform.position);
                if (direction.sqrMagnitude > .001f)
                    TurnTowards(direction, delta);
            }
            if (Crosses(window.x))
                DepartBlink();
            if (window.y - window.x > 1 && Crosses(Mathf.Min(window.x + 2, window.y - 1)))
                BlinkReached?.Invoke(this, BlinkCue.Trace, blinkOrigin + BlinkTravel());

            bool arrive = Crosses(window.y);
            Vector3 displacement = arrive ? BlinkTravel() : Vector3.zero;
            Vector3 before = transform.position;
            CollisionFlags contacts = MoveCapsule(displacement, delta);
            if (!arrive)
                return true;

            Vector3 applied = Planar(transform.position - before);
            blinkObstructed = blinkTarget != null &&
                (contacts & CollisionFlags.Sides) != 0 && (displacement - applied).sqrMagnitude > .0064f;
            if (blinkTarget != null)
            {
                Vector3 direction = Planar(blinkTarget.transform.position - transform.position);
                if (direction.sqrMagnitude > .001f)
                    transform.rotation = Quaternion.LookRotation(direction);
            }
            CapturePreviousPose();
            blinkArrived = true;
            BlinkHidden = false;
            BlinkReached?.Invoke(this, BlinkCue.Arrive, transform.position);
            return true;
        }

        private bool CanQueueBlinkFollowup(int frame) =>
            frame >= CurrentAction.Blink.FollowupBufferFrame && frame < CurrentAction.RecoveryCancelWindow.y;

        private bool QueueBlinkFollowup(int frame)
        {
            if (CanQueueBlinkFollowup(frame))
            {
                comboInput = DuelAction.Quick;
                comboInputFrame = frame;
                ReportCombo(ComboFeedback.Buffered, DuelAction.Quick);
            }
            else if (comboInput == DuelAction.None)
                ReportCombo(frame < CurrentAction.Blink.FollowupBufferFrame ? ComboFeedback.TooEarly : ComboFeedback.TooLate,
                    DuelAction.Quick);
            return true;
        }

        private bool TryBlinkFollowup(int frame)
        {
            Vector2Int window = CurrentAction.RecoveryCancelWindow;
            if (frame < window.x)
                return false;
            DuelActionAsset next = BlinkFollowup;
            if (frame >= window.y || next == null || !CanBeginInSpace(next))
            {
                ReportCombo(frame >= window.y ? ComboFeedback.TooLate : ComboFeedback.WrongSpace, comboInput);
                comboInput = DuelAction.None;
                return false;
            }

            int length = ComboLength;
            ReportCombo(ComboFeedback.Branched, comboInput, next);
            styleChain = Loadout.StyleChains != null && Style?.Ground == next;
            BeginAction(next, FighterPhase.Windup);
            ComboLength = length + 1;
            return true;
        }
    }
}
