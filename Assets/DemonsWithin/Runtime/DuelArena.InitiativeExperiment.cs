#if UNITY_EDITOR_WIN
using System;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelOpponent
    {
        internal bool PreviousDefense;
    }

    public sealed partial class DuelArena
    {
        // Use ordinary buffered player commands, the live motor and both hurtboxes.
        // Neither the script nor the outcome counters are available to the opponent.
        internal void VerifyInitiative(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "exchanges.csv"));
            file.WriteLine("mode,script,style,gap,steps,player,enemy,attacks,openers,firstP,firstD,hit,taken,guard,attempts,dodges,perfect,whiff,caught,counter,counterHits,damage,received,chase,after,lastD,clean,punished,unfinished");
            using var events = new StreamWriter(Path.Combine(folder, "actions.csv"));
            events.WriteLine("mode,script,style,gap,step,tick,distance,pPhase,pVer,pMove,pStart,pStrike,dPhase,dVer,dMove,dStart,dStrike,window,perfect,threat,recognized,source,cue,confirmed,intent,wait,planned,health,other");
            string set = Environment.GetEnvironmentVariable("DEMONS_DEFENSE_SET") ?? "";
            if (set != "before") VerifyInitiativeTiming(folder);
            bool animate = Environment.GetEnvironmentVariable("DEMONS_DEFENSE_ANIMATE") == "1";
            var left = animate ? player.GetComponent<FighterPresentation>() : null;
            var right = animate ? demon.GetComponent<FighterPresentation>() : null;
            string[] scripts = set == "variation"
                ? new[] { "offset", "break", "weave", "three", "still", "punish", "mix", "rush", "stop", "air", "thrust" }
                : new[] { "still", "patient", "away", "circle", "close", "jab", "heavy", "pair", "rush",
                    "delay", "switch", "pressure", "orbit", "guard", "withdraw", "air", "thrust", "lure", "stop" };
            try
            {
                foreach (bool previous in set == "before" ? new[] { true } : new[] { true, false })
                {
                    opponent.PreviousDefense = previous;
                    int rows = 0, moves = 0, hits = 0, loss = 0, dealt = 0, attempts = 0, successful = 0, perfects = 0;
                    foreach (var script in scripts)
                    for (int style = 0; style < 4; style++)
                    foreach (float gap in set == "variation" ? new[] { 1.18f, 1.9f, 3.72f } : new[] { 1.46f, 2.28f, 5.15f })
                    {
                        PlaceDefense(gap, style);
                        float dt = Time.fixedDeltaTime;
                        if (animate)
                        {
                            left.StepAnimation(dt);
                            right.StepAnimation(dt);
                        }
                        int checkUntil = 0, clean = 0, punished = 0;
                        string key = FormattableString.Invariant($"{(previous ? "before" : "after")},{script},{style},{gap:F2}");
                        int pCount = 0, dCount = 0, pOpen = 0, dOpen = 0, pFirst = 0, dFirst = 0, dLast = 0;
                        int hit = 0, taken = 0, guard = 0, dodges = 0, avoided = 0, perfect = 0, whiff = 0, caught = 0;
                        int chase = 0, after = 0, counter = 0, replies = 0, dodge = -1, counterVersion = -1;
                        bool pNew = false, dNew = false, dodging = false, evaded = false, missed = false, just = false;
                        bool fromPerfect = false;
                        inspectStarts = (p, d) =>
                        {
                            pNew = p != player.ActionVersion && player.Move != null;
                            dNew = d != demon.ActionVersion && demon.Move != null;
                            if (pNew)
                            {
                                pCount++;
                                if (pFirst == 0) pFirst = combatStep;
                                if (player.IsGroundOpener) pOpen++;
                            }
                            if (dNew)
                            {
                                dCount++;
                                if (dFirst == 0) dFirst = combatStep;
                                dLast = combatStep;
                                if (demon.IsGroundOpener) dOpen++;
                                if (fromPerfect && d == dodge && demon.Move.Action == DuelAction.Quick)
                                {
                                    Check(opponent.LastChoice.PlanId == 0 &&
                                        opponent.LastChoice.PlanTactic == DuelOpponent.Riposte, key + " mislabeled counter");
                                    counter++;
                                    counterVersion = demon.ActionVersion;
                                }
                            }
                            dodging = demon.Phase == FighterPhase.Dodge && !demon.IsSliding;
                            if (dodging && dodge != demon.ActionVersion)
                            {
                                dodges++;
                                dodge = demon.ActionVersion;
                                evaded = missed = just = false;
                            }
                        };
                        int limit = script == "still" || script == "stop" ? 810 : 580;
                        for (int tick = 0; tick < limit && !Finished; tick++)
                        {
                            int before = combatStep;
                            float distance = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up).magnitude;
                            var command = InitiativeScript(script, tick, distance);
                            fromPerfect = demon.Phase == FighterPhase.Dodge && demon.PerfectDodge;
                            filmLeftHit = filmRightHit = StrikeResult.None;
                            RunCommand(command);
                            if (before == combatStep) continue;
                            if (animate)
                            {
                                left.StepAnimation(dt);
                                right.StepAnimation(dt);
                            }
                            var tree = opponent.LiveTree;
                            if (tree.Intent == DuelTacticMove.Chase)
                            {
                                chase++;
                                if (dFirst > 0) after++;
                            }
                            if (filmLeftHit == StrikeResult.Hit) taken++;
                            if (filmRightHit == StrikeResult.Hit)
                            {
                                hit++;
                                if (demon.ActionVersion == counterVersion) replies++;
                            }
                            if (filmLeftHit == StrikeResult.Guarded) guard++;
                            if (dodging)
                            {
                                if (filmLeftHit == StrikeResult.Dodged && !evaded)
                                {
                                    avoided++;
                                    checkUntil = combatStep + Mathf.RoundToInt(.40f / dt);
                                    evaded = true;
                                    if (missed) { whiff--; missed = false; }
                                }
                                if (demon.PerfectDodge && !just) { perfect++; just = true; }
                                if (filmLeftHit == StrikeResult.Miss && !evaded && !missed) { whiff++; missed = true; }
                                if (filmLeftHit == StrikeResult.Hit) caught++;
                            }
                            if (checkUntil != 0 && filmLeftHit == StrikeResult.Hit)
                            {
                                punished++;
                                checkUntil = 0;
                            }
                            else if (combatStep == checkUntil) { clean++; checkUntil = 0; }
                            if (pNew || dNew || dodging || filmLeftHit != StrikeResult.None || filmRightHit != StrikeResult.None ||
                                tree.Threat || combatStep % 5 == 0 || opponent.DefenseSource != null)
                                events.WriteLine(FormattableString.Invariant($"{key},{combatStep},{tick},{distance:F3},{player.Phase},{player.ActionVersion},{player.Move?.name},{pNew},{filmLeftHit},{demon.Phase},{demon.ActionVersion},{demon.CurrentAction?.name},{dNew},{filmRightHit},{demon.DodgeWindow},{demon.PerfectDodge},{tree.Threat},{opponent.Perception.Recognized},{opponent.DefenseSource},{opponent.DefenseEvidence},{opponent.DefenseConfirmed},{tree.Intent},{tree.Wait:F2},{opponent.Mirror.AnswerPending},{player.Health},{demon.Health}"));
                        }
                        inspectStarts = null;
                        int damage = player.MaxHealth - player.Health, received = demon.MaxHealth - demon.Health;
                        file.WriteLine($"{key},{combatStep},{pCount},{dCount},{pOpen},{dOpen},{pFirst},{dFirst},{hit},{taken},{guard},{dodges},{avoided},{perfect},{whiff},{caught},{counter},{replies},{damage},{received},{chase},{after},{dLast},{clean},{punished},{(checkUntil != 0 ? 1 : 0)}");
                        if (!previous)
                        {
                            if (script is "still" or "close")
                                Check(pCount == 0 && dCount == 1 && dFirst * dt >= 5.4f && after == 0 &&
                                    chase * dt <= 1.8f && opponent.LastChoice.PlanId == 0 &&
                                    opponent.LastChoice.PlanTactic == DuelOpponent.Invitation, key + " opening");
                            if (script is "patient" or "away" or "circle")
                                Check(pCount == 0 && dCount == 0 && chase == 0, key + " chased");
                            if (script == "stop")
                                Check(dCount <= 1 && after == 0, key + " ignored disengagement");
                        }
                        rows++; moves += dCount; hits += hit; loss += received; dealt += damage;
                        attempts += dodges; successful += avoided; perfects += perfect;
                        Check(perfect <= avoided && avoided + whiff <= dodges && replies <= counter &&
                            clean + punished + (checkUntil != 0 ? 1 : 0) == avoided, key + " duplicate attribution");
                    }
                    events.Flush();
                    file.Flush();
                    Debug.Log($"[Pro] {(previous ? "before" : "after")} rows={rows}, starts={moves}, hits={hits}, damage={dealt}, taken={loss}, evaded={successful}/{attempts}, perfect={perfects}");
                }
                if (set == "") VerifyPressureDuel();
            }
            finally
            {
                inspectStarts = null;
                opponent.PreviousDefense = false;
            }
        }

        // Repeat the drill through player commands. The extra launcher must
        // follow a real hit, never a blocked or merely requested counter.
        private void VerifyPressureDuel()
        {
            bool initial = opponent.PressureDuel;
            int counters = 0, lifts = 0, hits = 0;
            try
            {
                opponent.PressureDuel = true;
                for (int style = 0; style < 4; style++)
                {
                    PlaceDefense(1.46f, style);
                    int confirmed = -1, lift = -1;
                    inspectStarts = (_, prior) =>
                    {
                        if (demon.ActionVersion == prior || demon.Move == null) return;
                        if (opponent.LastChoice.PlanTactic == DuelOpponent.RiposteLift)
                        {
                            Check(prior == confirmed && opponent.LastChoice.PlanId == 0 &&
                                demon.Move.Space == ActionSpace.GroundLaunch,
                                $"Counter launch at {combatStep} after {prior}, expected hit {confirmed}, " +
                                $"plan {opponent.LastChoice.PlanId}, move {demon.Move.name}/{demon.Move.Space}");
                            lift = demon.ActionVersion;
                            lifts++;
                        }
                        confirmed = -1;
                    };
                    for (int t = 0; t < 360 && !Finished; t++)
                    {
                        filmLeftHit = filmRightHit = StrikeResult.None;
                        RunCommand(InitiativeScript("heavy", t, Vector3.Distance(
                            player.transform.position, demon.transform.position)));
                        if (filmRightHit != StrikeResult.Hit) continue;
                        if (demon.ActionVersion == lift) hits++;
                        if (opponent.LastChoice.PlanTactic != DuelOpponent.Riposte) continue;
                        confirmed = filmRightVersion;
                        counters++;
                    }
                    inspectStarts = null;
                    PlaceDefense(1.46f, style);
                    for (int t = 0; t < 690 && !Finished; t++) RunCommand(default);
                    Check(opponent.Mirror.Snapshot().demonStarts <= 1, "Pressure carried into quiet round");
                }
                Check(lifts > 0 && lifts <= counters && hits <= lifts, "Missing or duplicate follow-up");
                Debug.Log($"[Pro] Pressure: {counters} counters hit, {lifts} launch attempts, {hits} landed");
            }
            finally
            {
                inspectStarts = null;
                opponent.PressureDuel = initial;
            }
        }

        // Only the history is supplied. From the fourth beat onward use the
        // ordinary player motor, opponent, hit checks and hit stop. A feint at
        // that point must produce the same scheduled step as a genuine attack.
        private void VerifyInitiativeTiming(string folder)
        {
            using var checks = new StreamWriter(Path.Combine(folder, "commitment.csv"));
            checks.WriteLine("action,case,at,commit,schedule,used,side,attempt,hit,result,outcome");
            float dt = Time.fixedDeltaTime;
            int count = 0, correct = 0;
            foreach (var action in new[] { DuelAction.Quick, DuelAction.Thrust })
            foreach (var test in new[] { "same", "wait", "late", "swap", "onlyTwo", "reset", "uneven" })
            {
                const int period = 90, at = 320;
                const float distance = 1.42f;
                PlaceDefense(distance, 0);
                var memory = opponent.Mirror.Cadence;
                var move = action == DuelAction.Quick ? player.Loadout.Styles[0].Ground : player.GetMove(action);
                int travel = action == DuelAction.Quick ? 11 : 10;
                for (int i = test == "onlyTwo" ? 1 : 0; i < 3; i++)
                {
                    int cue = at - (3 - i) * period + (test == "uneven" && i == 1 ? 21 : 0);
                    memory.BeginStep(cue, dt);
                    memory.Observe(cue, move, 101 + i, distance);
                    memory.BeginStep(cue + travel, dt);
                    memory.Contact(101 + i, StrikeResult.Hit);
                    memory.Contact(101 + i, StrikeResult.Hit);
                }
                if (test == "reset") opponent.ResetOpponent();
                combatStep = at - 29;
                int input = test == "wait" ? 0 : at + (test == "late" ? 24 : 0);
                int dodge = 0;
                for (int i = 0; i < 102 && combatStep < at + 55; i++)
                {
                    RunCommand(new Command { press = combatStep + 1 != input || hitStopRemaining > 0 ? DuelAction.None :
                        test == "swap" ? DuelAction.Delayed : action });
                    if (dodge == 0 && demon.Phase == FighterPhase.Dodge) dodge = combatStep;
                }
                var events = memory.Events();
                var w = events.Length > 0 ? events[0] : null;
                checks.WriteLine($"{action},{test},{at},{w?.committed},{w?.scheduled},{w?.applied},{w?.side},{input},{w?.contact},{w?.result},{w?.outcome}");
                bool bet = test is "same" or "wait" or "late" or "swap";
                if (bet)
                {
                    Check(events.Length == 1 && w.first < w.second && w.second < w.third && w.third < w.committed &&
                        w.expected == at && w.committed < at && w.scheduled == at + travel - Mathf.RoundToInt(.10f / dt) &&
                        w.applied == w.scheduled && dodge == w.applied && w.plan == 0 && w.side == 1,
                        "Retimed after commitment " + action + " " + test);
                    if (test == "same")
                    {
                        Check(w.result == "Dodged" && w.outcome == "covered", "Missed timed evade " + action);
                        correct++;
                    }
                    else Check(w.outcome == (test == "swap" ? "changed" : "no_contact") && memory.Tricked == 1,
                        "Ignored disproof " + test);
                }
                else Check(events.Length == 0 && (dodge == 0 || dodge > at), "Speculative step " + test);
                count++;
            }
            // A change in starting gap alone shouldn't erase a demonstrated
            // closing beat. An earlier miss or a distant contact must erase it.
            foreach (var action in new[] { DuelAction.Quick, DuelAction.Thrust })
            foreach (string test in new[] { "close", "miss", "outside", "beyond", "slow" })
            {
                var rhythm = new DuelCadence();
                var move = action == DuelAction.Quick ? player.Loadout.Styles[0].Ground : player.GetMove(action);
                int from = 20;
                foreach (float start in new[] { 3.45f, 2.62f, 1.84f })
                {
                    rhythm.BeginStep(from, dt);
                    rhythm.Observe(from, move, from, start);
                    rhythm.BeginStep(from + (test == "slow" && from == 110 ? 19 : 11), dt);
                    rhythm.Contact(from, test == "miss" && from == 110 ? StrikeResult.Miss : StrikeResult.Hit,
                        test == "outside" && from == 110 ? 3.1f : 1.3f);
                    from += 90;
                }
                rhythm.BeginStep(from - 5, dt);
                bool bet = rhythm.TryCommit(test == "beyond" ? 4.9f : 3.6f, true, true, Vector2.right,
                    0, out _, timeStep: true);
                Check(bet == (test == "close") && (!bet || rhythm.Recent.scheduled == from + 6),
                    "Unexpected closing forecast " + action + " " + test);
                count++;
            }
            foreach (var interrupt in new[] { "retreat", "block", "circle" })
            {
                PlaceDefense(5.6f, 0);
                bool approached = false, stopped = false;
                for (int t = 0; t < 600; t++)
                {
                    bool change = t >= 282 && t < 350;
                    RunCommand(new Command { block = change && interrupt == "block", movement = change ?
                        interrupt == "retreat" ? RelativeStep(0, -.8f) :
                        interrupt == "circle" ? RelativeStep(.78f) : default : default });
                    if (opponent.Offering) approached = true;
                    else if (approached) stopped = true;
                    Check(!stopped || !opponent.Offering, "Restarted a cancelled probe " + interrupt);
                }
                Check(approached && stopped && opponent.Mirror.Snapshot().demonStarts == 0, "Failed to disengage " + interrupt);
                count++;
            }
            Debug.Log($"[Pro] Timing and disengagement {count} checks, {correct} on-beat dodges");
        }

        private Command InitiativeScript(string script, int t, float gap)
        {
            if (script is "switch" or "pressure" or "orbit" or "guard" or "withdraw") return EntryScript(script, t);
            walkHeld = script != "rush";
            if (script is "patient" or "away" or "circle" or "close" or "still")
                return new Command { block = script == "patient", movement = script switch
                {
                    "circle" => RelativeStep(.84f, 0f),
                    "away" => RelativeStep(0f, -.72f),
                    "close" when gap > 1.48f => RelativeStep(0f, .82f),
                    _ => default
                }};
            int period = script switch
            {
                "rush" => 49, "weave" => 77, "offset" or "punish" => 93, "three" => 98,
                "air" => 106, "delay" or "lure" => 91, _ => 73
            };
            int number = t / period, beat = t % period;
            int pause = script switch
            {
                "delay" or "offset" => number % 2 == 0 ? 17 : 31,
                "break" when number == 3 => 39,
                "punish" => 28, "rush" => 5, _ => 18
            };
            bool hold = script == "stop" && number > 0 || script == "lure" && number == 3;
            bool next = script is "pair" or "three" or "weave" or "break" or "rush" or "punish";
            bool fire = beat == pause || next && beat == pause + 14 || script == "three" && beat == pause + 29;
            DuelAction attack = script switch
            {
                "heavy" => DuelAction.Delayed, "air" => DuelAction.AirOpener, "thrust" => DuelAction.Thrust,
                "mix" when number % 3 == 0 => DuelAction.Delayed, "mix" when number % 3 == 2 => DuelAction.Thrust,
                _ => DuelAction.Quick
            };
            return new Command
            {
                movement = hold ? default : RelativeStep(script == "weave" ? (number % 2 == 0 ? .52f : -.52f) : 0f,
                    gap > 1.52f ? .84f : 0f),
                press = !hold && fire ? attack : DuelAction.None,
                block = script == "punish" && beat >= 52
            };
        }
    }
}
#endif
