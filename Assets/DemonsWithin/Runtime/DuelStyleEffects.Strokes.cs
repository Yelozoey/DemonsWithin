using UnityEngine;
using static UnityEngine.Mathf;

namespace DemonsWithin
{
    internal sealed partial class DuelStyleEffects
    {
        // Linear HDR highlights with dark, opaque contours that survive bright arena floors.
        private static readonly Color Pearl = new(2.4f, 2.25f, 1.85f);
        private static readonly Color Ember = new(1.36f, .135f, .012f);
        private static readonly Color Brass = new(2.2f, .95f, .09f);
        private static readonly Color Rust = new(.19f, .012f, .015f);
        private static readonly Color Ice = new(.20f, 1.48f, 2f);
        private static readonly Color Blue = new(.016f, .32f, 1.12f);
        private static readonly Color Glass = new(.01f, .04f, .24f);
        private static readonly Color Plum = new(.115f, .009f, .32f);
        private static readonly Color Iris = new(.56f, .11f, 1.5f);
        private static readonly Color Silk = new(1.68f, .82f, 2.06f);
        private static readonly Color Ink = new(.002f, .046f, .048f);
        private static readonly Color Jade = new(.02f, .83f, .36f);
        private static readonly Color Foam = new(.76f, 1.86f, 1.03f);
        private static readonly Vector3 Up = Vector3.up;

        private static float Out(float t)
        {
            float k = Clamp01(1f - t);
            return 1f - k * k * k;
        }

        // Time and size changes apply to both the swing and its matching hit.
        private static void Accent(ref Stroke s)
        {
            (float scale, float duration) = s.Beat switch
            {
                Beat.Link => (.91f, .86f), Beat.Turn => (1.04f, .94f), Beat.Drive => (1.12f, .92f),
                Beat.End => (1.17f, 1.14f), Beat.Launch => (1.08f, 1.16f),
                Beat.AirStart => (.88f, .94f), Beat.AirTurn => (.98f, 1.04f), Beat.AirEnd => (1.12f, 1.11f),
                Beat.Branch => (.83f, .80f), Beat.BranchEnd => (1.08f, 1.07f),
                Beat.Left or Beat.AirLeft => (.94f, .91f), Beat.Right or Beat.AirRight => (1.06f, 1.02f),
                Beat.AirBranch => (1.04f, .95f), _ => (1f, 1f)
            };
            s.Size *= scale;
            s.Life *= duration;
            if (s.Beat is Beat.Link or Beat.Drive or Beat.AirTurn or Beat.Left or Beat.AirLeft or Beat.Branch)
                s.Side = -s.Side;
        }

