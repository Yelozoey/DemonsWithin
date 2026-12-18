using UnityEngine;

namespace DemonsWithin
{
    // The strike and its render may happen in different callbacks. The recording
    // owns this single-use receipt. Only a matching rendered pose sets seen.
    [System.Serializable]
    public sealed class DuelContactSample
    {
        public bool requested, seen, held;
        public float targetFrame, actualFrame, gapMetres;
        public int probes, activeFrom, activeTo;
        public float gapBefore, chosenFrame;
    }

    // Presentation only. Combat has already resolved against the action's hit box.
    // Choose the point on the animated body closest to the striking hand or shoe.
    internal struct DuelContactSurface
    {
        internal Vector3 Limb, Point, Normal;
        internal bool Left;
        internal float Gap;
        internal Transform Joint;

        internal static bool Find(Animator source, Animator target, bool foot, out DuelContactSurface contact)
        {
            contact = default;
            if (source == null || target == null || !source.isHuman || !target.isHuman) return false;
            var left = source.GetBoneTransform(foot ? HumanBodyBones.LeftFoot : HumanBodyBones.LeftHand);
            var right = source.GetBoneTransform(foot ? HumanBodyBones.RightFoot : HumanBodyBones.RightHand);
            if (left == null || right == null) return false;
            var tipLeft = source.GetBoneTransform(foot ? HumanBodyBones.LeftToes : HumanBodyBones.LeftMiddleProximal);
            var tipRight = source.GetBoneTransform(foot ? HumanBodyBones.RightToes : HumanBodyBones.RightMiddleProximal);
            var a = left.position;
            var b = right.position;
            var c = tipLeft != null ? tipLeft.position : a;
            var d = tipRight != null ? tipRight.position : b;
            var best = new DuelContactSurface { Gap = float.PositiveInfinity };
            var pelvis = target.GetBoneTransform(HumanBodyBones.Hips);
            var spine = target.GetBoneTransform(HumanBodyBones.Spine);
            var chest = target.GetBoneTransform(HumanBodyBones.Chest) ?? spine;
            var head = target.GetBoneTransform(HumanBodyBones.Head);
            var neck = target.GetBoneTransform(HumanBodyBones.Neck) ?? head;
            Segment(pelvis, spine, .16f);
            Segment(spine, chest, .15f);
            Segment(chest, neck, .145f);
            Segment(neck, head, .09f);
            if (head != null)
            {
                Vector3 centre = head.position + head.up * .062f;
                Capsule(centre, centre, .12f);
            }
            Segment(target.GetBoneTransform(HumanBodyBones.LeftUpperLeg),
                target.GetBoneTransform(HumanBodyBones.LeftLowerLeg), .095f);
            Segment(target.GetBoneTransform(HumanBodyBones.RightUpperLeg),
                target.GetBoneTransform(HumanBodyBones.RightLowerLeg), .095f);
            Segment(target.GetBoneTransform(HumanBodyBones.LeftUpperArm),
                target.GetBoneTransform(HumanBodyBones.LeftLowerArm), .066f);
            Segment(target.GetBoneTransform(HumanBodyBones.RightUpperArm),
                target.GetBoneTransform(HumanBodyBones.RightLowerArm), .066f);
            contact = best;
            return best.Joint != null;

            void Segment(Transform start, Transform end, float radius)
            {
                if (start != null && end != null) Capsule(start.position, end.position, radius);
            }

            void Capsule(Vector3 start, Vector3 end, float radius)
            {
                Vector3 path = end - start;
                float inverse = 1f / Mathf.Max(.0001f, path.sqrMagnitude);
                Test(a, true, start, path, inverse, radius);
                Test(b, false, start, path, inverse, radius);
                Test(c, true, start, path, inverse, radius);
                Test(d, false, start, path, inverse, radius);
            }

            void Test(Vector3 tip, bool useLeft, Vector3 start, Vector3 path, float inverse, float radius)
            {
                Vector3 near = start + path * Mathf.Clamp01(Vector3.Dot(tip - start, path) * inverse);
                Vector3 normal = tip - near;
                float distance = normal.magnitude;
                float gap = distance - radius - (foot ? .055f : .05f);
                if (gap >= best.Gap) return;
                normal = distance > .001f ? normal / distance : -source.transform.forward;
                best = new DuelContactSurface
                {
                    Left = useLeft, Joint = useLeft ? left : right, Limb = tip,
                    Normal = normal, Point = near + normal * radius, Gap = gap
                };
            }
        }
    }
}
