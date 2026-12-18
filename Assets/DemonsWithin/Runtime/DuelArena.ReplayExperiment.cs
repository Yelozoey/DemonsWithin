#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using Random = UnityEngine.Random;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        [Serializable]
        private struct Command
        {
            public Vector2 movement;
            public DuelAction press;
            public bool block;
        }

        [Serializable]
        private struct FighterState
        {
            public Vector3 position, velocity;
            public Quaternion rotation;
            public int health;
            public string phase, action;
            public float frame;

            public FighterState(DuelFighter fighter)
            {
                position = fighter.transform.position;
                velocity = fighter.ActualVelocity;
                rotation = fighter.transform.rotation;
                health = fighter.Health;
                phase = fighter.Phase.ToString();
                action = fighter.CurrentAction?.name;
                frame = fighter.ActionFrame;
            }
        }

        [Serializable]
        private struct FrameState
        {
            public int step, evidence;
            public FighterState player, demon;
            public DuelAction buffered;
            public float bufferTime, hitStop;
            public string move;
            public Random.State random;
        }

        [Serializable]
        private sealed class Replay
        {
            public int seed, checkpoint;
            public float delta;
            public string rules;
            public Command[] commands;
            public FrameState[] frames;
        }

        [Serializable]
        private sealed class ReplayResult
        {
            public int ticks, combatSteps, firstDifference = -1;
            public double pacedMs;
            public double[] replayMs = new double[3];
        }

        [Serializable]
        private sealed class Branch
        {
            public string choice;
            public FrameState[] frames;
        }

        [Serializable]
        private sealed class Comparison
        {
            public int prefixTicks, interventionTicks;
            public FrameState before;
            public Branch[] branches;
        }

        private void CompareBranches(Replay tape, string folder)
        {
            int fork = Array.FindIndex(tape.frames, f => f.move == "Slide");
            DuelExperiment.Check(fork > 0 && fork + 60 <= tape.frames.Length, "Missing slide opportunity");
            var moves = new[] { DuelTacticMove.Slide, DuelTacticMove.Chase, DuelTacticMove.None };
            var trial = new Comparison
            {
                prefixTicks = fork, interventionTicks = 10, before = tape.frames[fork - 1],
                branches = new Branch[moves.Length]
            };
            for (int arm = 0; arm < moves.Length; arm++)
            {
                var prefix = new FrameState[fork];
                Restore(tape, fork, prefix);
                for (int i = 0; i < fork; i++)
                    DuelExperiment.Check(JsonUtility.ToJson(prefix[i]) == JsonUtility.ToJson(tape.frames[i]),
                        $"Branch {arm} diverged before the decision at {i}");
                var branch = new Branch { choice = moves[arm].ToString(), frames = new FrameState[60] };
                trial.branches[arm] = branch;
                try
                {
                    for (int i = 0; i < branch.frames.Length; i++)
                    {
                        // A slide commits once. Movement and waiting require held input.
                        opponent.ExperimentMove = i < trial.interventionTicks && (arm != 0 || i == 0)
                            ? moves[arm] : null;
                        RunCommand(tape.commands[fork + i]);
                        branch.frames[i] = CaptureFrame();
                    }
                }
                finally { opponent.ExperimentMove = null; }
            }
            File.WriteAllText(Path.Combine(folder, "branches.json"), JsonUtility.ToJson(trial));
            var slide = trial.branches[0].frames[0];
            var chase = trial.branches[1].frames[9];
            var wait = trial.branches[2].frames[9];
            DuelExperiment.Check(slide.move == "Slide" && slide.demon.phase == "Dodge" &&
                chase.demon.phase == "Ready" && chase.move == "Chase" &&
                Vector3.Distance(chase.demon.position, chase.player.position) <
                Vector3.Distance(wait.demon.position, wait.player.position) &&
                wait.demon.velocity.magnitude < .1f, "Intervention did not execute");
        }

        private FrameState CaptureFrame() => new()
        {
            step = combatStep, evidence = opponent.Model.EligibleCount,
            player = new FighterState(player), demon = new FighterState(demon),
            buffered = bufferedAction, bufferTime = bufferTime, hitStop = hitStopRemaining,
            move = opponent.LiveMove.ToString(), random = Random.state
        };

        private void StartReplay(int seed)
        {
            // Historical benchmarks keep their original opponent unless the suite opts in.
            opponent.LegacyInitiative = true;
            opponent.ImitationEnabled = false;
            Random.InitState(seed);
            if (opponent.IsLlmMode)
                opponent.CycleMode(combatStep);
            if (opponent.IsAdaptive)
                opponent.ToggleAdaptation();
            ResetDuel();
            rig.SetLocked(true);
            sprintHeld = walkHeld = false;
        }

        internal void VerifyTrace(string folder)
        {
            // Identical scripts with and without capture. Compare each run's public event stream.
            foreach (var spec in new[] { ("alternating", 103), ("retreat", 21), ("flip", 54) })
            {
                string prefix = Path.Combine(folder, $"adaptive-{spec.Item1}-{spec.Item2}");
                RunScenario(folder, true, spec.Item2, spec.Item1, counter: spec.Item2 == 103, trace: false);
                File.Move(prefix + ".json", prefix + ".control");
                RunScenario(folder, true, spec.Item2, spec.Item1, counter: spec.Item2 == 103, trace: true);
                File.WriteAllText(prefix + ".trace", recording.CaptureTraceExperiment(
                    combatStep, opponent.Model.EligibleCount, observation.Pending));
            }
        }

        internal void VerifyTree(string folder)
        {
            VerifyTrace(folder);
            string fresh = Directory.CreateDirectory(Path.Combine(folder, "guard-check")).FullName;
            foreach (bool adaptive in new[] { false, true })
            foreach (string policy in new[] { "retreat", "switch", "alternating", "stop", "reverse", "random", "flip" })
            for (int variant = 160; variant < 176; variant++)
                RunScenario(fresh, adaptive, variant, policy);
        }

        private void CheckTree(bool traced)
        {
            var view = opponent.LiveTree;
            int active = opponent.ActiveNode;
            DuelExperiment.Check(view.Step == combatStep, "Stale live tree");
            if (active >= 0)
                DuelExperiment.Check(TreeReason(active) is "已选中" or "执行中", "Invalid active tree node");
            if (!traced)
                return;
            var d = opponent.Decision;
            DuelExperiment.Check(d.step == combatStep && view.Intent.ToString() == d.move &&
                d.active == active && view.Started == d.started && view.Consumed == d.consumed &&
                view.GuardAdjustment == d.guardAdjustment && view.InRange == d.inRange &&
                view.Ready == d.ready && view.Wait == d.wait && view.Distance == d.distance &&
                (string.IsNullOrEmpty(d.candidate) || d.candidate == view.Candidate.ToString()),
                "Live tree differs from exported trace");
        }

        // Freeze movement and guard at each actual combat step. Hit stop can last a
        // different number of physics updates on each side of the comparison.
        internal void VerifyPairedTrace(string folder)
        {
            foreach (var (policy, variant) in new[] { ("retreat", 21), ("flip", 54), ("alternating", 103) })
            {
                var tape = new List<Command>();
                RunScenario(folder, false, variant, policy, trace: false, tape: tape);
                foreach (string mode in new[] { "fixed", "repeat", "adaptive" })
                {
                    bool adaptive = mode == "adaptive";
                    StartReplay(2026 + variant);
                    movement = Vector2.zero;
                    guard = false;
                    if (adaptive)
                        opponent.ToggleAdaptation();
                    opponent.TraceEnabled = true;
                    roundCounted = true;
                    foreach (var command in tape)
                    {
                        while (hitStopRemaining > 0f && !Finished)
                            RunCommand(default);
                        if (Finished)
                            break;
                        if (command.movement != movement)
                            recording.RecordInput(combatStep + 1, "Move",
                                command.movement == Vector2.zero ? "Canceled" : "Performed", command.movement);
                        if (command.block != guard)
                            recording.RecordInput(combatStep + 1, "Guard", command.block ? "Performed" : "Canceled");
                        RunCommand(command);
                    }
                    File.WriteAllText(Path.Combine(folder, $"{policy}-{variant}-{mode}.trace"),
                        recording.CaptureTraceExperiment(combatStep, opponent.Model.EligibleCount,
                            observation.Pending, adaptive));
                }
            }
        }

        internal void VerifyContinuous(string folder)
        {
            string original = Directory.CreateDirectory(Path.Combine(folder, "continuous")).FullName;
            string holdout = Directory.CreateDirectory(Path.Combine(folder, "holdout")).FullName;
            string sweep = Directory.CreateDirectory(Path.Combine(folder, "sweep")).FullName;
            string audit = Directory.CreateDirectory(Path.Combine(folder, "audit")).FullName;
            string sequences = Directory.CreateDirectory(Path.Combine(folder, "sequences")).FullName;
            foreach (bool adaptive in new[] { false, true })
            {
                foreach (string policy in new[] { "alternating", "reverse", "random", "flip" })
                    for (int variant = 32; variant <= 47; variant++)
                        RunScenario(sequences, adaptive, variant, policy);
                for (int delay = 1; delay <= 6; delay++)
                    RunScenario(original, adaptive, delay, "original");
                foreach (string policy in new[] { "retreat", "still", "guard", "switch", "alternating", "strafe" })
                    for (int variant = 1; variant <= 3; variant++)
                        RunScenario(holdout, adaptive, variant, policy);
                foreach (string policy in new[] { "retreat", "switch", "alternating", "stop" })
                {
                    for (int variant = 4; variant <= 15; variant++)
                        RunScenario(sweep, adaptive, variant, policy);
                    for (int variant = 16; variant <= 31; variant++)
                        RunScenario(audit, adaptive, variant, policy);
                }
            }
        }

        internal void VerifyLab(string folder)
        {
            VerifyPairedTrace(folder);
            string unseen = Directory.CreateDirectory(Path.Combine(folder, "unseen")).FullName;
            foreach (bool adaptive in new[] { false, true })
                foreach (string policy in new[] { "retreat", "switch", "alternating", "stop", "reverse", "random", "flip" })
                    for (int variant = 144; variant < 160; variant++)
                        RunScenario(unseen, adaptive, variant, policy);
        }

        [Serializable]
        private sealed class Payoff
        {
            public float delta = Time.fixedDeltaTime;
            public bool counter;
            public int first, maxDelay;
            public List<Trial> runs = new();
        }

        [Serializable]
        private sealed class Trial
        {
            public string policy, arm, forecast, original, thrust, delayed, selected, actual, response, status;
            public int variant, step, tick = -1, tell, ticks, net60, net120;
            public int counterInputs, counterStarts, damageTaken, finalPlayer, finalDemon;
            public int[] evidence;
            public double thrustGain, delayedGain;
            public string rankPick;
            public bool probed;
            public int opportunities;
            public int specialInputs, specialStarts;
            public string strike;
            public ReadHistory history;
            public FrameState before;
            [NonSerialized] public DuelOpportunity exchange;
        }

        [Serializable]
        private sealed class ValuePolicy
        {
            public int version, horizon, minGroups;
            public Rule[] rules;

            [Serializable]
            public sealed class Rule
            {
                public string original, forecast, pick;
                public int groups;
            }

            internal string Pick(string original, string forecast)
            {
                foreach (var rule in rules)
                    if (rule.original == original && rule.forecast == forecast && rule.groups >= minGroups)
                        return rule.pick;
                return "original";
            }
        }

        private ValuePolicy frozenValue;

        internal void VerifyPayoff(string folder)
        {
            if (Environment.GetEnvironmentVariable("DEMONS_PAYOFF") == "3")
            {
                string table = File.ReadAllText(Environment.GetEnvironmentVariable("DEMONS_VALUE_RULES"));
                var model = JsonUtility.FromJson<ValuePolicy>(table);
                DuelExperiment.Check(model is { version: 1, horizon: 120, minGroups: 8, rules: { Length: > 0 } }
                    && Array.TrueForAll(model.rules, r => r.pick is "original" or "thrust" or "delayed"),
                    "Invalid value table");
                File.WriteAllText(Path.Combine(folder, "frozen.json"), table);
                frozenValue = model;
                try
                {
                    VerifyCohort(folder, false, 176, 12);
                    VerifyCohort(folder, true, 176, 12);
                }
                finally
                {
                    frozenValue = null;
                }
                return;
            }
            if (Environment.GetEnvironmentVariable("DEMONS_PAYOFF") == "2")
            {
                VerifyCohort(folder, true, 112, 14);
                VerifyTiming(folder);
                return;
            }
            VerifyCohort(folder, false, 48, 10);
            VerifyCohort(folder, true, 80, 10);
        }

        private void VerifyCohort(string folder, bool counter, int first, int maxDelay)
        {
            var report = new Payoff { counter = counter, first = first, maxDelay = maxDelay };
            var arms = new List<string> { "original", "prediction", "thrust", "delayed" };
            if (frozenValue != null)
                arms.Add("value");
            if (ranker != null)
                arms.Add("ranker");
            foreach (string policy in ranker != null ? new[] { "double", "feint", "mirrorFlip", "noisy" } :
                new[] { "alternating", "reverse", "flip", "random" })
            for (int variant = first; variant < first + 32; variant++)
            {
                Trial control = null;
                foreach (string arm in arms)
                {
                    var trial = new Trial { arm = arm, policy = policy, variant = variant };
                    try
                    {
                        RunScenario(folder, true, variant, policy, trial, counter, maxDelay);
                    }
                    finally
                    {
                        opponent.ExperimentChoice = null;
                    }
                    control ??= trial;
                    if (frozenValue != null && arm == "original")
                    {
                        string group = counter ? "counter" : "passive";
                        var record = recording.CaptureTraceExperiment(combatStep, opponent.Model.EligibleCount,
                            observation.Pending);
                        File.WriteAllText(Path.Combine(folder, $"{group}-{policy}-{variant}.json"), record);
                    }
                    if (trial.step == 0)
                        DuelExperiment.Check(trial.finalPlayer == control.finalPlayer && trial.finalDemon == control.finalDemon,
                            "Unchanged round diverged");
                    DuelExperiment.Check(trial.tick == control.tick && trial.step == control.step &&
                        trial.tell == control.tell && trial.forecast == control.forecast &&
                        trial.original == control.original && trial.thrust == control.thrust && trial.delayed == control.delayed &&
                        JsonUtility.ToJson(trial.before) == JsonUtility.ToJson(control.before) &&
                        string.Join(",", trial.evidence ?? Array.Empty<int>()) ==
                        string.Join(",", control.evidence ?? Array.Empty<int>()), $"Decision mismatch {policy}/{variant}/{arm}");
                    report.runs.Add(trial);
                }
            }
            File.WriteAllText(Path.Combine(folder, counter ? "counter.json" : "payoff.json"), JsonUtility.ToJson(report));
            DuelExperiment.Check(report.runs.Exists(t => t.step > 0), "No forecast reached a legal decision");
            DuelExperiment.Check(!counter || report.runs.Exists(t => t.counterStarts > 0), "Counter did not execute");
        }

        // Full rounds. Both schedules can substitute one thrust, with no access to future inputs.
        private void VerifyTiming(string folder)
        {
            var report = new Payoff { counter = true, first = 112, maxDelay = 14 };
            foreach (string policy in new[] { "alternating", "reverse", "flip", "random" })
            for (int variant = report.first; variant < report.first + 32; variant++)
            foreach (string arm in new[] { "original", "thrust", "afterThree" })
            {
                var trial = new Trial { arm = arm, policy = policy, variant = variant };
                try
                {
                    RunScenario(folder, true, variant, policy, trial, true, report.maxDelay, true);
                }
                finally
                {
                    opponent.ExperimentChoice = null;
                }
                report.runs.Add(trial);
            }
            File.WriteAllText(Path.Combine(folder, "schedules.json"), JsonUtility.ToJson(report));
        }

        private DuelTacticMove? PickOnce(Trial trial, int tick, int step, DuelActionAsset original,
            DuelActionAsset thrust, DuelActionAsset delayed)
        {
            if (readHistory != null)
            {
                if (observation.Pending != null) return null;
                if (readHistory.ends.Count < probeCount) return DuelTacticMove.Thrust;
                if (observation.VisibleTells < 4) return null;
                trial.history = readHistory.Snapshot(step);
            }
            var probe = trial.arm == "afterThree"
                ? observation.VisibleTells < 3 || observation.Pending != null ? null :
                    new DuelOpportunity { TellIndex = observation.VisibleTells + 1 }
                : observation.PreviewNext(step, original);
            if (probe == null && trial.history != null)
                probe = new DuelOpportunity { TellIndex = observation.VisibleTells + 1,
                    SequenceForecast = "Unknown", SequenceEvidence = Array.Empty<int>() };
            if (probe == null)
                return null;
            opponent.ExperimentChoice = null;
            trial.tick = tick;
            trial.step = step;
            trial.tell = probe.TellIndex;
            trial.before = CaptureFrame();
            trial.forecast = probe.SequenceForecast;
            trial.evidence = probe.SequenceEvidence;
            DuelExperiment.Check(trial.arm == "afterThree" || trial.history != null && trial.forecast == "Unknown" ||
                trial.evidence.Length >= 3 && Array.TrueForAll(trial.evidence, s => s < step),
                "Forecast must only use earlier exchanges");
            trial.original = original.name;
            trial.thrust = thrust.name;
            trial.delayed = delayed.name;
            trial.selected = original.name;
            string pick = trial.arm == "value" ? frozenValue.Pick(trial.original, trial.forecast) : trial.arm;
            if (trial.arm == "ranker") pick = trial.rankPick = ranker.Pick(trial);
            if (trial.arm is "reads" or "masked" or "expiry")
                pick = trial.rankPick = ModelForRead(trial).Pick(trial);
            if (trial.arm is "opportunity" or "probe")
                pick = trial.rankPick = PickByOpportunity(trial);
            if (pick == "original")
                return null;
            bool pursue = pick is "thrust" or "afterThree" || pick == "prediction" && trial.forecast == "Retreat";
            trial.selected = pursue ? thrust.name : delayed.name;
            return pursue ? DuelTacticMove.Thrust : DuelTacticMove.DelayedStrike;
        }

        // A separate script for evaluation, with varied approach distance and reaction delay.
        // No response input depends on the prediction or on whether the opportunity is eligible.
        [Serializable]
        private sealed class SlideTrial
        {
            public string policy, arm;
            public int variant, steps, left, right, firstAttack, firstContact, maxLeft, maxRight;
            public List<int> slides = new(), playerSlides = new();
            public List<int> eligible = new();
            public List<string> sources = new();
        }

        internal void VerifySlideOrigins(string folder, bool repeatTest)
        {
            string output = Directory.CreateDirectory(Path.Combine(folder, "slides")).FullName;
            string[] policies = { "still", "guard", "retreat", "stop", "alternating", "strafe", "escape" };
            string[] arms = repeatTest ? new[] { "adaptive", "pursuit", "once", "habit" } :
                new[] { "fixed", "adaptive", "pursuit" };
            try
            {
                foreach (var policy in repeatTest ? new List<string>(policies) { "late", "burst" }.ToArray() : policies)
                for (int i = repeatTest ? 1 : 0; i < 17; i++)
                foreach (string arm in arms)
                {
                    int variant = repeatTest ? 223 + i : i == 0 ? 1 : 207 + i;
                    var trial = new SlideTrial { policy = policy, variant = variant, arm = arm };
                    opponent.SlideRule = arm switch
                    {
                        "pursuit" => DuelSlideRule.Pursuit,
                        "once" => DuelSlideRule.Once,
                        "habit" => DuelSlideRule.Habit,
                        _ => DuelSlideRule.Original
                    };
                    RunScenario(output, arm != "fixed", variant, policy, counter: true, maxDelay: 12, slide: trial);
                    string prefix = Path.Combine(output, $"{arm}-{policy}-{variant}");
                    File.WriteAllText(prefix + ".sample", JsonUtility.ToJson(trial));
                    File.WriteAllText(prefix + ".json", recording.CaptureExperiment(combatStep, arm != "fixed",
                        opponent.Model.EligibleCount));
                }
            }
            finally { opponent.SlideRule = DuelSlideRule.Original; }
        }

        private void RunScenario(string path, bool adaptive, int variant, string policy, Trial trial = null,
            bool counter = false, int maxDelay = 10, bool fullRound = false, bool? trace = null,
            List<Command> tape = null, SlideTrial slide = null)
        {
            bool original = policy == "original";
            StartReplay(original ? 1214 : 2026 + variant);
            // The scripted input source starts neutral, irrespective of what was held at the previous stop.
            movement = Vector2.zero;
            guard = false;
            if (trace.HasValue)
            {
                opponent.TraceEnabled = trace.Value;
                showTree = !trace.Value;
                DuelExperiment.Check(opponent.LiveTree.Step == 0 && opponent.ActiveNode == -1, "Stale tree on reset");
            }
            if (adaptive)
                opponent.ToggleAdaptation();
            roundCounted = true;
            int tell = -1, version = -1, number = 0, delay = variant;
            var rng = new System.Random(731 + variant);
            var reactions = new System.Random(5039 + variant);
            bool blockOnTell = false;
            int changeAt = variant < 16 ? 650 : 500 + 50 * (variant % 8);
            int tick = 0, counterAt = -1;
            int answeredVersion = -1;
            if (trial != null)
                opponent.ExperimentChoice = (step, originalMove, thrust, delayed) =>
                    readLoop == null ? PickOnce(trial, tick, step, originalMove, thrust, delayed) :
                    NextRead(trial, tick, step, originalMove, thrust, delayed);
            for (; tick < (!fullRound && trial is { step: > 0 } ? trial.tick + 120 : 1500) && !Finished; tick++)
            {
                if (demon.ActionVersion != version)
                {
                    version = demon.ActionVersion;
                    tell = demon.Move != null ? combatStep : -1;
                    if (tell >= 0)
                    {
                        number++;
                        blockOnTell = policy switch
                        {
                            "guard" => true,
                            "alternating" => number % 2 == 0,
                            "reverse" => number % 2 == 1,
                            "random" => reactions.Next(2) == 0,
                            "flip" => number % 2 == (tell < changeAt ? 0 : 1),
                            "double" => number % 4 < 2,
                            "feint" => (number % 2 == 0) != (number % 5 == 0),
                            "mirrorFlip" => number % 2 == (tell < changeAt ? 1 : 0),
                            "noisy" => (number % 2 == 0) != (reactions.Next(5) == 0),
                            _ => false
                        };
                        if (!original)
                            delay = variant <= 3 ? rng.Next(2, 9) : rng.Next(1, maxDelay + 1);
                    }
                }
                int age = combatStep + 1 - tell;
                bool respond = tell >= 0 && age >= delay && age < delay + 18;
                bool block = respond && (blockOnTell || policy == "switch" && combatStep >= changeAt);
                Vector3 away = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position,
                    Vector3.up).normalized;
                Vector3 front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                Vector2 radial = new(Vector3.Dot(Vector3.Cross(Vector3.up, front), away), Vector3.Dot(front, away));
                Vector2 input = Vector2.zero;
                if (respond && !block && policy != "still" && !(policy == "stop" && combatStep >= changeAt))
                    input = policy == "strafe" ? Vector2.Perpendicular(radial) : radial;
                if (!original && variant <= 3 && tick < 8 && variant != 1)
                    input = variant == 2 ? radial : -radial;
                if (!original && variant >= 4 && tick < 16)
                    input = tick < 6 + variant % 6 * 2 ? (variant % 2 == 0 ? radial : -radial) : Vector2.zero;
                if (policy == "escape" && tick >= 16) input = radial;
                if (policy == "late" && tick >= 720) input = radial;
                if (policy == "burst" && tick >= 720) input = tick % 24 < 9 ? radial : Vector2.zero;
                if (input != movement)
                    recording.RecordInput(combatStep + 1, "Move", input == Vector2.zero ? "Canceled" : "Performed", input);
                if (block != guard)
                    recording.RecordInput(combatStep + 1, "Guard", block ? "Performed" : "Canceled");
                // Commit to one quick reply after each scripted block, regardless of hit or forecast.
                if (counter && block && !guard)
                    counterAt = combatStep + 18;
                // Stress suite only. After three tells, react once to each visible thrust.
                // Use the script's reaction delay, never the pending choice or future result.
                bool special = (readHistory != null ? ReactToThrust(trial.step > 0) : counterThrust && number >= 4) &&
                    tell >= 0 && age >= delay &&
                    demon.Move?.IsThrust == true && demon.ActionVersion != answeredVersion &&
                    demon.Phase == FighterPhase.Windup && player.CanAct;
                if (special)
                {
                    answeredVersion = demon.ActionVersion;
                    trial.specialInputs++;
                    counterAt = -1;
                }
                bool press = counter && counterAt == combatStep;
                if (press)
                {
                    counterAt = -1;
                    if (trial != null)
                        trial.counterInputs++;
                    else
                        recording.RecordInput(combatStep + 1, "Quick", "Buffered");
                }
                int playerVersion = player.ActionVersion;
                int demonVersion = demon.ActionVersion;
                var command = new Command { movement = input, block = block,
                    press = special ? DuelAction.Mikiri : press ? DuelAction.Quick : DuelAction.None };
                int priorStep = combatStep;
                RunCommand(command);
                if (readLoop != null) CheckReadStart(tick);
                if (slide != null && combatStep > priorStep)
                {
                    if (playerVersion != player.ActionVersion && player.IsSliding) slide.playerSlides.Add(combatStep);
                    if (demonVersion != demon.ActionVersion && demon.IsSliding)
                    {
                        slide.slides.Add(combatStep);
                        slide.eligible.Add(opponent.Model.EligibleCount);
                        slide.sources.Add(opponent.SlideSource.ToString());
                    }
                    if (slide.firstAttack == 0 && demon.Move != null) slide.firstAttack = combatStep;
                    if (slide.firstContact == 0 && player.Health < player.MaxHealth) slide.firstContact = combatStep;
                }
                if (trace.HasValue && combatStep > priorStep)
                    CheckTree(trace.Value);
                if (tape != null && combatStep > priorStep)
                    tape.Add(command);
                if (counter && trial != null && player.ActionVersion != playerVersion && player.Move?.Action == DuelAction.Quick)
                    trial.counterStarts++;
                if ((counterThrust || readHistory != null) && player.ActionVersion != playerVersion && player.Phase == FighterPhase.Mikiri)
                    trial.specialStarts++;
                if (trial == null || trial.step == 0)
                    continue;
                if (trial.tick == tick)
                {
                    var actual = observation.Pending ?? observation.LastOpportunity;
                    DuelExperiment.Check(actual != null && actual.StartStep == trial.step &&
                        actual.TellIndex == trial.tell && actual.Move.name == trial.selected,
                        $"Unexpected opener {policy}/{variant}/{trial.arm} at {trial.step}");
                    trial.exchange = actual;
                    trial.actual = actual.Move.name;
                }
                trial.ticks++;
                int net = trial.before.player.health - player.Health - (trial.before.demon.health - demon.Health);
                if (trial.ticks <= 60)
                    trial.net60 = net;
                if (trial.ticks <= 120)
                    trial.net120 = net;
            }
            if (slide != null)
            {
                slide.steps = combatStep;
                slide.maxLeft = player.MaxHealth;
                slide.maxRight = demon.MaxHealth;
                slide.left = player.Health;
                slide.right = demon.Health;
                return;
            }
            if (trial != null)
            {
                trial.finalPlayer = player.Health;
                trial.finalDemon = demon.Health;
                if (trial.exchange != null)
                {
                    trial.damageTaken = trial.before.demon.health - demon.Health;
                    trial.status = trial.exchange.Status.ToString();
                    trial.strike = trial.exchange.Result.ToString();
                    trial.response = trial.exchange.Response.ToString();
                }
                return;
            }
            string mode = adaptive ? "adaptive" : "fixed";
            string name = original ? mode : $"{mode}-{policy}";
            File.WriteAllText(Path.Combine(path, $"{name}-{variant}.json"),
                recording.CaptureExperiment(combatStep, adaptive, opponent.Model.EligibleCount));
        }

        private void RunCommand(Command command)
        {
            movement = command.movement;
            guard = command.block;
            if (command.press != DuelAction.None)
                BufferCombatAction(command.press);
            FixedUpdate();
        }

        // Reconstruct hidden state from the input prefix instead of copying live Unity objects.
        private void Restore(Replay tape, int count, FrameState[] actual)
        {
            StartReplay(tape.seed);
            DuelExperiment.Check(roundRules.Version == tape.rules && Time.fixedDeltaTime == tape.delta,
                "Replay requires identical rules and fixed timestep");
            for (int i = 0; i < count; i++)
            {
                RunCommand(tape.commands[i]);
                actual[i] = CaptureFrame();
            }
        }

        internal void VerifyReplay(string folder)
        {
            const int ticks = 180;
            var tape = new Replay
            {
                seed = 1214, delta = Time.fixedDeltaTime, commands = new Command[ticks],
                frames = new FrameState[ticks]
            };
            StartReplay(tape.seed);
            tape.rules = roundRules.Version;
            var result = new ReplayResult { ticks = ticks };
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < ticks; i++)
            {
                var command = new Command
                {
                    movement = i < 45 ? Vector2.down : Vector2.zero,
                    press = i switch { 48 => DuelAction.Parry, 49 => DuelAction.Delayed, _ => DuelAction.None },
                    block = i >= 100
                };
                tape.commands[i] = command;
                RunCommand(command);
                tape.frames[i] = CaptureFrame();
                if (bufferedAction != DuelAction.None && tape.checkpoint == 0)
                    tape.checkpoint = i + 1;
                // Pace the reference by fixed ticks; neither pass waits for animation or inference.
                double remaining = (i + 1) * tape.delta * 1000 - timer.Elapsed.TotalMilliseconds;
                if (remaining >= 1)
                    System.Threading.Thread.Sleep((int)remaining);
            }
            result.combatSteps = combatStep;
            result.pacedMs = timer.Elapsed.TotalMilliseconds;
            string path = Path.Combine(folder, "replay.json");
            File.WriteAllText(path, JsonUtility.ToJson(tape));
            tape = JsonUtility.FromJson<Replay>(File.ReadAllText(path));
            DuelExperiment.Check(tape.checkpoint > 0, "No buffered input at checkpoint");
            for (int run = 0; run < result.replayMs.Length; run++)
            {
                var actual = new FrameState[ticks];
                timer.Restart();
                Restore(tape, tape.checkpoint, actual);
                for (int i = tape.checkpoint; i < ticks; i++)
                {
                    RunCommand(tape.commands[i]);
                    actual[i] = CaptureFrame();
                }
                result.replayMs[run] = timer.Elapsed.TotalMilliseconds;
                for (int i = 0; i < ticks; i++)
                {
                    if (JsonUtility.ToJson(actual[i]) == JsonUtility.ToJson(tape.frames[i]))
                        continue;
                    result.firstDifference = i;
                    File.WriteAllText(Path.Combine(folder, "difference.json"), JsonUtility.ToJson(actual[i], true));
                    break;
                }
                if (result.firstDifference >= 0)
                    break;
            }
            File.WriteAllText(Path.Combine(folder, "timing.json"), JsonUtility.ToJson(result, true));
            DuelExperiment.Check(result.firstDifference < 0, $"Replay diverged at tick {result.firstDifference}");
            CompareBranches(tape, folder);
        }
    }
}
#endif