        // Broken brass collars slam forward, then open and drop away.
        private void Fist(Stroke s, float t)
        {
            float kick = Out(t * 2.6f);
            float pitch = s.Beat switch
            {
                Beat.Link => -.29f, Beat.Turn => .69f, Beat.End => .03f, Beat.Launch => 1.85f,
                Beat.AirStart => -.51f, Beat.AirTurn => .31f, Beat.AirEnd => -.92f,
                Beat.Branch => .44f, Beat.AirBranch => -.29f, _ => .12f
            };
            Vector3 axis = (s.Forward + Up * pitch + s.Side * (s.Beat == Beat.Link ? .54f : 0f)).normalized;
            Vector3 vertical = Vector3.Cross(axis, s.Side);
            Vector3 tip = s.Landed ? s.Point + axis * (.14f * t - .04f) :
                s.Point + axis * (.04f + .11f * kick + .06f * t) + Up * (s.Rising ? .12f * kick : 0);
            Bounce(tip - axis * .25f, .92f, Alpha(new Color(1.56f, .28f, .032f), .46f - .22f * t));
            Halo(tip, s.Landed ? .39f : .24f, Alpha(Ember, s.Landed ? .58f : .30f));
            for (int i = 0; i < 5; i++)
            {
                float u = i * .20f, a = 2.4f * i + 2.1f * t;
                Vector3 p = tip - axis * (.17f + u * .81f) + (vertical * Sin(a) + s.Side * Cos(a)) * (.105f + u * .16f);
                Mist(p, axis * (.45f - u * .13f), .20f + .09f * u, Alpha(Ember, .67f - .34f * u), t + i * .53f);
            }
            // Twisting heat trails close in on the knuckles. The dark edges separate them
            // from the hotter engraved rim even against the red sky.
            for (int j = 0; j < 6; j++)
            {
                for (int layer = 0; layer < 2; layer++)
                for (int i = 0; i <= 12; i++)
                {
                    float u = i / 12f;
                    float a = j * (PI / 3) + (s.Finish ? 3.9f : 1.42f) * u - 1.9f * t + s.Phase;
                    Vector3 d = vertical * Cos(a) + s.Side * Sin(a);
                    Vector3 p = tip - axis * ((1f - u) * (.81f + .34f * Scatter(j) - .36f * t)) +
                        d * (.09f + (1f - u) * .23f + .035f * Sin(a * 4f));
                    float w = Sin(PI * u) * (.056f + Scatter(j + 7) * .051f);
                    if (layer == 0) Band(i, p - d * w, p, Alpha(Rust, .12f), Ember, u, .92f, t);
                    else Band(i, p, p + d * w * .26f, Alpha(Brass, u), Pearl, u, .52f, t);
                }
            }
            for (int j = 0; j < 9; j++)
            {
                float a = j * 2.4f;
                Vector3 cross = vertical * Cos(a) + s.Side * Sin(a);
                Vector3 start = tip - axis * (.46f + .14f * (j % 4) + .12f * kick - t * .32f)
                    + cross * (.22f + .046f * (j % 3));
                Vector3 end = tip + cross * (.05f + .025f * (j % 3)) - axis * (.06f * (j % 4));
                Blade(start, end, Vector3.Cross(cross, axis) * (.05f + .025f * (j % 3)),
                    Alpha(Rust, 0f), Rust, Ember);
                Blade(start - cross * .04f, end, cross * .014f, Alpha(Ember, 0f), Brass, Pearl);
                Vector3 spark = tip + cross * (.21f + .27f * kick + .055f * (j % 3)) - axis * (.65f * t);
                Blade(spark - axis * .14f, spark, cross * .014f, Alpha(Ember, 0f), Ember, Brass);
            }
            int collars = !s.Landed ? 0 : s.Finish ? 3 : s.Beat is Beat.Link or Beat.Branch or Beat.AirStart ? 1 : 2;
            for (int j = 0; j < collars; j++)
            {
                float r = (.105f + .105f * kick + .14f * t) * (1f + j * .27f) * s.Size;
                Vector3 center = tip - axis * (.06f + j * (s.Finish ? .19f : .25f));
                for (int sector = 0; sector < 3; sector++)
                {
                    for (int layer = 0; layer < 3; layer++)
                    for (int i = 0; i <= 12; i++)
                    {
                        float u = i / 12f;
                        float angle = sector * (2f * PI / 3f) + u * 1.87f + j * .66f + t * 1.65f;
                        Vector3 d = (vertical * Sin(angle) + s.Side * Cos(angle)) * r;
                        Vector3 p = center + d;
                        float w = Sin(u * PI) * (j == 0 ? 1f : .52f);
                        if (layer == 0) Band(i, p - d * .44f, p + d * .44f, Alpha(Ember, .40f * w),
                            Alpha(Brass, .21f * w), u, Radiance);
                        else if (layer == 1) Band(i, p - (axis * .12f + d * .22f) * w, p, Rust, Ember, u, .65f, t);
                        else Band(i, p - axis * (.018f * w), p + d * (.085f * (1f - u)), Brass, Pearl, u);
                    }
                }
            }
            if (s.Landed && (s.Finish || s.Beat is Beat.Turn or Beat.AirBranch or Beat.Launch))
            {
                float span = (s.Finish ? .48f : .39f) * kick;
                Arc(tip, screenX, screenY, span, .054f, s.Phase + t * 2, s.Finish ? 5.86f : 3.85f, Rust, Brass, t);
                Arc(tip, screenX, screenY, span * .84f, .019f, s.Phase - t * 3, -4.17f, Ember, Pearl, t);
            }
            for (int i = 0; i < 26; i++)
            {
                float phase = Scatter(73 + i), height = Scatter(41 + i);
                float a = 2f * PI * phase + t;
                Vector3 d = vertical * Sin(a) + s.Side * Cos(a);
                Vector3 spark = tip + d * (.16f + height * .26f + .20f * t)
                    - axis * ((1f - t) * (.28f + Scatter(i) * 1.03f));
                Fleck(spark, axis * (.06f + .16f * height) - d * .038f, .004f + phase * .009f, Ember, Brass);
            }
        }

