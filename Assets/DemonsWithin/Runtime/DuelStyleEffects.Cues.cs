using UnityEngine;
using static UnityEngine.Mathf;

namespace DemonsWithin
{
    internal sealed partial class DuelStyleEffects
    {
        internal enum Cue : byte
        {
            None, Guard, Parry, Mikiri, Break, Depart, Trace, Arrival, Perfect, Step, Slide, Jump, Dive,
            Jab, Delayed, Thrust, BlinkFist
        }

        private static readonly Color Azure = new(.025f, .54f, 1.45f);
        private static readonly Color Cyan = new(.24f, 1.72f, 1.87f);
        private static readonly Color Scarlet = new(1.75f, .025f, .07f);
        private static readonly Color Bronze = new(.52f, .15f, .047f);
        private static readonly Color Dust = new(.62f, .36f, .22f);
        private static readonly Color Honey = new(1.8f, .94f, .36f);

        internal void Emit(Cue cue, Vector3 at, Vector3 direction, float scale = 1f, bool contact = false,
            DuelFighter source = null, int strike = 0)
        {
            float life = cue switch
            {
                Cue.Step => .19f, Cue.Slide => .205f, Cue.Jump => .34f, Cue.Dive => .52f,
                Cue.Break => .44f, Cue.Parry => .31f, Cue.Mikiri => .34f, Cue.Guard => .235f,
                Cue.Perfect => .35f, Cue.Trace => .159f, Cue.Arrival => .22f, Cue.Depart => .18f,
                Cue.Delayed => .31f, Cue.Thrust => .26f, _ => .205f
            };
            Vector3 flat = Vector3.ProjectOnPlane(direction, Up).normalized;
            if (flat.sqrMagnitude < .01f) flat = Vector3.forward;
            Add(new Stroke
            {
                Cue = cue, Life = life, Origin = at, Point = at + direction, Size = scale,
                Source = source, Version = source != null ? source.ActionVersion : 0, Strike = strike,
                Forward = flat, Side = Vector3.Cross(Up, flat), Contact = contact
            });
        }

        internal void Defense(ImpactCue cue, Vector3 at, Vector3 axis, float radius, Vector3 direction)
        {
            // Project in front of the struck capsule so the contact is readable from either side.
            var eye = camera.position;
            float depth = Vector3.Dot(at - eye, camera.forward);
            float face = Vector3.Dot(axis - eye, camera.forward) - radius - .055f;
            if (depth > .01f) at = eye + (at - eye) * Clamp01(Max(.10f, face) / depth);
            Emit(cue switch
            {
                ImpactCue.Parry => Cue.Parry, ImpactCue.Mikiri => Cue.Mikiri,
                ImpactCue.Break => Cue.Break, _ => Cue.Guard
            }, at, direction, 1, true);
        }

        private static Cue NeutralCue(DuelActionAsset move) => move.Action switch
        {
            DuelAction.Thrust => Cue.Thrust, DuelAction.Delayed => Cue.Delayed,
            DuelAction.BlinkStrike => Cue.BlinkFist, _ => Cue.Jab
        };

        private void CommonSwing(DuelFighter fighter, Pose pose, Vector3 limb, StrikeWind wind, int strike)
        {
            Vector3 axis = pose.rotation * Vector3.forward;
            float high = wind is StrikeWind.Kick or StrikeWind.Heel ? .67f : 1.04f;
            Vector3 p = pose.position + axis * Clamp(Vector3.Dot(axis, limb - pose.position), .65f, 1.32f);
            p.y = Max(p.y + high, limb.y);
            Emit(NeutralCue(fighter.Move), p, axis, fighter.Move.HeavyImpact ? 1.1f : .92f,
                source: fighter, strike: strike);
        }

        private void CommonContact(DuelFighter actor, DuelActionAsset move, Vector3 point, bool heavy)
            => Emit(NeutralCue(move), point, actor.transform.forward, heavy ? 1.13f : .92f, true);

        private void DrawCue(Stroke s, float t)
        {
            switch (s.Cue)
            {
                case Cue.Guard: case Cue.Parry: case Cue.Mikiri: case Cue.Break: Clash(s, t); break;
                case Cue.Depart: case Cue.Arrival: case Cue.Trace: case Cue.Perfect: PhaseTrail(s, t); break;
                case Cue.Step: case Cue.Slide: case Cue.Jump: case Cue.Dive: Terrain(s, t); break;
                default: Neutral(s, t); break;
            }
        }

