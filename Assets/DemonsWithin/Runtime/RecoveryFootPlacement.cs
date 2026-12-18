using UnityEngine;

namespace DemonsWithin
{
    internal sealed class RecoveryFootPlacement
    {
        private const float StepSeconds = .16f;
        private readonly Leg left, right;
        private Contact leftContact, rightContact;

        private struct Contact
        {
            private Vector3 previous, anchor, offset;
            private bool valid, planted;

            internal void Release(Leg leg, float delta)
            {
                if (!valid) return;
                planted = false;
                previous = leg.Foot.position;
                offset = Vector3.MoveTowards(offset, Vector3.zero, .9f * delta);
                if (offset.sqrMagnitude < .0000001f) this = default;
                else leg.Place(offset);
            }

            public void Update(Leg leg, float lowest, float delta, float pace)
            {
                Vector3 point = leg.Foot.position;
                float lift = point.y - lowest;
                float travel = Vector3.ProjectOnPlane(point - previous, Vector3.up).magnitude;
                float speed = travel / delta;
                previous = point;
                if (!valid) { valid = true; return; }
                if (travel > .45f) { this = default; return; }
                // Lock only the loaded ankle. Release before toe-off and never pull
                // a swinging leg back to its former support point.
                if (planted && (lift > .042f || speed > Mathf.Max(1.9f, pace * .82f)))
                    planted = false;
                if (!planted && lift < .018f && speed < Mathf.Max(1.25f, pace * .53f))
                {
                    planted = true;
                    anchor = point + offset;
                }
                offset = planted ? Vector3.ClampMagnitude(Vector3.ProjectOnPlane(anchor - point, Vector3.up), .115f)
                    : Vector3.MoveTowards(offset, Vector3.zero, 1.45f * delta);
                leg.Place(offset);
            }
        }

        public void Plant(bool walking, bool leavingStride, float delta, float pace)
        {
            if (leavingStride && left.IsValid && right.IsValid)
            {
                leftContact.Release(left, delta);
                rightContact.Release(right, delta);
                return;
            }
            if (!walking || delta <= 0 || !left.IsValid || !right.IsValid)
            {
                leftContact = rightContact = default;
                return;
            }
            float lowest = Mathf.Min(left.Foot.position.y, right.Foot.position.y);
            leftContact.Update(left, lowest, delta, pace);
            rightContact.Update(right, lowest, delta, pace);
        }
        private Vector3 blockedOffset;
        private float stepStart = -1f;
        private bool leftFirst;

        public RecoveryFootPlacement(Animator animator)
        {
            if (!animator.isHuman)
                return;
            left = new Leg(animator, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot);
            right = new Leg(animator, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot);
        }

        public void AddBlockedOffset(Vector3 offset) => blockedOffset += offset;

        public void Clear()
        {
            blockedOffset = Vector3.zero;
            stepStart = -1f;
        }

        public void Apply(bool fading, float now)
        {
            if (!left.IsValid || !right.IsValid || blockedOffset.sqrMagnitude < .000004f)
                return;

            if (fading)
            {
                left.Place(blockedOffset);
                right.Place(blockedOffset);
                return;
            }

            if (stepStart < 0f)
            {
                stepStart = now;
                leftFirst = Vector3.Dot(left.Foot.position - right.Foot.position, blockedOffset) < 0f;
            }

            float steps = (now - stepStart) / StepSeconds;
            if (steps >= 2f)
            {
                Clear();
                return;
            }

            left.Place(StepOffset(steps - (leftFirst ? 0f : 1f)));
            right.Place(StepOffset(steps - (leftFirst ? 1f : 0f)));
        }

        private Vector3 StepOffset(float progress)
        {
            progress = Mathf.Clamp01(progress);
            float lift = Mathf.Sin(progress * Mathf.PI) * Mathf.Min(.09f, blockedOffset.magnitude * .75f);
            return blockedOffset * (1f - Mathf.SmoothStep(0f, 1f, progress)) + Vector3.up * lift;
        }

        private readonly struct Leg
        {
            private readonly Transform thigh, shin;
            public readonly Transform Foot;
            public bool IsValid => thigh != null && shin != null && Foot != null;

            public Leg(Animator animator, HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones foot)
            {
                thigh = animator.GetBoneTransform(upper);
                shin = animator.GetBoneTransform(lower);
                Foot = animator.GetBoneTransform(foot);
            }

            public void Place(Vector3 offset)
            {
                if (offset.sqrMagnitude < .00000001f)
                    return;

                Vector3 hip = thigh.position;
                Vector3 upper = shin.position - hip;
                Vector3 lower = Foot.position - shin.position;
                Vector3 target = Foot.position + offset - hip;
                float upperLength = upper.magnitude;
                float lowerLength = lower.magnitude;
                float length = Mathf.Clamp(target.magnitude, Mathf.Abs(upperLength - lowerLength) + .0001f,
                    upperLength + lowerLength - .0001f);
                Vector3 direction = target.normalized;
                Vector3 bend = Vector3.ProjectOnPlane(upper, direction).normalized;
                if (bend.sqrMagnitude < .01f)
                    bend = Vector3.ProjectOnPlane(Foot.forward, direction).normalized;
                float along = (upperLength * upperLength - lowerLength * lowerLength + length * length) / (2f * length);
                float height = Mathf.Sqrt(Mathf.Max(0f, upperLength * upperLength - along * along));
                Vector3 knee = direction * along + bend * height;
                Quaternion footRotation = Foot.rotation;
                thigh.rotation = Quaternion.FromToRotation(upper, knee) * thigh.rotation;
                shin.rotation = Quaternion.FromToRotation(Foot.position - shin.position, hip + direction * length - shin.position) * shin.rotation;
                Foot.rotation = footRotation;
            }
        }
    }
}
