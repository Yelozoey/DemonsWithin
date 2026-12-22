#if UNITY_EDITOR_WIN
using System;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        // DWM4 contains sparse poses, not controller input. Approximate only
        // the LEFT player's public rhythm for a fresh, independent match.
        // Never feed the recorded right-hand actor or outcomes to the planner.
        private struct MotionBeat
        {
            internal Vector2 axis;
            internal DuelGait gait;
            internal DuelAction press;
            internal int form;
            internal bool block;
        }

        private MotionBeat[] ReadMovementSample(string source, string folder, out float gap)
        {
            Check(!string.IsNullOrEmpty(source) && Path.GetExtension(source).Equals(".dwm",
                StringComparison.OrdinalIgnoreCase) && File.Exists(source), "Set DEMONS_DWM_SAMPLE to a DWM4 duel");
            var film = DuelFilm.Load(source, new DuelFilm.Skeleton(player, demon));
            var frames = film.frames;
            Check(!film.info.bots && !film.info.clipped && frames.Count > 2 && frames[^1].step is > 0 and < 30000,
                "Expected an unclipped player duel with combat steps");
            var beats = new MotionBeat[frames[^1].step + 1];
            var first = frames[0];
            gap = Vector3.ProjectOnPlane(first.right.position - first.left.position, Vector3.up).magnitude;
            float ground = first.left.position.y;
            float walk = player.GaitSpeed(DuelGait.Walk), run = player.GaitSpeed(DuelGait.Run);
            int attacks = 0, strides = 0, defensive = 0;
            for (int i = 1; i < frames.Count; i++)
            {
                var prev = frames[i - 1];
                var f = frames[i];
                int span = f.step - prev.step;
                bool groundPair = Mathf.Abs(prev.left.position.y - ground) < .12f &&
                    Mathf.Abs(f.left.position.y - ground) < .12f;
                var heading = Vector3.ProjectOnPlane(prev.right.position - prev.left.position, Vector3.up).normalized;
                var delta = f.left.position - prev.left.position;
                var local = new Vector2(Vector3.Dot(delta, Vector3.Cross(Vector3.up, heading)), Vector3.Dot(delta, heading));
                float speed = local.magnitude / (Mathf.Max(1, span) * Time.fixedDeltaTime);
                bool walkable = f.stateLeft is FighterPhase.Ready or FighterPhase.Guard &&
                    prev.stateLeft == f.stateLeft && groundPair && span is > 0 and <= 6 && speed is > .25f and <= 10.7f;
                for (int step = prev.step + 1; step <= f.step; step++)
                {
                    ref var beat = ref beats[step];
                    beat.block = f.stateLeft == FighterPhase.Guard;
                    if (!walkable) continue;
                    beat.gait = speed < walk * 1.10f || beat.block ? DuelGait.Walk :
                        speed < run * 1.10f ? DuelGait.Run : DuelGait.Sprint;
                    float nominal = beat.block ? walk * .45f : player.GaitSpeed(beat.gait);
                    beat.axis = local.normalized * Mathf.Clamp01(speed / nominal);
                    strides++;
                }

                if (f.leftAction > 0 && f.leftKind != DuelFilm.MoveKind.Idle && f.demonstration > 0 &&
                    f.demonstration <= f.step && beats[f.demonstration].press == DuelAction.None)
                {
                    var action = f.leftKind switch
                    {
                        DuelFilm.MoveKind.Launch => DuelAction.AirOpener,
                        DuelFilm.MoveKind.Dive => DuelAction.AirDive,
                        DuelFilm.MoveKind.Delayed => DuelAction.Delayed,
                        DuelFilm.MoveKind.Blink => DuelAction.BlinkStrike,
                        DuelFilm.MoveKind.Thrust => DuelAction.Thrust,
                        DuelFilm.MoveKind.Slide => DuelAction.Dodge,
                        _ => DuelAction.Quick
                    };
                    beats[f.demonstration].press = action;
                    beats[f.demonstration].form = f.leftForm;
                    attacks++;
                }
                else if (f.stateLeft != prev.stateLeft && f.step > 0 && beats[f.step].press == DuelAction.None &&
                    f.stateLeft is FighterPhase.Parry or FighterPhase.Dodge or FighterPhase.Mikiri)
                {
                    beats[f.step].press = f.stateLeft == FighterPhase.Dodge ? DuelAction.Dodge :
                        f.stateLeft == FighterPhase.Parry ? DuelAction.Parry : DuelAction.Mikiri;
                    if (f.stateLeft == FighterPhase.Dodge && speed > .3f) beats[f.step].axis = local.normalized;
                    defensive++;
                }
            }
            Check(attacks > 0 && strides > 0, "No usable attack and movement history");
            using var trace = new StreamWriter(Path.Combine(folder, "sample.csv"));
            trace.WriteLine("step,x,y,gait,guard,press,form");
            for (int i = 1; i < beats.Length; i++)
            {
                var b = beats[i];
                trace.WriteLine(FormattableString.Invariant($"{i},{b.axis.x:F3},{b.axis.y:F3},{b.gait},{b.block},{b.press},{b.form}"));
            }
            Debug.Log($"[P0] Approximate sample {frames.Count} frames, {beats.Length - 1} steps, {strides} moving, {attacks} attacks, {defensive} escapes");
            return beats;
        }

        private Command FromSample(MotionBeat beat, bool pulse)
        {
            walkHeld = beat.gait == DuelGait.Walk;
            sprintHeld = beat.gait == DuelGait.Sprint;
            if (pulse && beat.form > 0 && beat.form <= player.StyleCount) player.SelectStyle(beat.form - 1);
            return new Command { press = pulse ? beat.press : DuelAction.None, block = beat.block,
                movement = RelativeStep(beat.axis.x, beat.axis.y) };
        }
    }
}
#endif
