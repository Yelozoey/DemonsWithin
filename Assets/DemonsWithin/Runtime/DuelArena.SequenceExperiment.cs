#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private void ResetSequenceActors(float gap, int style)
        {
            var axis = Vector3.ProjectOnPlane(demonSpawn.position - playerSpawn.position, Vector3.up).normalized;
            var mid = (playerSpawn.position + demonSpawn.position) * .5f;
            player.ResetFighter(mid - axis * gap * .5f, Quaternion.LookRotation(axis));
            demon.ResetFighter(mid + axis * gap * .5f, Quaternion.LookRotation(-axis));
            player.SelectStyle(style);
            Physics.SyncTransforms();
            SetImpactPause(false);
            leftString.Stop();
            rightString.Stop();
            walkHeld = false;
            hitStopRemaining = bufferTime = 0;
            bufferedAction = DuelAction.None;
        }

        private int TeachSequence(int form, string end, int sign, bool walk, int pause, int moving = 20,
            float gap = 1.18f, bool guard = false, bool interrupted = false)
        {
            ResetSequenceActors(gap, form);
            opponent.ExperimentIntent = guard ? new OpponentIntent(DuelTacticMove.Guard) : new OpponentIntent();
            walkHeld = walk;
            for (int n = 0; n < moving; ++n) RunCommand(new Command { movement = RelativeStep(sign) });
            walkHeld = false;
            for (int n = 0; n < pause; ++n) RunCommand(default);
            bool air = end is "dive" or "land";
            int length = end == "stop" ? 1 : end == "three" ? 3 : 2;
            RunCommand(new Command { press = air ? DuelAction.AirOpener : DuelAction.Quick });
            int start = combatStep, queued = -1;
            bool diving = false;
            for (int i = 0; i < 480; ++i)
            {
                DuelAction action = DuelAction.None;
                if (interrupted && player.ComboLength == length && player.CurrentStrikeResult == StrikeResult.Hit &&
                    hitStopRemaining <= 0 && player.Move != null)
                {
                    // Isolate the case where a real contact was earned but a
                    // subsequent recovery gets interrupted before neutral.
                    player.ReceiveStrike(StrikeResult.Hit, 1, demon.transform.position - player.transform.position);
                    interrupted = false;
                }
                if (air)
                {
                    if (player.AirWindow > 0 && player.CanAct && leftString.Hits < length) action = DuelAction.Quick;
                    if (end == "dive" && !diving && leftString.Hits >= length &&
                        player.Move?.Space == ActionSpace.Air && player.ActionFrame > player.Move.LastHitEnd + 4 &&
                        hitStopRemaining <= 0)
                    {
                        action = DuelAction.AirDive;
                        diving = true;
                    }
                }
                else if (player.Move != null && queued != player.ActionVersion && hitStopRemaining <= 0 &&
                    player.ComboLength < length && player.ActionFrame >= (end == "late" ? 32 : 6))
                {
                    action = end == "branch" ? DuelAction.Branch : DuelAction.Quick;
                    queued = player.ActionVersion;
                }
                RunCommand(new Command { press = action });
                if (player.CanAct && !player.IsAirborne && hitStopRemaining <= 0) break;
            }
            return start;
        }

        internal void VerifySequenceResponse(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "sequence-response.csv"));
            file.WriteLine("form,end,walk,mode,source,previous,begin,rest,opener,travel,pause,actualMovement,expected,started,hit,hurt,result,last,punished,pass");
            int good = 0, total = 0;
            try
            {
                for (int form = 0; form < 4; ++form)
                foreach (string end in new[] { "stop", "pair", "branch", "three", "land", "dive" })
                foreach (bool walk in new[] { true, false })
                foreach (string mode in new[] { "return", "interrupt" })
                {
                    PlaceDefense(1.18f, form);
                    int sign = walk ? -1 : 1;
                    int pause = walk ? 13 : 9;
                    var memory = opponent.Mirror.Sequences;
                    int first = TeachSequence(form, end, sign, walk, pause);
                    int second = TeachSequence(form, end, sign, walk, pause, 22);
                    var s = memory.Learned;
                    ResetSequenceActors(1.18f, form);
                    opponent.ExperimentIntent = null;
                    int began = 0;
                    for (int n = 0; n < 340; ++n)
                    {
                        bool interrupt = mode == "interrupt" && began > 0 && combatStep == began + 2;
                        RunCommand(interrupt ? new Command { press = DuelAction.Quick } : default);
                        var logs = memory.Replays();
                        if (logs.Length == 0) { if (n > 35) break; continue; }
                        began = logs[0].begin;
                        if (logs[0].end > 0 || Finished) break;
                    }
                    var attempts = memory.Replays();
                    var r = attempts.Length == 0 ? null : attempts[0];
                    bool ok = r != null && s != null && r.example == second && r.previous == first &&
                        (mode == "return" ?
                            r.actualMovement >= r.travel / 2 && r.rest - r.begin == s.Lead.Moving &&
                            r.opener - r.rest == s.Lead.Pause && r.started == s.Length && r.hit > 0 && r.hurt == 0 :
                            r.opener == 0 && (r.punished && memory.Learned == null || r.result is "opportunity_closed" or "changed_stride"));
                    file.WriteLine($"{form},{end},{walk},{mode},{r?.example},{r?.previous},{r?.begin},{r?.rest},{r?.opener},{r?.travel},{r?.pause},{r?.actualMovement},{r?.expected},{r?.started},{r?.hit},{r?.hurt},{r?.result},{r?.last},{r?.punished},{ok}");
                    if (ok) good++;
                    total++;
                }
            }
            finally
            {
                opponent.ExperimentIntent = null;
                StartReplay(1214);
            }
            Debug.Log($"Duel QA: sequence response {good}/{total}");
            Check(good == total, "Inspect sequence-response.csv");
        }

        internal void VerifySequenceMemory(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "sequence-examples.csv"));
            file.WriteLine("form,end,walk,side,pause,first,second,examples,records,direction,travel,rest,length,dive,last,pass");
            int total = 0, good = 0;
            try
            {
                for (int form = 0; form < 4; ++form)
                foreach (var end in new[] { "stop", "pair", "branch", "three", "land", "dive" })
                foreach (bool walk in new[] { true, false })
                {
                    int sign = walk ? -1 : 1;
                    int rest = walk ? 13 : 9;
                    PlaceDefense(1.18f, form);
                    var memory = opponent.Mirror.Sequences;
                    int before = TeachSequence(form, end, sign, walk, rest);
                    bool single = memory.Learned == null && memory.Examples().Length == 1;
                    int after = TeachSequence(form, end, sign, walk, rest, 22);
                    var s = memory.Learned;
                    var records = memory.Examples();
                    int length = end == "stop" ? 1 : end is "three" or "dive" ? 3 : 2;
                    bool ok = single && s != null && s.Previous == before && s.Step == after && s.Examples == 2 &&
                        s.Length == length && s.Dive == (end == "dive") && s.Lead.Side == sign &&
                        s.Lead.Pause == rest && s.Lead.Moving >= 19 && s.Lead.Moving <= 22 &&
                        s.Lead.Gait == (walk ? DuelGait.Walk : DuelGait.Run) &&
                        (end != "branch" || DuelCombo.IsBranchInput(s.Links[0].Input));
                    file.WriteLine($"{form},{end},{walk},{sign},{rest},{before},{after},{s?.Examples},{records.Length},{s?.Lead.Direction},{s?.Lead.Moving},{s?.Lead.Pause},{s?.Length},{s?.Dive},{s?.Last.name},{ok}");
                    ++total;
                    if (ok) ++good;
                }
            }
            finally
            {
                opponent.ExperimentIntent = null;
                walkHeld = false;
                StartReplay(1214);
            }
            Debug.Log($"Duel QA: verified player sequence memory {good}/{total}");
            Check(total == good, "Sequence sample mismatch, see sequence-examples.csv");
        }
    }
}
#endif
