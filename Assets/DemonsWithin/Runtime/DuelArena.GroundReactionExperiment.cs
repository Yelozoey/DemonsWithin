#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifyGroundReaction(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "reaction.csv"));
            file.WriteLine("case,style,cap,rate,travel,forward,lockedTicks,freeTicks");
            int samples = 0, pauses = 0, calibrated = 0;
            foreach (float budget in new[] { .21f, .37f, .64f, 1.02f })
            foreach (Vector3 input in new[] { Vector3.forward, Vector3.right, Vector3.back, new Vector3(-1f,0f,2f).normalized })
            {
                Vector3 whole = default;
                foreach (int count in new[] { 1, 30, 60, 120, 144 })
                {
                    DuelGroundRecoil curve = default;
                    Vector3 root = input * 1.45f + Vector3.up * .06f;
                    Check(curve.Sample(root) == root, "unarmed root");
                    curve.Begin(Vector3.forward, budget);
                    Check(curve.Sample(Vector3.zero) == Vector3.zero, "stationary reaction moved");
                    Vector3 result = default;
                    for (int n = 0; n < count; ++n) result += curve.Sample(root / count);
                    Check(Mathf.Abs(result.y - root.y) < .0001f && curve.Distance <= budget && result.z > 0f,
                        $"reaction direction {input}, budget {budget}");
                    if (count == 1) whole = result;
                    Check(Vector3.Distance(whole, result) < .0001f, $"reaction step size {count}");
                    file.WriteLine(FormattableString.Invariant($"travel,,{budget},{count},{curve.Distance:F5},{result.z:F5},,"));
                    samples++;
                }
            }

            foreach (var entry in LucyCombatLibrary.Load().Entries)
            {
                var move = entry.Action;
                if (move == null || move.ContactFrames == null || move.ContactFrames.Count == 0) continue;
                Check(move.Attack && move.ContactFrames.Count <= move.StrikeCount, $"orphan pose {move.name}");
                for (int window = 0; window < move.ContactFrames.Count; ++window)
                {
                    float pose = move.ContactFrame(window);
                    Check(pose == move.ContactFrames[window] && move.HasActiveStrike(pose) && move.MotionAt(pose) >= 0,
                        $"invalid contact pose {move.name}/{window}");
                    file.WriteLine(FormattableString.Invariant($"pose,{move.name},{window},{pose},,,,"));
                    calibrated++;
                }
            }
            Check(calibrated >= 24, "missing contact poses");

            try
            {
                for (int form = 0; form < 4; form++)
                foreach (bool broken in new[] { false, true })
                {
                    PlaceDefense(4.1f, form);
                    opponent.ExperimentIntent = new OpponentIntent();
                    RunCommand(new Command { press = DuelAction.Quick });
                    var mirror = opponent.Mirror;
                    string opening = player.Move?.name;
                    Check(mirror != null && mirror.Engaged, "opener not observed");
                    float dt = Time.fixedDeltaTime;
                    int before = Mathf.RoundToInt((DuelMirror.QuietSeconds - .16f) / dt);
                    // Earlier strikes can add a different number of hit-stop
                    // ticks per form. Only the arena's combat clock ages a read.
                    int deadline = combatStep + before;
                    for (int n = 0; combatStep < deadline && n < before + 20; ++n) RunCommand(default);
                    Check(combatStep == deadline, "setup did not advance");
                    Check(mirror.Engaged && player.CanAct, "invalid idle setup");
                    player.ReceiveStrike(StrikeResult.Hit, 1, demon.transform.position - player.transform.position);
                    if (broken) player.AddPosturePressure(player.CurrentMaxPosture);
                    FighterPhase expected = broken ? FighterPhase.Broken : FighterPhase.Stagger;
                    int locked = 0, free = 0;
                    while (player.Phase == expected && locked < 200)
                    {
                        Check(mirror.Engaged, $"involuntary silence {expected}/{form}");
                        RunCommand(default);
                        locked++;
                    }
                    Check(locked * dt > .16f && locked < 200 && mirror.Engaged, "recovery end");
                    while (mirror.Engaged && free < 30)
                    {
                        RunCommand(default);
                        free++;
                    }
                    Check(free * dt >= .10f && free * dt <= .21f && !mirror.Engaged,
                        $"release to neutral {form}/{expected} after {free} free steps, {opening}/{filmLeftHit}");
                    file.WriteLine($"{expected},{form},,,,,{locked},{free}");
                    pauses++;
                }
            }
            finally
            {
                opponent.ExperimentIntent = null;
                StartReplay(1214);
            }
            Debug.Log($"Duel QA: ground reaction {samples} subdivisions, {pauses} recoveries, {calibrated} poses");
        }
    }
}
#endif
