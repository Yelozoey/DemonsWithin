#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        // Learn from actual character controllers. The profile never sees the
        // command that is about to be applied, only completed public movement.
        private DuelStrideProfile LearnEntry(bool patient, int side)
        {
            DuelStrideProfile sample = default;
            float dt = Time.fixedDeltaTime;
            for (int example = 0; example < 4; example++)
            {
                PlaceDefense(patient ? 3.1f : 4.5f, 0);
                int steps = 34 + example * 2;
                int end = steps + (patient ? 11 : 0);
                for (int i = 0; i <= end; i++)
                {
                    int before = player.ActionVersion;
                    var axis = i < steps ? new Vector2(side * .68f, .65f) * (patient ? .54f : 1f) : Vector2.zero;
                    player.Step(demon, axis, i == end ? DuelAction.Quick : DuelAction.None, false, dt,
                        gait: patient ? DuelGait.Walk : DuelGait.Run, playerControlled: true);
                    bool opened = before != player.ActionVersion && player.IsGroundOpener;
                    sample.Observe(player, demon, opened, dt);
                    if (i == end) Check(opened, "Missing demonstration");
                }
            }
            return sample;
        }

        private static void VerifyCounterCover()
        {
            const float dt = .02f;
            foreach (string variant in new[] { "matched", "stopped", "other", "late", "paid", "restarted", "changed", "dodge", "fresh" })
            {
                var log = new DuelMoveReport();
                log.History.Openers = 1;
                var prior = new DuelMoveReport.Row { id = 1, player = true, attack = true, step = 40,
                    segment = 3, asset = "third", actorVersion = 3 };
                log.Add(prior, default);
                log.Contact(49, true, 3, StrikeResult.Guarded, 6, 3);
                log.RememberBlock(49, 5, 3, dt);
                Check(!log.MaintainBlock(64, 1, 49, 5, out _), "Held without historical loss");
                var finisher = new DuelMoveReport.Row { id = 2, player = true, attack = true, step = 64,
                    segment = variant == "restarted" ? 1 : 4, asset = "finisher", actorVersion = 4 };
                log.Add(finisher, default);
                var attempt = new DuelMoveReport.Row { id = 3, attack = true, step = 73, actorVersion = 6 };
                log.Add(attempt, new DuelBehaviorExecution());
                if (variant == "paid") log.Contact(74, false, 6, StrikeResult.Hit, 14, 6);
                if (variant != "stopped")
                {
                    int strike = variant == "late" ? 96 : 76;
                    log.Contact(strike, true, 4, StrikeResult.Hit, 30, 4);
                    log.Contact(strike, false, 6, StrikeResult.None, 0, 7);
                }
                log.History.Openers++;
                var guard = new DuelMoveReport.Row { id = 4, player = true, attack = true, step = 130,
                    segment = 2, asset = "second", actorVersion = 9, usedAt = 151,
                    used = variant == "dodge" ? LlmTacticsPlanner.LeaveString : LlmTacticsPlanner.CoverString };
                log.Add(guard, default);
                var block = new DuelMoveReport.Row { id = 5, player = true, attack = true, step = 147,
                    segment = 3, asset = variant == "other" ? "different" : "third", actorVersion = 10 };
                log.Add(block, default);
                log.Contact(156, true, 10, StrikeResult.Guarded, 6, 10);
                log.RememberBlock(156, 11, variant == "fresh" ? 9 : 10, dt);
                int held = 0;
                for (int step = 167; step < 211; step++)
                    if (log.MaintainBlock(step, 4, 156, variant == "changed" ? 12 : 11, out int evidence))
                    {
                        Check(evidence == 76 && step <= 185, "Overlong hold or wrong evidence");
                        held++;
                    }
                Check(held == (variant == "matched" ? 19 : 0) && block.usedAt == 0 &&
                    (held == 0 || block.coverLoss == finisher.id && block.coverPlan == guard.id),
                    "Bad after-block response " + variant);
            }
        }

        private void VerifyTravelLifecycle(string folder)
        {
            VerifyCounterCover();
            var slow = LearnEntry(true, -1);
            var fast = LearnEntry(false, 1);
            Check(slow.EntryWeight > .99f && slow.PreAttackRest >= .19f && fast.PreAttackRest == 0f &&
                slow.EntrySide < -.35f && fast.EntrySide > .35f && fast.EntryPace > slow.EntryPace &&
                fast.MovingAttack > .85f && slow.MovingAttack < .15f, "Visible approach history mixed");
            using var trace = new StreamWriter(Path.Combine(folder, "travel-life.csv"));
            trace.WriteLine("case,id,from,step,tactic,start,end,carried,metres,seconds,setup,interrupted,resumed,stop,then,hit,damage,loss,heading,pace,rest,actualSide,arc,peak");
            var failures = new List<string>();
            float measuredWalk = 0f;
            foreach (string sample in new[] { "steady", "rush", "arcLeft", "arcRight", "stagger", "renew", "deadline", "turned", "answered" })
            {
                bool profile = sample is "steady" or "rush";
                bool shield = !profile && sample is not ("turned" or "answered");
                bool arc = sample is "arcLeft" or "arcRight";
                var history = sample is "steady" or "arcLeft" ? slow : fast;
                PlaceDefense(shield ? 2.65f : profile ? 5.76f : 5.18f, 0);
                var probe = new DeviceProbe { preferred = LlmTacticsPlanner.MoveReply(
                    shield ? "侧移观察" : profile ? "远距靠近" : "闪身截步") };
                var backend = new DuelDeviceBackend(probe);
                var config = new LlmTacticsSettings();
                config.UseDevice(backend);
                opponent.UseStickFixture(config);
                var planner = opponent.Tactics;
                try
                {
                    if (profile || arc) opponent.Mirror.Strides = history;
                    for (int i = 0; i < 42; i++)
                    {
                        planner.ReadFixture(combatStep, player, demon);
                        RunCommand(new Command { block = shield && i < 32 });
                    }
                    DuelMoveReport.Travel first = null;
                    int simulated = -1;
                    for (int i = 0; i < 146; i++)
                    {
                        if (sample is "turned" or "answered" && simulated < 0 &&
                            planner.StickReport.moves.Exists(r => r.spacingOf > 0))
                            simulated = i;
                        // Deliver the completed choice only after the observed
                        // intent changed. The combat simulation keeps running.
                        if (simulated < 0 || i >= simulated + 5)
                            planner.ReadFixture(combatStep, player, demon);
                        if (first is { movedSteps: >= 9 } && simulated < 0)
                        {
                            if (sample == "stagger") { demon.Interrupt(); simulated = i; }
                            if (sample == "deadline") { planner.CheckTravelDeadline(combatStep); break; }
                        }
                        Vector2 move = default;
                        if (profile && i is >= 20 and < 26) move = RelativeStep(.18f);
                        if (!shield && !profile && i >= 6)
                            move = simulated < 0 ? RelativeStep(0f, -.34f) : RelativeStep(.78f);
                        RunCommand(new Command { movement = move,
                            press = i == 0 ? shield ? DuelAction.Delayed : DuelAction.Quick :
                                sample == "answered" && simulated == i ? DuelAction.Quick : DuelAction.None,
                            block = sample == "renew" && i is >= 52 and < 96 });
                        if (planner.Travel is { movedSteps: > 0 } leg) first ??= leg;
                    }
                    var rows = planner.StickReport.moves;
                    foreach (var r in rows)
                    {
                        if (r.travel is not { } t) continue;
                        trace.WriteLine(FormattableString.Invariant($"{sample},{r.id},{t.continuedFrom},{r.step},{t.tactic},{t.firstStep},{t.lastStep},{t.Carried:F2},{t.path:F3},{t.moved:F2},{t.setupSeconds:F2},{t.pauses},{t.resumes},{t.result},{t.followedBy},{t.followResult},{t.followDamage},{t.receivedDamage},{history.EntrySide:F2},{history.EntryPace:F2},{history.PreAttackRest:F2},{t.side},{t.angle:F2},{t.maxPower:F3}"));
                        Check(t.moved <= t.commanded + .0001f && t.firstStep == r.usedAt &&
                            (!string.IsNullOrEmpty(t.result) || planner.ActivePlanId == r.id),
                            "Use without motion or missing end");
                        if (t.followedBy > 0)
                        {
                            var strike = rows[t.followedBy - 1];
                            Check(strike.followedTravel == r.id && !strike.player && strike.attack &&
                                strike.step == t.afterAttack && strike.damage == t.followDamage &&
                                strike.strike == t.followResult && r.linkedDamage == 0, "Misattributed attack");
                        }
                    }
                    Check(first != null, "No physical route");
                    if (arc)
                    {
                        Check(first.tactic == DuelApproach.Orbit && first.directionChanges == 0 &&
                            first.side == (sample == "arcLeft" ? -1 : 1) && first.moved > .28f,
                            "Same orbit answer ignored the player's side");
                        float speed = first.sideways / first.moved;
                        if (sample == "arcLeft") measuredWalk = speed;
                        else Check(measuredWalk > 0f && speed > measuredWalk * 1.25f,
                            "Same orbit answer ignored the player's pace");
                    }
                    if (sample == "stagger") Check(first.pauses == 1 && first.resumes == 1 &&
                        Array.FindAll(planner.Audit(), a => a.kind == "used" && a.requestId == first.planId &&
                            a.step >= first.firstStep).Length == 1, "Stun reset timing or credited twice");
                    if (sample == "steady") Check(first.setupSeconds is >= .1f and <= .18f,
                        "No learned pre-strike pause");
                    if (sample == "rush") Check(first.setupSeconds == 0f, "Forced pause during rush");
                    if (sample == "renew") Check(rows.Exists(r => r.travel is { continuedFrom: > 0 } next &&
                        next.Carried > 0f && next.movingAtStart), "Lost continuity on same movement");
                    if (sample == "deadline") Check(first.result == "Strategy window ended", "Didn't expire");
                    if (sample is "turned" or "answered")
                    {
                        var change = rows.Find(r => r.spacingOf > 0);
                        Check(change != null && change.appliedAt == 0 && change.usedAt == 0 &&
                            change.reviewedAt > change.step && change.selection?.tactic == DuelApproach.Blink,
                            "Applied the old intercept");
                    }
                }
                catch (InvalidOperationException e) { failures.Add(sample + " " + e.Message); }
                finally
                {
                    planner.Stop("Rematch", combatStep);
                    backend.Close();
                }
            }
            Check(failures.Count == 0, string.Join(" | ", failures));
            Debug.Log("[P0] Pace, pre-strike pause, real stagger, renewal, deadline, turn and counter passed");
        }
    }

    public sealed partial class LlmTacticsPlanner
    {
        // Advance only this fixture's clock. No wall-clock wait or model call.
        internal void CheckTravelDeadline(int step)
        {
            Check(Travel is { firstStep: > 0 } && StrategyRemaining is > 0f and < 3f, "Fresh 3 s after adoption");
            int id = ActivePlanId;
            float budget = StrategyRemaining;
            Interrupt("entry_reacting", step);
            fightTime += budget - .01f;
            ExpireStrategy(step + 1);
            Check(ActivePlanId == id && PauseReason != null && StrategyRemaining < .02f, "Premature timeout");
            fightTime += .02f;
            ExpireStrategy(step + 2);
            Check(ActivePlanId == 0, "Suspension extended the decision");
        }
    }
}
#endif
