#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        // This fixture pins only a choice and an earlier sample. Both characters, animation
        // windows, hit boxes, guarding, interruption, playback and step accounting are live.
        internal void PinPair(DuelImitation memory)
        {
            BindStyle(memory);
            active = true;
            plan = new Strategy
            {
                Id = 54, Window = 2, Goal = "read_style", Names = new[] { PairEcho },
                Branches = new[] { DuelTacticMove.None }, Expires = fightTime + 3f,
                GroundPair = memory.GroundPair, Lesson = memory.Candidate
            };
        }

        internal void ExpirePairForCheck()
        {
            if (plan != null) plan.Expires = fightTime;
        }
    }

    public sealed partial class DuelOpponent
    {
        internal void UsePairFixture()
        {
            llmMode = adaptToPlayer = ImitationEnabled = CopyOpeners = true;
            wait = 0f;
            Tactics.PinPair(Imitation);
        }
    }

    public sealed partial class DuelArena
    {
        internal void VerifyGroundPairs(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "ground-pairs.csv"));
            file.WriteLine("form,route,case,previous,source,second,delay,plan,started,finished,actualDelay,clip,contact,reason,seenMs,readMs,threat");
            int valid = 0, played = 0, rejected = 0, swaps = 0;
            try
            {
                for (int form = 0; form < 4; ++form)
                foreach (var input in new[] { DuelAction.Quick, DuelAction.Branch })
                {
                    foreach (string mode in new[] { "repeat", "late", "blocked", "expired", "overlap", "switch" })
                        Replay(form, input, mode);
                    if (form == 0) Replay(form, input, "intercept");
                    if (form == 0 && input == DuelAction.Quick)
                    {
                        Replay(form, input, "read_boundary");
                        Replay(form, input, "below_read_time");
                    }
                }
            }
            finally
            {
                opponent.ExperimentIntent = null;
                StartReplay(1214);
            }
            Debug.Log($"Duel QA: ground pairs {played}/{valid}, rejects {rejected}, switches {swaps}");
            Check(played == 28 && valid == 28 && rejected == 16 && swaps == 8, "Two-move replay audit failed");

            void Replay(int form, DuelAction route, string mode)
            {
                PlaceDefense(1.05f, form);
                Pose p = new(player.transform.position, player.transform.rotation);
                Pose d = new(demon.transform.position, demon.transform.rotation);
                opponent.ExperimentIntent = new OpponentIntent();
                string label = $"{form}/{route}/{mode}";
                var memory = opponent.Imitation;
                void ResetActors()
                {
                    player.ResetFighter(p.position, p.rotation);
                    player.SelectStyle(form);
                    demon.ResetFighter(d.position, d.rotation);
                    Physics.SyncTransforms();
                    SetImpactPause(false);
                    hitStopRemaining = bufferTime = 0;
                    bufferedAction = DuelAction.None;
                }

                void Show(DuelAction input)
                {
                    ResetActors();
                    RunCommand(new Command { press = DuelAction.Quick });
                    bool sent = false;
                    var link = player.Loadout.StyleChains.Links.Find(edge => edge.From == player.Move && edge.Input == input);
                    Check(link != null, "Missing ground route " + label);
                    int earliest = mode == "late" ? link.OpenFrame + 7 : 4;
                    for (int t = 0; t < 135 && player.ComboLength < 2; ++t)
                    {
                        bool press = !sent && player.ActionFrame >= earliest && hitStopRemaining <= 0;
                        if (press) sent = true;
                        RunCommand(new Command { press = press ? input : DuelAction.None });
                    }
                    Check(player.ComboLength == 2 && memory.GroundPair.Route == input,
                        $"Missing real two-move example {label} {player.LastComboFeedback} / {memory.GroundPair.Route}");
                    if (mode == "late")
                        Check(memory.GroundPair.Gap * Time.fixedDeltaTime * link.From.Rate >= link.OpenFrame + 5f,
                            "Late input did not delay the second move " + label);
                }

                Show(route);
                Check(!memory.GroundPair.Learned, "One example unlocked a pair");
                Show(route);
                var pair = memory.GroundPair;
                Check(pair.Learned && pair.Previous > 0 && pair.Previous < pair.Opener && pair.Second > pair.Opener,
                    "Invalid pair provenance " + label);
                if (mode == "switch")
                {
                    var other = route == DuelAction.Quick ? DuelAction.Branch : DuelAction.Quick;
                    Show(other);
                    Check(!memory.GroundPair.Learned && !pair.Current(memory.GroundPair, combatStep + 1) &&
                        memory.Followup(pair.From).To == null, "Old branch survived the first switch");
                    Show(other);
                    Check(memory.GroundPair.Learned && memory.GroundPair.To != pair.To &&
                        memory.Followup(pair.From).To == memory.GroundPair.To, "New branch did not replace the old one");
                    file.WriteLine($"{form},{route},{mode},{pair.Previous},{pair.Opener},{pair.Second},{pair.Gap},0,0,0,0,{memory.GroundPair.To.name},,new_link,,,");
                    ++swaps;
                    return;
                }

                ResetActors();
                opponent.ExperimentIntent = null;
                opponent.UsePairFixture();
                int start = 0;
                bool swapped = false;
                bool sawThreat = false;
                int visible = 0;
                float seen = 0, latency = 0;
                for (int t = 0; t < 150; ++t)
                {
                    int age = start > 0 ? combatStep - start : -1;
                    // Keep the original +1 (180 ms) boundary. Recognition here
                    // depends on the sampled latency and the previous openers.
                    // +3 (140 ms) is strictly below even a familiar tell.
                    bool challenge = !swapped && hitStopRemaining <= 0 &&
                        (mode == "overlap" && age == pair.Gap - 5 ||
                         mode == "intercept" && age == (route == DuelAction.Quick ? 0 : 1) ||
                         mode == "read_boundary" && age == 1 ||
                         mode == "below_read_time" && age == 3);
                    if (challenge) swapped = true;
                    if (mode == "expired" && age >= 3) opponent.Tactics.ExpirePairForCheck();
                    RunCommand(new Command { press = challenge ? DuelAction.Quick : DuelAction.None,
                        block = mode == "blocked" && start > 0 });
                    if (swapped && opponent.LiveTree.Threat) sawThreat = true;
                    if (swapped && opponent.Perception.Start > start)
                    {
                        visible = opponent.Perception.Start;
                        seen = Mathf.Max(seen, opponent.Perception.Age);
                        latency = opponent.Perception.Latency;
                    }
                    if (start == 0 && demon.Move != null && opponent.LastChoice.PlanTactic == LlmTacticsPlanner.PairEcho)
                        start = combatStep;
                    if (start > 0 && (combatStep - start >= pair.Gap + 2 || opponent.PlayedPairAt > 0)) break;
                }

                var events = opponent.Tactics.Audit();
                var cancelled = Array.Find(events, e => e.kind == "pair_cancelled");
                int end = opponent.PlayedPairAt;
                file.WriteLine($"{form},{route},{mode},{pair.Previous},{pair.Opener},{pair.Second},{pair.Gap},54,{start},{end},{(end>0?end-start:0)},{pair.To.name},{filmRightHit},{cancelled.reason},{Mathf.RoundToInt(seen * 1000)},{Mathf.RoundToInt(latency * 1000)},{sawThreat}");
                Check(start > pair.Second, $"No valid plan start {label}, lesson {pair.Second}, {start}, {opponent.LastChoice.Tactic}");
                if (mode == "blocked" || mode == "expired")
                {
                    Check(end == 0 && !string.IsNullOrEmpty(cancelled.reason) &&
                        (mode != "blocked" || cancelled.reason == "different_contact"),
                        $"Invalid pair accepted {label}: {end} {cancelled.reason} {filmRightHit}");
                    rejected++;
                }
                else
                {
                    ++valid;
                    bool ok = end == start + pair.Gap && demon.Move == pair.To &&
                        opponent.ContinuationExample == pair.Second && opponent.CurrentBehavior.planId == 54 &&
                        opponent.CurrentBehavior.parentPlanId == 54 && (mode != "overlap" || swapped) &&
                        (mode != "intercept" || swapped && sawThreat && seen >= latency) &&
                        (mode != "read_boundary" || swapped && Mathf.Abs(seen - .18f) < .001f &&
                            latency >= .155f && sawThreat == (seen + .0001f >= latency)) &&
                        (mode != "below_read_time" || swapped && !sawThreat && seen > 0 &&
                            seen < .155f && seen < latency);
                    if (ok) ++played;
                    else Debug.LogWarning($"Pair fixture {label}: {start} + {pair.Gap}, got {end}, {cancelled.reason} " +
                        $"example {opponent.ContinuationExample}/{pair.Second}, plan {opponent.CurrentBehavior.planId}/" +
                        $"{opponent.CurrentBehavior.parentPlanId}, swapped {swapped}, threat {sawThreat}, observed {visible} age {seen:F3}/{latency:F3}");
                }
            }
        }
    }
}
#endif
