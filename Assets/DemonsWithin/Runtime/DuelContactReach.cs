using UnityEngine;

namespace DemonsWithin
{
    // Small corrections for retargeted clips. Rotate a two-bone chain without
    // scaling bones or changing the capsule. Retain the animated elbow/knee pole.
    internal sealed class DuelContactReach
    {
        private struct Offset
        {
            internal Transform Bone;
            private Quaternion before, delta;

            internal Offset(Transform bone)
            {
                Bone = bone;
                before = bone.localRotation;
                delta = Quaternion.identity;
            }

            internal void Capture() => delta = Bone.localRotation * Quaternion.Inverse(before);
            internal void Restore() => Bone.localRotation = before;
            internal void Blend(float weight) =>
                Bone.localRotation = Quaternion.Slerp(Quaternion.identity, delta, weight) * Bone.localRotation;
        }

        private Offset upper, lower, tip, back;
        private float remaining;
        private int version;
        private const float ReleaseSeconds = .084f;

        internal bool Land(Animator rig, int actionVersion, DuelContactSurface contact, bool foot, bool rising = false)
        {
            if (contact.Gap < .06f || contact.Gap > .6f) return false;
            bool left = contact.Left;
            var a = rig.GetBoneTransform(foot
                ? left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg
                : left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
            var b = rig.GetBoneTransform(foot
                ? left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg
                : left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
            var c = contact.Joint;
            if (a == null || b == null || c == null ||
                foot && c.position.y - rig.transform.position.y < .27f) return false;

            Vector3 origin = a.position;
            float first = (b.position - origin).magnitude;
            float second = (c.position - b.position).magnitude;
            if (first < .05f || second < .05f) return false;

            Vector3 step = -contact.Normal * Mathf.Min(foot ? .29f : rising ? .245f : .205f, contact.Gap - .015f);
            Vector3 path = c.position + step - origin;
            if (path.sqrMagnitude < .01f) return false;
            Vector3 heading = path.normalized;
            float reach = Mathf.Clamp(path.magnitude, Mathf.Abs(first - second) + .025f, (first + second) * .988f);
            Vector3 plane = Vector3.ProjectOnPlane(b.position - origin, c.position - origin);
            Vector3 bend = Vector3.ProjectOnPlane(plane, heading);
            if (bend.sqrMagnitude < .00001f) return false;
            float along = (first * first + reach * reach - second * second) / (2f * reach);
            float arc = Mathf.Sqrt(Mathf.Max(0f, first * first - along * along));
            Vector3 hinge = origin + heading * along + bend.normalized * arc;
            Vector3 end = origin + heading * reach;

            upper = new Offset(a);
            lower = new Offset(b);
            tip = new Offset(c);
            back = default;
            Vector3 local = c.InverseTransformPoint(contact.Limb);
            Quaternion wrist = c.rotation;
            Aim(a, b.position - origin, hinge - origin, foot ? 21f : 26f);
            Aim(b, c.position - b.position, end - b.position, foot ? 25f : 31f);
            c.rotation = Quaternion.RotateTowards(c.rotation, wrist, 22f);
            // When a target slips across a rising fist, finish the action with
            // the punching shoulder. Rotate above the pelvis only. The planted
            // feet, motor, root samples and already resolved hit do not change.
            if (rising && !foot && contact.Gap > .21f)
            {
                var spine = rig.GetBoneTransform(HumanBodyBones.Spine);
                Vector3 tipPosition = c.TransformPoint(local);
                Vector3 reachTo = contact.Point + contact.Normal * .065f;
                Vector3 remainingGap = reachTo - tipPosition;
                if (spine != null && remainingGap.sqrMagnitude > .075f * .075f)
                {
                    back = new Offset(spine);
                    Vector3 correction = Vector3.ClampMagnitude(remainingGap, .16f);
                    correction.y = Mathf.Clamp(correction.y, -.048f, .048f);
                    Vector3 ray = tipPosition - spine.position;
                    Aim(spine, ray, ray + correction, 12f);
                    if ((c.TransformPoint(local) - reachTo).sqrMagnitude < remainingGap.sqrMagnitude)
                        back.Capture();
                    else
                    {
                        back.Restore();
                        back = default;
                    }
                }
            }
            if ((c.TransformPoint(local) - contact.Point).sqrMagnitude >= (contact.Limb - contact.Point).sqrMagnitude)
            {
                if (back.Bone != null) back.Restore();
                upper.Restore();
                lower.Restore();
                tip.Restore();
                remaining = 0;
                return false;
            }
            upper.Capture();
            lower.Capture();
            tip.Capture();
            remaining = ReleaseSeconds;
            version = actionVersion;
            return true;
        }

        private static void Aim(Transform joint, Vector3 current, Vector3 next, float limit)
        {
            var wanted = Quaternion.FromToRotation(current, next) * joint.rotation;
            joint.rotation = Quaternion.RotateTowards(joint.rotation, wanted, limit);
        }

        internal void Release(int current, float dt)
        {
            if (remaining <= 0f) return;
            if (current != version || upper.Bone == null || lower.Bone == null || tip.Bone == null)
            {
                remaining = 0f;
                return;
            }
            remaining = Mathf.Max(0f, remaining - dt);
            float weight = Mathf.SmoothStep(0, 1, remaining / ReleaseSeconds);
            if (back.Bone != null) back.Blend(weight);
            upper.Blend(weight);
            lower.Blend(weight);
            tip.Blend(weight);
        }
    }
}