        // A faceted shard with a dark bevel on one side and a narrow reflected edge on the other.
        private void Crystal(Vector3 a, Vector3 b, Vector3 w, float opacity = 1f, float travel = 0f)
        {
            Vector3 joint = Vector3.LerpUnclamped(a, b, .38f);
            Vector3 ridge = joint + (b - a) * .15f - w * .18f;
            int n = vertices.Count;
            float surface = opacity < 1f ? Prism : 0f;
            Vertex(a, Alpha(Blue, .25f * opacity), new(0, .5f, surface, travel));
            Vertex(joint - w, Alpha(Glass, .48f + .52f * opacity), new(.38f, 0, surface, travel));
            Vertex(joint + w * .82f, Alpha(Ice, .25f + .75f * opacity), new(.38f, 1, surface, travel));
            Vertex(ridge, Alpha(Blue, opacity * opacity), new(.62f, .4f, surface, travel));
            Vertex(b, Alpha(Pearl, .48f + .52f * opacity), new(1, .5f, surface, travel));
            Triangle(n, n + 1, n + 3);
            Triangle(n, n + 3, n + 2);
            Triangle(n + 1, n + 3, n + 4);
            Triangle(n + 3, n + 4, n + 2);
            Blade(joint + w * .82f, b, w * .10f, Ice, Pearl, Pearl);
            Blade(ridge, b, w * .08f, Glass, Ice, Ice);
            if (surface == Prism)
            {
                Vector3 cut = Vector3.Lerp(joint - w, b, .40f);
                Blade(joint - w, cut, w * .075f, Blue, Ice, Pearl);
                Blade(cut, ridge, w * .065f, Ice, Blue, Ice);
                Blade(a, ridge, w * .046f, Glass, Blue, Ice);
                Glow(b - (b - a) * .2f, (b - a) * .42f, w * 1.35f, Alpha(Ice, .24f));
            }
        }

        // A single rising fan. The long facets spring out first, then split into tumbling splinters.
        private void Snap(Stroke s, float t)
        {
            float pop = Out(t * 3.4f);
            Vector3 foot = s.Point - Up * .058f;
            Vector3 sweep = (s.Forward + screenX * Vector3.Dot(s.Forward, screenX)).normalized;
            (float slope, float spread, int rays) = s.Beat switch
            {
                Beat.Link => (.10f, .22f, 1), Beat.End => (.72f, .62f, 3),
                Beat.Launch => (1.44f, .22f, 2), Beat.AirStart => (-.72f, .35f, 2),
                Beat.AirEnd => (-1.26f, .51f, 3), Beat.Branch => (.05f, .28f, 1),
                Beat.BranchEnd => (1.08f, .46f, 2), Beat.AirLeft => (-.19f, .41f, 2),
                Beat.AirRight => (.33f, .29f, 2), _ => (.92f, .36f, 2)
            };
            if (s.Second) slope = -.47f - slope * .37f;
            Vector3 start = foot - (sweep * Cos(slope) + Up * Sin(slope)) * (s.Finish ? .48f : .82f);
            if (s.Rising) start += Up * ((s.Landed ? .15f : .33f) * pop);
            Bounce(foot - sweep * .13f, .94f, Alpha(new Color(.10f, .69f, 1.35f), .385f - .16f * t));
            Halo(foot, .47f, Alpha(Blue, .4f));
            // A slower plume of granular frost in the gaps between the large ice faces.
            for (int i = 0; i < 7; i++)
            {
                float angle = slope + (i - 3) * spread * rays / 3f;
                Vector3 d = sweep * Cos(angle) + Up * Sin(angle);
                Vector3 p = start + d * (.27f + .57f * Out(t * 1.63f) + .14f * Scatter(i)) - Up * (.18f * t);
                Mist(p, d * (.33f + .14f * Scatter(i + 10)), .175f + .085f * t,
                    Alpha(Color.Lerp(Blue, Ice, Scatter(i + 51)), .48f * (1f - .51f * t)), t * .43f + i * .31f);
            }
            for (int j = -rays; j <= rays; j++)
            {
                float angle = slope + j * spread;
                Vector3 dir = (sweep * Cos(angle) + Up * Sin(angle) + s.Side * (.08f * j)).normalized;
                float length = (.46f + .66f * pop - .12f * Abs(j)) * s.Size;
                if (rays == 1 && j == 0) length *= 1.12f;
                Vector3 a = start + dir * (.04f + .51f * t);
                Vector3 tip = start + dir * (length + .20f * t);
                Vector3 w = Vector3.Cross(screenZ, dir).normalized * ((.083f - Abs(j) * .016f) * (1f - .6f * t));
                Crystal(a, tip, w, .51f, t + .04f * j);
                Blade(a - w * 1.2f, tip - w * .48f, w * .084f, Alpha(Blue, 0), Ice, Pearl);
                if (j == 0 || j == 2) Glint(tip, .065f * (1f - .6f * t), Ice);
                if (s.Finish || s.Rising)
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Vector3 root = Vector3.Lerp(a, tip, .49f);
                        Crystal(root, root + dir * (.24f * pop) + w * (side * 2.32f), w * .31f, .63f, t);
                    }
            }
            // The smaller fractures lag behind the fan and carry on past its edge.
            for (int i = 0; i < 24; i++)
            {
                float f = Scatter(i + 25), h = Scatter(i + 57);
                float flight = Clamp01((t - .23f * h) * 1.25f);
                float a = slope + (f * 2f - 1f) * (rays * spread + .12f);
                Vector3 d = sweep * Cos(a) + Up * Sin(a) + s.Side * (h - .5f) * .71f;
                Vector3 p = start + d * (.27f + (.68f + h * .39f) * Out(flight)) - Up * (.30f * flight * flight);
                Fleck(p, d * (.06f + .16f * (1 - flight)), (.004f + .007f * h) * Sin(PI * flight), Ice, Pearl);
            }
            for (int i = 0; i < 11; i++)
            {
                float a = i * 2.4f;
                Vector3 d = s.Side * Sin(a) + screenX * Cos(a) + Up * (-.4f + (i % 5) * .28f);
                Vector3 p = foot + d * (.22f + .52f * Out(t)) - Up * (.46f * t * t);
                Vector3 x = screenX * Cos(a + 4f * t) + screenY * Sin(a + 4f * t);
                Crystal(p - x * .067f, p + x * .10f, Vector3.Cross(screenZ, x) * .033f);
            }
        }

