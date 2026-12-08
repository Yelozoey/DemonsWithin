using UnityEngine;

namespace DemonsWithin
{
    internal static class DuelHudSkin
    {
        internal const string Address = "DuelHudSkin";
        private const int AtlasSize = 1024;
        private static Texture2D builtIn;

        // Rectangles also define the skin contract for signed asset releases.
        private static readonly Rect PlayerCard = new(0, 0, 469, 92);
        private static readonly Rect DemonCard = new(480, 0, 489, 92);
        private static readonly Rect MindCard = new(0, 104, 398, 170);
        private static readonly Rect RoundRibbon = new(416, 104, 376, 40);
        private static readonly Rect ControlsCard = new(0, 288, 417, 151);
        private static readonly Rect PlayerBar = new(0, 456, 306, 18);
        private static readonly Rect DemonBar = new(320, 456, 337, 18);
        private static readonly Rect Keycap = new(680, 456, 73, 25);
        private static readonly Rect PlayerTrack = new(0, 492, 306, 18);
        private static readonly Rect DemonTrack = new(320, 492, 337, 18);
        private static readonly Rect MindDivider = new(0, 528, 356, 2);
        private static readonly Rect CyanBullet = new(376, 526, 12, 12);
        private static readonly Rect PinkBullet = new(404, 526, 12, 12);

        internal static float Scale => Mathf.Clamp(Mathf.Min(Screen.width / 2047f, Screen.height / 1152f), .61f, 1.25f);

        internal static Color MindAccent => DuelUi.Color("hud.mind", new Color(1f, .25f, .61f));

        private static Texture2D Atlas => DuelHotUpdate.HudSkin != null ? DuelHotUpdate.HudSkin :
            builtIn != null ? builtIn : builtIn = Resources.Load<Texture2D>(Address);

        internal static bool Valid(Texture2D texture) => texture != null && texture.width == AtlasSize && texture.height == AtlasSize;

        internal static void HealthCard(Rect rect, bool mind)
        {
            if (!Draw(rect, mind ? DemonCard : PlayerCard))
                DuelInterface.Panel(rect, mind ? MindAccent : DuelInterface.Cyan, mind);
        }

        internal static void HealthBar(Rect rect, float health, bool mind)
        {
            if (!Draw(rect, mind ? DemonTrack : PlayerTrack))
                DuelInterface.Rect(new Rect(rect.x, rect.y + rect.height * .31f, rect.width, rect.height * .4f), DuelInterface.Border);
            float progress = Mathf.Clamp01(health);
            if (progress <= 0f)
                return;
            rect.width *= progress;
            var source = mind ? DemonBar : PlayerBar;
            source.width *= progress;
            if (!Draw(rect, source))
                DuelInterface.Rect(rect, mind ? MindAccent : DuelInterface.Cyan);
        }

        internal static void MindPanel(Rect rect) => Panel(rect, MindCard, MindAccent);
        internal static void ControlPanel(Rect rect) => Panel(rect, ControlsCard, DuelInterface.Cyan);

        internal static void Divider(Rect rect)
        {
            if (!Draw(rect, MindDivider))
                DuelInterface.Rect(rect, DuelInterface.Cyan);
        }

        internal static void Bullet(Rect rect, bool pink)
        {
            if (!Draw(rect, pink ? PinkBullet : CyanBullet))
                DuelInterface.Rect(new Rect(rect.x + rect.width * .25f, rect.y + rect.height * .25f,
                    rect.width * .5f, rect.height * .5f), pink ? MindAccent : DuelInterface.Cyan);
        }

        internal static void RoundPanel(Rect rect)
        {
            if (!Draw(rect, RoundRibbon))
                DuelInterface.Panel(rect, DuelInterface.Cyan);
        }

        internal static void ControlKey(Rect rect)
        {
            if (!Valid(Atlas))
            {
                DuelInterface.Panel(rect, DuelInterface.Border);
                return;
            }
            const float slice = 6f;
            float edge = Mathf.Min(slice * rect.height / Keycap.height, rect.width * .5f);
            Draw(new Rect(rect.x, rect.y, edge, rect.height), new Rect(Keycap.x, Keycap.y, slice, Keycap.height));
            Draw(new Rect(rect.x + edge, rect.y, rect.width - 2f * edge, rect.height),
                new Rect(Keycap.x + slice, Keycap.y, Keycap.width - 2f * slice, Keycap.height));
            Draw(new Rect(rect.xMax - edge, rect.y, edge, rect.height),
                new Rect(Keycap.xMax - slice, Keycap.y, slice, Keycap.height));
        }

        private static void Panel(Rect rect, Rect source, Color fallback)
        {
            if (!Valid(Atlas))
            {
                DuelInterface.Panel(rect, fallback);
                return;
            }

            const float slice = 24f;
            float edge = Mathf.Min(slice * rect.width / source.width, rect.height * .5f);
            Draw(new Rect(rect.x, rect.y, rect.width, edge), new Rect(source.x, source.y, source.width, slice));
            Draw(new Rect(rect.x, rect.y + edge, rect.width, rect.height - 2f * edge),
                new Rect(source.x, source.y + slice, source.width, source.height - 2f * slice));
            Draw(new Rect(rect.x, rect.yMax - edge, rect.width, edge), new Rect(source.x, source.yMax - slice, source.width, slice));
        }

        private static bool Draw(Rect rect, Rect pixels)
        {
            var texture = Atlas;
            if (!Valid(texture))
                return false;
            var uv = new Rect(pixels.x / AtlasSize, 1f - pixels.yMax / AtlasSize,
                pixels.width / AtlasSize, pixels.height / AtlasSize);
            GUI.DrawTextureWithTexCoords(rect, texture, uv, true);
            return true;
        }
    }
}
