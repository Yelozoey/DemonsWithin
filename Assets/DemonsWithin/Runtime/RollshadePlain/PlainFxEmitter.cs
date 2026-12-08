using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RollshadePlain
{
    public sealed class PlainFxEmitter : MonoBehaviour
    {
        public Material surfaceMaterial;
        public Mesh quad;
        public Mesh ring;
        public Mesh arc;
        public Mesh cone;
        public ParticleSystem sparks;
        public ParticleSystem dust;
        public ParticleSystem debris;

        private sealed class Surface
        {
            public MeshFilter mesh;
            public MeshRenderer renderer;
            public Transform transform;
            public MaterialPropertyBlock block = new();
            public Vector3 position;
            public Vector3 velocity;
            public Vector3 dimensions;
            public Color tint;
            public float age, life, rise, from, to, profile;
        }

        private readonly List<Surface> surfaces = new(96);
        private System.Random random;
        private static readonly int Tint = Shader.PropertyToID("_Tint");
        private static readonly int Profile = Shader.PropertyToID("_Profile");
        private static readonly int Phase = Shader.PropertyToID("_Phase");
        private static readonly Color Air = new(0.84f, 0.91f, 1f, 0.72f);
        private static readonly Color Spark = new(1f, 0.84f, 0.63f, 1f);
        private static readonly Color Grit = new(0.6f, 0.52f, 0.43f, 0.84f);

        public void BeginCast()
        {
            Clear();
            random = new System.Random(9047);
        }

        public void Prepare(PlainMoveId move, Vector3 origin, Vector3 forward, float duration)
        {
            Vector3 shoulder = origin + forward * 0.25f + Vector3.up * 1.21f;
            if (move == PlainMoveId.Strike || move == PlainMoveId.Palm || move == PlainMoveId.Uppercut)
            {
                if (move == PlainMoveId.Uppercut) shoulder.y -= 0.47f;
                Add(quad, shoulder, Rotation(-Vector3.forward, forward), Vector3.one * 0.56f,
                    Air * new Color(1f, 1f, 1f, 0.27f), Mathf.Max(0.15f, duration), 0.34f, 1.0f, 1f, Vector3.zero);
            }
            if (move == PlainMoveId.Tackle || move == PlainMoveId.Pound)
                DustAt(origin + Vector3.up * 0.045f, -forward, 9, 0.45f);
        }

        public void HeelGlint(Vector3 origin, Vector3 forward, float size)
        {
            Vector3 point = origin + forward * 0.06f + Vector3.up * 1.94f;
            Add(quad, point, Rotation(-Vector3.forward, forward), Vector3.one * (0.38f * size),
                Air, 0.18f, 0.42f, 1.05f, 1f, Vector3.zero);
        }

        public void Swing(PlainMove move, PlainBeat beat, Vector3 start, Vector3 target, Vector3 dir, float travel)
        {
            Vector3 side = Vector3.Cross(dir, Vector3.up);
            Vector3 normal = -side;
            Vector3 mid = Vector3.Lerp(start, target, 0.52f);
            mid.y = start.y + 1.2f;
            float size = beat.scale;
            switch (move.id)
            {
                case PlainMoveId.Uppercut:
                    Add(arc, mid - dir * 0.18f - Vector3.up * 0.20f, Rotation(normal, dir + Vector3.up),
                        Vector3.one * (1.30f * size), Air, 0.25f, 0.72f, 1.10f, 0f, Vector3.up * 1.25f);
                    Streaks(mid, (dir + Vector3.up).normalized, normal, size, 9);
                    break;
                case PlainMoveId.Kick:
                    Vector3 hip = start + dir * 0.34f + Vector3.up * move.kickHeight;
                    Add(arc, hip, Rotation((Vector3.up + dir * 0.11f - side * 0.30f).normalized, dir),
                        new Vector3(2.40f, 2.45f, 1f) * size, Air, 0.25f, 0.77f, 1.08f, 0f, dir * 0.32f);
                    Streaks(mid + side * 0.24f, (dir - side * 0.68f).normalized, normal, size, 7);
                    break;
                case PlainMoveId.Heel:
                    Add(arc, mid + Vector3.up * 0.22f - dir * 0.26f, Rotation(normal, dir + Vector3.up * 0.40f),
                        new Vector3(1.70f, 2.25f, 1f) * size, Air, 0.29f, 0.88f, 1.07f, 0f, Vector3.down * 1.3f);
                    Streaks(mid + Vector3.up * 0.38f, Vector3.down, normal, size, 9);
                    break;
                case PlainMoveId.Pound:
                    Add(arc, start + dir * 0.53f + Vector3.up * 1.05f, Rotation(normal, dir - Vector3.up * 0.14f),
                        new Vector3(1.40f, 1.76f, 1f) * size, Air, 0.23f, 0.80f, 1.08f, 0f, Vector3.down * 1.1f);
                    Streaks(start + dir * 0.58f + Vector3.up * 1.04f, Vector3.down, normal, size, 10);
                    break;
                case PlainMoveId.Tackle:
                    mid = start + dir * (travel * 0.48f) + Vector3.up * 0.97f;
                    Streaks(mid, dir, normal, size * 1.05f, 17);
                    for (int i = 0; i < 5; ++i)
                        DustAt(start + dir * (travel * (i * 0.21f)) + Vector3.up * 0.035f, -dir, 4, 0.72f);
                    break;
                default:
                    mid += side * (beat.side * 0.17f);
                    Streaks(mid, dir, normal, size, move.id == PlainMoveId.Rush ? 7 : 13);
                    if (move.id == PlainMoveId.Rush && size < 0.9f)
                        Streaks(mid - side * 0.37f + Vector3.up * 0.21f, dir, normal, size * 0.64f, 4);
                    else
                        Add(arc, mid, Rotation(normal, dir), Vector3.one * size * 0.82f,
                            Air, 0.16f, 0.66f, 1.12f, 0f, dir * 2.7f);
                    break;
            }
        }

        public void PoundGround(Vector3 point, float maximumRadius, float speed, float size)
        {
            Vector3 lifted = point + Vector3.up * 0.022f;
            float duration = maximumRadius / speed;
            Ring(lifted, Vector3.up, maximumRadius * 2f, duration, 0.012f, Air, Vector3.zero, 0.0f);
            Ring(lifted + Vector3.up * 0.009f, Vector3.up, maximumRadius * 1.75f, duration + 0.07f,
                0.012f, Air * new Color(1f, 1f, 1f, 0.42f), Vector3.zero, 0.045f);
            Crack(lifted, 1.40f * size);
            DustAt(lifted, Vector3.up, 21, size);
            Emit(debris, lifted, Vector3.up, 16, 1.1f, 3.2f, 0.07f * size, 0.42f, 0.78f, Grit);
            Emit(sparks, lifted, Vector3.up, 30, 1f, 4.9f, 0.052f * size, 0.13f, 0.34f, Spark);
        }

        public void Impact(PlainMove move, PlainBeat beat, PlainHit hit, Vector3 aim, Bounds target, float floor)
        {
            Vector3 p = hit.point;
            Vector3 normal = -Vector3.Cross(aim, Vector3.up);
            float size = beat.scale;
            bool tick = hit.role == PlainHitRole.Tick;
            bool strong = hit.role == PlainHitRole.Final;
            float duration = tick ? 0.12f : 0.20f;
            Color flash = new(1f, 0.96f, 0.89f, tick ? 0.87f : 1f);
            Shot(p, normal, size * (tick ? 0.74f : 1.18f), duration, flash);
            Emit(sparks, p, hit.direction, tick ? 12 : strong ? 44 : 26, tick ? 0.65f : 0.85f,
                tick ? 3.3f : 5.6f, size * 0.054f, 0.12f, strong ? 0.39f : 0.265f, Spark);
            if (!tick)
                Emit(debris, p, hit.direction, strong ? 13 : 5, 0.88f, 3.15f, size * 0.079f, 0.29f, 0.57f, Grit);
            Vector3 axis = move.id == PlainMoveId.Kick || move.id == PlainMoveId.Pound ? normal : hit.direction;
            Ring(p + hit.direction * 0.076f, axis, size * (tick ? 0.9f : 1.57f), tick ? 0.15f : 0.29f, 0.32f, Air, hit.direction * 0.5f);

            Vector3 ground = new(p.x, floor + 0.025f, p.z);
            switch (move.id)
            {
                case PlainMoveId.Strike:
                    if (strong || move.count <= 1)
                    {
                        ShockCone(p, aim, move.cone * move.size);
                        DustAt(ground, aim, 16, size);
                    }
                    break;
                case PlainMoveId.Rush:
                    if (strong)
                    {
                        ShockCone(p, aim, 0.90f * move.size);
                        Streaks(p - aim * 0.32f, aim, normal, 1.2f * size, 17);
                    }
                    break;
                case PlainMoveId.Uppercut:
                    ShockCone(p - Vector3.up * 0.18f, Vector3.up, 0.8f * move.size);
                    Streaks(p + Vector3.up * 0.72f, Vector3.up, normal, 1.2f * size, 15);
                    break;
                case PlainMoveId.Kick:
                    Ring(p, normal, 1.52f * size, 0.27f, 0.28f, Air, hit.direction * 0.84f);
                    Streaks(p, hit.direction, normal, size, 14);
                    DustAt(ground, hit.direction, 11, size);
                    break;
                case PlainMoveId.Heel:
                    Ring(ground, Vector3.up, 3.10f * size, 0.42f, 0.12f, Air, Vector3.zero);
                    Crack(ground + Vector3.up * 0.012f, 1.25f * size);
                    DustAt(ground, Vector3.up, 24, size);
                    Emit(debris, ground, Vector3.up, 15, 1.15f, 3.6f, 0.085f * size, 0.30f, 0.69f, Grit);
                    Streaks(p + Vector3.up * 0.53f, Vector3.down, normal, size, 15);
                    break;
                case PlainMoveId.Palm:
                    if (strong)
                    {
                        float through = Vector3.Dot(Vector3.Scale(target.extents, new Vector3(Mathf.Abs(aim.x), 0f, Mathf.Abs(aim.z))), Vector3.one);
                        Vector3 exit = target.center + aim * (through + 0.22f * size);
                        exit.y = p.y;
                        for (int i = 0; i < 4; ++i)
                            Ring(exit + aim * (0.31f * i), aim, (1.1f + i * 0.31f) * size,
                                0.29f, 0.28f, Air, aim * 1.38f, i * 0.035f);
                        Shot(exit, normal, 1.42f * size, 0.22f, flash);
                        Emit(sparks, exit, aim, 34, 0.36f, 5.2f, size * 0.053f, 0.17f, 0.38f, Spark);
                    }
                    break;
                case PlainMoveId.Tackle:
                    for (int i = 0; i < 3; ++i)
                        Ring(p + aim * (0.38f * (i + 1)), aim, (1.03f + i * 0.36f) * size,
                            0.30f, 0.25f, Air, aim * 1.12f, 0.035f * i);
                    Streaks(p, aim, normal, size, 15);
                    DustAt(ground, aim, 20, size);
                    break;
                case PlainMoveId.Pound:
                    Ring(p, Vector3.up, 1.82f * size, 0.32f, 0.22f, Air, Vector3.up * 1.46f);
                    Streaks(p + Vector3.up * 0.46f, Vector3.up, normal, size, 10);
                    break;
            }
        }

        private void ShockCone(Vector3 p, Vector3 axis, float size)
        {
            Add(cone, p, Rotation(axis, Vector3.up), new Vector3(1.15f, 1.15f, 1.68f) * size,
                Air * new Color(1f, 1f, 1f, 0.67f), 0.33f, 0.32f, 1f, 3f, axis * 0.75f);
            for (int i = 1; i <= 2; i++)
                Ring(p + axis * (0.44f * i * size), axis, (1.16f + i * 0.33f) * size, 0.28f, 0.24f, Air,
                    axis * 1.02f, 0.027f * i);
        }

        private void Ring(Vector3 p, Vector3 axis, float size, float life, float from, Color tint,
            Vector3 velocity, float delay = 0f)
        {
            Add(ring, p, Rotation(axis, Vector3.right), Vector3.one * size, tint,
                life, from, 1f, 0f, velocity, delay);
        }

        private void Crack(Vector3 p, float size)
        {
            Add(quad, p, Rotation(Vector3.up, Vector3.right), Vector3.one * size,
                new Color(0.27f, 0.21f, 0.17f, 0.85f), 0.9f, 0.88f, 1.10f, 4f, Vector3.zero);
        }

        private void Shot(Vector3 p, Vector3 axis, float size, float life, Color color)
        {
            Add(quad, p, Rotation(axis, Vector3.right), Vector3.one * size, color,
                life, 0.48f, 1.27f, 1f, Vector3.zero);
        }

        private void Streaks(Vector3 p, Vector3 dir, Vector3 normal, float size, int count)
        {
            Vector3 across = Vector3.Cross(normal, dir).normalized;
            for (int i = 0; i < count; i++)
            {
                Vector3 offset = across * Between(-0.49f, 0.49f) * size
                    + dir * Between(-0.66f, 0.63f) * size + normal * Between(-0.35f, 0.25f);
                var dims = new Vector3(Between(0.26f, 0.85f) * size, Between(0.026f, 0.053f) * size, 1f);
                Add(quad, p + offset, Rotation(normal, dir), dims, Air * new Color(1f, 1f, 1f, Between(0.45f, 1f)),
                    Between(0.10f, 0.21f), 0.92f, 1.20f, 2f, dir * Between(1.1f, 3f));
            }
        }

        private void DustAt(Vector3 p, Vector3 direction, int count, float size)
            => Emit(dust, p, (direction + Vector3.up * 0.56f).normalized, count, 1.02f,
                1.65f, 0.31f * size, 0.25f, 0.57f, new Color(0.67f, 0.59f, 0.51f, 0.48f));

        private void Emit(ParticleSystem system, Vector3 p, Vector3 axis, int count, float spread,
            float speed, float size, float lifeMin, float lifeMax, Color color)
        {
            if (system == null) return;
            for (int i = 0; i < count; i++)
            {
                Vector3 jitter = new Vector3(Between(-1, 1), Between(-1, 1), Between(-1, 1));
                var emit = new ParticleSystem.EmitParams
                {
                    position = p + jitter * 0.055f,
                    velocity = (axis + jitter.normalized * spread).normalized * Between(speed * 0.36f, speed),
                    startLifetime = Between(lifeMin, lifeMax),
                    startSize = Between(size * 0.45f, size * 1.35f),
                    startColor = color,
                    rotation = Between(0f, 360f)
                };
                system.Emit(emit, 1);
            }
            system.Pause(false);
        }

        private float Between(float a, float b) => a + (b - a) * (float)random.NextDouble();

        private static Quaternion Rotation(Vector3 normal, Vector3 tangent)
        {
            var right = Vector3.ProjectOnPlane(tangent, normal).normalized;
            if (right.sqrMagnitude < 0.01f) right = Vector3.Cross(normal, Vector3.forward).normalized;
            if (right.sqrMagnitude < 0.01f) right = Vector3.right;
            return Quaternion.LookRotation(normal, Vector3.Cross(normal, right));
        }

        private void Add(Mesh mesh, Vector3 p, Quaternion rotation, Vector3 dims, Color color,
            float life, float from, float to, float profile, Vector3 motion, float delay = 0f)
        {
            Surface item = null;
            for (int i = 0; i < surfaces.Count; i++)
                if (surfaces[i].age >= surfaces[i].life)
                {
                    item = surfaces[i];
                    break;
                }
            if (item == null)
            {
                var shape = new GameObject("Runtime Shape");
                shape.hideFlags = HideFlags.DontSave;
                shape.transform.SetParent(transform, false);
                item = new Surface
                {
                    transform = shape.transform,
                    mesh = shape.AddComponent<MeshFilter>(),
                    renderer = shape.AddComponent<MeshRenderer>()
                };
                item.renderer.sharedMaterial = surfaceMaterial;
                item.renderer.shadowCastingMode = ShadowCastingMode.Off;
                item.renderer.receiveShadows = false;
                surfaces.Add(item);
            }
            item.mesh.sharedMesh = mesh;
            item.transform.SetPositionAndRotation(p, rotation);
            item.dimensions = dims;
            item.tint = color;
            item.position = p;
            item.velocity = motion;
            item.age = -delay;
            item.life = life;
            item.rise = profile == 0 && from < 0.02f ? 0f : 0.08f;
            item.from = from;
            item.to = to;
            item.profile = profile;
            Apply(item);
        }

        private static void Apply(Surface item)
        {
            item.renderer.enabled = item.age >= 0f && item.age < item.life;
            if (!item.renderer.enabled) return;
            float t = Mathf.Clamp01(item.age / item.life);
            float scaleT = item.rise == 0f ? t : 1f - Mathf.Pow(1f - t, 2.4f);
            float visible = (item.rise == 0f ? 1f : Mathf.Clamp01((t + 0.032f) / item.rise))
                * Mathf.Pow(1f - t, item.profile == 4f ? 0.8f : 1.18f);
            item.transform.position = item.position + item.velocity * item.age;
            item.transform.localScale = item.dimensions * Mathf.Lerp(item.from, item.to, scaleT);
            Color tint = item.tint;
            tint.a *= visible;
            item.block.SetColor(Tint, tint);
            item.block.SetFloat(Profile, item.profile);
            item.block.SetFloat(Phase, t);
            item.renderer.SetPropertyBlock(item.block);
        }

        public void Advance(float dt)
        {
            if (dt <= 0f) return;
            foreach (Surface item in surfaces)
            {
                if (item.age >= item.life) continue;
                item.age += dt;
                Apply(item);
            }
            Advance(sparks, dt);
            Advance(dust, dt);
            Advance(debris, dt);
        }

        private static void Advance(ParticleSystem system, float dt)
        {
            if (system != null && system.particleCount > 0)
                system.Simulate(dt, false, false, false);
        }

        public void Clear()
        {
            foreach (Surface item in surfaces)
            {
                item.age = item.life;
                item.renderer.enabled = false;
            }
            Clear(sparks);
            Clear(dust);
            Clear(debris);
        }

        private static void Clear(ParticleSystem system)
        {
            if (system != null) system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        }
    }
}
