#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        internal void BeginLiveReplyTest()
        {
            BeginExperiment();
            settings = new LlmTacticsSettings {
                endpoint = "http://127.0.0.1:11439/v1/chat/completions", prewarmOllama = false
            };
            settingsError = settings.Validate();
            Check(settingsError == null, settingsError);
        }

        internal bool AwaitingReply => request != null;

        internal static void VerifyReplyProtocol(string folder, DuelFighter player, DuelFighter demon)
        {
            foreach (string scenario in new[] { "empty", "one", "wait", "mixed", "farPair", "farTriple", "distant",
                "before", "queued", "active", "spent", "expired", "invalid", "valid", "recheck", "recovered",
                "pending", "parryLock", "parryBefore" })
            {
                var t = new LlmTacticsPlanner { active = true, requestId = 7 };
                var memory = new DuelMissReplies();
                t.BindReplies(memory, true, 1.65f);
                int at = 0;
                void Sample(bool rush)
                {
                    at += 10;
                    memory.Begin(at, 4);
                    memory.Tick(at + 1, rush ? 5 : 4, rush, false, rush ? .04f : .16f);
                }
                if (scenario != "empty") Sample(scenario != "wait");
                if (scenario is not ("empty" or "one")) Sample(scenario is not ("mixed" or "wait"));
                if (scenario == "farTriple") Sample(true);
                if (scenario == "parryLock")
                {
                    memory.Countered();
                    memory.Countered();
                    Sample(true);
                    Sample(true);
                    Sample(true);
                }
                if (scenario is "recheck" or "recovered")
                {
                    Sample(false);
                    Sample(true);
                    Sample(true);
                    if (scenario == "recovered") Sample(true);
                }
                var windows = new DuelTacticalWindows { Distance = scenario == "distant" ? 4f : scenario.StartsWith("far") ? 2.3f : 1.3f };
                var responses = new DuelResponseModel();
                for (int step = 1; step <= 151 && t.sealedWindow == null; step++)
                    t.ObserveFrame(step, .02f, player, demon, Vector3.forward, windows, responses);
                var w = t.requestedWindow = t.sealedWindow;
                string context = CompactContext(w), schema = BuildSchema(w.goals);
                File.WriteAllText(Path.Combine(folder, scenario + ".json"), context);
                bool offered = scenario is not ("empty" or "one" or "wait" or "mixed" or "distant" or "recheck" or "parryLock");
                if (scenario == "parryLock") Check(!w.afterMiss.stepIn, "Suspended step-in");
                if (scenario == "farPair") Check(!w.afterMiss.stepIn && w.afterMiss.startMetres < windows.Distance,
                    "Planning prematurely widened strike gate");
                Check(schema.Contains(ReplyBranch) == offered && context.Contains(ReplyGoal) == offered &&
                    context.Contains("afterMiss") == (scenario != "empty"), scenario + " incorrect offer");
                if (scenario == "wait") Check(context.Contains("no_early_attack"), "Wait lost");
                if (!offered) continue;
                if (scenario == "before") Sample(false);
                if (scenario == "pending") memory.Begin(155, 4);
                if (scenario == "parryBefore")
                {
                    memory.Countered();
                    memory.Countered();
                }
                if (scenario == "spent") memory.SpendRead();
                if (scenario == "expired") memory.Tick(20, 8, false, false, 17f);
                if (scenario == "queued") t.plan = new Strategy { Id = 6, Goal = "read_style" };
                t.Accept(JsonUtility.ToJson(new Proposal { goal = ReplyGoal,
                    branches = new[] { ReplyBranch, scenario == "invalid" ? "slide_intercept" : "chase_far" } }),
                    160, 100, 0, player, Time.realtimeSinceStartupAsDouble);
                if (scenario == "queued")
                {
                    Check(t.queuedPlan != null, "Queue not exercised");
                    Sample(false);
                    t.plan = null;
                    t.ActivateQueued(161, player);
                }
                if (scenario == "active")
                {
                    Check(t.CanUseReply, "Missing initial plan");
                    Sample(false);
                    t.ReviewStrategy(player, demon, windows.Distance, false, false, 161);
                }
                Check((t.plan != null) == (scenario is "valid" or "farPair" or "farTriple" or "recovered"), scenario + " stale plan");
            }
        }
    }

    public sealed partial class DuelArena
    {
        internal void VerifyReplies(string folder, bool live)
        {
            StartReplay(1215);
            LlmTacticsPlanner.VerifyReplyProtocol(folder, player, demon);
            if (!live) return;
            enabled = false; // This editor fixture owns fixed steps and network polling.
            var trace = new List<string>();
            var routine = RunLiveReplies(folder, trace);
            double deadline = EditorApplication.timeSinceStartup + 150;
            EditorApplication.update += Advance;
            void Advance()
            {
                try
                {
                    Check(EditorApplication.timeSinceStartup < deadline, "Live reply test timed out");
                    if (routine.MoveNext()) return;
                    EditorApplication.update -= Advance;
                    Debug.Log("Duel experiment passed: " + folder);
                    EditorApplication.Exit(0);
                }
                catch (Exception ex)
                {
                    EditorApplication.update -= Advance;
                    File.WriteAllLines(Path.Combine(folder, "error.txt"), trace);
                    Debug.LogException(ex);
                    EditorApplication.Exit(1);
                }
            }
        }

        private IEnumerator<bool> RunLiveReplies(string folder, List<string> trace)
        {
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position - playerSpawn.position, Vector3.up).normalized;
            void Place(float gap)
            {
                player.ResetFighter(center - axis * (gap * .5f), Quaternion.LookRotation(axis));
                demon.ResetFighter(center + axis * (gap * .5f), Quaternion.LookRotation(-axis));
                Physics.SyncTransforms();
                bufferedAction = DuelAction.None;
                hitStopRemaining = 0;
                SetImpactPause(false);
            }

            // Avoid measuring the editor's first play-mode asset load as request time.
            for (int stable = 0; stable < 30; )
            {
                double start = Time.realtimeSinceStartupAsDouble;
                yield return true;
                stable = Time.realtimeSinceStartupAsDouble - start < .1 ? stable + 1 : 0;
            }
            int successes = 0;
            var distances = new List<string> { "scenario,step,approachMetres,openerMetres" };
            trace.Add("scenario,step,clip,source,plan,branch,parent");
            if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "24")
            {
                foreach (string script in new[] { "stepOut", "stepBait" })
                {
                    var session = LiveSession(folder, script, trace);
                    while (session.MoveNext()) yield return true;
                }
                yield break;
            }
            foreach (string label in new[] { "near", "approach", "stepIn", "change", "hold", "baitPair", "rebuilt" })
            {
                StartReplay(1215);
                roundCounted = true;
                opponent.ToggleAdaptation();
                bool delayed = label == "hold";
                int count = label switch { "stepIn" => 3, "baitPair" => 5, "rebuilt" => 6, _ => 2 };
                for (int n = 0; n < count; n++)
                {
                    Place(2.8f);
                    opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.FastStrike, action: DuelAction.Quick);
                    RunCommand(default);
                    opponent.ExperimentIntent = default(OpponentIntent);
                    for (int i = 0; i < 50 && !opponent.MissReplies.Pending; i++) RunCommand(default);
                    Check(opponent.MissReplies.Pending, "Missing real opener miss");
                    if (delayed || count > 3 && n == 2) for (int i = 0; i < 10; i++) RunCommand(default);
                    else RunCommand(new Command { press = DuelAction.Quick });
                }
                Check(opponent.MissReplies.Read == (delayed ? DuelMissReplies.Pattern.Wait : DuelMissReplies.Pattern.Rush),
                    "Wrong answer history");
                Check(opponent.MissReplies.Rechecking == (label == "baitPair"), "Wrong trust state");
                Place(count == 3 || label == "approach" ? 2.3f : 1.3f);
                var planner = opponent.Tactics;
                planner.BeginLiveReplyTest();
                opponent.EnableLlmMode(combatStep);
                opponent.PrepareGroundTrial();
                // Use the same observation, request, polling and validation code as the player build.
                for (int i = 0; i < 170 && !planner.AwaitingReply; i++)
                {
                    RunCommand(default);
                    planner.Tick(Time.realtimeSinceStartupAsDouble, combatStep, player, demon);
                }
                Check(planner.AwaitingReply, "No request");
                double next = Time.realtimeSinceStartupAsDouble;
                if (label == "change") opponent.MissReplies.Clear();
                int plan = 0, second = 0, released = -1;
                float initial = Vector3.Distance(player.transform.position, demon.transform.position);
                for (int i = 0; i < 280; i++)
                {
                    while (Time.realtimeSinceStartupAsDouble < next) yield return true;
                    next += Time.fixedDeltaTime;
                    planner.Tick(Time.realtimeSinceStartupAsDouble, combatStep, player, demon, false);
                    // Keep the opening fixed only for this controlled network trial.
                    if (!planner.AwaitingReply && released < 0)
                    {
                        released = combatStep;
                        opponent.ExperimentIntent = null;
                    }
                    int before = demon.ActionVersion;
                    float gap = Vector3.Distance(player.transform.position, demon.transform.position);
                    RunCommand(default);
                    if (demon.ActionVersion != before && demon.Move != null)
                    {
                        var choice = opponent.LastChoice;
                        int parent = opponent.CurrentBehavior.parentPlanId;
                        trace.Add($"{label},{combatStep},{demon.Move.name},{choice.Tactic},{choice.PlanId},{choice.PlanTactic},{parent}");
                        if (choice.PlanTactic == LlmTacticsPlanner.ReplyBranch && choice.PlanId > 0)
                        {
                            plan = choice.PlanId;
                            distances.Add(FormattableString.Invariant($"{label},{combatStep},{initial:F3},{gap:F3}"));
                            if (label == "approach") Check(gap <= 1.65f, "Early opener with two samples");
                        }
                        if (plan > 0 && parent == plan && demon.ComboLength == 2 && demon.Move.name == "Lucy_Fist05_2_Root")
                            second = plan;
                    }
                    if (released >= 0 && (second > 0 || combatStep - released > 80)) break;
                }
                opponent.ExperimentIntent = null;
                var events = planner.Audit();
                File.WriteAllLines(Path.Combine(folder, label + ".jsonl"), events.Select(e => JsonUtility.ToJson(e)));
                File.WriteAllLines(Path.Combine(folder, "ranges.csv"), distances);
                File.WriteAllLines(Path.Combine(folder, "starts.csv"), trace);
                Check(events.Any(e => e.kind == "selected"), "No valid reply: " + label);
                if (label is "change" or "hold" or "baitPair")
                    Check(plan == 0 && !events.Any(e => e.kind == "accepted" && e.goal == LlmTacticsPlanner.ReplyGoal),
                        "Invalid read applied");
                else if (second > 0 && events.Any(e => e.kind == "used" && e.requestId == second &&
                    e.tactic == LlmTacticsPlanner.ReplyBranch)) successes++;
            }
            Check(successes > 0, "No model-selected follow-up");
        }

        // No forced moves, history injection, spacing reset or waiting for inference.
        private IEnumerator<bool> LiveSession(string folder, string script, List<string> trace)
        {
            StartReplay(1315);
            roundCounted = true;
            player.SelectStyle(0);
            opponent.ExperimentIntent = null;
            opponent.ImitationEnabled = true;
            var planner = opponent.Tactics;
            planner.BeginLiveReplyTest();
            opponent.EnableLlmMode(combatStep);
            int due = -1, tell = -100, misses = 0;
            double next = Time.realtimeSinceStartupAsDouble;
            for (int tick = 0; tick < 1400 && !Finished; tick++)
            {
                while (Time.realtimeSinceStartupAsDouble < next) yield return true;
                next += Time.fixedDeltaTime;
                planner.Tick(Time.realtimeSinceStartupAsDouble, combatStep, player, demon);
                var away = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).normalized;
                var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                float gap = Vector3.Distance(player.transform.position, demon.transform.position);
                var dir = due >= 0 ? Vector3.zero : combatStep - tell < 25 ? away :
                    gap < 2.05f ? away * .75f : gap > 2.5f ? -away : Vector3.zero;
                bool answer = due >= 0 && combatStep >= due;
                if (answer) due = -1;
                filmRightHit = StrikeResult.None;
                int version = demon.ActionVersion;
                RunCommand(new Command {
                    movement = new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, front), dir), Vector3.Dot(front, dir)),
                    press = answer ? DuelAction.Quick : DuelAction.None });
                if (version != demon.ActionVersion && demon.Move != null)
                {
                    tell = combatStep;
                    var choice = opponent.LastChoice;
                    trace.Add($"{script},{combatStep},{demon.Move.name},{choice.Tactic},{choice.PlanId},{choice.PlanTactic},{opponent.CurrentBehavior.parentPlanId}");
                }
                if (filmRightHit == StrikeResult.Miss)
                {
                    misses++;
                    if (player.CanAct) due = combatStep + (script == "stepBait" && misses > 2 ? 10 : 0);
                }
            }
            planner.Stop("End of live script", combatStep);
            File.WriteAllText(Path.Combine(folder, script + "-round.json"),
                recording.CaptureExperiment(combatStep, true, opponent.Model.EligibleCount, planner.Audit()));
            var events = planner.Audit();
            File.WriteAllLines(Path.Combine(folder, script + ".jsonl"), events.Select(e => JsonUtility.ToJson(e)));
            File.WriteAllLines(Path.Combine(folder, "starts.csv"), trace);
            Check(events.Any(e => e.kind == "selected"), "No live model replies");
        }
    }
}
#endif
