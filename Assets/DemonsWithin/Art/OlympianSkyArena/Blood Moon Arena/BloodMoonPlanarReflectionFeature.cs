using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace DemonsWithin
{
    public sealed class BloodMoonPlanarReflectionFeature : ScriptableRendererFeature
    {
        private static readonly int Plane = Shader.PropertyToID("_BloodMoonReflectionPlane");
        private static readonly int Texture = Shader.PropertyToID("_BloodMoonReflectionTexture");

        private ReflectionPass pass;

        public override void Create()
        {
            pass = new ReflectionPass { renderPassEvent = RenderPassEvent.BeforeRenderingOpaques };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            // The Dusk variants share this renderer. Clear the availability for each camera.
            Shader.SetGlobalVector(Plane, Vector4.zero);
            var camera = renderingData.cameraData.camera;
            if (camera.cameraType != CameraType.Game || camera.stereoEnabled ||
                !BloodMoonCharacterLook.TryGetReflectionLook(camera, out var look))
                return;

            pass.Look = look;
            renderer.EnqueuePass(pass);
        }

        private sealed class ReflectionPass : ScriptableRenderPass
        {
            private sealed class PassData
            {
                public BloodMoonCharacterLook Look;
                public Vector4 Plane;
            }

            public BloodMoonCharacterLook Look;

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var camera = frameData.Get<UniversalCameraData>();
                var target = camera.cameraTargetDescriptor;
                int width = Mathf.Max(1, target.width / 2);
                int height = Mathf.Max(1, target.height / 2);
                var color = graph.CreateTexture(new TextureDesc(width, height)
                {
                    name = "Blood Moon reflected fighters",
                    colorFormat = GraphicsFormat.R8G8B8A8_UNorm,
                    filterMode = FilterMode.Bilinear,
                    clearBuffer = true,
                    clearColor = Color.clear
                });
                var depth = graph.CreateTexture(new TextureDesc(width, height)
                {
                    name = "Blood Moon reflection depth",
                    depthBufferBits = DepthBits.Depth16,
                    clearBuffer = true
                });

                using var builder = graph.AddRasterRenderPass<PassData>("Blood Moon planar reflections", out var data);
                data.Look = Look;
                data.Plane = new Vector4(Look.ReflectionHeight, 1, 1f / width, 1f / height);
                builder.SetRenderAttachment(color, 0, AccessFlags.Write);
                builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(color, Texture);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalVector(Plane, data.Plane);
                    // Submit the animated geometry directly so a fighter outside the main frustum
                    // can still be seen in the floor. No gameplay layers or duplicate rigs.
                    data.Look.DrawFighters(context.cmd, reflected: true);
                });
            }
        }
    }
}
