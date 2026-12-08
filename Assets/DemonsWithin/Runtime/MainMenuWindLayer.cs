using System;
using UnityEngine;
using UnityEngine.UI;

namespace DemonsWithin
{
    [DisallowMultipleComponent]
    public sealed class MainMenuWindLayer : MaskableGraphic
    {
        private const float ReferenceWidth = 1920f;
        private const float ReferenceHeight = 1080f;
        private const float CycleSeconds = 6f;

        [Serializable]
        private struct Stroke
        {
            public int depth;
            public int tile;
            public Vector2 start;
            public Vector2 end;
            public Vector2 size;
            public float phase;
            public float opacity;
        }

        [Serializable]
        private sealed class Layout
        {
            public Stroke[] strokes;
            public Vector4[] tiles;
        }

        [SerializeField] private Texture2D brushes;
        [SerializeField] private TextAsset layoutAsset;
        [SerializeField, Min(0), Tooltip("Speed relative to the six-second base cycle. Zero pauses this depth.")]
        private float farSpeed = .5f;
        [SerializeField, Min(0)] private float midSpeed = 1f;
        [SerializeField, Min(0)] private float nearSpeed = 1.5f;

        private Layout layout;
        private Vector3 phase;

        public float FarSpeed => farSpeed;
        public float MidSpeed => midSpeed;
        public float NearSpeed => nearSpeed;

        public override Texture mainTexture => brushes ? brushes : base.mainTexture;

        public void SetFarSpeed(float speed) => farSpeed = ValidSpeed(speed);
        public void SetMidSpeed(float speed) => midSpeed = ValidSpeed(speed);
        public void SetNearSpeed(float speed) => nearSpeed = ValidSpeed(speed);

        private static float ValidSpeed(float speed) =>
            float.IsNaN(speed) || float.IsInfinity(speed) ? 0f : Mathf.Max(0f, speed);

        protected override void OnEnable()
        {
            layout = null;
            base.OnEnable();
        }

#if UNITY_EDITOR
        protected override void OnValidate()
        {
            layout = null;
            base.OnValidate();
        }
#endif

        private void Update()
        {
            float step = Time.unscaledDeltaTime / CycleSeconds;
            var advance = new Vector3(ValidSpeed(farSpeed), ValidSpeed(midSpeed), ValidSpeed(nearSpeed)) * step;
            if (advance.sqrMagnitude == 0f)
                return;

            phase.x = Mathf.Repeat(phase.x + advance.x, 1f);
            phase.y = Mathf.Repeat(phase.y + advance.y, 1f);
            phase.z = Mathf.Repeat(phase.z + advance.z, 1f);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (!brushes || !layoutAsset)
                return;

            layout ??= JsonUtility.FromJson<Layout>(layoutAsset.text);
            if (layout?.strokes == null || layout.tiles == null)
                return;

            Rect rect = GetPixelAdjustedRect();
            foreach (var stroke in layout.strokes)
            {
                if ((uint)stroke.depth > 2 || (uint)stroke.tile >= (uint)layout.tiles.Length)
                    continue;

                float p = Mathf.Repeat(phase[stroke.depth] + stroke.phase, 1f);
                float fadeIn = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, .12f, p));
                float fadeOut = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(.74f, 1f, p));
                var tint = color;
                tint.a *= fadeIn * fadeOut * stroke.opacity;
                if (tint.a < .004f)
                    continue;

                Vector2 center = Vector2.LerpUnclamped(stroke.start, stroke.end, p);
                Vector2 axis = (stroke.end - stroke.start).normalized;
                Vector2 along = axis * (stroke.size.x * .5f);
                Vector2 down = new Vector2(-axis.y, axis.x) * (stroke.size.y * .5f);
                Vector4 tile = layout.tiles[stroke.tile];
                float u0 = tile.x;
                float u1 = tile.x + tile.z;
                float v1 = 1f - tile.y;
                float v0 = v1 - tile.w;
                int first = mesh.currentVertCount;
                AddVertex(mesh, rect, center - along + down, tint, new Vector2(u0, v0));
                AddVertex(mesh, rect, center - along - down, tint, new Vector2(u0, v1));
                AddVertex(mesh, rect, center + along - down, tint, new Vector2(u1, v1));
                AddVertex(mesh, rect, center + along + down, tint, new Vector2(u1, v0));
                mesh.AddTriangle(first, first + 1, first + 2);
                mesh.AddTriangle(first, first + 2, first + 3);
            }
        }

        private static void AddVertex(VertexHelper mesh, Rect rect, Vector2 pos, Color32 tint, Vector2 uv)
        {
            mesh.AddVert(
                new Vector3(rect.xMin + pos.x * rect.width / ReferenceWidth,
                    rect.yMax - pos.y * rect.height / ReferenceHeight),
                tint, uv);
        }
    }
}