        // Dark trailing edge, luminous ridgeline and a wider, feathered penumbra.
        private void Arc(Vector3 center, Vector3 x, Vector3 y, float radius, float width,
            float start, float sweep, Color shade, Color edge, float time)
        {
            if (radius < .002f || Abs(sweep) < .01f) return;
            int steps = Clamp(CeilToInt(Abs(sweep) * 7), 8, 44);
            for (int layer = 0; layer < 3; layer++)
            for (int i = 0; i <= steps; i++)
            {
                float u = (float)i / steps;
                float a = start + sweep * u;
                Vector3 d = x * Cos(a) + y * Sin(a);
                Vector3 tip = center + d * radius;
                float pressure = Sin(PI * u);
                Vector3 w = d * (width * pressure);
                if (layer == 0) Band(i, tip - w * 1.8f, tip + w * 1.8f, Alpha(edge, .19f),
                    Alpha(edge, .04f), u, Radiance);
                else if (layer == 1) Band(i, tip - w, tip, Alpha(shade, .12f), edge, u, .93f, time);
                else Band(i, tip - w * .21f, tip + w * .05f, edge, Alpha(Pearl, edge.a), u);
            }
        }

        private void Beam(Vector3 a, Vector3 b, float width, Color shade, Color bright)
        {
            Vector3 d = b - a;
            Vector3 w = Vector3.Cross(screenZ, d).normalized * width;
            Glow((a + b) * .5f, d * .58f, w * 2.8f, Alpha(bright, .24f));
            Blade(a, b, w, Alpha(shade, 0), shade, bright);
            Blade(a + d * .18f, b, w * .26f, Alpha(bright, .08f), bright, Pearl);
        }

        private void Sparks(Vector3 p, float t, int count, float size, float fall, Color baseColor, Color light)
        {
            for (int i = 0; i < count; i++)
            {
                float h = Scatter(187 + i), k = Scatter(67 + i);
                float a = 2 * PI * k;
                Vector3 d = (screenX * Cos(a) + screenY * Sin(a) - screenZ * (h * .32f)) * (.38f + .72f * h);
                float progress = Clamp01((t - k * .095f) * 1.11f);
                Vector3 q = p + (d * (.15f + Out(progress)) - Up * (progress * progress * fall)) * size;
                float r = (.006f + h * .012f) * (1f - progress) * size;
                Fleck(q, (d - Up * (2f * fall * progress)) * (r * 13), r, baseColor, light);
                if (i % 8 == 0) Glint(q, r * 4, light);
            }
        }

