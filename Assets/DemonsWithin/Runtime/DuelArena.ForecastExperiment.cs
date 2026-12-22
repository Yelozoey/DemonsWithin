#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        private Strategy withheldForecast;
        // Pin two choices only. The demonstrations, clock, landing, interrupts,
        // strategy review, movement and hit resolution all come from the duel.
        internal void PinForecast(DuelMirror source, DuelImitation memory, string mode)
        {
            Mirror = source;
            BindStyle(memory);
            active = true;
            var example = memory.Candidate;
            int air = source.Air.Example(example.Asset);
            int version = source.Cadence.Revision;
            Check(example.Matches >= 3 && (mode == "interval" || air > 0) && source.Cadence.Forecast,
                $"Missing demonstrations for {mode}: starts={example.Matches}, air={air}, streak={source.Cadence.Streak}, forecast={source.Cadence.Forecast}");
            Strategy Make(int id, string name) => new()
            {
                Id = id, Window = id, Goal = "read_style", Names = new[] { name },
                Branches = new[] { DuelTacticMove.None }, Expires = fightTime + 3f, Lesson = example,
                BeatRevision = version, AirExample = air
            };
            plan = Make(71, mode == "existing" ? GuardEcho : "mirror_opener");
            queuedPlan = Make(72, mode is "guard" or "bad_air" ? GuardEcho : BeatStep);
            if (mode == "interval")
            {
                // Isolate the execution clock from the promotion test below.
                // The abbreviated history has no live attack initiative.
                plan = queuedPlan;
                queuedPlan = null;
                return;
            }
            if (mode == "wrong_beat") queuedPlan.BeatRevision--;
            if (mode == "bad_air") queuedPlan.AirExample = 1;
            if (mode == "expired") queuedPlan.Expires = fightTime;
            if (mode == "old") queuedPlan.Id = 70;
            if (mode == "late")
            {
                withheldForecast = queuedPlan;
                queuedPlan = null;
            }
        }

        internal void DeliverForecastForCheck()
        {
            queuedPlan = withheldForecast;
            withheldForecast = null;
        }

        internal void EndForecastForCheck() { if (plan?.Id == 72) plan.Expires = fightTime; }
    }

    public sealed partial class DuelOpponent
    {
        internal void ForecastFixture(string mode)
        {
            llmMode = adaptToPlayer = ImitationEnabled = CopyOpeners = true;
            Tactics.PinForecast(Mirror, Imitation, mode);
        }

        internal void StepSideForCheck(int side) => evasions = side < 0 ? 1 : 0;
    }

    public sealed partial class DuelArena
    {
        // Supply just the previously resolved beat and the chosen strategy.
        // From here on, exercise the normal motor, i-frames and hit test.
        internal void VerifyAnticipatedStep(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder,"step-timing.csv"));
            log.WriteLine("form,gap,case,expected,commit,applied,side,attempt,contact,result,outcome,healthLost,clip,peakTravel");
            int count = 0, hits = 0, dodged = 0, timely = 0;
            const int due = 390;
            try
            {
                for (int style = 0; style < 4; style++)
                foreach (float gap in new[] { 1.1f, 1.42f })
                foreach (int sign in new[] { 1, -1 })
                {
                    foreach (string test in new[] { "on_beat", "ahead", "stop", "hold", "late", "swap" })
                    {
                        PlaceDefense(gap, style);
                        var memory = opponent.Mirror.Cadence;
                        var move = player.Loadout.Styles[style].Launch;
                        for (int n = 0; n < 3; n++)
                        {
                            int start = 30 + 120 * n;
                            memory.BeginStep(start, Time.fixedDeltaTime);
                            opponent.Imitation.Add(move, start, .8f, gap);
                            memory.Observe(start, move, 900+n, gap);
                            memory.BeginStep(start + 9, Time.fixedDeltaTime);
                            memory.Contact(900+n, StrikeResult.Hit);
                        }
                        combatStep = due - 16;
                        opponent.ForecastFixture("interval");
                        opponent.StepSideForCheck(sign);
                        Vector3 origin = demon.transform.position;
                        string clip = null;
                        float travel = 0f;
                        int at = test switch
                        {
                            "ahead" => due - 3,
                            "hold" => due + 6,
                            "late" => due + 21,
                            "stop" => 0,
                            _ => due
                        };
                        for (int i = 0; i < 96 && combatStep < due + 55 && !Finished; i++)
                        {
                            RunCommand(new Command { press = combatStep + 1 == at && hitStopRemaining <= 0 ?
                                test == "swap" ? DuelAction.Thrust : DuelAction.AirOpener : DuelAction.None });
                            if (demon.Phase == FighterPhase.Dodge)
                            {
                                clip ??= demon.CurrentAction.name;
                                travel = Mathf.Max(travel, Vector3.Distance(origin, demon.transform.position));
                            }
                        }

                        var events = memory.Events();
                        Check(events.Length == 1, $"Expected one timed decision at {gap}/{style}/{test}");
                        var w = events[0];
                        int lost = demon.MaxHealth - demon.Health;
                        log.WriteLine(FormattableString.Invariant(
                            $"{style},{gap:F2},{test},{w.expected},{w.committed},{w.applied},{w.side},{at},{w.contact},{filmLeftHit},{w.outcome},{lost},{clip},{travel:F3}"));
                        Check(w.choice == "step" && w.plan == 72 && w.expected == due &&
                            w.committed == due - 4 && w.applied == w.committed && (at == 0 || w.committed < at) &&
                            w.side == sign && (at != 0 || w.outcome == "no_contact") &&
                            clip == demon.Loadout.Dodges.Step(sign == 1 ? 1 : 3)?.name && travel < 1.24f,
                            $"Reactive step {style}/{gap}/{test} at {w.committed}/{w.applied} by {w.plan}");
                        if (test is "hold" or "late" && lost > 0) hits++;
                        if (test == "ahead" && filmLeftHit == StrikeResult.Dodged) dodged++;
                        if (test == "on_beat" && filmLeftHit == StrikeResult.Dodged) timely++;
                        count++;
                    }
                }
            }
            finally { StartReplay(1214); }
            Debug.Log($"Duel QA: scheduled step {count}/96, early dodged {dodged}/16, on beat {timely}/16, delayed hit {hits}/32");
            Check(count == 96 && timely == 16 && hits == 32, "A regular step must cover its beat and remain punishable");
        }

        internal void VerifyForecastQueue(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder,"forecast-queue.csv"));
            log.WriteLine("gap,case,offer,promoted,commit,owner,choice,side,applied,actual,result,outcome,reply,credited,passed");
            int passed = 0, total = 0, dodges = 0, answers = 0;
            try
            {
                foreach (float gap in new[] { .72f, 1.2f, 1.45f })
                {
                    int tick = 0, side = 0;
                    foreach (string test in new[] { "same", "stop", "swap", "quick", "delay", "guard",
                        "wrong_beat", "bad_air", "expired", "old", "existing", "withdraw", "late" })
                    {
                        PlaceDefense(gap, 0);
                        int offer = test == "late" ? 666 : 650;
                        int at = test == "stop" ? 0 : test == "delay" ? 700 : 669;
                        var key = test == "swap" ? DuelAction.Thrust : test == "quick" ? DuelAction.Quick : DuelAction.AirOpener;
                        for (int n = 0; n < 940 && combatStep < 719 && !Finished; n++)
                        {
                            int step = combatStep + 1;
                            bool frozen = hitStopRemaining > 0;
                            if (!frozen && step == 650) opponent.ForecastFixture(test);
                            if (!frozen && step == 666 && test == "late") opponent.Tactics.DeliverForecastForCheck();
                            if (!frozen && step == 666 && test == "withdraw") opponent.Tactics.EndForecastForCheck();
                            var action = step == at ? key : step switch
                            {
                                246 or 387 or 528 => DuelAction.AirOpener,
                                281 or 422 or 563 => DuelAction.Quick,
                                _ => DuelAction.None
                            };
                            RunCommand(new Command { press = frozen ? DuelAction.None : action });
                        }
                        var choices = opponent.Mirror.Cadence.Events();
                        Check(choices.Length > 0, "No commitment " + test);
                        var w = choices[0];
                        var audit = opponent.Tactics.Audit();
                        int promoted = Array.Find(audit, e => e.kind == "forecast_promoted").step;
                        int credited = Array.Find(audit, e => e.kind == "style_executed" && e.tactic == LlmTacticsPlanner.BeatStep).step;
                        bool foot = test is "same" or "stop" or "swap" or "quick" or "delay";
                        bool take = foot || test is "withdraw" or "guard";
                        bool valid = w.committed < 669 && w.third == 528 &&
                            (take ? promoted >= offer && promoted <= w.committed : promoted == 0);
                        if (test == "same") { tick = w.applied; side = w.side; }
                        valid &= foot
                            ? w.plan == 72 && w.choice == "step" && w.applied == tick && w.side == side && side != 0 &&
                                tick >= 669 && credited == tick && w.answer == 0
                            : credited == 0 && (test switch
                            {
                                "withdraw" => w.plan == 72 && w.applied == 0 && w.outcome == "unavailable",
                                "guard" => w.reserved == 72 && w.answerPlan == 72,
                                "existing" => w.reserved == 71 && w.answerPlan == 71,
                                _ => w.choice == "guard" && w.reserved == 0
                            });
                        log.WriteLine(FormattableString.Invariant(
                            $"{gap:F2},{test},{offer},{promoted},{w.committed},{Math.Max(w.plan,w.reserved)},{w.choice},{w.side},{w.applied},{w.actual},{w.result},{w.outcome},{w.answerPlan},{credited},{valid}"));
                        if (valid) passed++;
                        if (credited > 0) dodges++;
                        if (w.answerPlan > 0) answers++;
                        total++;
                    }
                }
            }
            finally { StartReplay(1214); }
            Debug.Log($"Duel QA: forecast queue {passed}/{total}, sidesteps {dodges}, answers {answers}");
            Check(passed == total && dodges == 15 && answers == 6, "Forecast appointment or timing changed");
        }
    }
}
#endif