        // A banked crescent and two fine orbit lines. The next authored window changes the bank and direction.
        private void Spin(Stroke s, float t)
        {
            float rush = Out(t * 1.65f);
            float sign = s.Second ? -1f : 1f;
            (float tilt, float rise, float length) = s.Beat switch
            {
                Beat.Link => (-.53f, -.39f, .82f), Beat.Turn => (.63f, .69f, 1.13f),
                Beat.End => (.34f, .04f, 1.29f), Beat.Launch => (.27f, 1.46f, 1.21f),
                Beat.AirStart => (-.56f, -.34f, 1.05f), Beat.AirEnd => (.54f, -.89f, 1.14f),
                Beat.Branch => (-.26f, .48f, .62f), Beat.AirLeft => (.69f, -.67f, .82f),
                Beat.AirRight => (-.49f, .51f, .98f), _ => (.20f, .0f, 1f)
            };
            float bank = sign * (tilt - .09f * t);
            Vector3 center = s.Origin + s.Forward * .08f + Up * (Clamp(s.Point.y - s.Origin.y, .85f, 1.12f)
                + (s.Rising ? .52f * rush : s.Beat == Beat.Link ? -.14f : 0f));
            float radius = (.79f + rush * .33f + t * .12f) * s.Size;
            float orbit = -.88f + rush * 2.23f;
            Bounce(center + (s.Forward * Cos(orbit) + s.Side * Sin(orbit)) * (radius * .7f),
                .93f, Alpha(new Color(.70f, .16f, 1.25f), .44f));
            for (int layer = 0; layer < 7; layer++)
            {
                for (int i = 0; i <= 48; i++)
                {
                    float u = i / 48f;
                    float arc = Lerp(-2.96f * length + t * 2.8f, .14f + rush * 1.86f, u);
                    float a = arc - (layer == 3 ? .38f : layer == 4 ? .76f : 0f);
                    float wave = Sin(PI * u);
                    Vector3 d = s.Forward * Cos(a) + s.Side * Sin(a);
                    // Bank along the kick, with a small lift on the far rim so the near
                    // and far edges don't collapse together when the camera changes sides.
                    float depth = Vector3.Dot(d, screenZ);
                    Vector3 p = center + d * radius + Up * (bank * Cos(a) + .20f * depth + rise * (u - .5f));
                    Vector3 w = (d * .31f + Up * (.14f * depth)) * (wave * (.66f + .75f * u));
                    switch (layer)
                    {
                        case 0: Band(i, p - w * 1.28f, p + w * 1.28f, Alpha(Iris, .28f), Alpha(Silk, .21f), u, Radiance); break;
                        case 1: Band(i, p - w * 1.66f, p, Alpha(Plum, 0), Iris, u, .98f, t); break;
                        case 2: Band(i, p - w, p, Alpha(Plum, .88f), Iris, u, Satin, t); break;
                        case 5:
                            Vector3 thread = p - w * (.60f + .15f * Sin(u * 19f - t * 6f));
                            Band(i, thread, thread + w * .062f, Alpha(Iris, .62f), Silk, u); break;
                        case 6: Band(i, p - w * .15f, p + w * .052f, Silk, Pearl, u); break;
                        default:
                            p += layer == 3 ? (d * .074f + Up * .046f) : (-d * .24f - Up * .16f);
                            Band(i, p, p + (d + Up) * (.018f * wave), Iris, Silk, u);
                            break;
                    }
                }
            }
            if (s.Finish || s.Beat is Beat.Turn or Beat.Launch)
            {
                Vector3 plane = s.Forward - Up * (bank + .17f);
                Arc(center, plane, -s.Side, radius * .9f, .14f, -2.51f + t * 2, 4.21f * rush, Plum, Silk, t);
                Arc(center, plane, -s.Side, radius * .98f, .025f, -2.25f + t * 2, 4.44f * rush, Iris, Pearl, t);
            }
            // Flecks picked up by the vortex trail the blade on orbits of different radii.
            for (int i = 0; i < 43; i++)
            {
                float f = Scatter(i), h = Scatter(i + 61);
                float a = -3.14f + 4.27f * f + t * (1.6f + 1.14f * h);
                Vector3 d = s.Forward * Cos(a) + s.Side * Sin(a);
                Vector3 tangent = s.Side * Cos(a) - s.Forward * Sin(a);
                Vector3 p = center + d * (radius - .35f + .63f * h) +
                    Up * (bank * Cos(a) + .20f * Vector3.Dot(d, screenZ) + .23f * Sin(37 * f + t * 3f));
                Fleck(p, tangent * (.036f + .13f * h), .004f + .008f * f, Iris, i % 6 == 0 ? Brass : Silk);
            }
            for (int i = 0; i < 13; i++)
            {
                float a = -.73f + i * .365f + rush * 1.54f;
                Vector3 d = s.Forward * Cos(a) + s.Side * Sin(a);
                Vector3 p = center + d * (radius + .08f * (i % 4)) +
                    Up * (bank * Cos(a) + .20f * Vector3.Dot(d, screenZ) + .12f * (i % 3));
                if (i % 4 == 0) Glint(p, .060f + .033f * Sin(i + t * 8f), Silk);
                else Blade(p - Up * .048f, p + Up * .042f, screenX * .023f, Plum, Iris, Silk);
            }
        }

