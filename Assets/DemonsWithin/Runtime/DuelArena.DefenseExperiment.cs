#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private void PlaceDefense(float gap, int style)
        {
            PlaceFlow(gap);
            opponent.LegacyInitiative = false;
            opponent.LegacyPersonality = false;
            opponent.ImitationEnabled = true;
            opponent.ToggleAdaptation();
            opponent.ExperimentIntent = null;
            player.SelectStyle(style);
            filmLeftHit = filmRightHit = StrikeResult.None;
        }

        // Uses actual inputs and resolves both hurt boxes. No opponent override in the free rows.
        internal void VerifyDefense(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder, "defense.csv"));
            using var trace = new StreamWriter(Path.Combine(folder, "per-step.csv"));
            log.WriteLine("mode,style,gap,action,idle,start,clip,threat,defense,active,choice,contact,result,damage,phase");
            trace.WriteLine("mode,style,gap,action,idle,step,player,playerFrame,distance,threat,demon,demonFrame,dodge,window,result");
            int landed = 0, close = 0, guards = 0, tests = 0, fast = 0, reads = 0, slowDodged = 0, farMiss = 0;
            foreach (var mode in new[] { "free", "held" })
            for (int style = 0; style < 4; style++)
            foreach (float gap in new[] { 1.2f, 1.55f, 1.75f, 2.1f })
            foreach (var action in new[] { DuelAction.AirOpener, DuelAction.Quick, DuelAction.Delayed, DuelAction.Thrust })
            foreach (int idle in new[] { 2, 13, 27, 51 })
            {
                if (mode == "held" && (idle != 13 || action != DuelAction.AirOpener)) continue;
                PlaceDefense(gap, style);
                if (mode == "held") opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.Guard);
                for (int i = 0; i < idle; i++) RunCommand(default);
                DuelExperiment.Check(demon.Move == null && player.Health == player.MaxHealth, "Unprovoked attack");
                int start = -1, threat = -1, defense = -1, active = -1, contact = -1;
                string choice = "", clip = "";
                for (int i = 0; i < 110; i++)
                {
                    RunCommand(new Command { press = i == 0 ? action : DuelAction.None });
                    if (start < 0 && player.Move != null) { start = combatStep; clip = player.Move.name; }
                    if (threat < 0 && opponent.LiveTree.Threat) threat = combatStep;
                    if (defense < 0 && demon.Phase is FighterPhase.Dodge or FighterPhase.Guard)
                    {
                        defense = combatStep;
                        choice = demon.Phase == FighterPhase.Guard ? "Guard" : demon.DirectionalDodgeMove.ToString();
                    }
                    if (active < 0 && (demon.Phase == FighterPhase.Guard || demon.DodgeWindow)) active = combatStep;
                    float d = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).magnitude;
                    trace.WriteLine(FormattableString.Invariant($"{mode},{style},{gap},{action},{idle},{combatStep},{player.Phase},{player.ActionFrame:F1},{d:F3},{opponent.LiveTree.Threat},{demon.Phase},{demon.ActionFrame:F1},{demon.DirectionalDodgeMove},{demon.DodgeWindow},{filmLeftHit}"));
                    if (filmLeftHit != StrikeResult.None) { contact = combatStep; break; }
                    if (start > 0 && player.Move == null) break;
                }
                log.WriteLine(FormattableString.Invariant($"{mode},{style},{gap},{action},{idle},{start},{clip},{threat},{defense},{active},{choice},{contact},{filmLeftHit},{demon.MaxHealth-demon.Health},{player.Phase}"));
                tests++;
                if (mode == "free" && defense >= 0 && defense - start < 10) fast++;
                if (mode == "free" && threat >= 0 && threat - start < 10) reads++;
                if (mode == "free" && gap < 2f && action == DuelAction.Delayed && filmLeftHit == StrikeResult.Dodged)
                    slowDodged++;
                if (mode == "free" && gap > 2f && action == DuelAction.AirOpener && filmLeftHit == StrikeResult.Miss)
                    farMiss++;
                if (gap >= 2f || action != DuelAction.AirOpener) continue;
                if (mode == "held")
                {
                    if (filmLeftHit == StrikeResult.Guarded) guards++;
                    continue;
                }
                close++;
                if (filmLeftHit == StrikeResult.Hit) landed++;
            }
            opponent.ExperimentIntent = null;
            Debug.Log($"Duel QA: {tests} attempts, {landed}/{close} close launches, {guards}/12 pre-held, {fast} early defenses");
            using var pair = new StreamWriter(Path.Combine(folder, "same-step.csv"));
            pair.WriteLine("action,botMove,clip,phase");
            DuelActionAsset original = null;
            foreach (var action in new[] { DuelAction.None, DuelAction.AirOpener, DuelAction.Quick, DuelAction.Thrust })
            {
                PlaceDefense(1.4f, 0);
                opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.Avoid, Vector2.right, DuelAction.Dodge);
                RunCommand(new Command { press = action });
                pair.WriteLine($"{action},{demon.DirectionalDodgeMove},{demon.CurrentAction?.name},{demon.Phase}");
                if (action == DuelAction.None) original = demon.CurrentAction;
                DuelExperiment.Check(demon.DirectionalDodgeMove == DuelTacticMove.Avoid && original != null &&
                    demon.CurrentAction == original, "Same-step promotion " + action);
            }
            opponent.ExperimentIntent = null;
            DuelExperiment.Check(close == 48 && landed == close && guards == 12 && fast == 0 && reads == 0 &&
                farMiss == 16 && slowDodged > 0, $"Neutral {landed} held {guards} early {fast}/{reads} far {farMiss}");
            CheckPrediction(folder);
            CheckReturnRead(folder);
        }

        // Inject only the completed history. The next attempt is a normal live motor and hit test.
        private void CheckPrediction(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "prediction.csv"));
            file.WriteLine("style,case,gap,lastExample,expected,commit,attempt,contact,choice,outcome,result,damage");
            int passed = 0, total = 0;
            for (int style = 0; style < 4; style++)
            foreach (var script in new[] { "same", "wait", "late", "swap", "uneven", "just_two", "far", "no_result" })
            foreach (float gap in new[] { 1.2f, 1.68f })
            {
                PlaceDefense(gap, style);
                var memory = opponent.Mirror.Cadence;
                var move = player.Loadout.Styles[style].Launch;
                const int period = 120, expected = 390;
                for (int k = script == "just_two" ? 1 : 0; k < 3; k++)
                {
                    int cue = expected - (3 - k) * period + (script == "uneven" && k == 1 ? 27 : 0);
                    memory.BeginStep(cue, Time.fixedDeltaTime);
                    memory.Observe(cue, move, k + 401, script == "far" && k == 1 ? 2.6f : gap);
                    memory.BeginStep(cue + 9, Time.fixedDeltaTime);
                    if (script == "no_result" && k == 2) continue;
                    memory.Contact(k + 401, StrikeResult.Hit);
                    memory.Contact(k + 401, StrikeResult.Hit);
                }
                combatStep = expected - 30;
                int at = expected + (script == "late" ? 24 : 0);
                while (combatStep < expected + 55)
                {
                    RunCommand(new Command { press = combatStep == at - 1 && script != "wait"
                        ? script == "swap" ? DuelAction.Thrust : DuelAction.AirOpener : DuelAction.None });
                    if (filmLeftHit != StrikeResult.None) break;
                }
                var wagers = memory.Events();
                var w = wagers.Length > 0 ? wagers[0] : null;
                int loss = demon.MaxHealth - demon.Health;
                file.WriteLine(FormattableString.Invariant($"{style},{script},{gap},{w?.third},{w?.expected},{w?.committed},{(script == "wait" ? -1 : at)},{combatStep},{w?.choice},{w?.outcome},{filmLeftHit},{loss}"));
                bool clean = w != null && wagers.Length == 1 && w.first < w.second && w.second < w.third &&
                    w.third < w.committed && w.committed < at && w.expected == expected;
                bool pass = script switch
                {
                    "same" => clean && w.outcome == "covered" && filmLeftHit == StrikeResult.Guarded,
                    "wait" => clean && w.outcome == "no_contact" && loss == 0 && !memory.Forecast,
                    "late" => clean && w.outcome == "no_contact" && filmLeftHit == StrikeResult.Hit,
                    "swap" => clean && w.outcome == "changed" && filmLeftHit == StrikeResult.Hit,
                    _ => wagers.Length == 0 && filmLeftHit == StrikeResult.Hit
                };
                total++;
                if (pass) passed++;
            }
            Debug.Log($"Duel QA: prediction {passed}/{total} including bait and cadence breaks");
            DuelExperiment.Check(passed == total, $"Prediction {passed}/{total}");
        }

        // Only historical examples are injected. From the first lift through landing,
        // attack, block and attempted counter, both fighters use their actual motors.
        private void CheckReturnRead(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "returns.csv"));
            file.WriteLine("style,case,gap,reset,commit,expected,actual,applied,contact,outcome,result,reply,replyResult,pass");
            int total = 0, passed = 0, answers = 0;
            for (int style = 0; style < 4; style++)
            foreach (string script in new[] { "same", "guard", "swap", "late", "wait", "one", "stale", "air", "interrupted", "pause" })
            foreach (float gap in new[] { 1.2f, 1.6f })
            {
                PlaceDefense(gap, style);
                var memory = opponent.Mirror.Cadence;
                var move = player.Loadout.Styles[style].Launch;
                float dt = Time.fixedDeltaTime;
                void Pose(int t, FighterPhase phase, bool grounded = true)
                {
                    memory.BeginStep(t, dt);
                    memory.Returns.Pose(t, dt, phase, grounded, 1.1f);
                }
                for (int i = 0; i < 2; i++)
                {
                    if (i == 1 && script == "one") break;
                    int pose = i == 0 ? 10 : 94;
                    if (i == 0)
                    {
                        // This fixture starts midway through a successful lift.
                        Pose(1, FighterPhase.Active, false);
                        memory.Returns.LaunchContact(StrikeResult.Hit);
                    }
                    Pose(pose, FighterPhase.Landing, i == 0 || script != "air");
                    Pose(pose + 14, FighterPhase.Ready);
                    memory.Observe(pose + 14, move, i + 600, 1.1f);
                    Pose(pose + 23, FighterPhase.Active);
                    if (i == 1 && script == "interrupted") continue;
                    memory.Contact(i + 600, StrikeResult.Hit);
                    memory.Contact(i + 600, StrikeResult.Hit);
                }
                if (script == "pause")
                {
                    Pose(152, FighterPhase.Landing);
                    Pose(166, FighterPhase.Ready);
                    Pose(184, FighterPhase.Ready);
                }
                combatStep = script == "stale" ? 780 : 249;
                RunCommand(new Command { press = DuelAction.AirOpener });
                int standing = -1, attempt = -1;
                bool lifted = false;
                for (int tick = 0; tick < 220 && !Finished; tick++)
                {
                    if (player.IsAirborne) lifted = true;
                    if (lifted && standing < 0 && player.CanAct && !player.IsAirborne)
                        standing = combatStep + 1;
                    bool press = standing > 0 && attempt < 0 && script != "wait" &&
                        combatStep + 1 >= standing + (script == "late" ? 24 : 0);
                    if (press) attempt = combatStep + 1;
                    RunCommand(new Command {
                        press = press ? script == "swap" ? DuelAction.Thrust : DuelAction.AirOpener : DuelAction.None,
                        block = !press && script == "guard" && attempt > 0 });
                    if (standing > 0 && combatStep - standing > 50) break;
                }
                var w = memory.Recent;
                bool clean = w != null && w.trigger == "Landing" && w.second == 24 && w.third == 108 &&
                    w.third < w.pose && w.pose < w.committed && w.committed < standing && w.applied >= w.committed;
                bool pass = lifted && standing > 0 && (script switch
                {
                    "same" or "guard" => clean && w.outcome == "covered" && w.actual == attempt &&
                        w.result == "Guarded" && w.applied <= w.contact && w.answer > w.contact &&
                        w.answerContact > w.answer && w.answerResult == (script == "guard" ? "Guarded" : "Hit"),
                    "swap" => clean && w.outcome == "changed" && w.result == "Hit",
                    "wait" or "late" => clean && w.outcome == "no_contact",
                    _ => w == null
                });
                if (w?.answer > 0) answers++;
                file.WriteLine(FormattableString.Invariant($"{style},{script},{gap},{w?.pose},{w?.committed},{w?.expected},{attempt},{w?.applied},{w?.contact},{w?.outcome},{w?.result},{w?.answer},{w?.answerResult},{pass}"));
                if (pass) passed++;
                total++;
            }
            Debug.Log($"Duel QA: landing reads {passed}/{total}, actual answers {answers}");
            DuelExperiment.Check(passed == total, $"Landing reads {passed}/{total}");
        }
    }
}
#endif
