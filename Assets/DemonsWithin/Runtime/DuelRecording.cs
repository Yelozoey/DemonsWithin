using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public readonly struct OpponentChoice
    {
        public readonly DuelAction Chosen;
        public readonly DuelAction Baseline;
        public readonly OpponentTactic Tactic;
        public readonly HabitEstimate EarlyParry;
        public readonly HabitEstimate Retreat;
        public readonly bool Adaptive;
        public readonly bool BaselineProbe;
        public readonly int PlanId;
        public readonly string PlanTactic;
        public readonly string BaselineClip, ChosenClip;

        public OpponentChoice(DuelAction chosen, DuelAction baseline, OpponentTactic tactic,
            HabitEstimate earlyParry, HabitEstimate retreat, bool adaptive, bool baselineProbe,
            int planId = 0, string planTactic = null, string baselineClip = null, string chosenClip = null)
        {
            Chosen = chosen;
            Baseline = baseline;
            Tactic = tactic;
            EarlyParry = earlyParry;
            Retreat = retreat;
            Adaptive = adaptive;
            BaselineProbe = baselineProbe;
            PlanId = planId;
            PlanTactic = planTactic;
            BaselineClip = baselineClip;
            ChosenClip = chosenClip;
        }

        public bool ReplacesBaseline => Baseline != DuelAction.None &&
            (Baseline != Chosen || BaselineClip != ChosenClip);
    }

    public sealed class DuelOpportunity
    {
        public int StartStep, EndStep, ResponseStep;
        internal int AttackSegment;
        internal FighterPhase StartPlayerPhase;
        public DuelAction Opener;
        public DuelActionAsset Move;
        public string Clip;
        public DuelDistance Distance;
        public float StartMetres, ResponseFrame;
        internal float WindupSeconds, RadialMetres;
        public OpportunityStatus Status;
        public DuelResponse Response;
        public StrikeResult Result;
        public OpponentChoice Choice;
        internal DuelResponsePrediction Prediction;
        internal int[] SharedRetreatSteps;
        internal bool InactiveReset;
        internal int TellIndex;
        internal string SequenceForecast;
        internal int[] SequenceEvidence;
    }

    [Serializable]
    internal struct DuelBehaviorExecution
    {
        public int step, planId, parentPlanId, segment, exampleStep;
        public string move, source, clip, actionAsset, gait, style;
        public string branchState, branchInput, reason;
        public float distance, windowSeconds;
    }

    public sealed class DuelRecording
    {
        internal DuelMirror Mirror;
        // Optional local diagnostics only. Never append dense samples to round telemetry.
        [Serializable]
        internal sealed class Decision
        {
            public int step, active, eligible, plan, intentPlan;
            public int cueStep, similarStarts;
            public string defenseSource;
            public int defenseEvidence, defenseConfirmed;
            public float readDelay, seenFor;
            public float poseAge, estimatedRecovery;
            public int poseSamples;
            public bool recognized;
            public float time, distance, wait, footwork, pressure, hitIn, retreatP, retreatN, parryP, parryN;
            public float planTime, windowTime;
            public bool threat, ready, canReact, inRange, probe, pending, consumed, started;
            public string mode, baseline, candidate, tactic, guardAdjustment, move, action, branch, gait, goal, pause;
            public string[] nodes, states, branches;
            public Vector2 steering, input;
            public bool blocking;
            public string press;
            public Body player, demon, afterPlayer, afterDemon;
        }

        [Serializable]
        internal struct Body
        {
            public Vector3 pos, velocity;
            public float frame;
            public int hp, max;
            public string phase, action;
            public Body(DuelFighter f)
            {
                pos = f.transform.position;
                velocity = f.ActualVelocity;
                hp = f.Health;
                max = f.MaxHealth;
                phase = f.Phase.ToString();
                action = f.CurrentAction?.name;
                frame = f.ActionFrame;
            }
        }

        [Serializable]
        private sealed class LocalTrace
        {
            public int version = 1, dropped;
            public Snapshot record;
            public Decision[] frames;
        }

        private readonly Queue<Decision> decisions = new();
        private int lostDecisions;
        private float traceSeconds;
        internal void Trace(Decision frame, DuelFighter player, DuelFighter demon, bool consumed, float delta)
        {
            frame.consumed = consumed;
            frame.afterPlayer = new Body(player);
            frame.afterDemon = new Body(demon);
            frame.time = traceSeconds += delta;
            Append(decisions, frame, 6000, ref lostDecisions);
        }

        private string TraceJson(Snapshot record)
        {
            record.fixedStepSeconds = Time.fixedDeltaTime;
            return JsonUtility.ToJson(new LocalTrace
                { record = record, dropped = lostDecisions, frames = decisions.ToArray() });
        }

        private const int InputLimit = 16384;
        // Only exported histories share this cap. Inference still uses its
        // own small observation windows and never sees audit-only entries.
        internal const int ExchangeLimit = 2048;

        [Serializable]
        private struct InputEntry
        {
            public int step;
            public string action, phase;
            public Vector2 movement;
        }

        [Serializable]
        private struct PlayerStart
        {
            public int step, segment;
            public string clip, form;
        }

        [Serializable]
        private struct StrikeEntry
        {
            public int step;
            public string attacker, action, result;
            public string clip, space;
            public int window, lost, hits;
            public float scale;
            public DuelContactSample pose;
            public int playerHealth, demonHealth;
        }

        [Serializable]
        private struct OpportunityEntry
        {
            public int startStep, endStep, responseStep;
            public float startMetres, responseFrame;
            public float windupSeconds, radialMetres;
            public string opener, clip, distance, status, response, result;
            public string startPlayerPhase;
            public string baselineAttack, chosenAttack, tactic;
            public string baselineClip, chosenClip;
            public bool adaptiveAtStart, baselineProbe;
            public int planId;
            public string planTactic;
            public float earlyParryProbability, earlyParryEvidence, retreatProbability, retreatEvidence;
            public DuelResponsePrediction prediction;
            public int[] sharedRetreatSteps;
            public bool inactiveReset;
            public int tellIndex;
            public string sequenceForecast;
            public int[] sequenceEvidence;
        }

        [Serializable]
        private sealed class Snapshot
        {
            public int schemaVersion = 2;
            public DuelMirror.Summary mirror;
            public DuelCadence.Wager[] predictions;
            public DuelAirMemory.Entry[] airEchoes;
            public DuelSequenceMemory.Evidence[] sequences;
            public DuelSequenceMemory.Replay[] sequenceReplies;
            public int droppedSequences;
            public DuelLaunchLog.Attempt[] launches;
            public int droppedLaunches, droppedPredictions, droppedModelEvents;
            public int droppedAirEchoes, droppedPersonalityEvents;
            public DuelPersonality.Profile personality;
            public DuelPersonality.Entry[] personalityEvents;
            public bool validationRun;
            public string matchId, clientId, outcome, arena, gameVersion, rulesVersion, finishedUtc, exitReason;
            public string platform;
            public int playerHealth, demonHealth, playerMaxHealth, demonMaxHealth;
            public float fixedStepSeconds;
            public string modeAtExport;
            public int step, eligibleOpportunities;
            public int droppedInput, droppedStrikes, droppedOpportunities, droppedOpponentBehaviors;
            public bool hasOpenOpportunity;
            public OpportunityEntry openOpportunity;
            public InputEntry[] input;
            public StrikeEntry[] strikes;
            public PlayerStart[] playerStarts;
            public int droppedPlayerStarts;
            public OpportunityEntry[] opportunities;
            public DuelBehaviorExecution[] opponentBehaviors;
            public DuelReplyLog.Entry[] missReplies;
            public int droppedMissReplies;
            public LlmTacticsEvent[] llm;
        }

        [Serializable]
        private sealed class SpectatorSnapshot
        {
            public int schemaVersion = 1;
            public string matchMode = "ai_spectator";
            public string arena, sparringStyle, sparringSide, winner, endReason, controllers, delayedModelSide;
            public float modelWindowOffsetSeconds;
            public float combatSeconds;
            public int leftHealth, rightHealth;
            public int leftQueuedWindows, rightQueuedWindows, leftExpiredWindows, rightExpiredWindows;
            public bool debugThinking;
            public DuelArena.SpectatorScore leftScore, rightScore;
            public Snapshot left, right;
            public LlmTacticsPlanner.SpectatorRequestTiming[] leftRequests, rightRequests;
        }

        private readonly Queue<InputEntry> input = new();
        private readonly Queue<StrikeEntry> strikes = new();
        private readonly Queue<PlayerStart> playerStarts = new();
        private int droppedPlayerStarts;
        internal readonly DuelLaunchLog Launches = new();
        private readonly Queue<OpportunityEntry> opportunities = new();
        private readonly Queue<DuelBehaviorExecution> opponentBehaviors = new();
        internal readonly DuelReplyLog Replies = new();
        private int droppedInput, droppedStrikes, droppedOpportunities, droppedOpponentBehaviors;
        private string matchId, rulesVersion;

        public void Reset(string roundRulesVersion = "builtin")
        {
            rulesVersion = roundRulesVersion;
            matchId = Guid.NewGuid().ToString("N");
            decisions.Clear();
            lostDecisions = 0;
            traceSeconds = 0f;
            input.Clear();
            strikes.Clear();
            playerStarts.Clear();
            droppedPlayerStarts = 0;
            Launches.Clear();
            opportunities.Clear();
            opponentBehaviors.Clear();
            Replies.Reset();
            droppedInput = droppedStrikes = droppedOpportunities = droppedOpponentBehaviors = 0;
        }

        // Audit the move after the fighter has accepted it. Buffered taps are not moves.
        internal void RecordPlayerStart(int step, DuelFighter player)
        {
            Append(playerStarts, new PlayerStart
            {
                step = step, segment = player.ComboLength, clip = player.Move.name,
                form = player.ActiveAttackStyle?.Name
            }, ExchangeLimit, ref droppedPlayerStarts);
        }

        public void RecordInput(int step, string action, string phase, Vector2 movement = default)
        {
            Append(input, new InputEntry { step = step, action = action, phase = phase, movement = movement },
                InputLimit, ref droppedInput);
        }

        public void RecordStrike(int step, bool fromPlayer, DuelAction action, StrikeResult result,
            int playerHealth, int demonHealth, string clip = null, ActionSpace space = ActionSpace.Ground,
            int window = 0, int lost = 0, int hits = 0, float scale = 1f, DuelContactSample pose = null)
        {
            Append(strikes, new StrikeEntry
            {
                step = step, attacker = fromPlayer ? "Player" : "Demon",
                action = action.ToString(), result = result.ToString(),
                clip = clip, space = space.ToString(), window = window, lost = lost, hits = hits, scale = scale, pose = pose,
                playerHealth = playerHealth, demonHealth = demonHealth
            }, ExchangeLimit, ref droppedStrikes);
        }

        public void RecordOpportunity(DuelOpportunity sample) =>
            Append(opportunities, Describe(sample), ExchangeLimit, ref droppedOpportunities);

        internal void RecordBehavior(DuelBehaviorExecution execution) =>
            Append(opponentBehaviors, execution, ExchangeLimit, ref droppedOpponentBehaviors);

        private static OpportunityEntry Describe(DuelOpportunity sample)
        {
            OpponentChoice choice = sample.Choice;
            return new OpportunityEntry
            {
                startStep = sample.StartStep, endStep = sample.EndStep, responseStep = sample.ResponseStep,
                startMetres = sample.StartMetres, responseFrame = sample.ResponseFrame,
                windupSeconds = sample.WindupSeconds, radialMetres = sample.RadialMetres,
                opener = sample.Opener.ToString(), clip = sample.Clip, distance = sample.Distance.ToString(),
                status = sample.Status.ToString(), response = sample.Response.ToString(), result = sample.Result.ToString(),
                startPlayerPhase = sample.StartPlayerPhase.ToString(),
                baselineAttack = choice.Baseline.ToString(), chosenAttack = choice.Chosen.ToString(),
                baselineClip = choice.BaselineClip, chosenClip = choice.ChosenClip,
                tactic = choice.Tactic.ToString(), earlyParryProbability = choice.EarlyParry.Probability,
                prediction = sample.Prediction,
                sharedRetreatSteps = sample.SharedRetreatSteps,
                inactiveReset = sample.InactiveReset,
                tellIndex = sample.TellIndex, sequenceForecast = sample.SequenceForecast,
                sequenceEvidence = sample.SequenceEvidence,
                adaptiveAtStart = choice.Adaptive, baselineProbe = choice.BaselineProbe,
                planId = choice.PlanId, planTactic = choice.PlanTactic,
                earlyParryEvidence = choice.EarlyParry.Evidence,
                retreatProbability = choice.Retreat.Probability, retreatEvidence = choice.Retreat.Evidence
            };
        }

#if UNITY_EDITOR
        internal string CaptureTraceExperiment(int step, int eligible, DuelOpportunity pending, bool adaptive = true)
        {
            var data = Capture(step, adaptive, eligible, pending, false, null);
            data.validationRun = true;
            return TraceJson(data);
        }

        internal string CaptureExperiment(int step, bool adaptive, int eligible, LlmTacticsEvent[] audit = null)
        {
            var data = Capture(step, adaptive, eligible, null, audit != null, audit);
            data.validationRun = true;
            data.fixedStepSeconds = Time.fixedDeltaTime;
            return JsonUtility.ToJson(data, true);
        }
#endif

        public string Export(int step, bool adaptive, int eligible, DuelOpportunity pending,
            bool llmMode = false, LlmTacticsEvent[] llm = null)
        {
            string directory = Path.Combine(Application.persistentDataPath, "Duels");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{matchId}.json");
            var record = Capture(step, adaptive, eligible, pending, llmMode, llm);
            File.WriteAllText(path, JsonUtility.ToJson(record, true));
            if (decisions.Count > 0)
                File.WriteAllText(Path.ChangeExtension(path, ".trace"), TraceJson(record));
            return path;
        }

        internal string CaptureRound(DuelArena arena, int step, DuelOpponent opponent, string result, string clientId,
            string exitReason)
        {
            var data = Capture(step, opponent.IsAdaptive, opponent.Model.EligibleCount, null,
                opponent.IsLlmMode, opponent.Tactics.Audit());
            data.schemaVersion = 3;
            data.droppedModelEvents = opponent.Tactics.DroppedEvents;
            data.validationRun = Application.isEditor &&
                Environment.GetEnvironmentVariable("DEMONS_TELEMETRY_VALIDATION") == "1";
            data.clientId = clientId;
            data.outcome = result;
            data.exitReason = exitReason;
            data.arena = arena.gameObject.scene.name;
            data.gameVersion = Application.version;
            data.platform = Application.platform == RuntimePlatform.WebGLPlayer ? "web" : "windows";
            data.finishedUtc = DateTime.UtcNow.ToString("O");
            data.fixedStepSeconds = Time.fixedDeltaTime;
            data.playerHealth = arena.Player.Health;
            data.demonHealth = arena.Demon.Health;
            data.playerMaxHealth = arena.Player.MaxHealth;
            data.demonMaxHealth = arena.Demon.MaxHealth;
            return JsonUtility.ToJson(data);
        }

        internal string CaptureSpectator(DuelArena arena, DuelRecording leftRecording, DuelOpponent leftBot,
            DuelOpponent rightBot, DuelSpectatorSetup setup, int step, float seconds, string winner, string endReason,
            DuelArena.SpectatorScore leftScore, DuelArena.SpectatorScore rightScore)
        {
            return JsonUtility.ToJson(new SpectatorSnapshot
            {
                arena = arena.gameObject.scene.name, controllers = setup.Mode.ToString(),
                sparringStyle = setup.DualModel ? null : setup.Style.ToString(),
                sparringSide = setup.DualModel ? null : setup.SwapSides ? "left" : "right",
                delayedModelSide = setup.DualModel ? setup.SwapSides ? "left" : "right" : null,
                modelWindowOffsetSeconds = setup.DualModel ? DuelArena.SharedModelWindowOffset : 0f,
                debugThinking = leftBot.Tactics.ShowsThinking || rightBot.Tactics.ShowsThinking,
                winner = winner, endReason = endReason, combatSeconds = seconds,
                leftHealth = arena.Player.Health, rightHealth = arena.Demon.Health,
                leftQueuedWindows = leftBot.Tactics.SharedWaitCount, rightQueuedWindows = rightBot.Tactics.SharedWaitCount,
                leftExpiredWindows = leftBot.Tactics.SharedExpiredCount, rightExpiredWindows = rightBot.Tactics.SharedExpiredCount,
                leftScore = leftScore, rightScore = rightScore,
                leftRequests = leftBot.Tactics.SpectatorRequests(), rightRequests = rightBot.Tactics.SpectatorRequests(),
                left = leftRecording.Capture(step, leftBot.IsAdaptive, leftBot.Model.EligibleCount, null,
                    leftBot.IsLlmMode, leftBot.Tactics.Audit()),
                right = Capture(step, rightBot.IsAdaptive, rightBot.Model.EligibleCount, null,
                    rightBot.IsLlmMode, rightBot.Tactics.Audit())
            });
        }

        private Snapshot Capture(int step, bool adaptive, int eligible, DuelOpportunity pending, bool llmMode,
            LlmTacticsEvent[] llm)
        {
            return new Snapshot
            {
                mirror = Mirror?.Snapshot(),
                predictions = Mirror?.Cadence.Events(),
                airEchoes = Mirror?.Air.Events(),
                sequences = Mirror?.Sequences.Examples(),
                sequenceReplies = Mirror?.Sequences.Replays(),
                droppedSequences = Mirror?.Sequences.Dropped ?? 0,
                personality = Mirror?.Personality?.Snapshot(),
                personalityEvents = Mirror?.Personality?.Events(),
                matchId = matchId, rulesVersion = rulesVersion, modeAtExport = llmMode ? "LLM" : adaptive ? "Adaptive" : "Baseline", step = step,
                eligibleOpportunities = eligible, droppedInput = droppedInput, droppedStrikes = droppedStrikes,
                droppedOpportunities = droppedOpportunities, input = input.ToArray(), strikes = strikes.ToArray(),
                playerStarts = playerStarts.ToArray(), droppedPlayerStarts = droppedPlayerStarts,
                opportunities = opportunities.ToArray(), llm = llm ?? Array.Empty<LlmTacticsEvent>(),
                opponentBehaviors = opponentBehaviors.ToArray(),
                launches = Launches.Snapshot(), droppedLaunches = Launches.Dropped,
                droppedPredictions = Mirror?.Cadence.Dropped ?? 0,
                droppedAirEchoes = Mirror?.Air.Dropped ?? 0,
                droppedPersonalityEvents = Mirror?.Personality?.Dropped ?? 0,
                missReplies = Replies.Snapshot(), droppedMissReplies = Replies.Dropped,
                droppedOpponentBehaviors = droppedOpponentBehaviors,
                hasOpenOpportunity = pending != null,
                openOpportunity = pending == null ? default : Describe(pending)
            };
        }

        private static void Append<T>(Queue<T> queue, T entry, int limit, ref int dropped)
        {
            if (queue.Count == limit)
            {
                queue.Dequeue();
                dropped++;
            }
            queue.Enqueue(entry);
        }
    }
}