        private static void BindSweep(ref Stroke s, Vector3 limb)
        {
            // During wind-up the raised boot is often *behind* the supporting leg.
            // Choose it once per strike and keep that bone through the crossing.
            s.Tail = s.Wake = s.Point;
            var rig = s.Source.GetComponent<FighterPresentation>()?.VisualAnimator;
            if (rig == null || !rig.isHuman) return;
            Transform left = rig.GetBoneTransform(s.Foot ? HumanBodyBones.LeftFoot : HumanBodyBones.LeftHand);
            Transform right = rig.GetBoneTransform(s.Foot ? HumanBodyBones.RightFoot : HumanBodyBones.RightHand);
            if (left == null || right == null) return;
            bool useLeft = s.Foot && !s.Air && Abs(left.position.y - right.position.y) > .08f
                ? left.position.y > right.position.y
                : (left.position - limb).sqrMagnitude < (right.position - limb).sqrMagnitude;
            s.Joint = useLeft ? left : right;
            if (s.Foot)
                s.Toe = rig.GetBoneTransform(useLeft ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes);
            s.Point = s.Joint.position;
            if (s.Toe != null) s.Point = Vector3.Lerp(s.Point, s.Toe.position, .55f);
            s.Tail = s.Wake = s.Point;
        }

        // A short two-stage wake retains the heel's path through hit stop and high turns.
        // Both filters operate in world space and are integrated in seconds, not in frames.
        private static void FollowSweep(ref Stroke s, float age)
        {
            if (s.Joint == null || age > .66f || s.Source == null || s.Source.ActionVersion != s.Version) return;
            Vector3 foot = s.Joint.position;
            if (s.Toe != null) foot = Vector3.Lerp(foot, s.Toe.position, .55f);
            s.Point = foot;
            s.Tail = Vector3.Lerp(s.Tail, s.Wake, 1f - Exp(-16f * Time.deltaTime));
            s.Wake = Vector3.Lerp(s.Wake, foot, 1f - Exp(-34f * Time.deltaTime));
        }

