using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Form = DemonsWithin.DuelStyleEffects.Form;
using Object = UnityEngine.Object;

namespace DemonsWithin
{
    // One draw for all ember paths and braziers. Their motion runs in the shader,
    // without particle object churn, gameplay randomness or per-frame mesh uploads.
    internal sealed class DuelStageLight
    {
        private static readonly int Beacons = Shader.PropertyToID("_DuelBraziers");
        private static readonly int Glow = Shader.PropertyToID("_DuelImpactLight");
        private static readonly int Source = Shader.PropertyToID("_DuelImpactPoint");
        private static readonly Vector4[] Off = new Vector4[4];
        private readonly GameObject lights;
        private readonly Material material;
        private readonly Mesh geometry;
        private readonly DuelCameraRig rig;
        private readonly List<MeshRenderer> replaced = new(10);
        private Vector3 tint;
        private float start, duration, energy;
        private bool lit;

        internal DuelStageLight(Transform stage, DuelCameraRig camera)
        {
            rig = camera;
            var shader = Resources.Load<Shader>("DuelEmbers");
            if (shader == null || !shader.isSupported) return;
            lights = new GameObject("Moon | Cinders",typeof(MeshFilter),typeof(MeshRenderer));
            lights.transform.SetParent(stage,false);
            var draw = lights.GetComponent<MeshRenderer>();
            draw.shadowCastingMode = ShadowCastingMode.Off;
            draw.receiveShadows = false;
            draw.reflectionProbeUsage = ReflectionProbeUsage.Off;
            draw.lightProbeUsage = LightProbeUsage.Off;
            draw.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            material = new Material(shader) { name="Cinders and fire" };
            geometry = MakeMesh(stage);
            draw.sharedMaterial = material;
            lights.GetComponent<MeshFilter>().sharedMesh = geometry;
            Clear();
        }

        private Mesh MakeMesh(Transform parent)
        {
            var positions = new List<Vector3>(1400);
            var corners = new List<Vector4>(1400);
            var channels = new List<Vector2>(1400);
            var triangles = new List<int>(2100);
            var random = new System.Random(613428);
            float Next() => (float)random.NextDouble();
            void Card(Vector3 center,float w,float h,int mode)
            {
                int i = positions.Count;
                float seed = Next();
                var point = parent.InverseTransformPoint(center);
                for (int j=0; j<4; j++)
                {
                    positions.Add(point);
                    corners.Add(new Vector4(j==0||j==3 ? -1 : 1,j<2 ? -1 : 1,w,h));
                    channels.Add(new Vector2(mode,seed));
                }
                triangles.Add(i); triangles.Add(i+1); triangles.Add(i+2);
                triangles.Add(i); triangles.Add(i+2); triangles.Add(i+3);
            }

            var torches = new Vector4[4];
            int n = 0;
            foreach(var lamp in Object.FindObjectsByType<MeshRenderer>())
            {
                if (lamp.gameObject.scene != parent.gameObject.scene ||
                    !lamp.enabled || lamp.name != "Amber beacon") continue;
                replaced.Add(lamp);
                var basePoint = lamp.bounds.center - Vector3.up*.05f;
                bool atRing = lamp.transform.parent != null && lamp.transform.parent.name.StartsWith("Terrace beacon",
                    System.StringComparison.Ordinal);
                if (atRing && n<torches.Length) torches[n++] =
                    new Vector4(basePoint.x,basePoint.y+.21f,basePoint.z,1);
                lamp.enabled = false;
                Card(basePoint,.92f,1.16f,1);
                for (int j=0; j<9; j++)
                {
                    float size = .009f+Next()*.021f;
                    Card(basePoint,size,size*(1.43f+Next()*1.5f),2);
                }
            }
            Shader.SetGlobalVectorArray(Beacons,torches);
            for(int i=0; i<192; i++)
            {
                float angle = Next()*Mathf.PI*2;
                float range = Mathf.Lerp(7.9f,16.1f,Next());
                float scale = Mathf.Lerp(.011f,.044f,Next());
                Card(new Vector3(Mathf.Cos(angle)*range,Next()*7.3f,Mathf.Sin(angle)*range),scale,scale*1.47f,0);
            }
            var mesh = new Mesh { name="Moon | Fire and dust" };
            mesh.SetVertices(positions);
            mesh.SetUVs(0,corners);
            mesh.SetUVs(1,channels);
            mesh.SetTriangles(triangles,0);
            var bounds=mesh.bounds;
            bounds.Expand(new Vector3(6,10,6));
            mesh.bounds=bounds;
            mesh.UploadMeshData(true);
            return mesh;
        }

        internal void Strike(Vector3 point, ImpactCue cue, Form style)
        {
            float factor = rig != null ? Mathf.Clamp01(rig.Settings.Impact) : 1;
            if (factor<=.01f) return;
            tint = cue switch
            {
                ImpactCue.Guard => new Vector3(.28f,.66f,1f),
                ImpactCue.Parry or ImpactCue.Mikiri => new Vector3(.35f,.96f,1f),
                ImpactCue.Break => new Vector3(1f,.085f,.033f),
                _ => style switch
                {
                    Form.Snap => new Vector3(.15f,.65f,1f),
                    Form.Spin => new Vector3(.68f,.29f,1f),
                    Form.Sweep => new Vector3(.11f,1f,.61f),
                    _ => new Vector3(1f,.41f,.073f)
                }
            };
            bool strong = cue is ImpactCue.Heavy or ImpactCue.Parry or ImpactCue.Mikiri or ImpactCue.Break;
            start = Time.time;
            duration = strong ? .204f : .142f;
            energy = factor * (strong ? 1.58f : cue == ImpactCue.Guard ? .57f : .95f);
            Shader.SetGlobalVector(Source,point);
            lit = true;
            Tick();
        }

        internal void Tick()
        {
            if (!lit) return;
            float t = (Time.time-start)/duration;
            if (t>=1) { Clear(); return; }
            float tail = 1-t;
            Shader.SetGlobalVector(Glow,tint*(tail*tail*energy));
        }

        internal void Clear()
        {
            lit = false;
            Shader.SetGlobalVector(Glow,Vector4.zero);
        }

        internal void Dispose()
        {
            Clear();
            Shader.SetGlobalVectorArray(Beacons,Off);
            foreach(var lamp in replaced)
                if(lamp != null) lamp.enabled = true;
            Object.Destroy(lights);
            Object.Destroy(material);
            Object.Destroy(geometry);
        }
    }
}
