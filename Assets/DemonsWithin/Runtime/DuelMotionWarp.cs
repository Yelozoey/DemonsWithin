using System;
using UnityEngine;

namespace DemonsWithin
{
    [Serializable]
    public sealed class DuelMotionWarp
    {
        private const float MaxYawSpeed = 180f;
        private const float MaxAirYawSpeed = 105f;
        private const float LockedGroundYawSpeed = 480f;
        private const float ContactFadeDistance = .30f;

        public bool Enabled;
        [Min(0)] public int StartFrame;
        [Min(0)] public int EndFrame;
        [Min(0f)] public float TargetDistance = .95f;
        [Min(0f)] public float AcquireDistance = 3.45f;
        [Range(0f, 90f)] public float FacingAngle = 48f;
        [Min(0f)] public float MaxCorrection = 1.45f;
        public AnimationCurve Curve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
        public bool YawEnabled = true;
        [Min(0)] public int YawStartFrame;
        [Min(0)] public int YawEndFrame;
        [Range(0f, 90f)] public float MaxYawCorrection = 30f;
        public AnimationCurve YawCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        public bool CanWarpYaw => YawEnabled && MaxYawCorrection > 0f;
        public float YawBudget => Mathf.Clamp(MaxYawCorrection, 0f, 90f);

        public Vector2Int Window(DuelActionAsset action) => ClampWindow(action, StartFrame, EndFrame);
        internal float StopDistance(float collisionDistance) => Mathf.Max(TargetDistance, collisionDistance);
        public Vector2Int YawWindow(DuelActionAsset action) => action.TurnWindow;
        internal Vector2Int ConfiguredYawWindow(DuelActionAsset action) => ClampWindow(action, YawStartFrame, YawEndFrame);

        private static Vector2Int ClampWindow(DuelActionAsset action, int start, int endFrame)
        {
            int limit = Mathf.Min(action.HitStart, action.Length);
            int end = endFrame > 0 ? Mathf.Min(endFrame, limit) : limit;
            return new Vector2Int(Mathf.Clamp(start, 0, Mathf.Max(0, end - 1)), end);
        }

        public float YawCorrection(DuelActionAsset action, float frame, float nextFrame, Vector3 position,
            Vector3 forward, Vector3 target, float contactDistance, float rootYaw, ref float remaining,
            bool lockedAim = false)
        {
            Vector2Int window = YawWindow(action);
            float from = Mathf.Max(frame, window.x);
            float to = Mathf.Min(nextFrame, window.y);
            if (!CanWarpYaw || to <= from || remaining <= 0f)
                return 0f;

            Vector3 offset = Vector3.ProjectOnPlane(target - position, Vector3.up);
            float distance = offset.magnitude;
            if (distance <= .001f || !lockedAim && (distance <= contactDistance || distance > AcquireDistance))
                return 0f;

            Vector3 direction = offset / distance;
            Vector3 predictedForward = Quaternion.AngleAxis(rootYaw, Vector3.up) * forward;
            float minDot = Mathf.Cos(FacingAngle * Mathf.Deg2Rad);
            if (!lockedAim && (Vector3.Dot(forward, direction) < minDot || Vector3.Dot(predictedForward, direction) < minDot))
                return 0f;

            float before = Progress(YawCurve, Mathf.InverseLerp(window.x, window.y, from));
            float after = Progress(YawCurve, Mathf.InverseLerp(window.x, window.y, to));
            float slice = Mathf.Max(0f, after - before);
            float contactWeight = Mathf.InverseLerp(contactDistance, contactDistance + ContactFadeDistance, distance);
            float speed = action.Space == ActionSpace.Air ? MaxAirYawSpeed : lockedAim ? LockedGroundYawSpeed : MaxYawSpeed;
            float limit = speed * (to - from) / action.Rate * (lockedAim ? Mathf.Lerp(.55f, 1f, contactWeight) : contactWeight);
            limit = Mathf.Min(limit, lockedAim ? remaining : Mathf.Min(remaining, YawBudget * slice));
            float error = Vector3.SignedAngle(predictedForward, direction, Vector3.up);
            float correction = Mathf.Clamp(error * slice / Mathf.Max(.0001f, 1f - before), -limit, limit);
            remaining -= Mathf.Abs(correction);
            return correction;
        }

        public Vector3 Correction(Vector2Int window, float frame, float nextFrame, Vector3 position,
            Vector3 forward, Vector3 target, float collisionDistance, Vector3 rootDelta, ref float remaining)
        {
            if (!Enabled || window.x >= window.y || frame >= window.y || nextFrame <= window.x || remaining <= 0f)
                return Vector3.zero;

            Vector3 toTarget = Vector3.ProjectOnPlane(target - position, Vector3.up);
            float range = toTarget.magnitude;
            float gap = StopDistance(collisionDistance);
            if (range <= gap || range > AcquireDistance ||
                Vector3.Dot(forward, toTarget / range) < Mathf.Cos(FacingAngle * Mathf.Deg2Rad))
                return Vector3.zero;

            Vector3 predicted = toTarget - Vector3.ProjectOnPlane(rootDelta, Vector3.up);
            float predictedRange = predicted.magnitude;
            if (predictedRange <= gap || Vector3.Dot(toTarget, predicted) <= 0f)
                return Vector3.zero;

            float before = Progress(Curve, Mathf.InverseLerp(window.x, window.y, frame));
            float after = Progress(Curve, Mathf.InverseLerp(window.x, window.y, nextFrame));
            float step = Mathf.Max(0f, after - before);
            float correction = Mathf.Min((predictedRange - gap) * step / Mathf.Max(.0001f, 1f - before), remaining);
            correction = Mathf.Min(correction, MaxCorrection * step);
            remaining -= correction;
            return predicted * (correction / predictedRange);
        }

        private static float Progress(AnimationCurve curve, float fraction)
        {
            if (curve == null || curve.length == 0 || fraction <= 0f || fraction >= 1f)
                return fraction;
            float start = curve.Evaluate(0f);
            float end = curve.Evaluate(1f);
            return end > start + .0001f ? Mathf.Clamp01((curve.Evaluate(fraction) - start) / (end - start)) : fraction;
        }
    }

}
