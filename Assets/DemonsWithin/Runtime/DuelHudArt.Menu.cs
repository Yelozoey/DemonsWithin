using UnityEngine;
using static UnityEngine.Mathf;

namespace DemonsWithin
{
    internal sealed partial class DuelHudArt
    {
        private static readonly Color Lacquer = new(.035f, .045f, .092f);
        private static readonly Color Slate = new(.104f, .126f, .19f);

        // The same two opposing brush directions as the title artwork.
        private void MenuPage()
        {
            float w = area.width, h = area.height;
            Rect(1, 12, w, h - 3f, Alpha(Night, .45f));
            Rect(0, 0, w, h, Alpha(Lacquer, .965f));
            Fade(0, 0, w, 110, Alpha(Slate, .85f), Alpha(Slate, 0), true);
            Fade(0, h - 92, w, 92, Alpha(Night, 0), Alpha(Night, .72f), true);
            Color dim = Alpha(Accent, .055f);
            for (int j = 0; j < 5; j++)
            {
                float x = w - 40 - j * 37;
                Point(new(x, 15f), new(x - 128 - 13 * j, 102 + 8 * j),
                    j % 2 == 0 ? 34f : 14f, dim, Alpha(Accent, 0f));
            }
            Fade(0, 0, w, 2, Accent, Alpha(Accent, .12f));
            Fade(0, h - 1, w, 1, Alpha(Ivory, .11f), Alpha(Accent, .49f));
            Fade(0, 0, 2, 101, Alpha(Accent, .82f), Alpha(Accent, 0), true);
            Fade(w - 2, h - 76, 2, 76, Alpha(Accent, 0), Alpha(Accent, .62f), true);
            for (int j = 0; j < 3; j++)
            {
                float x = 5 + j * 9;
                Line(new(x, .5f), new(x - 6f, 8), 3, Alpha(Accent, .9f - j * .23f));
            }
        }

        private void Choice()
        {
            float w = area.width, h = area.height, cut = Min(11f, h * .21f);
            float focus = Clamp01(Heat), selected = Clamp01(Fill);
            float highlight = Clamp01(selected * .52f + focus * .65f + Pulse * .6f);
            var a = new Vector2(cut, 0);
            var b = new Vector2(w, 0);
            var c = new Vector2(w - cut, h);
            var d = new Vector2(0, h);
            Color left = Color.Lerp(Slate, Accent, highlight * .45f);
            Color right = Color.Lerp(Lacquer, Accent, highlight * .16f);
            Q(a, b, c, d, left, right, right, left);
            Color pale = Alpha(Accent, .12f + .81f * highlight);
            Edge(a, b, 1.35f, pale, Alpha(Accent, .08f));
            Edge(d, c, 1.2f + selected, Alpha(Accent, .08f), pale);
            Line(a, d, 1, pale);
            Line(b, c, 1, pale);
            if (highlight > .015f)
            {
                var corner = new Vector2(6, h - 6);
                var edge = new Vector2(6 + cut, 5);
                Line(corner, edge, 3.3f, Alpha(Accent, highlight));
                float reach = (w - 2 * cut) * (.33f + .5f * focus);
                Edge(a, a + Vector2.right * reach, 2, Alpha(Accent, highlight), Alpha(Accent, 0f));
                if (selected > 0)
                    Gem(new(w - 15f, h * .5f), 3.7f, 4.6f, Accent);
            }
            if (Pulse > 0f) Q(a, b, c, d, Alpha(Ivory, .33f * Pulse));
        }

        private void Orbit()
        {
            Vector2 center = area.size * .5f;
            float r = Min(area.width, area.height) * .39f;
            Color a = Jade, b = Rose;
            float time = Clock;
            if (Form == 1)
            {
                // A thin watermark behind each page title.
                a = Alpha(Accent, .53f);
                b = Alpha(Ivory, .32f);
            }
            Ring(center, r, 1f, Alpha(Ivory, .25f));
            Ring(center, r - 3, 1.3f, b, -68f + time * 12f, 160f, true);
            Ring(center, r - 3, 1.3f, a, 112f + time * 12f, 160f, true);
            for (int i = 0; i < 2; ++i)
            {
                float start = 180f * i + time * (Form == 1 ? -15f : -62f);
                Color ink = i == 0 ? a : b;
                var (p, q) = Brush(0f);
                for (int j = 1; j <= 42; j++)
                {
                    var (k, l) = Brush(j / 42f);
                    Color inner = Alpha(ink, ink.a * .52f);
                    Q(p, q, l, k, inner, ink, ink, inner);
                    p = k;
                    q = l;
                }
                Gem(center + Unit(start - 4f) * r, r * .055f, r * .082f, ink);

                (Vector2, Vector2) Brush(float u)
                {
                    float width = (.067f + .233f * Sin(PI * u)) * r * (1 - .93f * u);
                    Vector2 d = Unit(start + 152f * u);
                    Vector2 point = center + d * (r * (.61f - .28f * u));
                    return (point - d * width, point + d * width);
                }
            }
            Gem(center, r * .12f, r * .17f, Gold);
        }

        private void MenuFoot()
        {
            float w = area.width, h = area.height;
            Fade(0, 0, w, h, Alpha(Night, 0), Alpha(Lacquer, .96f), true);
            Fade(0, h - 57, w, 57, Alpha(Lacquer, .48f), Alpha(Lacquer, .87f), true);
            Fade(0, h - 57, .5f * w, 1, Alpha(Jade, .7f), Alpha(Jade, .06f));
            Fade(w * .5f, h - 57, .5f * w, 1, Alpha(Rose, .06f), Alpha(Rose, .66f));
            Gem(new(w * .5f, h - 57), 5f, 3f, Gold);
        }

        private void Divide()
        {
            float y = area.height * .5f;
            Fade(0, y, area.width, 1.15f, Alpha(Accent, .42f), Alpha(Accent, .1f));
            Rect(0, y - .5f, area.width * Clamp01(Fill), 2f, Accent);
        }

        private void Wipe()
        {
            float w = area.width, h = area.height;
            float slide = (w + h * .42f + 80f) * Clamp01(Fill);
            for (int i = 0; i < 2; ++i)
            {
                float split = i == 0 ? 0f : w;
                float sign = i == 0 ? 1f : -1f;
                Vector2 a = new(split + sign * (.5f * slide - h * .21f), 0);
                Vector2 b = a + new Vector2(sign * h * .21f, h);
                Vector2 end = new(split, 0);
                Color ink = i == 0 ? Jade : Rose;
                Q(end, a, b, new Vector2(split,h), Lacquer);
                Edge(a,b,3.2f,ink,Alpha(ink,.25f));
                Edge(a - Vector2.right * (sign * 8f), b - Vector2.right * (sign * 8f),
                    1.1f, Alpha(ink, .3f), Alpha(ink, .02f));
            }
        }
    }
}