        private void Clash(Stroke s, float t)
        {
            Vector3 p = s.Origin;
            float pop = Out(t * 2.8f);
            float flash = 1 - Clamp01(t * 2.6f);
            bool guard = s.Cue == Cue.Guard, parry = s.Cue == Cue.Parry;
            Color tone = guard ? Azure : parry ? Brass : s.Cue == Cue.Break ? Ember : Scarlet;
            Color light = guard ? Cyan : parry ? Pearl : s.Cue == Cue.Break ? Honey : new Color(2.1f, .43f, .32f);
            float reach = guard ? .53f : parry ? .94f : .84f;
            Halo(p, reach * .66f, Alpha(tone, .42f + .48f * flash));
            Bounce(p, reach * 1.14f, Alpha(tone, .18f + .43f * flash));
            Flare(p, reach * (.34f + .61f * flash), light);
            Sparks(p, t, guard ? 15 : 32, reach, parry ? .1f : .62f, tone, light);
            if (guard)
            {
                // A convex, segmented shield with facets that fold inwards as the hit subsides.
                float r = .16f + .25f * pop - .089f * t;
                Vector3 x = (screenX * .62f + s.Side * .36f);
                if (x.magnitude < .46f) x = screenX * .66f;
                for (int j = 0; j < 6; j++)
                {
                    float a = PI * j / 3f + .24f * t;
                    Vector3 d = x * Cos(a) + screenY * Sin(a);
                    Vector3 e = x * Cos(a + .99f) + screenY * Sin(a + .99f);
                    // A dark bevel separates the guard from a blue ice attack behind it.
                    Band(0, p - screenZ * .11f, p + r * d, Alpha(Glass, .20f), Alpha(Glass, .76f), 0);
                    Band(1, p - screenZ * .11f, p + r * e, Alpha(Glass, .20f), Alpha(Azure, .52f), 1);
                    Band(0, p + r * .90f * d, p + r * 1.09f * d, Glass, Alpha(Glass, .43f), 0);
                    Band(1, p + r * .90f * e, p + r * 1.09f * e, Glass, Alpha(Glass, .43f), 1);
                    Beam(p + r * d, p + r * e, .014f, Blue, Cyan);
                    Glint(p + r * d, .034f * (1 - t), Pearl);
                    Arc(p, x, screenY, r * 1.18f, .054f, a, .86f, Glass, Cyan, t);
                }
                Glint(p, .155f * (1 - t), Pearl);
            }
            else if (parry)
            {
                for (int j = 0; j < 3; j++)
                {
                    float angle = j * PI * 2 / 3f + t * 1.86f;
                    Arc(p, screenX, screenY, .19f + pop * .36f + .18f * t, .077f, angle, 1.89f, Rust, Brass, t);
                    Arc(p, screenX, screenY, .12f + pop * .36f, .031f, -angle, -1.98f, Bronze, Pearl, t);
                }
                Vector3 ray = (screenY + screenX * .38f) * (.96f - .51f * t);
                Beam(p - ray, p + ray, .069f, Ember, Pearl);
                Beam(p - screenX * .68f, p + screenX * .71f, .037f, Brass, Pearl);
            }
            else if (s.Cue == Cue.Mikiri)
            {
                // The two red scythes contract across the line of the intercepted thrust.
                for (int j = -1; j <= 1; j += 2)
                {
                    Vector3 dir = (screenX * .81f + screenY * (.64f * j)) * (.34f + .61f * pop);
                    Beam(p - dir, p + dir, j < 0 ? .11f : .065f, Rust, Scarlet);
                    Arc(p, screenX, screenY * .64f, .83f - .42f * pop, .09f,
                        j * 1.57f + t, 2.76f, Rust, Scarlet, t);
                }
                Glint(p, .23f * (1 - t), light);
            }
            else
            {
                // Broken armor scatters outwards, tumbles edge-on and drops.
                for (int j = 0; j < 17; j++)
                {
                    float a = j * 2.4f, k = Scatter(j);
                    Vector3 d = screenX * Sin(a) + screenY * Cos(a);
                    Vector3 q = p + d * (.16f + (.28f + k * .54f) * Out(t * 1.37f)) - Up * (.59f * t * t);
                    Vector3 h = screenY * Sin(a + t * 4) + screenX * Cos(a + t * 4);
                    Vector3 w = Vector3.Cross(screenZ, h) * ((.04f + .064f * k) * Cos(a + 6 * t));
                    h *= (.08f + .13f * k) * (1 - t * .47f);
                    Blade(q - h, q + h, w, Rust, Ember, Honey);
                    Blade(q + w, q + h, w * .26f, Bronze, Honey, Pearl);
                    if (j % 2 == 0) Beam(p + d * (.77f * t), q, .024f * (1 - t), Rust, Brass);
                }
            }
        }

