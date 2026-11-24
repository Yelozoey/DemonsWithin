using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DemonsWithin
{
    [DefaultExecutionOrder(200)]
    [DisallowMultipleComponent]
    public sealed class BloodMoonCharacterLook : MonoBehaviour
    {
        [SerializeField] private DuelArena duel;
        [SerializeField] private Shader fighterShader;
        [SerializeField] private Collider reflectionFloor;
        [SerializeField] private FighterLighting playerLighting = new()
        {
            key = new Vector3(.54f, .48f, -.64f),
            lit = new Vector3(1.15f, .96f, .93f),
            shadow = new Vector3(1.03f, .76f, .86f),
            rim = new Vector3(-.59f, .29f, .75f),
            rimTint = new Vector3(1.34f, .86f, .78f),
            clothThreshold = .42f
        };

        [SerializeField] private FighterLighting demonLighting = new()
        {
            key = new Vector3(-.59f, .40f, -.70f),
            lit = new Vector3(1.09f, .94f, 1.02f),
            shadow = new Vector3(.77f, .72f, 1.12f),
            rim = new Vector3(.52f, .31f, .79f),
            rimTint = new Vector3(.90f, .78f, 1.30f),
            clothThreshold = .27f
        };

        [Serializable]
        private struct FighterLighting
        {
            public Vector3 key;
            [Tooltip("Linear RGB multipliers for the lit and shaded color bands.")]
            public Vector3 lit;
            public Vector3 shadow;
            public Vector3 rim;
            public Vector3 rimTint;
            [Range(-.5f, .5f)] public float clothThreshold;
        }

        private static readonly int SurfaceKind = Shader.PropertyToID("_SurfaceKind");
        private static readonly int KeyDirection = Shader.PropertyToID("_KeyDirection");
        private static readonly int LitTint = Shader.PropertyToID("_LitTint");
        private static readonly int ShadeTint = Shader.PropertyToID("_ShadeTint");
        private static readonly int RimDirection = Shader.PropertyToID("_RimDirection");
        private static readonly int RimTint = Shader.PropertyToID("_CharacterRimTint");
        private static readonly int ClothThreshold = Shader.PropertyToID("_ClothShadowThreshold");
        private static readonly int SkinLift = Shader.PropertyToID("_SkinLift");
        private static readonly int FaceArt = Shader.PropertyToID("_FaceArt");
        private static readonly int FaceOrigin = Shader.PropertyToID("_FaceOrigin");
        private static readonly int FaceRight = Shader.PropertyToID("_FaceRight");
        private static readonly int FaceUp = Shader.PropertyToID("_FaceUp");
        private static readonly int BumpScale = Shader.PropertyToID("_BumpScale");
        private static readonly int BumpMap = Shader.PropertyToID("_BumpMap");
        private static readonly int CullModeId = Shader.PropertyToID("_M_CullMode");
        private static readonly int ReflectionCull = Shader.PropertyToID("_ReflectionCull");
        private static readonly int EdgeGroup = Shader.PropertyToID("_EdgeGroup");
        private static readonly int TorsoOrigin = Shader.PropertyToID("_TorsoOrigin");
        private static readonly int TorsoAxis = Shader.PropertyToID("_TorsoAxis");

        private readonly List<(SkinnedMeshRenderer renderer, Material[] original, bool updateOffscreen)> bindings = new();
        private readonly List<(SkinnedMeshRenderer renderer, Material material, int submesh, int reflection, int edgeData)> draws = new();
        private static readonly Dictionary<SceneHandle, BloodMoonCharacterLook> SceneLooks = new();

        public float ReflectionHeight => reflectionFloor.bounds.max.y;

        internal static bool TryGetCameraLook(Camera camera, out BloodMoonCharacterLook look)
        {
            return SceneLooks.TryGetValue(camera.gameObject.scene.handle, out look) &&
                look != null && look.isActiveAndEnabled && look.draws.Count > 0;
        }

        internal static bool TryGetReflectionLook(Camera camera, out BloodMoonCharacterLook look)
        {
            return TryGetCameraLook(camera, out look) && look.reflectionFloor != null &&
                camera.transform.position.y > look.ReflectionHeight;
        }

        internal void DrawFighters(RasterCommandBuffer cmd, bool reflected)
        {
            foreach (var (renderer, material, submesh, reflection, edgeData) in draws)
            {
                int shaderPass = reflected ? reflection : edgeData;
                if (shaderPass >= 0 && renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy)
                    cmd.DrawRenderer(renderer, material, submesh, shaderPass);
            }
        }

        private readonly List<Material> ownedMaterials = new();
        private readonly List<(Transform hips, Transform chest, Material material)> cloth = new();
        private readonly List<(Transform head, Transform leftEye, Transform rightEye, float sign, Material material)> faces = new();

        private void Start()
        {
            Style(duel.Player.transform, false);
            Style(duel.Demon.transform, true);
        }

        private void LateUpdate() => RefreshShadingFrames();

        // Also used when the editor poses an actor for a still.
        public void RefreshShadingFrames()
        {
            foreach (var (head, leftEye, rightEye, sign, material) in faces)
            {
                if (head == null || leftEye == null || rightEye == null || material == null)
                    continue;

                Vector3 eyeLine = rightEye.position - leftEye.position;
                float span = Mathf.Max(eyeLine.magnitude, .025f);
                Vector3 right = eyeLine.normalized * sign;
                Vector3 up = Vector3.ProjectOnPlane(head.up, right).normalized;
                Vector3 origin = (leftEye.position + rightEye.position) * .5f;
                material.SetVector(FaceOrigin, new Vector4(origin.x, origin.y, origin.z, 1f / span));
                material.SetVector(FaceRight, new Vector4(right.x, right.y, right.z, 0));
                material.SetVector(FaceUp, new Vector4(up.x, up.y, up.z, 0));
            }

            foreach (var (hips, chest, material) in cloth)
            {
                if (hips == null || chest == null || material == null)
                    continue;

                Vector3 origin = hips.position;
                Vector3 spine = chest.position - origin;
                float length = spine.magnitude;
                if (length < .001f)
                    continue;
                Vector3 axis = spine / length;
                material.SetVector(TorsoOrigin, new Vector4(origin.x, origin.y, origin.z, 1f / length));
                material.SetVector(TorsoAxis, new Vector4(axis.x, axis.y, axis.z, 0));
            }
        }

        // Takes the visible avatar hierarchy after FighterPresentation has selected its model.
        public int Style(Transform avatar, bool demon)
        {
            var styled = new Dictionary<(Material source, bool tangents), Material>();
            var lighting = demon ? demonLighting : playerLighting;
            var pose = avatar.GetComponentInChildren<Animator>();
            int changed = 0;
            foreach (var renderer in avatar.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                var original = renderer.sharedMaterials;
                var replacement = (Material[])original.Clone();
                bool hasTangents = renderer.sharedMesh != null &&
                    renderer.sharedMesh.HasVertexAttribute(VertexAttribute.Tangent);
                bool changedRenderer = false;
                for (int slot = 0; slot < original.Length; slot++)
                {
                    Material source = original[slot];
                    if (source == null || !TrySurface(source, out int kind))
                        continue;
                    var key = (source, hasTangents);
                    if (!styled.TryGetValue(key, out Material material))
                    {
                        material = new Material(source)
                        {
                            name = source.name + " (Blood Moon)",
                            shader = fighterShader,
                            renderQueue = source.renderQueue,
                            hideFlags = HideFlags.DontSave
                        };
                        material.SetVector(KeyDirection, lighting.key);
                        material.SetVector(LitTint, lighting.lit);
                        material.SetVector(ShadeTint, lighting.shadow);
                        material.SetVector(RimDirection, lighting.rim.normalized);
                        material.SetVector(RimTint, lighting.rimTint);
                        material.SetFloat(ClothThreshold, lighting.clothThreshold);
                        material.SetFloat(SurfaceKind, kind);
                        // Reserve zero for background and disjoint ID ranges for each fighter.
                        material.SetFloat(EdgeGroup, kind + (demon ? 9 : 1));
                        var cull = (CullMode)material.GetFloat(CullModeId);
                        material.SetFloat(ReflectionCull, cull switch
                        {
                            CullMode.Back => (float)CullMode.Front,
                            CullMode.Front => (float)CullMode.Back,
                            _ => (float)CullMode.Off
                        });
                        material.SetFloat(SkinLift, demon ? .04f : .015f);
                        if (kind == 0)
                            BindFace(pose, material);
                        if (kind == 4)
                            BindCloth(pose, material);
                        bool useBootNormal = kind == 5 && hasTangents && source.HasProperty(BumpMap) &&
                            source.GetTexture(BumpMap) != null;
                        material.SetFloat(BumpScale, useBootNormal ? .10f : 0);
                        styled.Add(key, material);
                        ownedMaterials.Add(material);
                    }
                    replacement[slot] = material;
                    if (renderer.sharedMesh != null && slot < renderer.sharedMesh.subMeshCount)
                    {
                        int reflection = material.FindPass("Fighter reflection");
                        int edgeData = material.FindPass("Fighter edge data");
                        if (reflection >= 0 || edgeData >= 0)
                            draws.Add((renderer, material, slot, reflection, edgeData));
                    }
                    changedRenderer = true;
                    changed++;
                }
                if (changedRenderer)
                {
                    renderer.sharedMaterials = replacement;
                    bindings.Add((renderer, original, renderer.updateWhenOffscreen));
                    if (reflectionFloor != null)
                        renderer.updateWhenOffscreen = true;
                }
            }
            RefreshShadingFrames();
            if (draws.Count > 0)
                SceneLooks[gameObject.scene.handle] = this;
            return changed;
        }

        private void BindCloth(Animator pose, Material material)
        {
            if (pose == null || !pose.isHuman)
                return;

            Transform hips = pose.GetBoneTransform(HumanBodyBones.Hips);
            Transform chest = pose.GetBoneTransform(HumanBodyBones.UpperChest) ??
                pose.GetBoneTransform(HumanBodyBones.Chest);
            if (hips != null && chest != null)
                cloth.Add((hips, chest, material));
        }

        private void BindFace(Animator pose, Material material)
        {
            if (pose == null || !pose.isHuman)
                return;

            Transform head = pose.GetBoneTransform(HumanBodyBones.Head);
            Transform left = pose.GetBoneTransform(HumanBodyBones.LeftEye);
            Transform right = pose.GetBoneTransform(HumanBodyBones.RightEye);
            if (head == null || left == null || right == null)
                return;

            Vector3 forward = Vector3.Cross(right.position - left.position, head.up);
            float sign = Vector3.Dot(forward, pose.transform.forward) < 0 ? -1 : 1;
            faces.Add((head, left, right, sign, material));
            material.SetFloat(FaceArt, 1);
        }

        private static bool TrySurface(Material material, out int kind)
        {
            string label = material.name;
            string shader = material.shader.name;
            kind = -1;
            if (shader != "VRM10/Universal Render Pipeline/MToon10" && shader != "DemonsWithin/Lucy Hair and Skin")
                return false;
            if (material.renderQueue >= (int)RenderQueue.Transparent)
                return false;

            if (label.Contains("_SKIN", StringComparison.OrdinalIgnoreCase))
                kind = label.Contains("_Face_", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
            else if (label.Contains("_HAIR", StringComparison.OrdinalIgnoreCase))
                kind = label.Contains("_HairBack_", StringComparison.OrdinalIgnoreCase) ? 3 : 2;
            else if (label.Contains("_CLOTH", StringComparison.OrdinalIgnoreCase))
                kind = label.Contains("_Shoes_", StringComparison.OrdinalIgnoreCase) ? 5 : 4;
            return kind >= 0;
        }

        private void OnDestroy()
        {
            var scene = gameObject.scene.handle;
            if (SceneLooks.TryGetValue(scene, out var registered) && registered == this)
                SceneLooks.Remove(scene);
            foreach (var (renderer, original, updateOffscreen) in bindings)
            {
                if (renderer == null)
                    continue;
                renderer.sharedMaterials = original;
                renderer.updateWhenOffscreen = updateOffscreen;
            }

            foreach (Material material in ownedMaterials)
            {
                if (Application.isPlaying)
                    Destroy(material);
                else
                    DestroyImmediate(material);
            }
        }
    }
}
