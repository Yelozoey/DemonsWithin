using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace DemonsWithin
{
    internal enum ImpactCue { Light, Heavy, Guard, Parry, Mikiri, Break }

    [DefaultExecutionOrder(140)]
    internal sealed partial class DuelCombatEffects : MonoBehaviour
    {
        private enum Effect { Impact, Footwork, DiveWave, Echo, BlinkGhost, BlinkFleck, BlinkTrace, BlinkRing }
        private static readonly int Opacity = Shader.PropertyToID("_Opacity");

        private sealed class Visual
        {
            public Transform Transform;
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public Mesh Snapshot;
            public Effect Kind;
            public Vector3 Position, Scale, Drift;
            public Vector3 ContactAxis;
            public float ContactRadius;
            public float Started, Duration, Strength, Spin;
        }

        private readonly List<Visual> active = new();
        private readonly Stack<Visual> pool = new();
        private MaterialPropertyBlock properties;
        private Camera view;
        private Material graphicMaterial, echoMaterial;
        private Mesh guardMesh, breakMesh;
        private AudioSource impactAudio;
        private AudioClip[] impactSounds;
        private DuelFighter echoSource, lastEchoFighter;
        private int echoesLeft, lastEchoVersion;
        private float nextEcho;

        internal void Bind(Camera camera, DuelFighter player, DuelFighter opponent)
        {
            view = camera;
            impactAudio = gameObject.AddComponent<AudioSource>();
            impactAudio.playOnAwake = false;
            impactSounds = new[]
            {
                ContactSound("Light hit", 155f, .10f, .50f), ContactSound("Heavy hit", 83f, .17f, .65f),
                ContactSound("Guard", 322f, .095f, .28f), ContactSound("Parry", 840f, .14f, .36f),
                ContactSound("Mikiri", 510f, .17f, .49f), ContactSound("Posture break", 115f, .25f, .73f)
            };
            Shader shader = Resources.Load<Shader>("DuelCelEffects");
            if (shader == null || !shader.isSupported)
            {
                Debug.LogError("The duel needs the URP DuelCelEffects shader.", this);
                return;
            }
            properties = new MaterialPropertyBlock();
            graphicMaterial = new Material(shader) { name = "Cel combat shapes", renderQueue = 3030 };
            echoMaterial = new Material(shader) { name = "Cel dodge echoes", renderQueue = 3010 };
            echoMaterial.SetFloat("_TwoTone", 1f);
            echoMaterial.SetFloat("_Cull", (float)CullMode.Back);
            echoMaterial.SetFloat("_WriteDepth", 1f);
            echoMaterial.SetColor("_LightTone", new Color32(125, 246, 231, 255));
            echoMaterial.SetColor("_ShadowTone", new Color32(102, 91, 208, 255));
            guardMesh = CreateShape("Guard sparks", new Vector2[]
                { new(-.88f, 0), new(-.22f, .15f), new(0, .86f), new(.18f, .20f),
                    new(.91f, 0), new(.16f, -.16f), new(0, -.80f), new(-.18f, -.17f) }, .78f, .42f,
                new Color32(24, 63, 91, 255), new Color32(103, 208, 243, 255), new Color32(232, 253, 255, 255));
            breakMesh = CreateBreak();
            BindFootwork(player, opponent);
            BindWind(player, opponent);
            BindBlink(player, opponent);
        }

        internal void Hit(DuelFighter attacker, DuelFighter target, DuelActionAsset move, ImpactCue cue = ImpactCue.Light,
            DuelFighter reference = null, int strikeIndex = 0)
        {
            if (impactAudio != null)
                impactAudio.PlayOneShot(impactSounds[(int)cue], cue == ImpactCue.Guard ? .65f : .88f);
            if (graphicMaterial == null)
                return;

            var capsule = target.GetComponent<CharacterController>();
            Vector3 centre = target.transform.TransformPoint(capsule.center);
            Vector3 scale = target.transform.lossyScale;
            float radius = capsule.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
            float shaft = Mathf.Max(0f, capsule.height * Mathf.Abs(scale.y) * .5f - radius);
            Vector3 strike = attacker.transform.TransformPoint(move.HitBoxForStrike(strikeIndex).Center);
            bool landed = cue is ImpactCue.Light or ImpactCue.Heavy;
            bool foot = move.ResolveWind() is StrikeWind.Kick or StrikeWind.Heel;
            if (landed && TryStrikeLimb(attacker, foot, attacker.transform.forward, out Vector3 limb))
                strike.y = limb.y;
            Vector3 axis = target.transform.up;
            Vector3 nearest = centre + axis * Mathf.Clamp(Vector3.Dot(strike - centre, axis), -shaft, shaft);
            Vector3 towardAttacker = Vector3.ProjectOnPlane(attacker.transform.position - nearest, axis);
            Vector3 radial = Vector3.ProjectOnPlane(strike - nearest, axis);
            if (Vector3.Dot(radial, towardAttacker) <= 0f)
                radial = towardAttacker;
            if (radial.sqrMagnitude < .001f)
                radial = -attacker.transform.forward;
            Vector3 contact = nearest + radial.normalized * radius;
            if (landed)
            {
                PlayRollshadeImpact(attacker, capsule, move, cue, contact);
                return;
            }
            DuelFighter recipient = reference != null ? reference : target;
            bool shattered = cue == ImpactCue.Break;
            if (recipient != target)
            {
                nearest = recipient.transform.position + Vector3.up;
                contact = nearest + towardAttacker.normalized * .12f;
            }
            var visual = Show(Effect.Impact, shattered ? "Posture Shards" : "Guard Sparks",
                shattered ? breakMesh : guardMesh, graphicMaterial, contact, shattered ? .35f : .22f, 1f);
            visual.Scale = Vector3.one * (shattered ? .80f : cue == ImpactCue.Guard ? .35f : .47f);
            visual.ContactAxis = nearest;
            visual.ContactRadius = radius;
            Vector3 swing = view.transform.InverseTransformDirection(attacker.transform.forward);
            visual.Spin = Mathf.Atan2(swing.y, swing.x) * Mathf.Rad2Deg * .20f;
            UpdateVisual(visual, 0f);
        }

        internal void PerfectDodge(DuelFighter fighter)
        {
            if (fighter == lastEchoFighter && fighter.ActionVersion == lastEchoVersion)
                return;
            lastEchoFighter = fighter;
            lastEchoVersion = fighter.ActionVersion;
            echoSource = fighter;
            echoesLeft = 2;
            nextEcho = Time.time;
        }

        internal void Clear()
        {
            if (impactAudio != null)
                impactAudio.Stop();
            echoSource = lastEchoFighter = null;
            ClearFootwork();
            ClearWind();
            foreach (Visual visual in active)
                Recycle(visual);
            active.Clear();
        }

        private void LateUpdate()
        {
            if (graphicMaterial == null)
                return;
            ShowPendingSwings();

            ShowSlide(footworkPlayer, ref playerSlide);
            ShowSlide(footworkOpponent, ref opponentSlide);

            if (echoSource != null && Time.time >= nextEcho)
            {
                CaptureEcho(echoSource, echoesLeft == 2);
                if (--echoesLeft == 0)
                    echoSource = null;
                nextEcho = Time.time + .062f;
            }

            for (int i = active.Count - 1; i >= 0; i--)
            {
                Visual visual = active[i];
                float age = (Time.time - visual.Started) / visual.Duration;
                if (age >= 1f)
                {
                    Recycle(visual);
                    active.RemoveAt(i);
                }
                else
                    UpdateVisual(visual, age);
            }
        }

        private void CaptureEcho(DuelFighter fighter, bool first)
        {
            Vector3 behind = -fighter.DodgeDirection * (first ? .68f : .30f);
            foreach (SkinnedMeshRenderer source in fighter.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!source.enabled || source.sharedMesh == null)
                    continue;

                var visual = Show(Effect.Echo, "Perfect Dodge Afterimage", null, echoMaterial,
                    source.transform.position + behind, first ? .32f : .24f, first ? .88f : .64f);
                visual.Snapshot ??= new Mesh { name = "Baked dodge pose" };
                source.BakeMesh(visual.Snapshot);
                visual.Filter.sharedMesh = visual.Snapshot;
                var materials = new Material[visual.Snapshot.subMeshCount];
                for (int i = 0; i < materials.Length; i++)
                    materials[i] = echoMaterial;
                visual.Renderer.sharedMaterials = materials;
                visual.Transform.SetPositionAndRotation(visual.Position, source.transform.rotation);
                visual.Transform.localScale = source.transform.lossyScale;
            }
        }

        private Visual Show(Effect kind, string name, Mesh mesh, Material material, Vector3 position, float duration, float strength)
        {
            if (!pool.TryPop(out Visual visual))
            {
                var item = new GameObject(name);
                item.transform.SetParent(transform, false);
                var filter = item.AddComponent<MeshFilter>();
                var renderer = item.AddComponent<MeshRenderer>();
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                visual = new Visual { Transform = item.transform, Renderer = renderer, Filter = filter };
            }
            visual.Transform.gameObject.name = name;
            visual.Kind = kind;
            visual.Position = position;
            visual.Started = Time.time;
            visual.Duration = duration;
            visual.Strength = strength;
            visual.Filter.sharedMesh = mesh;
            visual.Renderer.sharedMaterials = new[] { material };
            visual.Transform.gameObject.SetActive(true);
            active.Add(visual);
            return visual;
        }

        private void UpdateVisual(Visual visual, float age)
        {
            float fade = 1f - Mathf.InverseLerp(.40f, 1f, age);
            if (visual.Kind == Effect.Impact)
            {
                float remaining = 1f - Mathf.Clamp01(age / .27f);
                float expansion = 1f - remaining * remaining;
                Transform camera = view.transform;
                Vector3 sight = visual.Position - camera.position;
                float depth = Vector3.Dot(sight, camera.forward);
                // Preserve the projected contact while drawing just ahead of the struck capsule.
                float surface = Vector3.Dot(visual.ContactAxis - camera.position, camera.forward) - visual.ContactRadius;
                float depthRatio = depth > .01f ? Mathf.Clamp01(Mathf.Max(view.nearClipPlane + .02f, surface - .025f) / depth) : 1f;
                visual.Transform.SetPositionAndRotation(camera.position + sight * depthRatio,
                    camera.rotation * Quaternion.Euler(0f, 0f, visual.Spin + age * 12f));
                visual.Transform.localScale = visual.Scale * (depthRatio * Mathf.Lerp(.42f, 1.12f, expansion));
            }
            else if (visual.Kind == Effect.Footwork)
            {
                Vector3 motion = visual.Drift * age;
                motion.y = visual.Drift.y * Mathf.Sin(age * Mathf.PI);
                visual.Transform.position = visual.Position + motion;
                visual.Transform.localScale = visual.Scale * Mathf.Lerp(.84f, 1.12f, age);
                fade = (1f - age) * (1f - .35f * age);
            }
            else if (visual.Kind == Effect.DiveWave)
            {
                float remaining = 1f - age;
                visual.Transform.position = visual.Position;
                visual.Transform.localScale = visual.Scale * (1.16f - .84f * remaining * remaining);
                fade = remaining * remaining;
            }
            properties.Clear();
            if (visual.Kind >= Effect.BlinkGhost)
            {
                UpdateBlinkVisual(visual, age);
                return;
            }
            properties.SetFloat(Opacity, visual.Strength * fade);
            visual.Renderer.SetPropertyBlock(properties);
        }

        private void Recycle(Visual visual)
        {
            if (visual.Transform != null)
                visual.Transform.gameObject.SetActive(false);
            pool.Push(visual);
        }

        private void OnDestroy()
        {
            ReleaseWind();
            ReleaseBlink();
            ReleaseFootwork();
            foreach (Visual visual in active)
                Destroy(visual.Snapshot);
            foreach (Visual visual in pool)
                Destroy(visual.Snapshot);
            Destroy(guardMesh);
            Destroy(breakMesh);
            Destroy(graphicMaterial);
            Destroy(echoMaterial);
            if (impactSounds != null)
                foreach (AudioClip clip in impactSounds)
                    Destroy(clip);
        }

        private static AudioClip ContactSound(string title, float pitch, float duration, float noise)
        {
            const int rate = 24000;
            float[] samples = new float[Mathf.CeilToInt(duration * rate)];
            var random = new System.Random(421);
            for (int i = 0; i < samples.Length; i++)
            {
                float time = i / (float)rate;
                float progress = time / duration;
                float envelope = Mathf.Min(1f, time * 900f) * (1f - progress);
                float phase = Mathf.PI * 2f * pitch * time * (1f - .17f * progress);
                float tone = .65f * Mathf.Sin(phase) + .25f * Mathf.Sin(phase * 2.05f);
                float crack = ((float)random.NextDouble() * 2f - 1f) * Mathf.Exp(-progress * 9f);
                samples[i] = .34f * envelope * envelope * (tone * (1f - noise) + crack * noise);
            }
            var clip = AudioClip.Create(title, samples.Length, 1, rate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private static Mesh CreateBreak()
        {
            var points = new List<Vector3>();
            var colors = new List<Color>();
            var triangles = new List<int>();
            for (int i = 0; i < 9; i++)
            {
                float angle = (i + .25f) * Mathf.PI * 2f / 9f;
                Vector3 axis = new(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
                Vector3 side = new(-axis.y, axis.x, 0f);
                float spread = i % 2 == 0 ? .97f : .74f;
                Vector3[] shard = { axis * (spread + .25f), axis * (spread - .22f) + side * .14f,
                    axis * (spread - .34f) - side * .04f, axis * spread - side * .10f };
                int start = points.Count;
                points.AddRange(shard);
                colors.Add(new Color32(255, 241, 182, 255));
                colors.Add(new Color32(255, 132, 64, 255));
                colors.Add(new Color32(132, 48, 72, 255));
                colors.Add(new Color32(255, 186, 84, 255));
                triangles.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
            }
            var mesh = new Mesh { name = "Posture break shards" };
            mesh.SetVertices(points);
            mesh.SetColors(colors);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        private static Mesh CreateShape(string name, Vector2[] outline, float middle, float core, Color edge, Color body, Color centre)
        {
            var vertices = new List<Vector3>();
            var colors = new List<Color>();
            var triangles = new List<int>();
            AddBand(1f, middle, edge.linear);
            AddBand(middle, core, body.linear);
            AddBand(core, 0f, centre.linear);

            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            return mesh;

            void AddBand(float outer, float inner, Color color)
            {
                for (int i = 0; i < outline.Length; i++)
                {
                    Vector2 a = outline[i], b = outline[(i + 1) % outline.Length];
                    Triangle(a * outer, b * outer, b * inner);
                    if (inner > 0f)
                        Triangle(a * outer, b * inner, a * inner);
                }

                void Triangle(Vector2 a, Vector2 b, Vector2 c)
                {
                    triangles.Add(vertices.Count);
                    triangles.Add(vertices.Count + 1);
                    triangles.Add(vertices.Count + 2);
                    vertices.Add(a);
                    vertices.Add(b);
                    vertices.Add(c);
                    colors.Add(color);
                    colors.Add(color);
                    colors.Add(color);
                }
            }
        }
    }
}
