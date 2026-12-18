using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    internal sealed partial class DuelCombatEffects
    {
        private static readonly Color Stone = ((Color)new Color32(155, 101, 76, 255)).linear;
        private static readonly Color Gold = ((Color)new Color32(223, 171, 108, 255)).linear;
        private static readonly Color Ivory = ((Color)new Color32(252, 225, 175, 255)).linear;

        private struct SlideTrail
        {
            public int Version, Stamps;
            public Vector3 Position;
        }

        private DuelFighter footworkPlayer, footworkOpponent;
        private SlideTrail playerSlide, opponentSlide;
        private Mesh slideStreak, takeoffArc, diveArc, stoneChip;

        private void BindFootwork(DuelFighter player, DuelFighter opponent)
        {
            slideStreak = FootworkMesh("Tapered slide streaks",
                new Vector3[]
                {
                    new(-.25f, 0f, -.72f), new(-.14f, 0f, -.08f), new(-.07f, 0f, .03f), new(-.10f, 0f, -.19f),
                    new(.28f, 0f, -.54f), new(.17f, 0f, -.12f), new(.11f, 0f, -.05f), new(.13f, 0f, -.21f)
                },
                new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 },
                new[] { Stone, Gold, Ivory, Gold, Stone, Gold, Ivory, Gold });
            takeoffArc = CreateFootworkArc("Split takeoff arcs", 3, .53f, .05f, 1.12f);
            diveArc = CreateFootworkArc("Broken impact wave", 6, .62f, .11f, .88f);
            stoneChip = FootworkMesh("Faceted stone chip",
                new Vector3[]
                {
                    new(-.55f, 0f, -.30f), new(.20f, .08f, -.47f), new(.60f, 0f, .10f),
                    new(-.21f, 0f, .46f), new(.06f, .64f, .10f)
                },
                new[] { 0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4, 0, 3, 2, 0, 2, 1 },
                new[] { Stone, Stone, Gold, Gold, Ivory });
            footworkPlayer = player;
            footworkOpponent = opponent;
            footworkPlayer.Jumped += ShowJumpTakeoff;
            footworkOpponent.Jumped += ShowJumpTakeoff;
            footworkPlayer.AirDiveLanded += ShowDiveImpact;
            footworkOpponent.AirDiveLanded += ShowDiveImpact;
            ClearFootwork();
        }

        private void ClearFootwork()
        {
            playerSlide = new SlideTrail { Version = -1 };
            opponentSlide = new SlideTrail { Version = -1 };
        }

        private void ShowSlide(DuelFighter fighter, ref SlideTrail trail)
        {
            if (fighter == null || fighter.Phase != FighterPhase.Dodge)
                return;
            Vector3 ground = fighter.GetRenderPose().position;
            if (!fighter.TryGetSurfaceAt(ground, out ground.y))
                return;
            if (trail.Version != fighter.ActionVersion)
            {
                trail = new SlideTrail { Version = fighter.ActionVersion, Position = ground };
                if (!fighter.IsSliding) styleEffects?.Emit(DuelStyleEffects.Cue.Step, ground, fighter.DodgeDirection);
            }
            if (!fighter.IsSliding) return;
            if ((ground - trail.Position).sqrMagnitude < (trail.Stamps == 0 ? .10f * .10f : .42f * .42f))
                return;

            Vector3 heading = fighter.DodgeDirection;
            if (styleEffects != null)
            {
                styleEffects.Emit(DuelStyleEffects.Cue.Slide, ground, heading);
                trail.Position = ground;
                trail.Stamps++;
                return;
            }
            Quaternion rotation = Quaternion.LookRotation(heading);
            Vector3 edge = rotation * Vector3.right * (trail.Stamps % 2 == 0 ? 1f : -1f);
            Vector3 origin = ground + Vector3.up * .022f - heading * .13f;
            ShowFootwork("Slide streaks", slideStreak, origin, rotation, Vector3.one,
                -heading * .15f, .18f, .9f);
            ShowFootwork("Slide grit", stoneChip, origin + edge * .17f, rotation, Vector3.one * .06f,
                edge * .16f - heading * .33f + Vector3.up * .10f, .20f, .90f);
            trail.Position = ground;
            trail.Stamps++;
        }

        private void ShowJumpTakeoff(Vector3 position, Vector3 heading)
        {
            if (styleEffects != null)
            {
                styleEffects.Emit(DuelStyleEffects.Cue.Jump, position, heading);
                return;
            }
            position += Vector3.up * .024f;
            Quaternion rotation = Quaternion.LookRotation(heading);
            ShowFootwork("Takeoff arcs", takeoffArc, position, rotation, Vector3.one,
                Vector3.zero, .20f, .88f);
            for (int i = 0; i < 4; i++)
            {
                Quaternion scatter = rotation * Quaternion.Euler(0f, 40f + i * 92f, 0f);
                Vector3 outward = scatter * Vector3.forward;
                float size = i % 2 == 0 ? .075f : .05f;
                ShowFootwork("Takeoff grit", stoneChip, position + outward * (.24f + .03f * i), scatter,
                    Vector3.one * size, outward * .27f + Vector3.up * (.12f + .025f * i), .22f, .95f);
            }
        }

        private void ShowDiveImpact(Vector3 position, Vector3 heading)
        {
            if (styleEffects != null)
            {
                styleEffects.Emit(DuelStyleEffects.Cue.Dive, position + heading * .16f, heading);
                return;
            }
            Vector3 origin = position + Vector3.up * .026f + heading * .24f;
            Quaternion rotation = Quaternion.LookRotation(heading);
            ShowFootwork("Dive shockwave", diveArc, origin, rotation, new Vector3(1.86f, 1f, 1.72f),
                Vector3.zero, .32f, .94f, Effect.DiveWave);
            ShowFootwork("Dive inner impact", diveArc, origin + Vector3.up * .013f,
                rotation * Quaternion.Euler(0f, 28f, 0f), new Vector3(1.03f, 1f, .92f),
                Vector3.zero, .18f, .92f, Effect.DiveWave);

            for (int i = 0; i < 10; i++)
            {
                Quaternion scatter = rotation * Quaternion.Euler(0f, i * 137.5f, 0f);
                Vector3 outward = scatter * Vector3.forward;
                float size = .07f + (i % 4) * .026f;
                ShowFootwork("Dive stone fragment", stoneChip, origin + outward * (.19f + (i % 3) * .10f),
                    scatter, Vector3.one * size, outward * (.57f + (i % 4) * .16f) + Vector3.up * (.20f + (i % 3) * .085f),
                    .30f + (i % 4) * .035f, .95f);
            }
        }

        private void ShowFootwork(string name, Mesh mesh, Vector3 origin, Quaternion rotation, Vector3 scale,
            Vector3 drift, float duration, float opacity, Effect effect = Effect.Footwork)
        {
            var visual = Show(effect, name, mesh, graphicMaterial, origin, duration, opacity);
            visual.Scale = scale;
            visual.Drift = drift;
            visual.Transform.rotation = rotation;
            UpdateVisual(visual, 0f);
        }

        private static Mesh CreateFootworkArc(string name, int count, float startRadius, float width, float sweep)
        {
            const int steps = 9;
            var vertices = new List<Vector3>();
            var colors = new List<Color>();
            var triangles = new List<int>();
            for (int arc = 0; arc < count; arc++)
            {
                int start = vertices.Count;
                for (int i = 0; i <= steps; i++)
                {
                    float t = (float)i / steps;
                    float angle = arc * (2f * Mathf.PI / count) + .18f + t * (sweep - .13f * (arc % 3));
                    Vector3 radial = new(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                    float radius = startRadius + t * .09f;
                    vertices.Add(radial * radius);
                    vertices.Add(radial * (radius - width * Mathf.Sin(t * Mathf.PI)));
                    colors.Add(Gold);
                    colors.Add(Ivory);
                    if (i > 0)
                    {
                        int a = start + (i - 1) * 2;
                        triangles.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
                    }
                }
            }
            return FootworkMesh(name, vertices.ToArray(), triangles.ToArray(), colors.ToArray());
        }

        private static Mesh FootworkMesh(string name, Vector3[] vertices, int[] triangles, Color[] colors)
        {
            var mesh = new Mesh { name = name, vertices = vertices, triangles = triangles, colors = colors };
            mesh.RecalculateNormals();
            return mesh;
        }

        private void ReleaseFootwork()
        {
            if (footworkPlayer != null)
            {
                footworkPlayer.Jumped -= ShowJumpTakeoff;
                footworkPlayer.AirDiveLanded -= ShowDiveImpact;
            }
            if (footworkOpponent != null)
            {
                footworkOpponent.Jumped -= ShowJumpTakeoff;
                footworkOpponent.AirDiveLanded -= ShowDiveImpact;
            }
            Destroy(slideStreak);
            Destroy(takeoffArc);
            Destroy(diveArc);
            Destroy(stoneChip);
        }
    }
}