        private void PhaseTrail(Stroke s, float t)
        {
            bool perfect = s.Cue == Cue.Perfect;
            bool trace = s.Cue == Cue.Trace;
            bool incoming = s.Cue == Cue.Arrival;
            Color edge = perfect ? Foam : Cyan;
            Vector3 floor = s.Origin + Up * .04f;
            Vector3 chest = s.Origin + Up * .98f;
            if (trace || perfect)
            {
                Vector3 start = perfect ? chest - s.Forward * 1.14f : chest;
                Vector3 path = perfect ? s.Forward * 1.42f : s.Point - s.Origin;
                if (path.sqrMagnitude < .01f) return;
                for (int j = 0; j < 5; j++)
                {
                    float h = Scatter(j + 1);
                    for (int layer = 0; layer < 2; layer++)
                    for (int i = 0; i <= 20; i++)
                    {
                        float u = i * .05f, v = Lerp(t * .61f, .77f + .23f * Out(t * 4), u);
                        float angle = v * (perfect ? 3.1f : 5.77f) + j * 2.4f - t * 3.9f;
                        float w = Sin(u * PI);
                        Vector3 offset = Up * (.16f * (j - 2) + Cos(angle) * .18f) + s.Side * (.22f * Sin(angle));
                        Vector3 p = start + path * v + offset * (perfect ? 1 : .35f + .65f * w);
                        Vector3 rim = Vector3.Cross(screenZ, path).normalized * ((.04f + .086f * h) * w);
                        if (rim.sqrMagnitude < .000001f) rim = screenX * (.061f * w);
                        if (layer == 0) Band(i, p - rim, p + rim, Alpha(Plum, .05f), Alpha(Iris, .32f), u, Satin, t);
                        else Band(i, p, p + rim * .21f, Azure, edge, u, .72f, t);
                    }
                }
                for (int i = 0; i < 21; i++)
                {
                    float f = Scatter(i), h = Scatter(i + 23);
                    Vector3 p = start + path * (.15f + .72f * f + .22f * t)
                        + (Up * (h - .5f) + s.Side * (f - .5f)) * (.88f + .61f * t);
                    Fleck(p, s.Forward * (.07f + .21f * h), .011f, Iris, edge);
                }
                if (perfect)
                {
                    Arc(chest, screenX, screenY, .39f + .47f * Out(t), .068f, .48f + 2 * t, 4.86f, Iris, Foam, t);
                    Flare(chest, .44f * (1 - t), edge);
                }
                return;
            }

            float r = incoming ? .76f - .36f * Out(t * 1.9f) : .22f + .51f * Out(t * 1.8f);
            Bounce(chest, .92f, Alpha(Cyan, .15f * (1 - t)));
            Glow(floor, s.Side * r, s.Forward * r, Alpha(Azure, .56f));
            for (int j = 0; j < 4; j++)
            {
                float a = j * PI * .5f + t * (incoming ? -2.32f : 1.09f);
                Arc(floor, s.Side, s.Forward, r, .082f, a, 1.43f, Plum, edge, t);
                Vector3 d = s.Side * Cos(a) + s.Forward * Sin(a);
                Vector3 p = floor + d * r * .76f;
                Beam(p, p + Up * ((.56f + .85f * Scatter(j)) * (1 - t)) - d * .18f, .024f, Iris, edge);
            }
            Flare(chest, incoming ? .49f : .35f, edge);
        }

