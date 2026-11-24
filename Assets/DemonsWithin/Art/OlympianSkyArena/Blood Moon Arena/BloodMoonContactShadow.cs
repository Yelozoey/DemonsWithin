using UnityEngine;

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
            shadowMesh.enabled = left.z > 0 || right.z > 0 || fallback.z > 0;
            if (!shadowMesh.enabled)
                return;

            float ground = floor.Raycast(new Ray(fighterPosition + Vector3.up * .55f, Vector3.down),
                out RaycastHit hit, 2.8f) ? hit.point.y : floor.bounds.max.y;
            transform.position = new Vector3(fighterPosition.x, ground + .032f, fighterPosition.z);
            transform.localScale = new Vector3(.30f, 1f, .30f);
            Vector2 leftAxis = ShoeAxis(leftFoot, leftToes);
            Vector2 rightAxis = ShoeAxis(rightFoot, rightToes);
            block.SetVector(LeftContact, left);
            block.SetVector(RightContact, right);
            block.SetVector(Fallback, fallback);
            block.SetVector(SoleAxes, new Vector4(leftAxis.x, leftAxis.y, rightAxis.x, rightAxis.y));
            shadowMesh.SetPropertyBlock(block);
        }

        private void ResolveFeet(Animator pose)
        {
            avatar = pose;
            bool human = avatar != null && avatar.isHuman;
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
