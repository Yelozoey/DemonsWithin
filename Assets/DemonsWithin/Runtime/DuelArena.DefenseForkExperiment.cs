#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        // A fourth lift is actually blocked, the player guards the answer. At 707 the
        // opponent is free to echo that guard even on a blank input. At 732 a fresh
        // opener must not bring forward the previous turn's spacing decision.
        internal void VerifyDefenseForks(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder, "defense-forks.csv"));
            log.WriteLine("distance,branch,button,step,preGap,state,read,threat,move,after,source,evidence,confirmed,matched");
            int tests = 0, failures = 0, copied = 0, lifts = 0;
            foreach (float distance in new[] { .72f, 1.2f, 1.45f })
            foreach (int fork in new[] { 707, 732 })
            {
                var baseline = new DuelRecording.Decision[8];
                foreach (DuelAction button in new[] { DuelAction.AirOpener, DuelAction.None, DuelAction.Thrust, DuelAction.Quick })
                {
                    PlaceDefense(distance, 0);
                    opponent.TraceEnabled = true;
                    bool matched = true, sawCopy = false;
                    for (int tick = 0; tick < 930 && combatStep < fork + 10 && !Finished; ++tick)
                    {
                        int at = combatStep + 1;
                        var action = at == fork ? button : at > fork ? DuelAction.None : at switch
                        {
                            246 or 387 or 528 or 669 or 707 => DuelAction.AirOpener,
                            281 or 422 or 563 => DuelAction.Quick,
                            _ => DuelAction.None
                        };
                        bool frozen = hitStopRemaining > 0;
                        RunCommand(new Command { press = frozen ? DuelAction.None : action, block = at is > 669 and < 707 });
                        if (frozen || combatStep != at) continue;
                        var d = opponent.Decision;
                        if (at == 710 && d.move == "Guard" && d.defenseSource == "mirror_guard" &&
                            d.defenseEvidence == 694 && d.defenseConfirmed is >= 702 and < 707)
                            sawCopy = true;
                        int offset = at - fork;
                        if (offset is < 0 or >= 8) continue;
                        var reference = baseline[offset] ??= d;
                        // Ignore the newly pressed action itself. The preceding state and old
                        // commitment must agree up to the first possible 155 ms reaction.
                        bool same = d != null && d.move == reference.move && d.action == reference.action &&
                            d.intentPlan == reference.intentPlan && d.steering == reference.steering &&
                            d.afterDemon.phase == reference.afterDemon.phase && !d.recognized && !d.threat &&
                            (offset > 0 || (d.player.pos - reference.player.pos).sqrMagnitude < 1e-8f &&
                            (d.demon.pos - reference.demon.pos).sqrMagnitude < 1e-8f &&
                            d.player.phase == reference.player.phase && d.demon.phase == reference.demon.phase &&
                            d.player.hp == reference.player.hp && d.demon.hp == reference.demon.hp);
                        matched &= same;
                        log.WriteLine(FormattableString.Invariant(
                            $"{distance:F2},{fork},{button},{at},{d.distance:F3},{d.player.phase},{d.recognized},{d.threat},{d.move},{d.afterDemon.phase},{d.defenseSource},{d.defenseEvidence},{d.defenseConfirmed},{same}"));
                    }
                    var launches = recording.Launches.Snapshot();
                    if (sawCopy) ++copied;
                    bool lifted = fork == 732 && button == DuelAction.AirOpener &&
                        launches.Length == 6 && launches[5].start == 732 && launches[5].lifted;
                    if (lifted) ++lifts;
                    if (!matched || !sawCopy || combatStep < fork + 10 || launches.Length < 4 ||
                        launches[3].result != "Guarded" || launches[3].defenseSource != "forecast" ||
                        fork == 732 && button == DuelAction.AirOpener && !lifted) ++failures;
                    ++tests;
                }
            }
            opponent.TraceEnabled = false;
            Debug.Log($"Duel QA: defense forks {tests-failures}/{tests}, prior guard {copied}, late launches {lifts}/3");
            DuelExperiment.Check(failures == 0 && lifts == 3, $"Defense forks failed {failures}/{tests}");
        }
    }
}
#endif