        private void Terrain(Stroke s, float t)
        {
            bool dive = s.Cue == Cue.Dive, jump = s.Cue == Cue.Jump;
            Vector3 p = s.Origin + Up * .028f;
            float rush = Out(t * 1.64f);
            if (!dive && !jump)
            {
                bool slide = s.Cue == Cue.Slide;
                for (int j = -1; j <= 1; j += 2)
                {
                    Vector3 at = p + s.Side * (j * (.085f + .13f * t));
                    Vector3 d = s.Forward * (slide ? .91f : .56f);
                    Beam(at - d * (.62f + .61f * t), at + d * .15f, slide ? .028f : .014f, Bronze, Honey);
                    Mist(at - d * .23f + Up * (.025f + .127f * t), d * .52f, .16f, Alpha(Dust, .52f), t + j);
                    for (int i = 0; i < 5; i++)
                    {
                        float f = Scatter(i + (j + 1) * 5);
                        Vector3 q = at - d * (rush * f) + Up * ((.03f + f * .13f) * Sin(t * PI));
                        Fleck(q, -d * .11f, .013f * (1 - t), Bronze, Honey);
                    }
                }
                return;
            }
            float scale = dive ? 1.0f : .5f;
            float radius = (.16f + 1.34f * rush + .19f * t) * scale;
            Glow(p, s.Side * radius, s.Forward * radius, Alpha(Honey, dive ? .47f : .22f));
            if (dive)
            {
                Bounce(p + Up * .22f, 1.26f, Alpha(Honey, .47f * (1 - t)));
                Flare(p + Up * .12f, 1.14f * (1 - t), Pearl);
            }
            int sectors = dive ? 7 : 4;
            for (int j = 0; j < sectors; j++)
            {
                float step = 2 * PI / sectors, a = j * step + .41f;
                Arc(p, s.Forward, s.Side, radius, dive ? .143f : .065f, a + t * .32f, step * .92f, Bronze, Honey, t);
                if (dive)
                    Arc(p, s.Forward, s.Side, radius * .79f, .038f, a - t, step * .81f, Rust, Pearl, t);
                Vector3 d = s.Forward * Cos(a) + s.Side * Sin(a);
                Mist(p + d * radius * .78f + Up * ((.11f + t * .19f) * scale),
                    (screenX + d) * (.42f * scale), .38f * scale, Alpha(Dust, dive ? .79f : .53f), t * .61f + j);
                if (!dive) continue;
                // Short branches of light fade in place behind the expanding shock front.
                Vector3 root = p + d * .14f;
                Vector3 tangent = Vector3.Cross(Up, d);
                for (int k = 1; k <= 4; k++)
                {
                    Vector3 end = p + d * (.14f + k * .32f * rush) + tangent * ((Scatter(j * 5 + k) - .5f) * .29f);
                    Beam(root, end, .026f * (1 - t), Rust, Brass);
                    root = end;
                }
            }
            for (int j = 0; j < (dive ? 39 : 17); j++)
            {
                float a = j * 2.4f;
                float f = Scatter(81 + j), h = Scatter(91 + j);
                Vector3 d = s.Forward * Cos(a) + s.Side * Sin(a);
                float flight = Clamp01(t * (.94f + .56f * h));
                Vector3 q = p + (d * (.19f + rush * (1.25f * f + .35f))
                    + Up * (flight * (1 - flight) * (1.0f + 2.41f * h))) * scale;
                float r = (.024f + f * .073f) * scale * (1 - t * .71f);
                if (j % 3 == 0)
                {
                    Vector3 x = (screenX * Sin(a + t * 9) + screenY * Cos(a + t * 9)) * r;
                    Vector3 y = Vector3.Cross(screenZ, x);
                    Blade(q - x, q + x, y * .74f, Rust, Bronze, Dust);
                    Blade(q + y * .72f, q + x, x * .23f, Bronze, Honey, Pearl);
                }
                else Fleck(q, (d + Up * (1 - flight * 2)) * .14f, r * .19f, Bronze, Honey);
            }
        }

        private void Neutral(Stroke s, float t)
        {
            bool blink = s.Cue == Cue.BlinkFist, thrust = s.Cue == Cue.Thrust, heavy = s.Cue == Cue.Delayed;
            Color shade = blink ? Iris : thrust ? Rust : Bronze;
            Color light = blink ? Cyan : thrust ? Scarlet : Honey;
            Vector3 p = s.Origin;
            float rush = Out(t * 2.68f);
            if (s.Contact)
            {
                p -= screenZ * .12f;
                Flare(p, .56f * s.Size * (1 - t), Pearl);
                Halo(p, .38f * s.Size, Alpha(light, .72f));
                Sparks(p, t, heavy ? 35 : 23, s.Size * .74f, .59f, light, Pearl);
                Bounce(p, .69f, Alpha(light, .36f * (1 - t)));
                return;
            }
            Vector3 f = s.Forward;
            Vector3 tip = p + f * (.14f * rush + (thrust ? .45f : 0f));
            float radius = (heavy ? .45f : thrust ? .17f : .27f) * (.56f + .73f * rush);
            Halo(tip, radius * 1.4f, Alpha(light, .49f));
            if (thrust)
                Beam(tip - f * 1.52f, tip + f * .19f, .079f, Scarlet, Pearl);
            if (heavy)
                Arc(p - f * .51f, f, Up, .69f, .18f, .98f, -2.68f * rush, Bronze, Honey, t);
            for (int j = 0; j < 7; j++)
            {
                float a = j * .898f + t * 2;
                Vector3 d = Up * Cos(a) + s.Side * Sin(a);
                Vector3 b = tip + d * (radius * (1 - t));
                Beam(p + d * radius * 1.22f - f * ((thrust ? 1.37f : .88f) * Scatter(j)),
                    b, .012f + .023f * Scatter(j + 4), shade, light);
                if (j < 3)
                    Arc(tip - f * (j * (thrust ? .39f : .08f)), s.Side, Up, radius * (1 + j * .18f),
                        .052f, j * 2.1f + t, 1.86f, shade, light, t);
            }
        }
    }
}
