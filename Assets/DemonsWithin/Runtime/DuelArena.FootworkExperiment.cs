#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private Vector2 RelativeStep(float lateral, float forward = 0f)
        {
            var axis = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up).normalized;
            var view = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
            var world = Vector3.Cross(Vector3.up, axis) * lateral + axis * forward;
            return new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, view), world), Vector3.Dot(view, world));
        }

        internal void VerifyFootwork(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "footwork.csv"));
            file.WriteLine("gait,side,rest,first,stop,reverse,starts,attacks,guard,correct,travel");
            int total = 0;
            string failures = "";
            try
            {
                foreach (bool walk in new[] { true, false })
                foreach (int side in new[] { 1, -1 })
                foreach (int pause in new[] { 0, 4, 28 })
                {
                    PlaceDefense(4.25f, 0);
                    int first = -1, stop = -1, reverse = -1, starts = 0, guards = 0, correct = 0;
                    bool previous = false;
                    float travel = 0;
                    var gait = walk ? DuelGait.Walk : DuelGait.Run;
                    const int change = 82;
                    int turn = change + pause, end = turn + 74;
                    for (int t = 0; t < end + 30; ++t)
                    {
                        int sign = t < change ? side : t < turn ? 0 : t < end ? -side : 0;
                        walkHeld = walk;
                        RunCommand(new Command { movement = RelativeStep(sign) });
                        if (demon.Phase == FighterPhase.Guard) guards++;
                        bool moving = demon.WantsMovement;
                        if (moving && !previous) starts++;
                        if (moving && first < 0) first = t;
                        if (t >= change && !moving && stop < 0) stop = t;
                        previous = moving;
                        var measured = DuelFootwork.Measure(demon, player);
                        int actual = measured == DuelFootwork.Motion.Left ? -1 : measured == DuelFootwork.Motion.Right ? 1 : 0;
                        if (t >= turn && actual == -side && reverse < 0) reverse = t;
                        if (t is >= 17 and < change || t >= turn + 19 && t < end)
                            if (moving && actual == sign && demon.Gait == gait) correct++;
                        travel += demon.ActualVelocity.magnitude * Time.fixedDeltaTime;
                    }
                    int attacks = opponent.Mirror.Snapshot().demonStarts;
                    string row = FormattableString.Invariant($"{gait},{side},{pause},{first},{stop},{reverse},{starts},{attacks},{guards},{correct},{travel:F3}");
                    file.WriteLine(row);
                    bool valid = first is >= 8 and <= 15 && reverse >= turn + 8 && reverse <= turn + 20 &&
                        (pause == 28 ? stop >= change + 8 && stop <= change + 14 : stop >= end) &&
                        starts == (pause == 28 ? 2 : 1) && correct >= 116 && !previous &&
                        attacks == 0 && guards == 0 && travel > 1.5f;
                    if (!valid) failures += " " + row;
                    total++;
                }
            }
            finally
            {
                walkHeld = false;
                StartReplay(1214);
            }
            Check(failures.Length == 0, "Footwork drift" + failures);
            Debug.Log($"Duel QA: matched stop, gait, turn and side in {total} quiet exchanges");
        }
    }
}
#endif
