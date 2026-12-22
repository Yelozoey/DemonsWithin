using UnityEngine;

namespace DemonsWithin
{
    internal sealed class RecoveryFootPlacement
    {
        private const float StepSeconds = .16f;
        private readonly Leg left, right;
        private Contact leftContact, rightContact;
        private float restHeight = float.PositiveInfinity;
        private bool calibrated;
        private bool landed, release;
        private float decay;
        private Vector3 fromLeft, fromRight, releaseRoot;

        // If an action interrupts the plant, keep the first new pose close to
        // the departing ankle. This never postpones the input or moves the motor.
        public void BlendRelease(bool allow, float dt, Vector3 root)
        {
            if (landed)
            {
                landed = false;
                release = true;
                decay = 0f;
                fromLeft = left.Foot.position - root;
                fromRight = right.Foot.position - root;
                releaseRoot = root;
                return;
            }
            if (!release && decay <= 0f) return;
            if (!allow || (root - releaseRoot).sqrMagnitude > .64f)
            {
                release = false;
                decay = 0f;
                return;
            }
            if (release)
            {
                release = false;
                decay = .145f;
            }
            decay = Mathf.Max(0f, decay - dt);
            float weight = Mathf.SmoothStep(0f, 1f, decay / .145f);
            Blend(left, ref fromLeft);
            Blend(right, ref fromRight);

            void Blend(Leg leg, ref Vector3 from)
            {
                // Track the *current* target through its fade, even if the
                // outgoing clip was itself still fading into a stop.
                Vector3 error = from + root - leg.Foot.position;
                leg.Place(Vector3.ClampMagnitude(error * weight, .40f));
                from = leg.Foot.position - root;
            }
        }

        // Measure the avatar in its own idle pose. A capsule's skin width and
        // a retargeted ankle may both differ from the mesh's visual origin.
        public void ObserveIdle(float floor)
        {
            if (calibrated || !left.IsValid || !right.IsValid) return;
            restHeight = Mathf.Min(left.Foot.position.y, right.Foot.position.y) - floor;
            calibrated = true;
        }

        private struct Contact
        {
            private Vector3 previous, anchor, offset;
            private bool valid, planted;
            private Vector3 takeoff;
            private float ankle;
            private bool landing, support;

            internal void Release(Leg leg, float delta)
            {
                if (!valid) return;
                planted = false;
                previous = leg.Foot.position;
                offset = Vector3.MoveTowards(offset, Vector3.zero, .9f * delta);
                if (offset.sqrMagnitude < .0000001f) this = default;
                else leg.Place(offset);
            }

            internal void Land(Leg leg, float delta, float elapsed, bool wasSupport, float ground)
            {
                if (!valid) return;
                if (!landing)
                {
                    takeoff = previous + offset;
                    ankle = takeoff.y;
                    landing = true;
                    support = wasSupport;
                    planted = false;
                }
                previous = leg.Foot.position;
                float age = elapsed + delta;
                float phase = Mathf.InverseLerp(support ? .066f : 0f, support ? .256f : .144f, age);
                var gap = Vector3.ProjectOnPlane(takeoff - previous, Vector3.up);
                if (gap.sqrMagnitude > 2.25f) { this = default; return; }
                // Touch down with the free ankle before transferring the support.
                // The arc is a clearance above the floor, not additive lift
                // on top of an already airborne running pose.
                float stride = Mathf.InverseLerp(.04f, .23f, gap.magnitude);
                float swing = Mathf.InverseLerp(support ? .131f : 0f, support ? .27f : .213f, age);
                float lift = .055f * stride * Mathf.Sin(Mathf.PI * swing);
                float settle = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.205f, .28f, age));
                float height = Mathf.Lerp(ground + lift, previous.y, settle);
                ankle = Mathf.MoveTowards(ankle, height, 2.6f * delta);
                offset = Vector3.ClampMagnitude(gap * (1f - Mathf.SmoothStep(0f, 1f, phase)), .33f);
                leg.Place(offset + Vector3.up * Mathf.Clamp(ankle - previous.y, -.125f, .105f));
                if (settle >= 1f) this = default;
            }

            internal float Height => previous.y + offset.y;

            public void Update(Leg leg, float lowest, float delta, float pace)
            {
                // The separate blend handles the interrupted plant. A new
                // step must not carry the same old offset a second time.
                if (landing) this = default;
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

        public void Plant(bool walking, bool leavingStride, float delta, float pace, float landing, float floor)
        {
            if (leavingStride && left.IsValid && right.IsValid)
            {
                if (landing >= 0f && delta > 0f)
                {
                    landed = landing < .28f;
                    if (!float.IsInfinity(restHeight)) floor += restHeight;
                    else floor = Mathf.Min(left.Foot.position.y, right.Foot.position.y);
                    bool leftSupport = leftContact.Height <= rightContact.Height;
                    leftContact.Land(left, delta, landing, leftSupport, floor);
                    rightContact.Land(right, delta, landing, !leftSupport, floor);
                    return;
                }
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
            // A player may be moving already when the arena opens.
            if (!calibrated) restHeight = Mathf.Min(restHeight, lowest - floor);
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
