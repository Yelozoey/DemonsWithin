using System;
using UnityEngine;
using UnityEngine.UI;

namespace DemonsWithin
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class MainMenuVfxLayer : MaskableGraphic
    {
        private const float Width = 1920f;
        private const float Height = 1080f;
        private const float Duration = 8f;
        private const int GlowSegments = 24;
        private static readonly Color Blue = new Color32(93, 211, 244, 255);
        private static readonly Color Red = new Color32(255, 107, 133, 255);
        private static readonly Color BlueCore = new Color32(209, 248, 255, 255);
        private static readonly Color RedCore = new Color32(255, 213, 197, 255);
        private static readonly Vector2[] UnitCircle = CreateCircle();

        [SerializeField, Range(0f, 1.5f)] private float intensity = 1f;
        [SerializeField, Min(0f)] private float playbackSpeed = 1f;

        private enum Kind { Dust, Shard, Streak }

        private struct Particle
        {
            public Vector2 origin;
            public Vector2 delta;
            public float offset;
            public float size;
            public float opacity;
            public float tilt;
            public int frequency;
            public bool warm;
            public Kind kind;
        }

        private Particle[] particles;
        private float seconds;

        public void SetIntensity(float strength)
        {
            intensity = Mathf.Clamp(Valid(strength), 0f, 1.5f);
            SetVerticesDirty();
        }

        public void SetPlaybackSpeed(float speed) => playbackSpeed = Mathf.Max(0f, Valid(speed));

        private static float Valid(float value) =>
            float.IsNaN(value) || float.IsInfinity(value) ? 0f : value;

        protected override void OnEnable()
        {
            raycastTarget = false;
            base.OnEnable();
        }

        private void Update()
        {
            float speed = Mathf.Max(0f, Valid(playbackSpeed));
            if (speed == 0f || intensity == 0f)
                return;
            seconds = Mathf.Repeat(seconds + Time.unscaledDeltaTime * speed, Duration);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (intensity <= 0f)
                return;

            particles ??= CreateParticles();
            var painter = new Painter(mesh, GetPixelAdjustedRect(), intensity);
            DrawGlow(painter);
            foreach (var particle in particles)
                DrawParticle(painter, particle);
            DrawArc(painter, false);
            DrawArc(painter, true);
            DrawClash(painter);
        }

        private void DrawGlow(Painter painter)
        {
            float swell = .65f + .35f * Mathf.Cos(seconds * Mathf.PI * .5f);
            painter.Halo(new Vector2(42, 248), new Vector2(443, 398), Blue, .24f * swell);
            painter.Halo(new Vector2(1888, 269), new Vector2(440, 390), Red, .26f * (1.4f - .4f * swell));
            painter.Halo(new Vector2(66, 1052), new Vector2(346, 199), Blue, .16f * swell);
            painter.Halo(new Vector2(1870, 1029), new Vector2(354, 211), Red, .17f * swell);
        }

        private void DrawParticle(Painter painter, Particle particle)
        {
            float p = Mathf.Repeat(particle.frequency * seconds / Duration + particle.offset, 1f);
            float envelope = Ramp(0f, .16f, p) * (1f - Ramp(.62f, 1f, p));
            if (envelope <= .005f)
                return;

            Vector2 direction = particle.delta.normalized;
            Vector2 position = particle.origin + p * particle.delta;
            position += new Vector2(-direction.y, direction.x) *
                        (9f * Mathf.Sin((p + particle.offset) * Mathf.PI * 2f));
            float scale = particle.size * (.82f + .18f * Mathf.Sin(p * Mathf.PI));
            Color hue = particle.warm ? Red : Blue;
            Color core = particle.warm ? RedCore : BlueCore;
            Vector2 tail = position - direction * scale;
            float alpha = envelope * particle.opacity * Focus(position);
            if (particle.kind == Kind.Streak)
                alpha *= Focus(tail);
            if (alpha <= .007f)
                return;

            if (particle.kind == Kind.Dust)
            {
                painter.Diamond(position, direction, scale * 1.9f, scale, hue, alpha * .26f);
                painter.Diamond(position, direction, scale, scale * .65f, core, alpha);
            }
            else if (particle.kind == Kind.Shard)
            {
                float angle = particle.tilt + p * 2.2f;
                Vector2 axis = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                painter.Diamond(position, axis, scale, scale * .49f, hue, alpha);
                painter.Diamond(position, axis, scale * .74f, scale * .14f, core, alpha * .82f);
            }
            else
            {
                painter.Trail(tail, position, 10.4f, hue, alpha * .22f);
                painter.Trail(tail, position, 3.7f, hue, alpha * .94f);
                painter.Trail(Vector2.Lerp(tail, position, .39f), position, 1.55f, core, alpha);
                painter.Diamond(position, direction, 8.6f, 3.4f, core, alpha);
            }
        }

        private void DrawArc(Painter painter, bool warm)
        {
            float time = Mathf.Repeat(seconds + (warm ? 2.18f : .35f), 4f);
            float alpha = Ramp(.22f, .31f, time) * (1f - Ramp(.38f, .78f, time));
            if (alpha <= .005f)
                return;
            Color hue = warm ? Red : Blue;
            Color core = warm ? RedCore : BlueCore;
            Vector2 origin = warm ? new Vector2(1851, 61) : new Vector2(66, 76);
            Vector2 tip = warm ? new Vector2(1536, 211) : new Vector2(423, 222);
            Vector2 axis = (tip - origin).normalized;
            Vector2 normal = new Vector2(-axis.y, axis.x);
            Vector2 previous = origin;
            for (int i = 1; i <= 9; i++)
            {
                float p = i / 9f;
                Vector2 point = Vector2.Lerp(origin, tip, p) + normal *
                    (Mathf.Sin(p * Mathf.PI) * (i % 2 == 0 ? -21f : 15f));
                float strength = alpha * Mathf.Sin((p * .76f + .07f) * Mathf.PI);
                painter.Segment(previous, point, 10f, hue, strength * .13f);
                painter.Segment(previous, point, 3.7f, hue, strength * .81f);
                painter.Segment(previous, point, 1.5f, core, strength * .71f);
                if (i == 3 || i == 6)
                    painter.Trail(point, point - axis * 27f + normal * (i == 3 ? 17f : -21f),
                        2f, hue, strength * .66f);
                previous = point;
            }
        }

        private void DrawClash(Painter painter)
        {
            float time = Mathf.Repeat(seconds + .68f, 4f);
            if (time < .45f || time > 1.38f)
                return;

            Vector2 center = new Vector2(960f, 521f);
            float impulse = Ramp(.45f, .58f, time) * (1f - Ramp(.60f, .98f, time));
            painter.Halo(center, new Vector2(215, 47), Blue, impulse * .33f);
            painter.Halo(center + new Vector2(28, 2), new Vector2(148, 42), Red, impulse * .29f);
            painter.Trail(center + new Vector2(-220, -18), center, 3.4f, BlueCore, impulse * .78f);
            painter.Trail(center + new Vector2(207, 12), center, 3.4f, RedCore, impulse * .81f);
            painter.Diamond(center, Vector2.right, 35f, 7.6f, BlueCore, impulse * .87f);
            painter.Diamond(center + new Vector2(5, 0), Vector2.up, 17f, 3.6f, RedCore, impulse * .71f);
            for (int i = 0; i < 12; i++)
            {
                float p = Mathf.Clamp01((time - .53f - i % 3 * .037f) / .69f);
                float alpha = Ramp(0f, .14f, p) * (1f - Ramp(.32f, 1f, p));
                float side = i % 2 == 0 ? -1f : 1f;
                Vector2 delta = new Vector2(side * (42f + i * 9f),
                    Mathf.Sin(i * 1.7f) * (14f + i * .95f));
                Vector2 end = center + delta * Mathf.Lerp(.12f, 1f, p);
                Color hue = side < 0f ? BlueCore : RedCore;
                painter.Trail(end - delta.normalized * (18f - 12f * p), end, 2.2f, hue, alpha * .93f);
            }
        }

        private static float Focus(Vector2 position)
        {
            float cover = ScreenZone(position, 326, 615, 456, 704, 42);
            cover = Mathf.Max(cover, ScreenZone(position, 1351, 1639, 456, 703, 42));
            cover = Mathf.Max(cover, ScreenZone(position, 798, 1120, 235, 447, 26));
            cover = Mathf.Max(cover, ScreenZone(position, 752, 1171, 579, 854, 24));
            return 1f - cover;
        }

        private static float ScreenZone(Vector2 p, float left, float right, float top, float bottom, float margin)
        {
            return Ramp(left - margin, left, p.x) * (1f - Ramp(right, right + margin, p.x)) *
                   Ramp(top - margin, top, p.y) * (1f - Ramp(bottom, bottom + margin, p.y));
        }

        private static float Ramp(float min, float max, float value) =>
            Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(min, max, value));

        private static Particle[] CreateParticles()
        {
            var random = new System.Random(61723);
            var items = new Particle[140];
            for (int i = 0; i < items.Length; i++)
            {
                bool warm = i % 2 == 1;
                int slot = i / 2;
                bool bottom = slot % 3 == 0;
                bool outer = slot % 5 == 0;
                Kind kind = slot < 32 ? Kind.Dust : slot < 49 ? Kind.Shard : Kind.Streak;
                float x = outer ? RandomRange(random, -95, 129) : RandomRange(random, -130, 390);
                float y = bottom ? RandomRange(random, 835, 1150) : RandomRange(random, -115, 337);
                float dx = outer ? RandomRange(random, 94, 209) : RandomRange(random, 140, 337);
                float dy = bottom ? RandomRange(random, -146, -67) : RandomRange(random, 69, 186);
                float size;
                float opacity;
                switch (kind)
                {
                    case Kind.Streak:
                        size = RandomRange(random, 50, 157);
                        opacity = RandomRange(random, .68f, 1f);
                        dx *= 1.46f;
                        dy *= 1.2f;
                        break;
                    case Kind.Shard:
                        size = RandomRange(random, 8, 27);
                        opacity = RandomRange(random, .55f, .95f);
                        break;
                    default:
                        size = RandomRange(random, 1.3f, 5f);
                        opacity = RandomRange(random, .18f, .57f);
                        break;
                }
                items[i] = new Particle
                {
                    origin = new Vector2(warm ? Width - x : x, y),
                    delta = new Vector2(warm ? -dx : dx, dy),
                    frequency = kind == Kind.Streak ? 2 + random.Next(2) : 1 + random.Next(2),
                    offset = RandomRange(random, 0, 1),
                    size = size,
                    opacity = opacity,
                    tilt = RandomRange(random, 0, Mathf.PI * 2f),
                    kind = kind,
                    warm = warm
                };
            }
            return items;
        }

        private static float RandomRange(System.Random random, float min, float max) =>
            Mathf.LerpUnclamped(min, max, (float)random.NextDouble());

        private static Vector2[] CreateCircle()
        {
            var points = new Vector2[GlowSegments];
            for (int i = 0; i < points.Length; i++)
            {
                float angle = (float)i / GlowSegments * Mathf.PI * 2f;
                points[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            }
            return points;
        }

        private readonly struct Painter
        {
            private readonly VertexHelper mesh;
            private readonly Rect rect;
            private readonly float intensity;

            public Painter(VertexHelper mesh, Rect rect, float intensity)
            {
                this.mesh = mesh;
                this.rect = rect;
                this.intensity = intensity;
            }

            public void Segment(Vector2 from, Vector2 to, float width, Color color, float alpha)
            {
                Vector2 axis = (to - from).normalized;
                Vector2 normal = new Vector2(-axis.y, axis.x) * (width * .5f);
                int start = mesh.currentVertCount;
                Add(from - normal, color, alpha);
                Add(from + normal, color, alpha);
                Add(to + normal, color, alpha);
                Add(to - normal, color, alpha);
                mesh.AddTriangle(start, start + 1, start + 2);
                mesh.AddTriangle(start, start + 2, start + 3);
            }

            public void Trail(Vector2 from, Vector2 to, float width, Color color, float alpha)
            {
                Vector2 axis = (to - from).normalized;
                Vector2 normal = new Vector2(-axis.y, axis.x) * (width * .5f);
                int start = mesh.currentVertCount;
                Add(from, color, 0f);
                Add(to - normal, color, alpha);
                Add(to + normal, color, alpha);
                mesh.AddTriangle(start, start + 1, start + 2);
            }

            public void Diamond(Vector2 center, Vector2 axis, float length, float width, Color color, float alpha)
            {
                Vector2 along = axis * (length * .5f);
                Vector2 across = new Vector2(-axis.y, axis.x) * (width * .5f);
                int start = mesh.currentVertCount;
                Add(center - along, color, alpha);
                Add(center + across, color, alpha);
                Add(center + along, color, alpha);
                Add(center - across, color, alpha);
                mesh.AddTriangle(start, start + 1, start + 2);
                mesh.AddTriangle(start, start + 2, start + 3);
            }

            public void Halo(Vector2 center, Vector2 radius, Color color, float alpha)
            {
                int start = mesh.currentVertCount;
                Add(center, color, alpha);
                for (int ring = 1; ring <= 4; ring++)
                {
                    float distance = ring * .25f;
                    float fade = (1f - distance) * (1f - distance);
                    foreach (Vector2 point in UnitCircle)
                        Add(center + Vector2.Scale(point, radius) * distance, color, alpha * fade);
                }
                for (int i = 0; i < GlowSegments; i++)
                {
                    int next = (i + 1) % GlowSegments;
                    mesh.AddTriangle(start, start + 1 + i, start + 1 + next);
                    for (int ring = 1; ring < 4; ring++)
                    {
                        int inner = start + 1 + (ring - 1) * GlowSegments;
                        int outer = inner + GlowSegments;
                        mesh.AddTriangle(inner + i, outer + i, outer + next);
                        mesh.AddTriangle(inner + i, outer + next, inner + next);
                    }
                }
            }

            private void Add(Vector2 point, Color color, float alpha)
            {
                color.a = Mathf.Clamp01(alpha * intensity);
                mesh.AddVert(new Vector3(rect.xMin + point.x * rect.width / Width,
                    rect.yMax - point.y * rect.height / Height), color, new Vector2(.5f, .5f));
            }
        }
    }
}

