using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace DemonsWithin
{
    public sealed class BloodMoonCharacterEdgesFeature : ScriptableRendererFeature
    {
        [SerializeField] private Shader compositeShader;

        private Material composite;
        private EdgePass pass;

        public override void Create()
        {
            CoreUtils.Destroy(composite);
            composite = compositeShader != null ? CoreUtils.CreateEngineMaterial(compositeShader) : null;
            pass = new EdgePass { renderPassEvent = RenderPassEvent.AfterRenderingSkybox };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var camera = renderingData.cameraData.camera;
            if (composite == null || camera.cameraType != CameraType.Game || camera.stereoEnabled ||
                !BloodMoonCharacterLook.TryGetCameraLook(camera, out var look))
                return;

            pass.Look = look;
            pass.Composite = composite;
            renderer.EnqueuePass(pass);
        }

        protected override void Dispose(bool disposing) => CoreUtils.Destroy(composite);

        private sealed class EdgePass : ScriptableRenderPass
        {
            private sealed class EdgeData
            {
                public BloodMoonCharacterLook Look;
            }

            private sealed class CompositeData
            {
                public Material Material;
                public TextureHandle Edges;
            }

            public BloodMoonCharacterLook Look;
            public Material Composite;

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                var desc = graph.GetTextureDesc(resources.activeColorTexture);
                desc.name = "Blood Moon character ID and eye depth";
                desc.colorFormat = GraphicsFormat.R16G16_SFloat;
                desc.filterMode = FilterMode.Point;
                desc.wrapMode = TextureWrapMode.Clamp;
                desc.clearBuffer = true;
                desc.clearColor = Color.clear;
                desc.bindTextureMS = false;
                desc.enableRandomWrite = false;
                var edges = graph.CreateTexture(desc);

                using (var builder = graph.AddRasterRenderPass<EdgeData>("Blood Moon character edge data", out var data))
                {
                    data.Look = Look;
                    builder.SetRenderAttachment(edges, 0, AccessFlags.Write);
                    builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                    builder.SetRenderFunc(static (EdgeData data, RasterGraphContext context) =>
                        data.Look.DrawFighters(context.cmd, reflected: false));
                }

                using (var builder = graph.AddRasterRenderPass<CompositeData>("Blood Moon interior lines", out var data))
                {
                    data.Edges = edges;
                    data.Material = Composite;
                    builder.UseTexture(edges);
                    builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                    builder.SetRenderFunc(static (CompositeData data, RasterGraphContext context) =>
                    {
                        Blitter.BlitTexture(context.cmd, data.Edges, new Vector4(1, 1, 0, 0), data.Material, 0);
                    });
                }
            }
        }
    }
}
