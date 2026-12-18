using UnityEngine;
using Bone = UnityEngine.HumanBodyBones;

namespace DemonsWithin
{
    [DefaultExecutionOrder(210)]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshRenderer))]
    public sealed class BloodMoonContactShadow : MonoBehaviour
    {
        [SerializeField] private DuelFighter fighter;
        [SerializeField] private Collider floor;

        private static readonly int LeftContact = Shader.PropertyToID("_LeftContact");
        private static readonly int RightContact = Shader.PropertyToID("_RightContact");
        private static readonly int Fallback = Shader.PropertyToID("_Fallback");
        private static readonly int SoleAxes = Shader.PropertyToID("_SoleAxes");
        private static readonly int Axis = Shader.PropertyToID("_CasterAxis");
        private static readonly int Shape = Shader.PropertyToID("_CasterShape");

        // Soft shadow for the key above the moon. Shorten the low sun's projection
        // so aerial play always has a readable point of reference on the floor.
        // Keep in sync with the fixed array count in Blood Moon Contact Shadow.
        private static readonly (Bone From, Bone To, float Width)[] Parts =
        {
            (Bone.Head, Bone.Head, .153f),
            (Bone.Neck, Bone.Hips, .154f),
            (Bone.LeftUpperArm, Bone.RightUpperArm, .092f),
            (Bone.LeftUpperArm, Bone.LeftLowerArm, .06f),
            (Bone.LeftLowerArm, Bone.LeftHand, .052f),
            (Bone.RightUpperArm, Bone.RightLowerArm, .06f),
            (Bone.RightLowerArm, Bone.RightHand, .052f),
            (Bone.LeftUpperLeg, Bone.LeftLowerLeg, .082f),
            (Bone.LeftLowerLeg, Bone.LeftFoot, .064f),
            (Bone.RightUpperLeg, Bone.RightLowerLeg, .082f),
            (Bone.RightLowerLeg, Bone.RightFoot, .064f),
            (Bone.LeftUpperLeg, Bone.RightUpperLeg, .123f)
        };
        private readonly Transform[] joints = new Transform[(int)Bone.LastBone];
        private readonly Vector4[] axes = new Vector4[Parts.Length];
        private readonly Vector4[] shapes = new Vector4[Parts.Length];

        private MeshRenderer shadowMesh;
        private MaterialPropertyBlock block;
        private Animator avatar;
        private Transform leftFoot, rightFoot, leftToes, rightToes;

        private void LateUpdate()
        {
            if (fighter == null || floor == null)
            {
                GetComponent<MeshRenderer>().enabled = false;
                return;
            }

            Animator pose = avatar != null && avatar.isActiveAndEnabled
                ? avatar
                : fighter.GetComponentInChildren<Animator>();
            ApplyPose(pose, fighter.GetRenderPose().position);
        }

        // The arena and posed editor captures use the same sampling and blend.
        public void ApplyPose(Animator pose, Vector3 fighterPosition)
        {
            if (shadowMesh == null)
                shadowMesh = GetComponent<MeshRenderer>();
            block ??= new MaterialPropertyBlock();
            if (avatar != pose)
                ResolveFeet(pose);

            bool hasFeet = leftFoot != null && rightFoot != null;
            Vector4 left = hasFeet ? SampleFoot(leftFoot, leftToes) : Vector4.zero;
            Vector4 right = hasFeet ? SampleFoot(rightFoot, rightToes) : Vector4.zero;
            Vector4 fallback = hasFeet ? Vector4.zero : SampleBody(fighterPosition);
            shadowMesh.enabled = hasFeet || fallback.z > 0;
            if (!shadowMesh.enabled)
                return;

            float ground = floor.Raycast(new Ray(fighterPosition + Vector3.up * .55f, Vector3.down),
                out RaycastHit hit, 2.8f) ? hit.point.y : floor.bounds.max.y;
            PlaceCaster(fighterPosition,ground,hasFeet);
            Vector2 leftAxis = ShoeAxis(leftFoot, leftToes);
            Vector2 rightAxis = ShoeAxis(rightFoot, rightToes);
            block.SetVector(LeftContact, left);
            block.SetVector(RightContact, right);
            block.SetVector(Fallback, fallback);
            block.SetVector(SoleAxes, new Vector4(leftAxis.x, leftAxis.y, rightAxis.x, rightAxis.y));
            shadowMesh.SetPropertyBlock(block);
        }

        private void PlaceCaster(Vector3 position, float ground, bool hasFeet)
        {
            // Tight extents keep fill rate proportional to the caster. Projecting the
            // bones rather than the motor also works during a turn or final collapse.
            var root = new Vector2(position.x, position.z);
            var extent = Vector2.one * .77f;
            Vector2 lower = root - extent, upper = root + extent;
            float size = hasFeet ? Mathf.Clamp(avatar.humanScale,.78f,1.22f) : 1f;
            for (int i=0; i<Parts.Length; i++)
            {
                var (from,to,radius) = Parts[i];
                var a = joints[(int)from];
                var b = joints[(int)to];
                if (!hasFeet || a == null || b == null)
                {
                    shapes[i] = Vector4.zero;
                    continue;
                }
                var p = Project(a.position, ground);
                var q = Project(b.position, ground);
                var v = q-p;
                float h = Mathf.Max(0,(a.position.y+b.position.y)*.5f-ground);
                float spread = .044f + h * .069f;
                float width = radius*size + h*.019f;
                float opacity = .54f/(1f+.78f*h+.15f*h*h);
                // Precompute the reciprocal squared distance and height falloff.
                axes[i] = new Vector4(p.x,p.y,v.x,v.y);
                shapes[i] = new Vector4(1/Mathf.Max(.000001f,v.sqrMagnitude),
                    width-spread*.68f, 1/(spread*1.76f), opacity);
                var padding = Vector2.one*(width+1.12f*spread);
                lower = Vector2.Min(lower, Vector2.Min(p,q)-padding);
                upper = Vector2.Max(upper, Vector2.Max(p,q)+padding);
            }
            block.SetVectorArray(Axis,axes);
            block.SetVectorArray(Shape,shapes);
            var center=(lower+upper)*.5f;
            transform.position = new Vector3(center.x, ground+.027f, center.y);
            // Unity's built-in Plane is ten metres wide.
            transform.localScale = new Vector3((upper.x-lower.x)*.1f,1f,(upper.y-lower.y)*.1f);
        }

        private static Vector2 Project(Vector3 p, float ground)
        {
            float height = Mathf.Max(0,p.y-ground);
            float reach = height/(1+.26f*height);
            return new Vector2(p.x+.31f*reach,p.z-.84f*reach);
        }

        private void ResolveFeet(Animator pose)
        {
            avatar = pose;
            bool human = avatar != null && avatar.isHuman;
            System.Array.Clear(joints,0,joints.Length);
            if (human)
                foreach(var (from,to,_) in Parts)
                {
                    joints[(int)from] = avatar.GetBoneTransform(from);
                    joints[(int)to] = avatar.GetBoneTransform(to);
                }
            leftFoot = human ? avatar.GetBoneTransform(HumanBodyBones.LeftFoot) : null;
            rightFoot = human ? avatar.GetBoneTransform(HumanBodyBones.RightFoot) : null;
            leftToes = human ? avatar.GetBoneTransform(HumanBodyBones.LeftToes) : null;
            rightToes = human ? avatar.GetBoneTransform(HumanBodyBones.RightToes) : null;
        }

        private static Vector2 ShoeAxis(Transform ankle, Transform toes)
        {
            if (ankle == null || toes == null)
                return Vector2.up;
            Vector3 toeDirection = toes.position - ankle.position;
            var acrossFloor = new Vector2(toeDirection.x, toeDirection.z);
            return acrossFloor.sqrMagnitude > .000001f ? acrossFloor.normalized : Vector2.up;
        }

        private Vector4 SampleFoot(Transform ankle, Transform toes)
        {
            Vector3 sole = toes != null ? Vector3.Lerp(ankle.position, toes.position, .52f) : ankle.position;
            float footHeight = toes != null ? Mathf.Min(ankle.position.y, toes.position.y) : ankle.position.y;
            if (!floor.Raycast(new Ray(sole + Vector3.up * .40f, Vector3.down), out RaycastHit hit, 1.55f))
                return Vector4.zero;

            float allowance = avatar.humanScale * (toes != null ? .066f : .113f);
            float lift = Mathf.Max(0f, footHeight - hit.point.y - allowance);
            float fade = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.026f, .16f, lift));
            float radius = Mathf.Lerp(.115f, .134f, 1 - fade) * Mathf.Clamp(avatar.humanScale,.85f,1.45f);
            return new Vector4(hit.point.x, hit.point.z, fade, radius);
        }

        private Vector4 SampleBody(Vector3 position)
        {
            if (!floor.Raycast(new Ray(position + Vector3.up * .4f, Vector3.down), out RaycastHit hit, 1.85f))
                return Vector4.zero;

            float lift = Mathf.InverseLerp(.03f,1.2f,position.y-hit.point.y);
            return new Vector4(hit.point.x, hit.point.z, 1-lift, Mathf.Lerp(.54f,.41f,lift));
        }
    }
}