        // A breaking wave pulled along by the striking boot. The two filtered samples
        // control the bend and lag, while the crest starts exactly at the moving boot.
        private void Sweep(Stroke s, float t)
        {
            Vector3 head = s.Point;
            float open = .36f + .64f * Out(t * 2.95f);
            float length = open * s.Size;
            // Every bend is relative to the tracked foot. Vary only the trailing
            // current, never translate the crest away from the animated joint.
            (float curl, float lift, float width) = s.Beat switch
            {
                Beat.Link => (.48f, .37f, .83f), Beat.Turn => (1.23f, -.32f, 1.12f),
                Beat.Drive => (.78f, .68f, .87f), Beat.End => (1.17f, -.45f, 1.27f),
                Beat.Launch => (.48f, -.92f, 1.18f), Beat.AirStart => (1.05f, .5f, .86f),
                Beat.AirEnd => (.76f, .94f, 1.09f), Beat.Branch => (.58f, .14f, .69f),
                Beat.Left => (.77f, -.57f, 1.06f), Beat.Right => (.93f, .52f, 1.05f),
                Beat.AirBranch => (1.31f, -.44f, .98f), _ => (1f, 0f, 1f)
            };
            float rise = lift * open * (s.Second ? -.76f : 1f);
            Vector3 behind = s.Side * (length * curl);
            Vector3 start = s.Tail - s.Forward * (.81f * length) + behind * .54f + Up * (rise - .16f - .28f * t);
            Vector3 bend = s.Tail + behind * .97f + s.Forward * (.24f * length) + Up * (rise * .76f - .32f * t);
            Vector3 shoulder = s.Wake + behind * .68f + s.Forward * (.34f * length) - Up * (.23f * rise);
            if (!s.Air)
            {
                start.y = Max(start.y, s.Origin.y + .045f);
                bend.y = Max(bend.y, s.Origin.y + .055f);
            }
            Vector3 normal = Up - s.Forward * .25f;
            Vector3 Path(float u)
            {
                float v = 1 - u;
                return head * (v * v * v) + shoulder * (3 * u * v * v) + bend * (3 * v * u * u) + start * (u * u * u);
            }

            // Broad wash, ink undercut, rolling white edge and two broken filaments.
            Bounce(head + Up * .065f, .68f, Alpha(new Color(.024f, .91f, .52f), .34f * open));
            Halo(head, .36f, Alpha(Jade, .44f));
            for (int layer = 0; layer < 6; layer++)
            for (int i = 0; i <= 36; i++)
            {
                float u = i / 36f;
                float taper = (1f - u) * (.52f + .77f * Sin(PI * u));
                float crest = Sin(17f * u - t * 6f) * .043f + Sin(38f * u - t * 12f) * .022f;
                Vector3 p = Path(u);
                Vector3 w = (normal + s.Side * (.52f * Sin(u * 6f - .4f))) * (taper * open * width);
                Vector3 rim = p + w * (.145f + crest);
                Vector3 low = p - w * (.28f - crest);
                switch (layer)
                {
                    case 0:
                        Band(i, p - w * .46f, p + w * .46f, Alpha(Jade, .36f), Alpha(Foam, .14f), u, Radiance);
                        break;
                    case 1: Band(i, low - w * .09f, rim, Alpha(Ink, .04f), Ink, u, .83f, t); break;
                    case 2: Band(i, low, rim, Alpha(Ink, .74f), Jade, u, Water, t); break;
                    case 3: Band(i, rim - w * .055f, rim, Jade, Foam, u, .62f, t); break;
                    case 4:
                        Vector3 thread = low - w * (.084f + .072f * Sin(10f * u - t * 8f));
                        float gleam = .51f + .46f * Sin(u * 22 - t * 9);
                        Band(i, thread, thread + w * .028f, Alpha(Jade, gleam), Alpha(Foam, gleam), u, .91f, t);
                        break;
                    case 5:
                        Vector3 seam = p + w * (.07f * Sin(u * 11f - t * 7f));
                        Band(i, seam, seam + w * .019f, Alpha(Jade, .4f), Foam, u, .84f, t);
                        break;
                }
            }

            if (s.Finish || s.Rising || s.Beat is Beat.Turn or Beat.Drive or Beat.AirBranch)
            {
                // Split a second tongue from the same toe and roll it back over the wash.
                for (int layer = 0; layer < 2; layer++)
                for (int i = 0; i <= 30; i++)
                {
                    float u = i / 30f;
                    float split = Sin(PI * u) * open;
                    Vector3 p = Path(u) + (Up * (.29f - rise * .45f) - s.Side * (.45f * curl)) * split
                        + s.Forward * (.14f * Sin(PI * 2 * u) * open);
                    Vector3 w = (Up - s.Side * .56f) * (split * (s.Finish ? .21f : .13f));
                    if (layer == 0) Band(i, p - w, p, Alpha(Ink, .31f), Jade, u, Water, t + .32f);
                    else Band(i, p, p + w * .12f, Jade, Foam, u, .67f, t);
                }
            }
            // Curled foam fingers shed from the ridge, with smaller beads on ballistic paths.
            int curls = s.Finish ? 7 : s.Beat == Beat.Link ? 3 : 5;
            for (int j = 0; j < curls; j++)
            {
                float at = .055f + .77f * j / curls + t * .10f;
                float h = (.25f + .15f * Scatter(j)) * (1f - at) * open;
                for (int i = 0; i <= 12; i++)
                {
                    float u = i / 12f;
                    float angle = u * 3.71f;
                    Vector3 p = Path(at + u * .17f) + (Up * Sin(angle) +
                        s.Forward * (.68f * (1f - Cos(angle)))) * h;
                    Vector3 w = (normal * Cos(angle) - s.Side * Sin(angle)) * (h * .34f * (1f - u));
                    Band(i, p - w, p + w, Alpha(Ink, .14f), j % 2 == 0 ? Foam : Jade, u, .95f, t);
                }
                // Round, uneven pearls on the curling lip separate the water from the flat silk arc.
                for (int i = 0; i < 9; i++)
                {
                    float u = .16f + .65f * Scatter(i + j * 9);
                    float angle = 3.71f * u;
                    float seed = Scatter(149 + i + j * 9);
                    Vector3 p = Path(at + u * .17f) + (Up * (Sin(angle) + .41f * seed) +
                        s.Forward * (.68f * (1f - Cos(angle))) + s.Side * ((t + seed) * .28f)) * h;
                    float r = (.002f + .015f * seed) * (1f - at) * open;
                    Vector3 fall = Up * (r * 1.5f);
                    Blade(p + fall, p - fall, screenX * r, Ink, Jade, Foam);
                    Halo(p, r * 1.9f, Alpha(Pearl, .63f));
                }
            }
            for (int i = 0; i < 35; i++)
            {
                float k = Scatter(i), h = Scatter(i + 42);
                float flight = Clamp01(t * 1.52f - k * .34f);
                Vector3 velocity = s.Side * (k - .36f) + s.Forward * (.42f * h) + Up * (.69f + h * .73f);
                Vector3 p = Path(.84f * k) + velocity * flight - Up * (flight * flight * 1.53f);
                float r = (.006f + .017f * h) * Sin(flight * PI);
                Vector3 d = (velocity - Up * (3.06f * flight)).normalized * (r * 4.7f);
                Fleck(p, d, r, Jade, Foam);
                if (i % 5 == 0) Glint(p, r * 1.75f, Foam);
            }
            Flare(head, (.18f + .12f * open) * (1f - t), Foam);

            // A faint reflection below a low pass, never a second full-strength ground slash.
            if (s.Air) return;
            float bounce = 1f - InverseLerp(.23f, 1.18f, head.y - s.Origin.y);
            if (bounce <= 0f) return;
            Vector3 wash = head;
            wash.y = s.Origin.y + .03f;
            Glow(wash, s.Side * .83f, s.Forward * .67f, Alpha(Jade, .29f * bounce));
            for (int i = 0; i <= 24; i++)
            {
                float u = i / 24f;
                Vector3 p = Path(u);
                p.y = wash.y;
                Band(i, p, p + s.Forward * (.11f * Sin(u * PI)), Alpha(Ink, .12f * bounce),
                    Alpha(Jade, .42f * bounce), u, .93f, t);
            }
        }

