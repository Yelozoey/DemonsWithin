using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace DemonsWithin
{
    [DisallowMultipleComponent]
    [ExecuteAlways]
    internal sealed class LucyAppearance : MonoBehaviour
    {
        private const string AvatarResource = "DuelAvatars/AvatarSample_M";
        private const string DemonAvatarResource = "DuelAvatars/AvatarSample_B";
        private const string SourceShader = "VRM10/Universal Render Pipeline/MToon10";
        private static readonly int Surface = Shader.PropertyToID("_Surface");
        private static readonly int SurfaceExposure = Shader.PropertyToID("_SurfaceExposure");
        private static readonly int AlphaMode = Shader.PropertyToID("_AlphaMode");
        private static readonly int ShadeColor = Shader.PropertyToID("_ShadeColor");
        private static readonly int UseCourtyardLighting = Shader.PropertyToID("_UseCourtyardLighting");
        private readonly List<RendererBinding> bindings = new();
        private readonly Dictionary<Material, Material> materials = new();

        private enum SurfaceKind { Skin, Hair, HairLining, Iris, Sclera }

        private sealed class RendererBinding
        {
            public SkinnedMeshRenderer Renderer;
            public Material[] OriginalMaterials;
            public Material[] StyledMaterials;
            public Mesh OriginalMesh;
            public Mesh TangentMesh;
        }

        public static void Attach(GameObject source, Animator visual, bool useCourtyardLighting = false)
        {
            bool isDemon = source == Resources.Load<GameObject>(DemonAvatarResource);
            if ((!isDemon && source != Resources.Load<GameObject>(AvatarResource)) ||
                !visual.TryGetComponent<UniVRM10.Vrm10Instance>(out _) ||
                visual.TryGetComponent<LucyAppearance>(out _))
                return;

            Shader shader = Resources.Load<Shader>("LucyAppearance/LucyHairAndSkin");
            if (shader == null || !shader.isSupported)
                return;

            var appearance = visual.gameObject.AddComponent<LucyAppearance>();
            appearance.hideFlags = HideFlags.DontSave;
            Shader courtyard = useCourtyardLighting ? Resources.Load<Shader>("LucyAppearance/CourtyardMToon") : null;
            appearance.Bind(shader, courtyard, isDemon, useCourtyardLighting);
            appearance.Apply(true);
        }

        private void Bind(Shader shader, Shader courtyard, bool isDemon, bool useCourtyardLighting)
        {
            foreach (var renderer in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Mesh originalMesh = renderer.sharedMesh;
                if (originalMesh == null)
                    continue;

                Material[] original = renderer.sharedMaterials;
                Material[] styled = null;
                Mesh tangentMesh = null;
                bool canGenerateTangents = originalMesh.isReadable &&
                    originalMesh.HasVertexAttribute(VertexAttribute.Normal) &&
                    originalMesh.HasVertexAttribute(VertexAttribute.TexCoord0);
                bool hasTangents = originalMesh.HasVertexAttribute(VertexAttribute.Tangent);

                for (int index = 0; index < original.Length; index++)
                {
                    Material source = original[index];
                    SurfaceKind? kind = TryGetSurface(source, out SurfaceKind surface) ? surface : null;
                    if (!kind.HasValue && (courtyard == null || source == null || source.shader.name != SourceShader))
                        continue;
                    if (kind == SurfaceKind.Hair && !hasTangents)
                    {
                        if (!canGenerateTangents)
                            continue;
                        if (tangentMesh == null)
                        {
                            tangentMesh = Instantiate(originalMesh);
                            tangentMesh.name = originalMesh.name + " · Hair Tangents";
                            tangentMesh.hideFlags = HideFlags.DontSave;
                            tangentMesh.RecalculateTangents();
                        }
                    }

                    styled ??= (Material[])original.Clone();
                    styled[index] = GetStyledMaterial(source, shader, courtyard, kind, isDemon, useCourtyardLighting);
                }

                if (styled != null)
                {
                    bindings.Add(new RendererBinding
                    {
                        Renderer = renderer,
                        OriginalMaterials = original,
                        StyledMaterials = styled,
                        OriginalMesh = originalMesh,
                        TangentMesh = tangentMesh
                    });
                }
            }
        }

        private Material GetStyledMaterial(Material source, Shader shader, Shader courtyard, SurfaceKind? kind,
            bool isDemon, bool useCourtyardLighting)
        {
            if (materials.TryGetValue(source, out Material styled))
                return styled;

            bool eye = kind is SurfaceKind.Iris or SurfaceKind.Sclera;
            styled = new Material(source)
            {
                shader = kind.HasValue && !eye ? shader : courtyard != null ? courtyard : source.shader,
                name = source.name + (isDemon ? " · Demon" : " · Lucy"),
                hideFlags = HideFlags.DontSave,
                renderQueue = source.renderQueue
            };
            if (eye)
            {
                float gain = kind == SurfaceKind.Iris ? .76f : .81f;
                styled.color = DimColor(source.color, gain);
                styled.SetColor(ShadeColor, DimColor(source.GetColor(ShadeColor), gain));
            }
            else if (kind is SurfaceKind surface)
            {
                styled.SetFloat(Surface, (float)surface);
                if (useCourtyardLighting)
                    styled.SetFloat(UseCourtyardLighting, 1f);
                if (isDemon)
                    styled.SetFloat(SurfaceExposure, kind == SurfaceKind.Skin ? 1.58f : 1.82f);
            }
            materials.Add(source, styled);
            return styled;
        }

        private static Color DimColor(Color color, float gain) =>
            new(color.r * gain, color.g * gain, color.b * gain, color.a);

        private static bool TryGetSurface(Material source, out SurfaceKind kind)
        {
            kind = SurfaceKind.Skin;
            if (source == null || source.shader.name != SourceShader || !source.HasProperty(AlphaMode))
                return false;

            string name = source.name;
            if (name.Contains("_EyeIris_", StringComparison.OrdinalIgnoreCase))
            {
                kind = SurfaceKind.Iris;
                return true;
            }
            if (name.Contains("_EyeWhite_", StringComparison.OrdinalIgnoreCase))
            {
                kind = SurfaceKind.Sclera;
                return true;
            }
            if (source.GetFloat(AlphaMode) != 1f)
                return false;

            if (name.Contains("_HairBack_", StringComparison.OrdinalIgnoreCase))
                kind = SurfaceKind.HairLining;
            else if (name.Contains("_HAIR_", StringComparison.OrdinalIgnoreCase))
                kind = SurfaceKind.Hair;
            else if (!name.Contains("_SKIN", StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        private void OnEnable() => Apply(true);

        private void OnDisable() => Apply(false);

        private void Apply(bool styled)
        {
            foreach (RendererBinding binding in bindings)
            {
                if (binding.Renderer == null)
                    continue;
                if (binding.TangentMesh != null)
                    binding.Renderer.sharedMesh = styled ? binding.TangentMesh : binding.OriginalMesh;
                binding.Renderer.sharedMaterials = styled ? binding.StyledMaterials : binding.OriginalMaterials;
            }
        }

        private void OnDestroy()
        {
            foreach (Material material in materials.Values)
                Release(material);
            foreach (RendererBinding binding in bindings)
                if (binding.TangentMesh != null)
                    Release(binding.TangentMesh);
        }

        private void Release(UnityEngine.Object asset)
        {
            if (Application.IsPlaying(gameObject))
                Destroy(asset);
            else
                DestroyImmediate(asset);
        }
    }
}
