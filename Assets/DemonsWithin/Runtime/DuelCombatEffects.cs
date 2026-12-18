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
        private static readonly int EchoWash = Shader.PropertyToID("_Wash");

        private sealed class Visual
        {
            public Transform Transform;
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public Mesh Snapshot;
            public Effect Kind;
            public DuelFighter EchoOwner;
            public int EchoVersion;
            public Vector3 Position, Scale, Drift;
            public Vector3 ContactAxis;
            public float ContactRadius;
            public float Started, Duration, Strength, Spin;
        }

        private readonly List<Visual> active = new();
        private readonly List<(DuelFighter Source, DuelFighter Target, DuelActionAsset Move,
            ImpactCue Cue, int Strike, Vector3 Fallback, DuelContactSample Sample)> contacts = new(2);
        private readonly Stack<Visual> pool = new();
        private MaterialPropertyBlock properties;
        private Camera view;
        private Material graphicMaterial, echoMaterial;
        private Mesh guardMesh, breakMesh;
        internal DuelSound Sound { get; private set; }
        private DuelStageLight stage;
        private DuelFighter echoSource, lastEchoFighter;
        private int echoesLeft, lastEchoVersion;
        private float nextEcho;

        internal void Bind(Camera camera, DuelFighter player, DuelFighter opponent)
        {
            view = camera;
            Sound = DuelSound.Create(gameObject, camera);
            Shader shader = Resources.Load<Shader>("DuelCelEffects");
            if (shader == null || !shader.isSupported)
            {
                Debug.LogError("The duel needs the URP DuelCelEffects shader.", this);
                return;
            }
            properties = new MaterialPropertyBlock();
            graphicMaterial = new Material(shader) { name = "Cel combat shapes", renderQueue = 3030 };
            // Draw after the contact brush. A transparent echo writes depth
            // to hide its own back layers, never to mask a later strike.
            echoMaterial = new Material(shader) { name = "Cel dodge echoes", renderQueue = 3028 };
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
            if (FindAnyObjectByType<BloodMoonCharacterLook>() != null)
                stage = new DuelStageLight(transform,camera.GetComponent<DuelCameraRig>());
        }

        internal void Hit(DuelFighter attacker, DuelFighter target, DuelActionAsset move, ImpactCue cue = ImpactCue.Light,
            DuelFighter reference = null, int strikeIndex = 0, DuelContactSample sample = null, bool strikeBreak = false)
        {
            if (graphicMaterial == null)
                return;

            var capsule = target.GetComponent<CharacterController>();
            Vector3 centre = target.transform.TransformPoint(capsule.center);
            Vector3 scale = target.transform.lossyScale;
            float radius = capsule.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
            float shaft = Mathf.Max(0f, capsule.height * Mathf.Abs(scale.y) * .5f - radius);
            Vector3 strike = attacker.transform.TransformPoint(move.HitBoxForStrike(strikeIndex).Center);
            bool landed = cue is ImpactCue.Light or ImpactCue.Heavy || strikeBreak;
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
                // Keep both hits of a trade. Character poses are final after
                // FighterPresentation.LateUpdate, before this component draws.
                if (contacts.Count == 8) contacts.RemoveAt(0);
                contacts.Add((attacker, target, move, cue, strikeIndex, contact, sample));
                return;
            }
            DuelFighter recipient = reference != null ? reference : target;
            if (recipient != target)
            {
                nearest = recipient.transform.position + Vector3.up;
                contact = nearest + towardAttacker.normalized * .12f;
            }
            DefenseImpact(attacker, cue, contact, nearest, radius);
        }

        private void DefenseImpact(DuelFighter attacker, ImpactCue cue, Vector3 contact, Vector3 nearest, float radius)
        {
            bool shattered = cue == ImpactCue.Break;
            stage?.Strike(contact,cue,DuelStyleEffects.Form.Common);
            if (styleEffects != null)
            {
                styleEffects.Defense(cue, contact, nearest, radius, attacker.transform.forward);
                return;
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
            Sound?.Dodge(fighter.transform.position);
            lastEchoFighter = fighter;
            styleEffects?.Emit(DuelStyleEffects.Cue.Perfect, fighter.GetRenderPose().position, fighter.DodgeDirection);
            lastEchoVersion = fighter.ActionVersion;
            echoSource = fighter;
            echoesLeft = 2;
            nextEcho = Time.time;
        }

        internal void Clear()
        {
            stage?.Clear();
            Sound?.Clear();
            echoSource = lastEchoFighter = null;
            ClearFootwork();
            ClearWind();
            foreach (Visual visual in active)
                Recycle(visual);
            active.Clear();
        }

        private void LateUpdate()
        {
            if (graphicMaterial != null) ShowPendingSwings();
            ShowContacts();
            stage?.Tick();
            if (graphicMaterial == null)
                return;

            ShowSlide(footworkPlayer, ref playerSlide);
            ShowSlide(footworkOpponent, ref opponentSlide);
            styleEffects?.Draw();

            if (echoSource != null && !SameDodge(echoSource, lastEchoVersion)) echoSource = null;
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
                if (age >= 1f || visual.Kind == Effect.Echo && !SameDodge(visual.EchoOwner, visual.EchoVersion))
                {
                    Recycle(visual);
                    active.RemoveAt(i);
                }
                else
                    UpdateVisual(visual, age);
            }
        }

        private void ShowContacts()
        {
            foreach (var (source, target, move, cue, strike, fallback, sample) in contacts)
            {
                if (source == null || target == null || move == null) continue;
                Vector3 point = fallback;
                Vector3 origin = fallback;
                bool foot = move.ResolveWind() is StrikeWind.Kick or StrikeWind.Heel;
                var view = source.GetComponent<FighterPresentation>();
                if (move.Action != DuelAction.AirDive &&
                    DuelContactSurface.Find(view?.VisualAnimator,
                        target.GetComponent<FighterPresentation>()?.VisualAnimator, foot, out var body))
                {
                    point = body.Point;
                    origin = body.Limb;
                    if (sample != null && view.TryGetActionFrame(move, out float frame))
                    {
                        sample.seen = true;
                        sample.held = source.ImpactPaused;
                        sample.actualFrame = frame;
                        sample.gapMetres = body.Gap;
                        if (sample.held) view.RecordArc(sample);
                    }
                }
                var capsule = target.GetComponent<CharacterController>();
                if (cue == ImpactCue.Break)
                {
                    // When an unguarded blow breaks posture the shards belong to
                    // that exact contact, even on a high kick or low sweep.
                    Vector3 scale = target.transform.lossyScale;
                    float radius = capsule.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
                    DefenseImpact(source, cue, point, target.transform.TransformPoint(capsule.center), radius);
                    continue;
                }
                stage?.Strike(point, cue, styleEffects?.Resolve(source, move) ?? DuelStyleEffects.Form.Common);
                PlayStrikeImpact(source, capsule, move, cue, point, origin, strike);
            }
            contacts.Clear();
        }

        private static bool SameDodge(DuelFighter fighter, int version) =>
            fighter != null && fighter.Phase == FighterPhase.Dodge && fighter.ActionVersion == version;

        private void CaptureEcho(DuelFighter fighter, bool first)
        {
            // Stay on the path the fighter actually took, even if a wall or
            // the rim of the arena shortened the sidestep.
            Vector3 path = Vector3.ProjectOnPlane(fighter.DodgeOrigin - fighter.GetRenderPose().position, Vector3.up);
            Vector3 behind = Vector3.ClampMagnitude(path * (first ? 1f : .46f), first ? .74f : .43f);
            foreach (SkinnedMeshRenderer source in fighter.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!source.enabled || source.forceRenderingOff || source.sharedMesh == null)
                    continue;

                var visual = Show(Effect.Echo, "Perfect Dodge Afterimage", null, echoMaterial,
                    source.transform.position + behind, first ? .24f : .17f, first ? .46f : .28f);
                visual.EchoOwner = fighter;
                visual.EchoVersion = fighter.ActionVersion;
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
            else if (visual.Kind == Effect.Echo)
                fade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.12f, 1f, age));
            properties.Clear();
            if (visual.Kind >= Effect.BlinkGhost)
            {
                UpdateBlinkVisual(visual, age);
                return;
            }
            if (visual.Kind == Effect.Echo)
                properties.SetFloat(EchoWash, Mathf.SmoothStep(0f, .96f, age));
            properties.SetFloat(Opacity, visual.Strength * fade);
            visual.Renderer.SetPropertyBlock(properties);
        }

        private void Recycle(Visual visual)
        {
            visual.EchoOwner = null;
            if (visual.Transform != null)
                visual.Transform.gameObject.SetActive(false);
            pool.Push(visual);
        }

        private void OnDestroy()
        {
            stage?.Dispose();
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
