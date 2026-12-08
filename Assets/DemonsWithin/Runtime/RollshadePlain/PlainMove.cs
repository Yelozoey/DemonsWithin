using System;
using System.Collections.Generic;
using UnityEngine;

namespace RollshadePlain
{
    public enum PlainMoveId { Strike, Rush, Uppercut, Kick, Heel, Palm, Tackle, Pound }
    public enum PlainHitRole { First, Link, Tick, Final }
    public enum PlainCueKind { Swing, Hit, Preparation, Ground }
    public enum PlainPush { Forward, Up, Side, Down, UpForward }

    [Serializable]
    public struct PlainBeat
    {
        public float time;
        public PlainCueKind cue;
        public PlainHitRole role;
        public PlainPush push;
        public float power;
        public float scale;
        public float height;
        public int side;

        public PlainBeat(float time, PlainCueKind cue, PlainHitRole role, PlainPush push,
            float power, float scale, float height, int side)
        {
            this.time = time;
            this.cue = cue;
            this.role = role;
            this.push = push;
            this.power = power;
            this.scale = scale;
            this.height = height;
            this.side = side;
        }
    }

    [CreateAssetMenu(menuName = "Rollshade Plain/Move Profile")]
    public sealed class PlainMove : ScriptableObject
    {
        public PlainMoveId id;
        public string displayName;
        [Min(0)] public float windup;
        [Min(0.001f)] public float active;
        [Min(0)] public float recovery;
        [Min(0.01f)] public float range;
        [Min(0.01f)] public float size = 1f;
        [Min(0.01f)] public float power = 1f;
        [Min(1)] public int count = 1;
        [Min(0.001f)] public float gap = 0.16f;
        [Min(0)] public float followDelay = 0.1f;
        [Min(0.1f)] public float waveSpeed = 9f;
        [Min(0.1f)] public float cone = 0.9f;
        [Min(0.1f)] public float kickHeight = 1.15f;

        public void FillTimeline(List<PlainBeat> timeline)
        {
            timeline.Clear();
            void Swing(float time, float scale = 1f, int side = 1)
                => timeline.Add(new PlainBeat(time, PlainCueKind.Swing, PlainHitRole.First,
                    PlainPush.Forward, power, scale * size, 0.56f, side));
            void Hit(float time, PlainHitRole role, float p, float scale, PlainPush push,
                float height = 0.56f, int side = 1)
                => timeline.Add(new PlainBeat(time, PlainCueKind.Hit, role, push, p, scale * size, height, side));

            switch (id)
            {
                case PlainMoveId.Strike:
                    for (int i = 0; i < Mathf.Max(1, count); ++i)
                    {
                        bool last = i == count - 1;
                        float start = windup + i * gap;
                        int side = i % 2 == 0 ? 1 : -1;
                        Swing(start, last ? 0.9f : 0.58f, side);
                        Hit(start + (last ? active : 0.05f),
                            last && count > 1 ? PlainHitRole.Final : i == 0 ? PlainHitRole.First : PlainHitRole.Link,
                            power * (last ? 1f : 0.55f), last ? 0.8f : 0.5f, PlainPush.Forward, 0.56f, side);
                    }
                    break;
                case PlainMoveId.Rush:
                    int punches = Mathf.Max(3, count);
                    for (int i = 0; i < punches; ++i)
                    {
                        int side = i % 2 == 0 ? 1 : -1;
                        float start = windup + i * gap;
                        Swing(start, 0.43f + i * 0.025f, side);
                        Hit(start + gap * 0.7f, i == 0 ? PlainHitRole.First : PlainHitRole.Tick,
                            0.3f, 0.43f + i * 0.025f, PlainPush.Forward,
                            0.43f + (i % 3) * 0.12f, side);
                    }
                    float finisher = windup + punches * gap + 0.15f;
                    Swing(finisher, 1.05f);
                    Hit(finisher + active, PlainHitRole.Final, power, 0.9f, PlainPush.Forward);
                    break;
                case PlainMoveId.Uppercut:
                    Swing(windup);
                    Hit(windup + 0.6f * active, PlainHitRole.Final, power, 0.85f, PlainPush.Up, 0.46f);
                    break;
                case PlainMoveId.Kick:
                    Swing(windup);
                    float arcFraction = (2.6f - 0.05f) / (2.6f + 0.9f);
                    float contact = 1f - Mathf.Pow(1f - arcFraction, 1f / 2.2f);
                    Hit(windup + active * contact, PlainHitRole.Final, power, 0.9f, PlainPush.Side, 0.53f);
                    break;
                case PlainMoveId.Heel:
                    timeline.Add(new PlainBeat(windup * 0.7f, PlainCueKind.Preparation,
                        PlainHitRole.First, PlainPush.Down, power, size, 0.9f, 1));
                    Swing(windup);
                    Hit(windup + active + 0.001f, PlainHitRole.Final, power, 1f, PlainPush.Down, 0.76f);
                    break;
                case PlainMoveId.Palm:
                    Swing(windup, 0.75f);
                    Hit(windup + active, PlainHitRole.First, power * 0.5f, 1f, PlainPush.Forward);
                    Hit(windup + active + followDelay, PlainHitRole.Final, power, 1f, PlainPush.Forward);
                    break;
                case PlainMoveId.Tackle:
                    Swing(windup, 1.15f);
                    Hit(windup + active, PlainHitRole.Final, power, 1f, PlainPush.Forward, 0.49f);
                    break;
                case PlainMoveId.Pound:
                    Swing(windup, 1.1f);
                    timeline.Add(new PlainBeat(windup + active + 0.001f, PlainCueKind.Ground,
                        PlainHitRole.Final, PlainPush.UpForward, power, size, 0.35f, 1));
                    break;
            }
            timeline.Sort((a, b) => a.time.CompareTo(b.time));
        }

        public float GetEndTime(List<PlainBeat> timeline)
        {
            float end = timeline[timeline.Count - 1].time + recovery;
            return id == PlainMoveId.Pound ? end + range / waveSpeed : end;
        }
    }

    public readonly struct PlainHit
    {
        public readonly PlainMoveId move;
        public readonly Collider target;
        public readonly Vector3 point;
        public readonly Vector3 direction;
        public readonly float power;
        public readonly PlainHitRole role;
        public readonly float hitStop;
        public readonly int index;

        public PlainHit(PlainMoveId move, Collider target, Vector3 point, Vector3 direction,
            float power, PlainHitRole role, float hitStop, int index)
        {
            this.move = move;
            this.target = target;
            this.point = point;
            this.direction = direction;
            this.power = power;
            this.role = role;
            this.hitStop = hitStop;
            this.index = index;
        }
    }
}
