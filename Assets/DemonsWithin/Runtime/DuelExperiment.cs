#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DemonsWithin
{
    // A batch-only Play Mode fixture. It never runs when opening a scene normally.
    public static class DuelExperiment
    {
        private const string OutputKey = "DemonsWithin.DuelExperiment";
        private const string ArenaPath = "Assets/DemonsWithin/Scenes/OlympianSkyArenaDuskPolished.unity";
        private const string TrainingPath = "Assets/DemonsWithin/Scenes/TrainingArena.unity";

        public static void Run() => Enter(ArenaPath);
        public static void RunTraining() => Enter(TrainingPath);

        private static void Enter(string scene)
        {
            string folder = Environment.GetEnvironmentVariable("DEMONS_EXPERIMENT_DIR");
            if (!Application.isBatchMode || string.IsNullOrWhiteSpace(folder) || Directory.Exists(folder))
                throw new InvalidOperationException("Use batch mode with a new DEMONS_EXPERIMENT_DIR.");
            Directory.CreateDirectory(folder);
            EditorSceneManager.OpenScene(scene);
            SessionState.SetString(OutputKey, folder);
            EditorApplication.EnterPlaymode();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Execute()
        {
            string folder = SessionState.GetString(OutputKey, "");
            if (folder.Length == 0 || !Application.isBatchMode)
                return;
            SessionState.EraseString(OutputKey);
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().path == TrainingPath)
            {
                double deadline = EditorApplication.timeSinceStartup + 90;
                EditorApplication.update += CheckTraining;
                void CheckTraining()
                {
                    var instance = UnityEngine.Object.FindAnyObjectByType<DuelArena>();
                    if (instance == null && EditorApplication.timeSinceStartup < deadline)
                        return;
                    EditorApplication.update -= CheckTraining;
                    bool ready = instance != null && instance.isActiveAndEnabled && instance.IsComboTraining &&
                        instance.gameObject.scene.path == ArenaPath && instance.Player != null && instance.Demon != null;
                    if (ready)
                        File.WriteAllText(Path.Combine(folder, "training.txt"), TrainingPath + " -> " + ArenaPath);
                    else
                        Debug.LogError("Training entry did not initialize the Blood Moon arena");
                    EditorApplication.Exit(ready ? 0 : 1);
                }
                return;
            }
            try
            {
                var arena = UnityEngine.Object.FindAnyObjectByType<DuelArena>();
                Check(arena != null && !arena.IsComboTraining && arena.gameObject.scene.path == ArenaPath,
                    "Blood Moon scene required");
                string checkSuite = Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE");
#if UNITY_EDITOR_WIN
                if (checkSuite == "89")
                {
                    arena.VerifyInitiative(folder);
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite == "92")
                {
                    arena.VerifyLiveMovement(folder, animate: true, compare: true);
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite == "90")
                {
                    arena.VerifyLiveMovement(folder, animate: true, defenseStudy: true);
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite is "82" or "84" or "85" or "88")
                {
                    arena.VerifyLiveMovement(folder, checkSuite != "82", checkSuite == "84", checkSuite == "88");
                    EditorApplication.Exit(0);
                    return;
                }
#endif
                if (checkSuite == "91")
                {
#if UNITY_EDITOR_WIN
                    arena.VerifyInitiative(Directory.CreateDirectory(Path.Combine(folder, "initiative")).FullName);
#endif
                    arena.VerifyGuardRelease(Directory.CreateDirectory(Path.Combine(folder, "guard")).FullName);
                    arena.VerifyMirror(Directory.CreateDirectory(Path.Combine(folder, "mirror")).FullName, false);
                    arena.VerifyStick(Directory.CreateDirectory(Path.Combine(folder, "stick")).FullName);
                    checkSuite = "69";
                }
                if (checkSuite == "87")
                {
                    arena.VerifyGuardRelease(folder);
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite == "86")
                {
                    arena.VerifyFootRelease(folder);
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite == "83")
                {
                    arena.VerifySteeringPresentation(folder);
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite == "81")
                {
                    arena.VerifyStick(folder);
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite == "80")
                {
                    arena.VerifyLongPressure(folder);
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite is "78" or "79")
                {
                    arena.VerifyRepeatRetreat(folder, checkSuite == "79");
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite == "77")
                {
                    LlmTacticsPlanner.VerifyCoveredProbe(arena.Player);
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite is "75" or "76")
                {
                    arena.VerifyStoppedAnswers(folder, checkSuite == "76");
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite is "72" or "73" or "74")
                {
                    arena.VerifyProbeStrings(folder, checkSuite == "73", checkSuite == "74");
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite == "71")
                {
                    arena.VerifyProbeMotion(folder);
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite == "70")
                {
                    arena.VerifyEscapeGeometry(folder);
                    EditorApplication.Exit(0);
                    return;
                }
                if (checkSuite is "68" or "69")
                {
                    arena.VerifyOpportunityProfile(folder);
                    if (checkSuite == "68")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "67";
                }
                if (checkSuite is "66" or "67")
                {
                    arena.VerifySequenceResponse(folder);
                    if (checkSuite == "66")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "65";
                }
                if (checkSuite is "64" or "65")
                {
                    arena.VerifySequenceMemory(folder);
                    if (checkSuite == "64")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "63";
                }
                if (checkSuite is "62" or "63")
                {
                    arena.VerifyFootwork(folder);
                    if (checkSuite == "62")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "61";
                }
                if (checkSuite is "60" or "61")
                {
                    arena.VerifyAnticipatedStep(folder);
                    if (checkSuite == "60")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "59";
                }
                if (checkSuite is "58" or "59")
                {
                    arena.VerifyForecastQueue(folder);
                    if (checkSuite == "58")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "57";
                }
                if (checkSuite is "56" or "57")
                {
                    arena.VerifyReturnOrigins(folder);
                    arena.VerifyMovingTakeoff(folder);
                    if (checkSuite == "56")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "55";
                }
                if (checkSuite is "54" or "55")
                {
                    arena.VerifyLaunchPath(folder);
                    if (checkSuite == "54")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "53";
                }
                if (checkSuite is "52" or "53")
                {
                    arena.VerifyGroundReaction(folder);
                    if (checkSuite == "52")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "51";
                }
                if (checkSuite is "50" or "51")
                {
                    arena.VerifyGroundPairs(folder);
                    if (checkSuite == "50")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "49";
                }
                if (checkSuite is "48" or "49")
                {
                    arena.VerifyContinuations(folder);
                    if (checkSuite == "48")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "47";
                }
                if (checkSuite is "46" or "47")
                {
                    arena.VerifyPoseTiming(folder);
                    if (checkSuite == "46")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "45";
                }
                if (checkSuite is "44" or "45")
                {
                    arena.VerifyLaunchTrades(folder);
                    if (checkSuite == "44")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "43";
                }
                if (checkSuite is "42" or "43")
                {
                    arena.VerifyDefenseForks(folder);
                    if (checkSuite == "42")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                    checkSuite = "41";
                }
                if (checkSuite is "40" or "41")
                {
                    arena.VerifyLaunchExits(folder);
                    if (checkSuite == "40")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                }
                if (checkSuite is "38" or "39" or "41")
                {
                    arena.VerifyAirInputs(folder);
                    if (checkSuite == "38")
                    {
                        EditorApplication.Exit(0);
                        return;
                    }
                }
                if (checkSuite is "37" or "39" or "41")
                {
                    arena.VerifyClosing(folder);
                    arena.VerifyDefense(folder);
                    arena.VerifyFlow(folder);
                    Debug.Log("Duel QA: combined fighting, perception and camera checks passed");
                    EditorApplication.Exit(0);
                    return;
                }
                if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "36")
                {
                    arena.VerifyClosing(folder);
                    EditorApplication.Exit(0);
                    return;
                }
                if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "35")
                {
                    arena.VerifyDefense(folder);
                    EditorApplication.Exit(0);
                    return;
                }
                if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "34")
                {
                    arena.VerifyFlow(folder);
                    EditorApplication.Exit(0);
                    return;
                }
                VerifyTransfer();
                var fixture = new ExchangeFixture(arena);
                fixture.VerifyRetreat(folder);
                foreach (var history in new[] { DuelResponse.Wait, DuelResponse.Guard, DuelResponse.Retreat })
                    new ExchangeFixture(arena).VerifyHistory(folder, history);
                arena.VerifyReplay(folder);
                if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "33")
                    arena.VerifyChainTiming(folder);
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") is "31" or "32")
                {
                    arena.VerifyPersonality(folder);
                    arena.VerifyChainTiming(folder, true);
                    arena.VerifyMirror(Directory.CreateDirectory(Path.Combine(folder, "local")).FullName, false);
                    if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "32")
                    {
                        arena.VerifyMirror(Directory.CreateDirectory(Path.Combine(folder, "live")).FullName, true);
                        return;
                    }
                }
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "30")
                {
                    string local = Directory.CreateDirectory(Path.Combine(folder, "local")).FullName;
                    string live = Directory.CreateDirectory(Path.Combine(folder, "live")).FullName;
                    arena.VerifyMirror(local, false);
                    arena.VerifyMirror(live, true);
                    return;
                }
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") is "28" or "29")
                {
                    bool live = Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "29";
                    arena.VerifyMirror(folder, live);
                    if (live) return;
                }
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "27")
                {
                    arena.VerifyReplyTrust(folder);
                    arena.VerifyReplyCosts(folder);
                }
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "26")
                {
                    arena.VerifyReplyTrust(folder);
                    arena.VerifyReplyCosts(folder);
                    arena.VerifyCombatWindows(folder, true);
                    arena.VerifyStyleRoles(folder);
                }
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "25")
                    arena.VerifyReplyCosts(folder);
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") is "22" or "23" or "24")
                {
                    bool live = Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") != "22";
                    arena.VerifyReplies(folder, live);
                    if (live) return;
                }
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "21")
                {
                    arena.VerifyContinuousChoices(folder, "prior");
                    arena.VerifyContinuousChoices(folder, "candidate");
                    arena.VerifyContinuousChoices(folder, "wide");
                    arena.VerifyContinuousChoices(folder, "held-prior");
                    arena.VerifyContinuousChoices(folder, "held");
                }
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "20")
                {
                    arena.VerifyCombatWindows(folder, true);
                    arena.VerifyStyleRoles(folder);
                }
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "19")
                    arena.VerifyStyleRoles(folder);
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "18")
                    arena.VerifyCombatWindows(folder, true);
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "17")
                {
                    arena.VerifyCombatWindows(folder);
                    arena.VerifyReadLoop(folder, true, true);
                }
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "16")
                    arena.VerifyCombatWindows(folder);
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") is "14" or "15")
                    arena.VerifyReadLoop(folder, Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "15");
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") is "12" or "13")
                    arena.VerifyReads(folder, Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "13");
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") is "10" or "11")
                    arena.VerifyRanker(folder, Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "11");
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "9")
                {
                    arena.VerifyContinuations(folder);
                    arena.VerifyBait(folder);
                    arena.VerifyImitation(folder);
                    arena.VerifyStyleMemory(folder);
                }
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "8")
                {
                    arena.VerifyImitation(folder);
                    arena.VerifyStyleMemory(folder);
                }
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "7")
                    arena.VerifyImitation(folder);
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") is "5" or "6")
                    arena.VerifySlideOrigins(folder, Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "6");
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "4")
                    arena.VerifyTree(folder);
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "3")
                    arena.VerifyLab(folder);
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "2")
                    arena.VerifyPairedTrace(folder);
                else if (Environment.GetEnvironmentVariable("DEMONS_TRACE_SUITE") == "1")
                    arena.VerifyTrace(folder);
                else if (Environment.GetEnvironmentVariable("DEMONS_PAYOFF") is "1" or "2" or "3")
                    arena.VerifyPayoff(folder);
                else
                    arena.VerifyContinuous(folder);
                Debug.Log("Duel experiment passed: " + folder);
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        private static void VerifyTransfer()
        {
            var model = new DuelResponseModel();
            DuelOpportunity Sample(int step, DuelResponse reaction = DuelResponse.Retreat) => new()
            {
                StartStep = step, EndStep = step + 13, ResponseStep = step + 9, Opener = DuelAction.Quick, Clip = "clip-" + step,
                StartPlayerPhase = FighterPhase.Ready, Distance = DuelDistance.Mid,
                WindupSeconds = .26f, Response = reaction, Status = OpportunityStatus.Eligible
            };
            var third = Sample(61, DuelResponse.Guard);
            model.Observe(Sample(1));
            Check(model.Predict(Sample(31), .02f, out var hint).state == "tentative" && hint[0] == 1 &&
                model.PredictLatest(DuelDistance.Mid, 31, .02f).response == null, "Hint leaked into planning");
            model.Observe(Sample(31));
            var actual = model.Predict(third, .02f, out var proof);
            Check(actual.state == "ready" && actual.response == "Retreat" && proof.SequenceEqual(new[] { 1, 31 }) &&
                model.PredictLatest(DuelDistance.Mid, 61, .02f).response == null, "Missing or premature transfer");
            var fast = Sample(61);
            fast.WindupSeconds = .08f;
            Check(model.Predict(fast, .02f, out _).state == "observe" &&
                model.Predict(Sample(1500), .02f, out _).state == "observe", "Stale or short-window transfer");
            model.Observe(third);
            Check(model.Predict(Sample(91), .02f, out _).state == "observe", "Guard failed to invalidate transfer");
            model.Observe(Sample(91));
            model.Reset();
            Check(model.Predict(Sample(121), .02f, out _).state == "observe", "Transfer crossed a reset");
            Debug.Log("Retreat transfer checks passed");
        }

        internal static void Check(bool success, string message)
        {
            if (!success)
                throw new InvalidOperationException(message);
        }
    }

    internal sealed class ExchangeFixture
    {
        private readonly DuelFighter player, demon;
        private readonly Vector3 origin, direction;
        private readonly DuelOpponent opponent;
        private readonly OpponentModel model;
        private readonly DuelRecording recording = new();
        private readonly DuelObservation observation;
        private readonly float delta = Time.fixedDeltaTime;
        private int step;

        internal ExchangeFixture(DuelArena arena)
        {
            player = arena.Player;
            demon = arena.Demon;
            opponent = UnityEngine.Object.FindAnyObjectByType<DuelOpponent>();
            // This controlled history fixture deliberately requires an unprovoked repeat_setup.
            opponent.LegacyInitiative = true;
            opponent.ResetOpponent();
            opponent.Tactics.BeginExperiment();
            opponent.EnableLlmMode(0);
            model = opponent.Model;
            direction = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up).normalized;
            origin = (player.transform.position + demon.transform.position) * .5f;
            recording.Reset("controlled");
            observation = new DuelObservation(model, recording);
            observation.Completed += opponent.Tactics.Observe;
        }

        private void Place()
        {
            // Restore the same physical setup without clearing completed observations.
            player.ResetFighter(origin - direction * .65f, Quaternion.LookRotation(direction));
            demon.ResetFighter(origin + direction * .65f, Quaternion.LookRotation(-direction));
            Physics.SyncTransforms();
        }

        private DuelOpportunity Exchange(DuelResponse response, bool useDecision = false)
        {
            Place();
            int tell = -1;
            int reactionSteps = Mathf.CeilToInt(.10f / delta);
            for (int frame = 0; frame < 100; frame++)
            {
                step++;
                Vector3 before = player.transform.position;
                Vector3 opponentBefore = demon.transform.position;
                int version = player.ActionVersion;
                // Only an attack that was already visible on a previous step can trigger input.
                if (tell < 0 && demon.Move != null)
                    tell = step - 1;
                bool reacting = tell >= 0 && step - tell >= reactionSteps;
                bool guard = reacting && response == DuelResponse.Guard;
                Vector2 movement = reacting && response == DuelResponse.Retreat ? Vector2.down : Vector2.zero;
                if (reacting && step - tell == reactionSteps)
                    recording.RecordInput(step, guard ? "Guard" : "Move", "Performed", movement);
                player.Step(demon, movement, DuelAction.None, guard, delta, run: true, playerControlled: true);
                if (frame == 0 && useDecision)
                {
                    int previous = demon.ActionVersion;
                    var intent = opponent.Decide(player, delta, step);
                    bool consumed = demon.Step(player, intent.Movement, intent.Action, intent.Guard, delta,
                        gait: intent.Gait, playerControlled: true, useStyleRoute: intent.UsesStyle, lockAttackTarget: true);
                    var actual = opponent.RecordStep(intent, previous, consumed, step, out _);
                    DuelExperiment.Check(consumed && demon.Move != null && actual.move != null,
                        $"No actual attack for {intent.Move} at {step}");
                    recording.RecordBehavior(actual);
                }
                else
                    demon.Step(player, Vector2.zero, frame == 0 ? DuelAction.Delayed : DuelAction.None, false, delta);
                observation.ObserveStep(step, delta, player, demon, before, opponentBefore, version,
                    useDecision ? opponent.LastChoice : default);
                StrikeResult result = demon.AssessStrike(player);
                if (result == StrikeResult.None)
                    continue;
                observation.Close(step, result);
                DuelOpportunity item = observation.LastOpportunity;
                Debug.Log($"Trial {item.StartStep} {item.Opener} {item.Clip} {item.Distance} {item.Status} " +
                          $"{item.Response} at {item.ResponseStep} {item.Result} prediction={item.Prediction.state}");
                DuelExperiment.Check(item.Status == OpportunityStatus.Eligible && item.Response == response &&
                    item.StartStep == tell && item.ResponseStep >= tell + reactionSteps, "Observed response mismatch");
                return item;
            }
            throw new InvalidOperationException("No strike resolved");
        }

        internal void VerifyHistory(string folder, DuelResponse history)
        {
            string label = history == DuelResponse.Wait ? "empty" : history.ToString();
            if (history != DuelResponse.Wait)
            {
                Exchange(history);
                Exchange(history);
            }
            Place();
            // Match the current observation window in all arms. History is the only treatment.
            var planner = opponent.Tactics;
            step = Mathf.RoundToInt(LlmTacticsPlanner.WindowSeconds / delta);
            for (int i = 0; i < Mathf.RoundToInt(LlmTacticsPlanner.WindowSeconds / delta); i++)
            {
                if (opponent.CooldownRemaining > delta)
                    opponent.Decide(player, delta, step);
                opponent.ObserveTacticalStep(player, ++step, delta);
            }
            planner.CheckExperimentWindow(folder, label, step, player);
            if (history != DuelResponse.Retreat)
                return;

            var changed = Exchange(DuelResponse.Guard, useDecision: true);
            var log = planner.Audit();
            DuelExperiment.Check(changed.Choice.PlanTactic == "repeat_setup" && changed.Choice.PlanId > 0 &&
                changed.Prediction.response == "Retreat" && planner.ActivePlanId == 0 &&
                log.Any(item => item.kind == "pattern_changed" && item.step == changed.EndStep) &&
                log.Any(item => item.kind == "ended" && item.reason == "Player changed response"),
                "The counterexample did not withdraw the plan");
            Place();
            int deadline = step + Mathf.RoundToInt(3f / delta);
            while (opponent.CooldownRemaining > delta && step < deadline)
            {
                opponent.Decide(player, delta, ++step);
                opponent.ObserveTacticalStep(player, step, delta);
            }
            DuelExperiment.Check(planner.RecheckMove(changed.Distance) != null, "Missing recheck opener");
            var confirmed = Exchange(DuelResponse.Guard, useDecision: true);
            DuelExperiment.Check(confirmed.Prediction.state == "recheck" && confirmed.Choice.PlanId == 0 &&
                confirmed.Clip == changed.Clip && confirmed.Opener == changed.Opener &&
                !planner.IsRecheckingAt(confirmed.Distance) &&
                planner.Audit().Any(item => item.kind == "pattern_confirmed" && item.step == confirmed.EndStep),
                "Second consistent response did not confirm the change");
            File.WriteAllText(Path.Combine(folder, "switch.json"),
                recording.CaptureExperiment(step, true, model.EligibleCount, planner.Audit()));
        }

        internal void VerifyRetreat(string folder)
        {
            var first = Exchange(DuelResponse.Retreat);
            var second = Exchange(DuelResponse.Retreat);
            var third = Exchange(DuelResponse.Retreat);
            DuelExperiment.Check(first.Opener == second.Opener && first.Clip == second.Clip &&
                first.Distance == second.Distance && third.Prediction.state == "ready" &&
                third.Prediction.response == "Retreat" && third.Prediction.samples == 2, "Retreat was not learned");
            File.WriteAllText(Path.Combine(folder, "retreat.json"),
                recording.CaptureExperiment(step, false, model.EligibleCount));
        }
    }

    public sealed partial class LlmTacticsPlanner
    {
        internal void BeginExperiment()
        {
            active = false;
            Reset(0);
            active = true;
        }

        internal void CheckExperimentWindow(string folder, string label, int step, DuelFighter player)
        {
            var window = sealedWindow ?? throw new InvalidOperationException("Missing observation window");
            File.WriteAllText(Path.Combine(folder, "window-" + label + ".json"), JsonUtility.ToJson(window, true));
            Debug.Log($"History {label}: {window.responsePrediction.state}, {window.goals[0].goal}");
            DuelExperiment.Check(window.retreatSeconds == 0 && window.playerPhase == "Ready" &&
                Mathf.Abs(window.endMetres - 1.3f) < .01f, "Unmatched current state");
            if (label == "empty")
            {
                DuelExperiment.Check(window.responsePrediction.samples == 0 &&
                    !window.goals.Any(goal => goal.goal is "pursue" or "break_guard"), "Unexpected habit");
                return;
            }
            string expected = label == "Retreat" ? "pursue" : "break_guard";
            DuelExperiment.Check(window.responsePrediction.response == label && window.goals[0].goal == expected &&
                window.goals[0].evidence.Length == 2, "Wrong evidence or candidate");
            if (label != "Retreat")
                return;
            // Controlled reply isolates the normal acceptance and execution path from model latency.
            requestedWindow = window;
            requestId++;
            Accept("{\"goal\":\"pursue\",\"branches\":[\"chase_far\",\"thrust_near\"]}",
                step, 0, 0, player, Time.realtimeSinceStartupAsDouble);
            DuelExperiment.Check(ActivePlanId != 0, "Controlled pursuit rejected");
        }
    }
}
#endif