        private void Contact(Stroke s, float t)
        {
            var (dark, mid, light) = s.Form switch
            {
                Form.Fist => (Rust, Ember, Brass),
                Form.Snap => (Glass, Blue, Ice),
                Form.Spin => (Plum, Iris, Silk),
                _ => (Ink, Jade, Foam)
            };
            float pop = Out(t * 2.8f);
            float size = s.Size * (1f - t * .5f);
            Vector3 p = s.Point - screenZ * .095f;
            ContactWake(s, p, t, dark, mid, light);
            if (t < .5f)
            {
                float flash = 1f - t * 2f;
                Bounce(p, size * .96f, Alpha(mid, .32f * flash));
                Halo(p, .45f * size, Alpha(mid, .65f * flash));
                Flare(p, size * .29f * flash, light);
                Glint(p, size * .104f * flash, light);
            }
            // A finer, staggered spray outlives the heavy shards. Gravity and drag
            // distinguish the falling cinders and drops from the suspended starlight.
            bool hot = s.Form == Form.Fist;
            bool orbit = s.Form == Form.Spin;
            float gravity = orbit ? -.19f : s.Form == Form.Sweep ? 1.25f : .62f;
            for (int i = 0; i < (hot ? 30 : 16); i++)
            {
                float k = Scatter(i + 721), h = Scatter(i + 171);
                float flight = Clamp01((t - h * .14f) / (1f - h * .14f));
                float a = k * PI * 2f + s.Phase + (orbit ? 1.6f * flight : 0);
                Vector3 d = screenX * Cos(a) + screenY * Sin(a);
                Vector3 v = d * (.25f + .71f * h) + s.Forward * (.40f * k) + Up * (.19f * h);
                Vector3 ember = p + v * Out(flight) * s.Size - Up * (gravity * flight * flight);
                float w = (.006f + .010f * h) * (1f - flight);
                Vector3 path = (v - Up * (gravity * flight * 2)).normalized * w * (hot ? 11f : 5f);
                Fleck(ember, path, w, hot ? Brass : light, Pearl);
                if (i % 7 == 0) Glint(ember, .054f * Sin(flight * PI), light);
            }
            for (int i = 0; i < 11; i++)
            {
                float angle = 2.4f * i + s.Phase;
                Vector3 d = screenX * Cos(angle) + screenY * Sin(angle);
                Vector3 normal = screenY * Cos(angle) - screenX * Sin(angle);
                float reach = (.20f + (i % 5) * .093f) * s.Size;
                Vector3 v = d * reach + s.Forward * (.04f + (i % 4) * .045f);
                if (s.Rising) v += Up * .37f;
                if (s.Beat == Beat.AirEnd) v -= Up * .27f;
                Vector3 tip = p + v * (.30f + pop * .61f + .38f * t);
                float w = (.013f + .007f * (i % 4)) * size;
                switch (s.Form)
                {
                    case Form.Fist:
                        Blade(p + v * t, tip, normal * w, Alpha(dark, .1f), mid, light);
                        Blade(tip + v * .09f, tip + v * .28f, normal * w * .5f, mid, light, Pearl);
                        break;
                    case Form.Snap:
                        Crystal(tip - d * size * .16f, tip + d * .065f, normal * w * 1.6f);
                        break;
                    case Form.Spin:
                        if (i % 4 == 0) Glint(tip, .08f * size, light);
                        else Blade(tip - normal * .16f, tip, d * w, Alpha(mid, 0), mid, light);
                        break;
                    case Form.Sweep:
                        tip -= Up * (.49f * t * t);
                        Blade(tip - (d + Up) * .09f, tip, normal * w * 1.4f, dark, mid, light);
                        break;
                }
            }
        }
    }
}
