using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace DemonsWithin
{
    internal sealed partial class DuelCombatEffects
    {
        private static readonly int Dissolve = Shader.PropertyToID("_Dissolve");
        private DuelFighter blinkPlayer, blinkOpponent;
        private Material blinkGhost, blinkFleck, blinkAccent;
        private Mesh blinkFleckShape, blinkTraceShape, blinkFootRing;

        private void BindBlink(DuelFighter player, DuelFighter opponent)
        {
            Shader shader = Resources.Load<Shader>("DuelBlinkEffects");
            if (shader == null || !shader.isSupported)
                return;

            blinkGhost = new Material(shader) { name = "Blink silhouette", renderQueue = 3015 };
            blinkGhost.SetFloat("_Cutout", 1f);
            blinkGhost.SetFloat("_Cull", (float)CullMode.Back);
            blinkGhost.SetFloat("_WriteDepth", 1f);
            blinkGhost.SetColor("_LightTone", new Color(.35f, .96f, 1.03f));
            blinkGhost.SetColor("_ShadowTone", new Color(.30f, .11f, .64f));
            blinkFleck = new Material(shader) { name = "Blink fragments", renderQueue = 3032 };
            blinkFleck.SetColor("_LightTone", new Color(.68f, .99f, 1.05f));
            blinkFleck.SetColor("_ShadowTone", new Color(.53f, .36f, .88f));
            blinkAccent = new Material(blinkFleck) { name = "Blink highlights" };
            blinkAccent.SetColor("_ShadowTone", new Color(.36f, .89f, 1.04f));

            blinkFleckShape = BlinkQuad("Blink fragment", new(-.68f, 0, 0), new(-.15f, .54f, 0),
                new(.61f, .11f, 0), new(.09f, -.28f, 0));
            blinkTraceShape = BlinkQuad("Blink slash", new(-.50f, -.005f, 0), new(.14f, .032f, 0),
                new(.52f, .058f, 0), new(.24f, .005f, 0));
            blinkFootRing = CreateBlinkRing();
            blinkPlayer = player;
            blinkOpponent = opponent;
            blinkPlayer.BlinkReached += ShowBlink;
            blinkOpponent.BlinkReached += ShowBlink;
        }

        private void ShowBlink(DuelFighter fighter, BlinkCue cue, Vector3 position)
        {
            switch (cue)
            {
                case BlinkCue.Depart:
                    styleEffects?.Emit(DuelStyleEffects.Cue.Depart, position, fighter.transform.forward);
                    CaptureBlinkPose(fighter);
                    ScatterBlinkFlecks(position, fighter.transform.forward, false);
                    break;
                case BlinkCue.Trace:
                    styleEffects?.Emit(DuelStyleEffects.Cue.Trace, fighter.transform.position, position - fighter.transform.position);
                    ShowBlinkTrace(fighter.transform.position, position);
                    break;
                case BlinkCue.Arrive:
                    ScatterBlinkFlecks(position, fighter.transform.forward, true);
                    if (fighter.TryGetSurfaceAt(position, out float surface))
                        position.y = surface;
                    styleEffects?.Emit(DuelStyleEffects.Cue.Arrival, position, fighter.transform.forward);
                    BlinkVisual(Effect.BlinkRing, blinkFootRing, blinkAccent, position + Vector3.up * .037f,
                        Quaternion.identity, Vector3.one, .186f, .63f);
                    break;
            }
        }

        private void CaptureBlinkPose(DuelFighter fighter)
        {
            var animator = fighter.GetComponent<FighterPresentation>()?.VisualAnimator;
            if (!animator)
                return;
            foreach (var source in animator.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!source.enabled || source.forceRenderingOff || source.sharedMesh == null)
                    continue;
                var visual = BlinkVisual(Effect.BlinkGhost, null, blinkGhost, source.transform.position,
                    source.transform.rotation, Vector3.one, .181f, .72f);
                visual.Snapshot ??= new Mesh { name = "Baked blink pose" };
                // The baked VRM pose already has the avatar's world scale.
                source.BakeMesh(visual.Snapshot);
                visual.Filter.sharedMesh = visual.Snapshot;
                var materials = new Material[visual.Snapshot.subMeshCount];
                Array.Fill(materials, blinkGhost);
                visual.Renderer.sharedMaterials = materials;
            }
        }

        private void ScatterBlinkFlecks(Vector3 at, Vector3 heading, bool arrival)
        {
            Transform camera = view.transform;
            int count = arrival ? 14 : 13;
            for (int i = 0; i < count; i++)
            {
                float angle = i * 2.3999632f;
                Vector3 radial = camera.right * Mathf.Cos(angle) + camera.up * Mathf.Sin(angle);
                float size = .034f + i % 4 * .016f;
                Vector3 start = at + Vector3.up * (.52f + i % 6 * .17f) +
                    radial * (.29f + .015f * i) - camera.forward * .12f;
                var visual = BlinkVisual(Effect.BlinkFleck, blinkFleckShape, blinkFleck, start,
                    camera.rotation * Quaternion.Euler(0, 0, angle * 55f), new(size * 1.40f, size * .64f, 1f),
                    .13f + i % 3 * .025f, i % 4 == 0 ? .72f : .52f);
                visual.Drift = (radial * (.7f + .046f * i) - heading * (arrival ? .07f : .65f)) * visual.Duration;
            }
            if (!arrival)
                return;
            for (int i = 0; i < 6; i++)
            {
                float angle = i * Mathf.PI / 3f;
                Vector3 radial = new(Mathf.Cos(angle), 0, Mathf.Sin(angle));
                var visual = BlinkVisual(Effect.BlinkFleck, blinkFleckShape, blinkAccent,
                    at + radial * .26f + Vector3.up * .045f, camera.rotation * Quaternion.Euler(0, 0, 18f + i * 17f),
                    new(.12f, .025f, 1), .17f, .50f);
                visual.Drift = (radial * 1.45f + Vector3.up * .28f) * visual.Duration;
            }
        }

        private void ShowBlinkTrace(Vector3 origin, Vector3 destination)
        {
            Transform camera = view.transform;
            Vector3 travel = camera.InverseTransformDirection(destination - origin);
            float length = new Vector2(travel.x, travel.y).magnitude;
            if (length < .12f)
                return;
            float angle = Mathf.Atan2(travel.y, travel.x) * Mathf.Rad2Deg;
            Vector3 center = (origin + destination) * .5f + Vector3.up * .96f - camera.forward * .22f;
            for (int i = 0; i < 2; i++)
            {
                bool second = i == 1;
                var visual = BlinkVisual(Effect.BlinkTrace, blinkTraceShape, blinkAccent,
                    center - (second ? camera.right * .10f + camera.up * .105f : Vector3.zero),
                    camera.rotation * Quaternion.Euler(0, 0, angle - (second ? 6f : 0f)),
                    new Vector3(length * (second ? .53f : .98f), second ? .67f : .86f, 1f),
                    second ? .076f : .068f, second ? .43f : .62f);
                visual.Drift = (destination - origin).normalized * (.25f * visual.Duration);
            }
        }

        private Visual BlinkVisual(Effect effect, Mesh mesh, Material material, Vector3 position, Quaternion rotation,
            Vector3 scale, float lifetime, float opacity)
        {
            var visual = Show(effect, effect.ToString(), mesh, material, position, lifetime, opacity);
            visual.Scale = scale;
            visual.Drift = Vector3.zero;
            visual.Transform.SetPositionAndRotation(position, rotation);
            UpdateVisual(visual, 0f);
            return visual;
        }

        private void UpdateBlinkVisual(Visual visual, float age)
        {
            visual.Transform.position = visual.Position + visual.Drift * age;
            float scale = visual.Kind switch
            {
                Effect.BlinkRing => 1f + age * .32f,
                Effect.BlinkFleck => 1f - age * .50f,
                _ => 1f
            };
            visual.Transform.localScale = visual.Scale * scale;
            properties.SetFloat(Opacity, visual.Strength * (1f - age) * (1f - age * .4f));
            if (visual.Kind == Effect.BlinkGhost)
                properties.SetFloat(Dissolve, Mathf.Clamp01((age - .04f) / .85f));
            visual.Renderer.SetPropertyBlock(properties);
        }

        private static Mesh BlinkQuad(string title, params Vector3[] points)
        {
            var mesh = new Mesh { name = title, vertices = points, triangles = new[] { 0, 1, 2, 0, 2, 3 } };
            mesh.RecalculateNormals();
            return mesh;
        }

        private static Mesh CreateBlinkRing()
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            for (int arc = 0; arc < 3; arc++)
            {
                int start = vertices.Count;
                for (int i = 0; i <= 10; i++)
                {
                    float t = i / 10f;
                    float angle = arc * Mathf.PI * 2f / 3f + t * (1.30f + .13f * arc);
                    Vector3 radial = new(Mathf.Cos(angle), 0, Mathf.Sin(angle));
                    vertices.Add(radial * .47f);
                    vertices.Add(radial * (.462f - .033f * Mathf.Sin(t * Mathf.PI)));
                    if (i == 0)
                        continue;
                    int a = start + (i - 1) * 2;
                    triangles.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
                }
            }
            var mesh = new Mesh { name = "Blink landing arcs", vertices = vertices.ToArray(), triangles = triangles.ToArray() };
            mesh.RecalculateNormals();
            return mesh;
        }

        private void ReleaseBlink()
        {
            if (blinkPlayer != null)
                blinkPlayer.BlinkReached -= ShowBlink;
            if (blinkOpponent != null)
                blinkOpponent.BlinkReached -= ShowBlink;
            Destroy(blinkGhost);
            Destroy(blinkFleck);
            Destroy(blinkAccent);
            Destroy(blinkFleckShape);
            Destroy(blinkTraceShape);
            Destroy(blinkFootRing);
        }
    }
}
