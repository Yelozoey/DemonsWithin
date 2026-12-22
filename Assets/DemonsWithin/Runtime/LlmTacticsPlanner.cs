using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace DemonsWithin
{
    [Serializable]
    public struct LlmTacticsEvent
    {
        public int requestId, step, latencyMs, dispatchMs, serverMs, modelLoadMs, inferenceMs, serverCreatedMs;
        public int headersMs, firstByteMs, bodyMs, polledMs, decodedMs, appliedMs;
        public int requestBytes, promptTokens, completionTokens, sampleCount, citedSamples;
        public int pressureStarts, window;
        public float distanceMetres, separationSpeed, retreatSpeed, attackIn, evadeIn, hitIn, sideStepIn, circleIn;
        public float observedSeconds, remainingSeconds, stationarySeconds;
        public double timeSeconds;
        public string kind, tactic, reason, range, opener, clip, before, after, basis, goal, transport, timeoutPhase, contextJson;
        public string launchState, namedAirState, slideState;
        public string modelContext;
        public int[] evidence;
        public string[] offers, branches;
    }

    public sealed partial class LlmTacticsPlanner
    {
        public const float WindowSeconds = 3f;
        private const float RouteSeconds = 6f;
        private const int EvidenceLimit = 12;
        // A long, close match can exceed 250 decisions and lifecycle events in 80 s.
        // Preserve a bounded local record including the evidence for each late reply.
        private const int AuditLimit = 2048;
        private const float PressureSeconds = 4.2f;
        private const float HabitMemorySeconds = 7.5f;
        private const double RecheckSeconds = 12;
        private const float PressureRange = 3f, FlankRange = 3.35f, GuardRange = 2.7f;
        private const string SystemPrompt =
            "Demon. Return compact JSON with one offered goal and 2-4 unique branches from it. " +
            "Branches are ordered by current availability: ready first, unmarked next, wait or blocked last. " +
            "Keep a predicted opening as a fallback. Use chase_far before slide marked sprint. " +
            "Evade pressure then punish, chase retreat, probe stillness. " +
            "Prefer preferredGoal when two reactions match the same move and range. " +
            "Use one line exactly in this format: {\"goal\":\"GOAL\",\"branches\":[\"FIRST\",\"SECOND\"]}. " +
            "Add a third or fourth distinct fallback if useful.";
        private const string ThinkingPrompt =
            "Demon duel. Think in one short sentence about the strongest evidence. " +
            "Then return one offered goal and 2-4 distinct branches from that goal as JSON. " +
            "Ready branches first, blocked branches last. Keep one safe fallback.";
        private const string ThinkingLanguage =
            "推理全文都用简体中文。用一句话写出最重要的观察和选招理由，然后马上输出战术 JSON。JSON 的键名和候选标识原样保留。";

        [Serializable]
        private struct Sample
        {
            public int id;
            public string opener, clip, range, response, result;
            [NonSerialized] public DuelActionAsset source;
            [NonSerialized] public int endStep;
            [NonSerialized] public float time;
            [NonSerialized] public bool replayable;
        }

        [Serializable]
        private sealed class Offer
        {
            public string goal;
            public string[] branches;
            public int[] evidence;
            public bool repeatOpener;
            [NonSerialized] public Sample pattern;
        }

        [Serializable]
        private sealed class Window
        {
            public DuelMirror.Summary mirror;
            public DuelPersonality.Profile personality;
            public int number, fromStep, toStep, attackStarts, dodges, recoveryOpenings, incomingWinds;
            public float fromSeconds, toSeconds, startMetres, endMetres, minMetres, maxMetres;
            public float retreatSeconds, peakRetreatSpeed, strafeSeconds, stationarySeconds;
            public string playerPhase, demonPhase;
            [NonSerialized] public CommentaryCue commentaryCue;
            [NonSerialized] public string launchState, namedAirState, slideState;
            [NonSerialized] public DuelApproaches approaches;
            public float branchRemaining, attackIn;
            public Sample[] samples;
            public Offer[] goals;
            public DuelResponsePrediction responsePrediction;
            public string preferredGoal;
            public StyleSnapshot style;
            public ReplySnapshot afterMiss;
            public bool focusedStyle;
            [NonSerialized] public DuelImitation.Lesson lesson;
            [NonSerialized] public DuelGroundPair groundPair;
            [NonSerialized] public DuelSequenceMemory.Sample sequence;
            [NonSerialized] public string form;
        }

        [Serializable]
        private sealed class Proposal
        {
            public string goal;
            public string[] branches;
        }

        private sealed class Strategy
        {
            public int Id, Window;
            public int ReplyRevision, BeatRevision, AirExample;
            public string Goal, PauseReason;
            public string[] Names;
            public DuelTacticMove[] Branches;
            public Sample Pattern;
            public DuelImitation.Lesson Lesson;
            public DuelGroundPair GroundPair;
            public DuelSequenceMemory.Sample Sequence;
            public bool LiveMove, SequenceReserved;
            public DuelMoveReport.Travel Travel;
            public Strategy BeforeCover;
            public int Origin;
            public float BaitUntil;
            public bool ReplayPending;
            public float Expires;
            public double Requested;
            public LateralWait WaitReasons;
            public int ContinuationActionVersion = -1, ContinuationResults;
            public string RouteTactic, LastRouteBlock;
            public float RouteExpires;
            public float OffContextSince = -1f;
            public readonly HashSet<(string, string)> RouteWaits = new();
            public readonly HashSet<(string, string)> ActionChecks = new();
            public readonly Dictionary<string, string> LastActionCheck = new();
            public readonly HashSet<string> StartedActions = new();
        }

        private static readonly string[] StyleNames = { "fist", "snap", "spin", "sweep" };
        private static readonly Dictionary<string, DuelTacticMove> BranchMoves = CreateBranchMoves();

        private static Dictionary<string, DuelTacticMove> CreateBranchMoves()
        {
            var moves = new Dictionary<string, DuelTacticMove>
            {
                ["evade_windup"] = DuelTacticMove.FightAvoid,
                ["long_dodge_thrust"] = DuelTacticMove.Dodge,
                ["launch_recovery"] = DuelTacticMove.AirChain,
                ["quick_safe"] = DuelTacticMove.FastStrike,
                ["ground_safe"] = DuelTacticMove.GroundChain,
                [ReplyBranch] = DuelTacticMove.GroundChain,
                ["delay_guard"] = DuelTacticMove.DelayedStrike,
                ["delay_timing"] = DuelTacticMove.DelayedStrike,
                ["thrust_near"] = DuelTacticMove.Thrust,
                [DuelApproach.Close] = DuelTacticMove.Chase,
                [DuelApproach.Cut] = DuelTacticMove.Chase,
                [DuelApproach.Draw] = DuelTacticMove.Retreat,
                ["slide_intercept"] = DuelTacticMove.Slide,
                [DuelApproach.Blink] = DuelTacticMove.BlinkStrike,
                ["avoid_close"] = DuelTacticMove.Avoid,
                [DuelApproach.Orbit] = DuelTacticMove.Circle,
                ["mirror_opener"] = DuelTacticMove.None, // Resolved against the actual loadout.
                [GuardEcho] = DuelTacticMove.None, // After a predicted guard and a confirmed block.
                [PairEcho] = DuelTacticMove.None, // Resolve the observed opener and replay the measured second beat.
                [SequenceEcho] = DuelTacticMove.None,
                [CoverString] = DuelTacticMove.None,
                [LeaveString] = DuelTacticMove.None,
                ["punish_recovery"] = DuelTacticMove.FastStrike,
                ["bait_step"] = DuelTacticMove.Retreat,
                [BeatStep] = DuelTacticMove.Avoid
            };
            for (int i = 0; i < StyleNames.Length; i++)
            {
                moves.Add(StyleBranchName(i, false), DuelTacticMove.GroundChain);
                moves.Add(StyleBranchName(i, true), DuelTacticMove.AirChain);
            }
            return moves;
        }

        internal static string StyleBranchName(int index, bool air) =>
            index >= 0 && index < StyleNames.Length ? StyleNames[index] + (air ? "_air_branch" : "_ground_branch") : null;

        internal static string BranchActionName(string branch) =>
            branch != null && BranchMoves.TryGetValue(branch, out var move) ? TacticName(move) : null;

        internal static int BranchStyle(string tactic, bool air)
        {
            string suffix = air ? "_air_branch" : "_ground_branch";
            if (tactic == null || !tactic.EndsWith(suffix, StringComparison.Ordinal))
                return -1;
            return Array.IndexOf(StyleNames, tactic.Substring(0, tactic.Length - suffix.Length));
        }

        private readonly Queue<Sample> samples = new();
        private readonly Queue<LlmTacticsEvent> audit = new();
        private readonly Queue<float> pressureStarts = new();
        private LlmTacticsSettings settings;
        private bool sharedSpectatorModel;
        private bool spectatorThinking;
        private string lastThinkingText;
        private string lastThinkingOutcome;
        private float observationOffset;
        private List<SpectatorRequestTiming> spectatorRequests;
        private int sharedWaitingWindow, requestQueueMs;
        private double sharedWaitStarted, reservedUntil;

        [Serializable]
        internal struct SpectatorRequestTiming
        {
            public int id, window, latencyMs, serverMs, modelLoadMs, dispatchMs, queueMs, firstThinkingMs;
            public double sentAt;
            public bool tacticValidated, tacticAdopted;
            public string result, timeoutPhase, thinking;
        }
        private string settingsError;
        private UnityWebRequest warmup;
        private double warmupStarted;
        private LlmTacticsRequest request;
        private Window accumulating, sealedWindow, requestedWindow;
        internal DuelMirror Mirror;
        private bool exchanging;
        private int requestId, sentWindow, observedStep, observedPlayerVersion, lastOpeningVersion, lastThreatVersion;
        private float fightTime, retreatSpeed, separationSpeed, lastDistance, retreatAt, stationarySeconds;
        private Strategy plan, queuedPlan, routePlan;
        private string localInterruption, lastCommentaryLine;
        private readonly int[] nextCommentaryLine = new int[Enum.GetValues(typeof(CommentaryCue)).Length];
        private bool active;
        private DuelTacticalWindows windows;
        private Sample recheck;
        private double recheckUntil;
        private bool confirmedRecheck;

        public string Status { get; private set; } = "Off";
        public string LatestObservation { get; private set; }
        public string DecisionSummary { get; private set; }
        internal bool ShowsThinking => spectatorThinking && active;
        internal string ThinkingText => request?.ThinkingText ?? lastThinkingText;
        internal string ThinkingOutcome => request != null ? "生成中" : lastThinkingOutcome;
        internal int AuditRevision { get; private set; }
        internal int DroppedEvents { get; private set; }
        internal int SelectedCount { get; private set; }
        internal int AppliedCount { get; private set; }
        internal int SharedWaitCount { get; private set; }
        internal int SharedExpiredCount { get; private set; }
        internal bool IsWarmingUp => warmup != null;
        internal bool IsRequestPending => request != null || moveReport?.Pending == true;
        internal bool WaitingForSharedModel => sharedWaitingWindow != 0;
        internal string PendingCommentaryLine { get; private set; }
        internal bool HasSettingsError => settingsError != null;
        internal string DisplayModel => settings?.model?.StartsWith("qwen", System.StringComparison.OrdinalIgnoreCase) == true
            ? "Qwen" : "LLM";
        internal string LastServiceIssue { get; private set; }
        internal bool WarmingUp => active && (warmup != null && !warmup.isDone ||
            PerMove && settings.MoveBackend.Warming);
        internal int ActivePlanId => plan?.Id ?? 0;
        internal string StrategyGoal => plan?.Goal;
        internal string[] StrategyBranches => plan?.Names;
        internal bool IsRecheckingAt(DuelDistance band) => recheck.response != null &&
            !confirmedRecheck && recheck.range == RangeName(band) && Time.realtimeSinceStartupAsDouble < recheckUntil;
        internal string PauseReason => plan?.PauseReason;
        internal string LastInterruption { get; private set; }
        internal float StrategyRemaining => plan == null ? 0f : Mathf.Max(0f, plan.Expires - fightTime);
        internal float ObservationRemaining => Mathf.Max(0f, NextSeal - fightTime);
        internal bool InitialObservation => sealedWindow == null;
        internal DuelTacticMove[] ActiveBranches =>
            plan != null && plan.PauseReason == null && StrategyRemaining > 0f ? plan.Branches : Array.Empty<DuelTacticMove>();
        internal string PendingRoute
        {
            get
            {
                if (routePlan == null)
                    return null;
                if (routePlan.RouteTactic != null)
                    return routePlan.RouteTactic;
                foreach (string name in routePlan.Names)
                    if (IsNamedRoute(name))
                        return name;
                return null;
            }
        }
        internal int RoutePlanId => routePlan?.Id ?? 0;
        internal string[] RouteOptions => routePlan?.Names ?? Array.Empty<string>();
        internal bool CanStartRoute => routePlan != null && routePlan.RouteTactic == null && localInterruption == null;
        internal bool PrefersBranch(string tactic) => tactic != null && routePlan != null && localInterruption == null &&
            (routePlan.RouteTactic == null || routePlan.RouteTactic == tactic) &&
            Array.IndexOf(routePlan.Names, tactic) >= 0;

        internal static bool IsNamedRoute(string tactic) =>
            BranchStyle(tactic, false) >= 0 || BranchStyle(tactic, true) >= 0;
        public LlmTacticsEvent[] Audit() => audit.ToArray();

        internal void ConfigureSpectatorModel(bool sharedModel, float offset, bool thinking = false)
        {
            sharedSpectatorModel = sharedModel;
            spectatorThinking = thinking && LlmTacticsSettings.ThinkingDebugAvailable;
            observationOffset = offset;
            spectatorRequests = new List<SpectatorRequestTiming>();
        }

        internal SpectatorRequestTiming[] SpectatorRequests() =>
            spectatorRequests?.ToArray() ?? Array.Empty<SpectatorRequestTiming>();

        internal bool HoldsSharedModel(double now) => request != null || now < reservedUntil;

        internal float ReadyWindowEnd => CanDispatch ? sealedWindow.toSeconds : float.PositiveInfinity;

        private bool CanDispatch => active && settingsError == null && warmup == null && request == null &&
            sealedWindow != null && sealedWindow.number > sentWindow;

        internal void WaitForSharedModel(double now, int step)
        {
            if (!CanDispatch || sharedWaitingWindow == sealedWindow.number)
                return;
            sharedWaitingWindow = sealedWindow.number;
            sharedWaitStarted = now;
            SharedWaitCount++;
            Log("shared_model_wait", step, window: sharedWaitingWindow);
        }

        private float NextSeal => previousSeal + WindowSeconds + (sealedWindow == null ? observationOffset : 0f);

        public void SetActive(bool value, int step)
        {
            if (value == active)
                return;
            active = value;
            LastServiceIssue = null;
            if (!value)
            {
                Stop("Mode changed", step);
                ResetBait();
                Status = "Off";
                return;
            }
            ClearWindowClock();
            settings = LlmTacticsSettings.Load(out settingsError);
            if (sharedSpectatorModel)
                settings.UseSharedSpectatorModel();
            if (spectatorThinking)
            {
                settings.UseSpectatorThinkingModel();
                settingsError = null;
            }
            if (settings.OnDevice && spectatorRequests != null)
                settingsError = "Device model supports single-player duels only";
            settingsError ??= settings.Validate();
            Status = settingsError ?? "Opening observation";
            StartWarmup(step);
        }

        public void Reset(int step)
        {
            Stop("Rematch", step);
            LastServiceIssue = null;
            samples.Clear();
            audit.Clear();
            DroppedEvents = 0;
            AuditRevision++;
            requestId = 0;
            recheck = default;
            recheckUntil = 0;
            confirmedRecheck = false;
            LatestObservation = DecisionSummary = null;
            ClearWindowClock();
            Status = active ? settingsError ?? "Opening observation" : "Off";
            if (active)
                StartWarmup(step);
        }

        public void Stop(string reason, int step)
        {
            warmup = null;
            DiscardQueued(step, reason);
            CloseRoute(step, reason);
            CancelPendingRequest(reason, step);
            EndPlan(step, reason);
            StopMoves(reason);
            if (active)
                Status = reason;
        }

        internal void CancelPendingRequest(string reason, int step)
        {
            if (request != null)
            {
                if (sharedSpectatorModel)
                    reservedUntil = request.Started + settings.Timeout;
                RecordSpectatorRequest("canceled", Mathf.RoundToInt((float)(Time.realtimeSinceStartupAsDouble - request.Started) * 1000f), 0);
                Log("canceled", step, requestId, requestedWindow?.number ?? 0, reason: reason);
                CloseRequest();
                Status = plan != null ? "Strategy active" : "Observing";
            }
        }

        private void ClearWindowClock()
        {
            ResetBait();
            lastTravel = null;
            spacing = default;
            lastPreference = null;
            changedPreference = false;
            previousSeal = 0;
            pressureStarts.Clear();
            Array.Clear(nextCommentaryLine, 0, nextCommentaryLine.Length);
            lastCommentaryLine = PendingCommentaryLine = null;
            lastThinkingText = null;
            lastThinkingOutcome = null;
            accumulating = sealedWindow = requestedWindow = null;
            exchanging = false;
            Mirror = null;
            observedStep = sentWindow = 0;
            SelectedCount = AppliedCount = 0;
            SharedWaitCount = SharedExpiredCount = sharedWaitingWindow = requestQueueMs = 0;
            spectatorRequests?.Clear();
            observedPlayerVersion = lastOpeningVersion = lastThreatVersion = -1;
            fightTime = retreatSpeed = separationSpeed = lastDistance = stationarySeconds = 0f;
            retreatAt = float.NegativeInfinity;
            LastInterruption = localInterruption = null;
            windows = default;
        }

        public void Observe(DuelOpportunity exchange)
        {
            int usedPlan = exchange.Choice.PlanId;
            if (usedPlan != 0)
            {
                Log("outcome", exchange.EndStep, usedPlan, tactic: exchange.Choice.PlanTactic,
                    evidence: new[] { exchange.StartStep }, pattern: new Sample { clip = exchange.Clip },
                    reason: exchange.Result == StrikeResult.None ? exchange.Status.ToString() : exchange.Result.ToString());
                if (plan?.Id == usedPlan && exchange.Result is StrikeResult.Parried or StrikeResult.Mikiri)
                    Interrupt("Probe countered", exchange.EndStep);
            }
            if (exchange.Status != OpportunityStatus.Eligible)
                return;

            var sample = new Sample
            {
                id = exchange.StartStep, endStep = exchange.EndStep, opener = exchange.Opener.ToString(),
                clip = exchange.Clip, range = RangeName(exchange.Distance), response = exchange.Response.ToString(),
                result = exchange.Result.ToString(), source = exchange.Move, time = fightTime,
                replayable = exchange.AttackSegment <= 1
            };
            TrackChange(sample, exchange.EndStep);
            if (samples.Count == EvidenceLimit)
                samples.Dequeue();
            samples.Enqueue(sample);
            LatestObservation = $"Player responded {sample.response} to {sample.clip ?? sample.opener} at {sample.range} range.";
            if (plan != null && Contradicts(plan.Pattern, sample))
                EndPlan(exchange.EndStep, "Player changed response");
            if (routePlan != null && Contradicts(routePlan.Pattern, sample))
                CloseRoute(exchange.EndStep, "player_changed_response");
        }

        private void TrackChange(Sample sample, int step)
        {
            Sample first = default, second = default;
            foreach (Sample previous in samples)
            {
                if (previous.time < fightTime - HabitMemorySeconds || !SameContext(previous, sample))
                    continue;
                first = second;
                second = previous;
            }
            if (second.response == null)
                return;

            int priorPlan = plan != null && Contradicts(plan.Pattern, sample) ? plan.Id : 0;
            double now = Time.realtimeSinceStartupAsDouble;
            if (MatchesReaction(first, second) && second.response != sample.response &&
                (confirmedRecheck || recheckUntil <= now || SameContext(recheck, sample) || priorPlan != 0))
            {
                recheck = sample;
                recheckUntil = now + RecheckSeconds;
                confirmedRecheck = false;
                if (active)
                    Log("pattern_changed", step, priorPlan, reason: "First conflicting exchange", pattern: sample,
                        before: second.response, evidence: new[] { first.id, second.id, sample.id });
            }
            else if (recheck.response != null && SameContext(recheck, sample) && !confirmedRecheck)
            {
                if (MatchesReaction(second, sample))
                {
                    confirmedRecheck = true;
                    if (active)
                        Log("pattern_confirmed", step, reason: "Two matching exchanges", pattern: sample,
                            before: second.response, evidence: new[] { second.id, sample.id });
                }
                else
                    recheck = sample;
            }
        }

        internal DuelActionAsset RecheckMove(DuelDistance band) =>
            IsRecheckingAt(band) && recheck.replayable ? recheck.source : null;

        internal DuelActionAsset StrategyReplay(DuelDistance band) =>
            plan is { ReplayPending: true, PauseReason: null } && StrategyRemaining > 0f &&
            fightTime - plan.Pattern.time <= HabitMemorySeconds && plan.Pattern.range == RangeName(band)
                ? plan.Pattern.source : null;

        internal bool HasRecentGuard(DuelDistance band)
        {
            string range = RangeName(band);
            if (recheck.range == range && recheck.response == "Guard" && Time.realtimeSinceStartupAsDouble < recheckUntil)
                return true;
            Sample latest = default;
            foreach (Sample sample in samples)
                if (sample.range == range)
                    latest = sample;
            return latest.response == "Guard";
        }

        internal void ObserveFrame(int step, float delta, DuelFighter player, DuelFighter demon,
            Vector3 away, DuelTacticalWindows current, DuelResponseModel responseModel)
        {
            if (!active || delta <= 0f || observedStep == step)
                return;

            fightTime += delta;
            bool opening = Mirror != null && Mirror.Engaged && !exchanging;
            if (Mirror != null)
            {
                if (exchanging && !Mirror.Engaged)
                {
                    const string reason = "Player disengaged";
                    DiscardQueued(step, reason);
                    CloseRoute(step, reason);
                    CancelPendingRequest(reason, step);
                    EndPlan(step, reason);
                    sentWindow = sealedWindow?.number ?? 0;
                    Log("mirror_pause", step);
                }
                exchanging = Mirror.Engaged;
                if (opening)
                {
                    // Don't mistake peaceful observation time for a combat opening.
                    accumulating = null;
                    previousSeal = fightTime - delta;
                    stationarySeconds = 0f;
                    pressureStarts.Clear();
                }
            }
            // Hitstun grants no opportunity to decide. Count only time the player can act.
            if (!ForcedGroundRecovery(player))
                stationarySeconds = StandingInPlace(player) ? stationarySeconds + delta : 0f;
            float blend = Mathf.Clamp01(delta / .28f);
            var velocity = player.WantsMovement && !player.IsAirborne ? player.ActualVelocity : Vector3.zero;
            float radial = Vector3.Dot(velocity, away);
            retreatSpeed = Mathf.Lerp(retreatSpeed, radial, blend);
            if (observedStep != 0)
            {
                float rate = Mathf.Clamp((current.Distance - lastDistance) / delta, -12f, 12f);
                separationSpeed = Mathf.Lerp(separationSpeed, rate, blend);
            }
            if (retreatSpeed > .65f && current.Distance > 2.1f)
                retreatAt = fightTime;

            accumulating ??= new Window
            {
                number = (sealedWindow?.number ?? 0) + 1, fromStep = observedStep,
                fromSeconds = previousSeal,
                startMetres = current.Distance, maxMetres = current.Distance, minMetres = current.Distance
            };
            accumulating.stationarySeconds = Mathf.Max(accumulating.stationarySeconds, stationarySeconds);
            if (radial > .85f)
                accumulating.retreatSeconds += delta;
            accumulating.peakRetreatSpeed = Mathf.Max(accumulating.peakRetreatSpeed, retreatSpeed);
            if (Mathf.Abs(Vector3.Dot(velocity, Vector3.Cross(Vector3.up, away))) > 1.2f)
                accumulating.strafeSeconds += delta;
            if (player.Phase == FighterPhase.Dodge)
                accumulating.commentaryCue = CommentaryCue.Dodge;
            else if (player.Phase == FighterPhase.Guard)
                accumulating.commentaryCue = CommentaryCue.Guard;
            else if (radial > .85f && accumulating.retreatSeconds >= .25f)
                accumulating.commentaryCue = CommentaryCue.Retreat;
            if (player.ActionVersion != observedPlayerVersion)
            {
                observedPlayerVersion = player.ActionVersion;
                if (player.Move is DuelActionAsset attack && current.Distance <= attack.Reach + .45f)
                {
                    pressureStarts.Enqueue(fightTime);
                    if (++accumulating.attackStarts >= 2)
                        accumulating.commentaryCue = CommentaryCue.Pressure;
                }
                if (player.Phase == FighterPhase.Dodge)
                    accumulating.dodges++;
            }
            while (pressureStarts.Count > 0 && fightTime - pressureStarts.Peek() > PressureSeconds)
                pressureStarts.Dequeue();
            if (current.Threat && lastThreatVersion != player.ActionVersion)
            {
                accumulating.incomingWinds++;
                lastThreatVersion = player.ActionVersion;
            }
            if (current.Launch && lastOpeningVersion != player.ActionVersion)
            {
                accumulating.recoveryOpenings++;
                lastOpeningVersion = player.ActionVersion;
            }

            observedStep = step;
            lastDistance = current.Distance;
            windows = current;
            accumulating.minMetres = Mathf.Min(accumulating.minMetres, current.Distance);
            accumulating.maxMetres = Mathf.Max(accumulating.maxMetres, current.Distance);
            accumulating.endMetres = current.Distance;
            if (PerMove && moveReport != null && Mirror != null)
            {
                ObserveSpacing(step, delta, player, demon);
                if (moveReport.History.Pending.Count == 0) return;
                var look = new DuelMoveHistory.Look(moveReport.History);
                accumulating.fromStep = look.First;
                accumulating.fromSeconds = Mathf.Max(0, fightTime - look.Steps * delta);
                accumulating.attackStarts = look.Starts;
                accumulating.dodges = look.Dodges;
                accumulating.strafeSeconds = look.Sidesteps * delta;
                accumulating.retreatSeconds = look.Back * delta;
                previousSeal = fightTime;
                SealWindow(step, delta, player, demon, responseModel);
                sentWindow = sealedWindow.number;
                var learned = Mirror.Sequences.Learned;
                if (learned != null && learned.Opener == sealedWindow.lesson.Asset &&
                    Mirror.Sequences.Current(learned, step, Mirror.Air))
                    sealedWindow.sequence = learned;
                SendMoves(sealedWindow, look);
                return;
            }
            bool replyEvent = ReplyEvent();
            bool early = (CheckStyleEvent() || replyEvent || opening) && fightTime + .0001f < NextSeal;
            if (early || fightTime + .0001f >= NextSeal)
            {
                if (early && opening) Log("mirror_open", step, window: accumulating.number);
                else if (early && replyEvent) Log("reply_replan", step, window: accumulating.number, reason: "rush");
                else if (early) Log("style_replan", step, window: accumulating.number,
                    reason: style.Candidate.FromRound > 0 ? "memory" : "new_preference");
                previousSeal = early ? fightTime : NextSeal;
                changedPreference = false;
                SealWindow(step, delta, player, demon, responseModel);
            }
        }

        private void SealWindow(int step, float delta, DuelFighter player, DuelFighter demon, DuelResponseModel responseModel)
        {
            var window = accumulating;
            window.toStep = step;
            window.toSeconds = previousSeal;
            CaptureStyle(window, player);
            CaptureReplies(window, player, demon);
            window.playerPhase = player.Phase.ToString();
            window.demonPhase = demon.Phase.ToString();
            window.approaches = windows.Approaches;
            window.branchRemaining = windows.BranchRemaining;
            window.attackIn = AuditWindow(windows.AttackIn);
            window.launchState = windows.LaunchState;
            window.namedAirState = windows.NamedAirState;
            window.slideState = windows.SlideState;
            window.responsePrediction = responseModel.PredictLatest(OpponentModel.Band(window.endMetres), step, delta);
            window.goals = BuildGoals(window);
            PreferPredictedGoal(window);
            OfferReply(window);
            window.samples = Array.FindAll(samples.ToArray(), sample => sample.endStep > window.fromStep ||
                Array.Exists(window.goals, offer => Array.IndexOf(offer.evidence, sample.id) >= 0));
            if (sharedWaitingWindow != 0)
            {
                SharedExpiredCount++;
                Log("shared_model_window_expired", step, window: sharedWaitingWindow);
                sentWindow = sharedWaitingWindow;
                sharedWaitingWindow = 0;
            }
            sealedWindow = window;
            if (Mirror != null)
            {
                window.mirror = Mirror.Snapshot();
                window.personality = Mirror.Personality?.Snapshot();
                FocusOnStyle(window);
                if (!Mirror.Engaged) sentWindow = window.number;
            }
            accumulating = null;
            Log("observed", step, window: window.number);
        }

        private static void PreferPredictedGoal(Window window)
        {
            var prediction = window.responsePrediction;
            string goal = prediction.response switch
            {
                nameof(DuelResponse.Retreat) => "pursue",
                nameof(DuelResponse.Guard) => "break_guard",
                nameof(DuelResponse.Dodge) or nameof(DuelResponse.Strafe) => "flank",
                nameof(DuelResponse.Attack) => "contain_pressure",
                nameof(DuelResponse.Wait) => "press_stillness",
                _ => null
            };
            if (goal == null)
                return;
            int index = Array.FindIndex(window.goals, offer => offer.goal == goal &&
                (offer.pattern.response == null || offer.pattern.opener == prediction.opener &&
                    offer.pattern.clip == prediction.clip && offer.pattern.response == prediction.response));
            if (index < 0)
                return;
            window.preferredGoal = goal;
            var preferred = window.goals[index];
            Array.Copy(window.goals, 0, window.goals, 1, index);
            window.goals[0] = preferred;
        }

        private Offer[] BuildGoals(Window window)
        {
            var offers = new List<Offer>(4);
            DuelTacticsPolicy policy = DuelHotUpdate.Tactics;
            DuelDistance band = OpponentModel.Band(window.endMetres);
            bool rechecking = IsRecheckingAt(band);
            string range = RangeName(band);
            var retreat = rechecking ? default : FindEvidence("Retreat", range);
            var guard = rechecking ? default : FindEvidence("Guard", range);
            if (window.attackStarts >= 2 || window.incomingWinds >= 2 ||
                window.attackStarts == 1 && window.incomingWinds == 1 && window.endMetres <= policy.PressureEndMetres)
                AddGoal("contain_pressure", default, "evade_windup", "launch_recovery", "avoid_close",
                    "quick_safe", "circle_safe", "ground_safe", "long_dodge_thrust");
            if (rechecking)
            {
                offers.RemoveAll(offer => !GoalInRange(offer.goal, window.endMetres));
                if (offers.Count == 0)
                    AddGoal("probe", default, "quick_safe", "circle_safe", "chase_far");
                return offers.ToArray();
            }

            if (retreat.pattern.response != null ||
                policy.SustainedRetreat(window.retreatSeconds, window.maxMetres, window.endMetres))
            {
                if (windows.Blink)
                    AddGoal("pursue", retreat, "blink_intercept", "slide_intercept", "chase_far", "thrust_near", "ground_safe");
                else
                    AddGoal("pursue", retreat, "slide_intercept", "chase_far", "thrust_near", "ground_safe");
            }
            if (window.dodges >= 2 || policy.SustainedStrafe(window.strafeSeconds, window.endMetres))
                AddGoal("flank", default, "circle_safe", "avoid_close", "ground_safe", "launch_recovery");
            if (window.playerPhase == nameof(FighterPhase.Guard) || guard.pattern.response != null)
                AddGoal("break_guard", guard, "delay_guard", "ground_safe", "launch_recovery", "circle_safe");
            if (offers.Count == 0 && window.stationarySeconds >= policy.StationarySeconds)
            {
                var waits = FindEvidence("Wait", range);
                Sample latest = FindLatestInRange(range);
                if (waits.pattern.response != null)
                    AddGoal("press_stillness", waits, "ground_safe", "chase_far");
                else if (latest.opener == nameof(DuelAction.Quick) && latest.result == nameof(StrikeResult.Parried))
                    AddGoal("test_timing", (latest, new[] { latest.id }), "delay_timing", "chase_far");
                else
                    AddGoal("test_stillness", default, "quick_safe", "chase_far");
            }
            offers.RemoveAll(offer => !GoalInRange(offer.goal, window.endMetres));
            if (offers.Count == 0)
                AddGoal("probe", default, "quick_safe", "ground_safe", "circle_safe", "launch_recovery", "chase_far");
            var orderedGoals = policy.Order(offers, offer => offer.goal, new DuelTacticsPolicy.Observation(
                window.endMetres, window.retreatSeconds, window.peakRetreatSpeed, window.strafeSeconds,
                window.stationarySeconds, window.attackStarts, window.dodges, window.incomingWinds));
            if (window.lesson.Asset == null) return orderedGoals;
            var withStyle = new Offer[orderedGoals.Length + 1];
            withStyle[0] = new Offer { goal = "read_style", evidence = Array.Empty<int>(),
                branches = window.style.beatRevision > 0 ? new[] { BeatStep, "mirror_opener", "punish_recovery" } :
                    window.style.baitRestMs > 0 ? new[] { "punish_recovery", "mirror_opener" } :
                    window.attackStarts >= 2 || window.playerPhase == nameof(FighterPhase.Recovery)
                    ? new[] { "punish_recovery", "bait_step", "mirror_opener" }
                    : new[] { "mirror_opener", "punish_recovery", "bait_step" } };
            Array.Copy(orderedGoals, 0, withStyle, 1, orderedGoals.Length);
            return withStyle;

            void AddGoal(string goal, (Sample pattern, int[] evidence) read, params string[] branches)
            {
                var candidates = new List<string>(branches.Length + 2);
                if (windows.AirBranch != null && Array.IndexOf(branches, "launch_recovery") >= 0)
                    candidates.Add(windows.AirBranch);
                if (windows.GroundBranch != null && Array.IndexOf(branches, "ground_safe") >= 0)
                    candidates.Add(windows.GroundBranch);
                candidates.AddRange(branches);
                var ordered = new string[candidates.Count];
                int count = 0;
                for (int priority = 0; priority <= 3; priority++)
                    foreach (string branch in candidates)
                        if (BranchPriority(window, branch) == priority)
                            ordered[count++] = branch;
                offers.Add(new Offer
                {
                    goal = goal, branches = ordered,
                    pattern = read.pattern, evidence = read.evidence ?? Array.Empty<int>(),
                    repeatOpener = read.pattern.replayable && read.pattern.source != null && read.pattern.response is "Retreat" or "Guard"
                });
            }
        }

        private (Sample pattern, int[] evidence) FindEvidence(string response, string range)
        {
            var history = samples.ToArray();
            var considered = new HashSet<(string, string, string)>();
            float since = fightTime - HabitMemorySeconds;
            for (int i = history.Length - 1; i > 0 && history[i].time >= since; i--)
            {
                Sample next = history[i];
                if (next.range != range || !considered.Add((next.opener, next.clip, next.range)) || next.response != response)
                    continue;
                for (int j = i - 1; j >= 0 && history[j].time >= since; j--)
                {
                    Sample prior = history[j];
                    if (SameContext(prior, next))
                    {
                        if (MatchesReaction(prior, next))
                            return (next, new[] { prior.id, next.id });
                        break;
                    }
                }
            }
            return (default, Array.Empty<int>());
        }

        private Sample FindLatestInRange(string range)
        {
            Sample result = default;
            foreach (var sample in samples)
                if (sample.range == range && fightTime - sample.time <= HabitMemorySeconds)
                    result = sample;
            return result;
        }

        public void Tick(double now, int step, DuelFighter player = null, DuelFighter demon = null, bool allowDispatch = true)
        {
            if (!active || settingsError != null)
                return;
            ExpireStrategy(step);
            ActivateQueued(step, player);
            // In dual mode the other planner may already have consumed and disposed the shared warmup.
            if (warmup != null && !LlmTacticsRequest.IsSharedWarmup(warmup))
                warmup = null;
            if (warmup != null && warmup.isDone)
            {
                bool loaded = warmup.result == UnityWebRequest.Result.Success;
                LastServiceIssue = loaded ? null : "预热失败";
                Log(loaded ? "warmup_ready" : "warmup_failed", step, reason: loaded ? null : warmup.error,
                    latency: (int)((now - warmupStarted) * 1000));
                if (request == null && plan == null)
                    Status = loaded ? "Opening observation" : "Ollama warmup failed";
                LlmTacticsRequest.FinishOllamaWarmup(warmup);
                warmup = null;
            }
            if (PerMove)
            {
                if (settings.OnDevice && !settings.MoveBackend.Warming && !settings.MoveBackend.Ready)
                {
                    Status = settingsError = "On-device model unavailable";
                    StopMoves("Device model unavailable");
                    return;
                }
                ReceiveMoves(step, player, demon);
                return;
            }
            if (request != null)
            {
                if (!request.Poll(now, out string content, out string error, out int latency, out int dispatch))
                    return;
                int selectedBefore = SelectedCount;
                LastServiceIssue = error == null ? null : error == "Timeout" ? "响应超时" : "连接失败";
                if (error == null)
                    Accept(content, step, latency, dispatch, player, request.Started);
                else
                    Reject(step, error, latency, dispatch);
                bool validated = SelectedCount > selectedBefore;
                bool adopted = queuedPlan?.Id == requestId || plan?.Id == requestId;
                RecordSpectatorRequest(error ?? "completed", latency, dispatch, validated, adopted);
                if (spectatorThinking)
                {
                    lastThinkingOutcome = error == "Timeout" ? "超时 · 行为树接手" :
                        adopted ? "战术已采纳" : validated ? "战术窗口已变化" : "本次未采纳";
                }
                CloseRequest();
            }

            if (allowDispatch)
                DispatchRequest(now, step);
        }

        internal void DispatchRequest(double now, int step)
        {
            if (!CanDispatch)
                return;
            requestedWindow = sealedWindow;
            sentWindow = requestedWindow.number;
            requestQueueMs = sharedWaitingWindow == sentWindow ? Mathf.Max(0, (int)((now - sharedWaitStarted) * 1000)) : 0;
            sharedWaitingWindow = 0;
            requestId++;
            string schema = requestedWindow.focusedStyle ? PairSchema(requestedWindow.goals[0]) :
                settings.jsonMode ? BuildSchema(requestedWindow.goals) : null;
            string hint = DuelHotUpdate.Tactics.PlanningHint;
            string prompt = spectatorThinking ? ThinkingPrompt : SystemPrompt;
            if (requestedWindow.style != null) prompt += StylePrompt;
            if (requestedWindow.afterMiss != null) prompt += ReplyPrompt;
            if (requestedWindow.mirror != null)
                prompt += " Mirror the player's pace (gapMs between openers, 0 unknown) and chainLimit. Prefer observed playerStyle.";
            if (requestedWindow.personality != null)
                prompt += " Use personality to match style, pace and footwork. In adjust phase avoid the player's failed immediate returns. Choose only offered options.";
            if (requestedWindow.focusedStyle) prompt = requestedWindow.groundPair.Learned ? PairEchoPrompt : StyleChoicePrompt;
            if (!string.IsNullOrWhiteSpace(hint))
                prompt += " Preference: " + hint;
            if (spectatorThinking && !settings.UsesWebGateway)
                prompt += "\n" + ThinkingLanguage;
            string payload = requestedWindow.focusedStyle ? PairContext(requestedWindow) : CompactContext(requestedWindow);
            request = LlmTacticsRequest.Start(settings, prompt, payload,
                now, out string startError, schema, maxTokens: spectatorThinking ? 384 : 96);
            if (request == null)
            {
                if (spectatorThinking)
                    lastThinkingOutcome = "请求未启动";
                RecordSpectatorRequest(startError, 0, 0);
                LastServiceIssue = "请求失败";
                Reject(step, startError, 0, 0);
                CloseRequest();
                return;
            }

            PendingCommentaryLine = SelectCommentaryLine(requestedWindow);
            Status = "Thinking";
            var choices = new HashSet<string>();
            foreach (Offer offer in requestedWindow.goals)
                foreach (string branch in offer.branches)
                    choices.Add(offer.goal is "read_style" or ReplyGoal || BranchStyle(branch, false) >= 0 || BranchStyle(branch, true) >= 0
                        ? branch : TacticName(BranchMoves[branch]));
            Log("request", step, requestId, requestedWindow.number, offers: new List<string>(choices).ToArray(), context: payload);
        }

        private static string CompactContext(Window window)
        {
            // Keep full precision and window identifiers in the audit. Only the model projection is compact.
            var json = new StringBuilder(768).Append('{');
            json.Append("\"attackStarts\":").Append(window.attackStarts)
                .Append(",\"dodges\":").Append(window.dodges)
                .Append(",\"recoveryOpenings\":").Append(window.recoveryOpenings)
                .Append(",\"incomingWinds\":").Append(window.incomingWinds);
            Number("startMetres", window.startMetres);
            Number("endMetres", window.endMetres);
            Number("minMetres", window.minMetres);
            Number("maxMetres", window.maxMetres);
            Number("retreatSeconds", window.retreatSeconds);
            Number("peakRetreatSpeed", window.peakRetreatSpeed);
            Number("strafeSeconds", window.strafeSeconds);
            Number("stationarySeconds", window.stationarySeconds);
            // Phase and goal names come from enums and the fixed candidate table.
            json.Append(",\"playerPhase\":\"").Append(window.playerPhase)
                .Append("\",\"demonPhase\":\"").Append(window.demonPhase).Append('"');
            Number("branchRemaining", window.branchRemaining);
            Number("attackIn", window.attackIn);
            if (window.personality != null)
                json.Append(",\"personality\":").Append(JsonUtility.ToJson(window.personality));
            if (window.mirror != null)
                json.Append(",\"mirror\":{\"openers\":").Append(window.mirror.playerOpeners)
                    .Append(",\"gapMs\":").Append(window.mirror.gapMs)
                    .Append(",\"chainLimit\":").Append(window.mirror.chainLimit).Append('}');
            if (window.samples.Length > 0)
                Array("samples", window.samples);
            json.Append(",\"goals\":[");
            for (int i = 0; i < window.goals.Length; i++)
            {
                var offer = window.goals[i];
                if (i > 0)
                    json.Append(',');
                json.Append("{\"goal\":\"").Append(offer.goal).Append("\",\"branches\":[");
                for (int j = 0; j < offer.branches.Length; j++)
                {
                    if (j > 0)
                        json.Append(',');
                    json.Append('"').Append(offer.branches[j]).Append('"');
                }
                json.Append(']');
                if (offer.evidence.Length > 0)
                {
                    json.Append(",\"evidence\":[");
                    for (int j = 0; j < offer.evidence.Length; j++)
                    {
                        if (j > 0)
                            json.Append(',');
                        json.Append(offer.evidence[j]);
                    }
                    json.Append(']');
                }
                if (offer.repeatOpener)
                    json.Append(",\"repeatOpener\":true");
                json.Append('}');
            }
            json.Append(']');
            AppendAvailability(window, json);
            if (window.afterMiss != null)
                json.Append(",\"afterMiss\":").Append(JsonUtility.ToJson(window.afterMiss));
            if (window.style != null)
                json.Append(",\"playerStyle\":").Append(JsonUtility.ToJson(window.style));
            if (!string.IsNullOrEmpty(window.responsePrediction.state))
                json.Append(",\"responsePrediction\":").Append(JsonUtility.ToJson(window.responsePrediction));
            if (!string.IsNullOrEmpty(window.preferredGoal))
                json.Append(",\"preferredGoal\":\"").Append(window.preferredGoal).Append('"');
            return json.Append('}').ToString();

            void Number(string name, float value) => json.Append(",\"").Append(name).Append("\":")
                .Append(value.ToString("0.##", CultureInfo.InvariantCulture));

            void Array<T>(string name, T[] values)
            {
                json.Append(",\"").Append(name).Append("\":[");
                for (int i = 0; i < values.Length; i++)
                {
                    if (i > 0)
                        json.Append(',');
                    json.Append(JsonUtility.ToJson(values[i]));
                }
                json.Append(']');
            }
        }

        private static void AppendAvailability(Window window, StringBuilder json)
        {
            var written = new HashSet<string>();
            foreach (Offer offer in window.goals)
            {
                foreach (string branch in offer.branches)
                {
                    string state = BranchAvailability(window, branch);
                    if (state != null)
                        State(branch, state);
                }
            }
            if (written.Count > 0)
                json.Append('}');

            void State(string name, string value)
            {
                if (written.Add(name))
                    json.Append(written.Count == 1 ? ",\"availability\":{" : ",")
                        .Append('"').Append(name).Append("\":\"").Append(value).Append('"');
            }
        }

        private static int BranchPriority(Window window, string branch)
        {
            if (branch == "chase_far" && window.slideState == "needs_sprint")
                return 0;
            return BranchAvailability(window, branch) switch
            {
                "ready" => 0,
                "wait" => 2,
                "blocked" => 3,
                _ => 1
            };
        }

        private static string BranchAvailability(Window window, string branch)
        {
            string reason = branch switch
            {
                "launch_recovery" => window.launchState,
                "slide_intercept" => window.slideState,
                _ when BranchStyle(branch, true) >= 0 => window.namedAirState,
                _ => null
            };
            return reason switch
            {
                null => null,
                "ready" => "ready",
                "needs_sprint" => "sprint",
                "wait_recovery" when branch == "launch_recovery" => "opening",
                "wait_recovery" or "footwork_cooldown" or "attack_gate" or "fighter_committed" => "wait",
                _ => "blocked"
            };
        }

        private string SelectCommentaryLine(Window window)
        {
            CommentaryCue cue = window.commentaryCue;
            var lines = DuelHotUpdate.Tactics.Commentary(cue);
            int index = (int)cue;
            int line = nextCommentaryLine[index] % lines.Count;
            string text = lines[line].Trim();
            if (text == lastCommentaryLine)
            {
                line = (line + 1) % lines.Count;
                text = lines[line].Trim();
            }
            nextCommentaryLine[index] = (line + 1) % lines.Count;
            lastCommentaryLine = text;
            return cue switch
            {
                CommentaryCue.Pressure when window.attackStarts >= 2 =>
                    DuelUi.Format("ai.analysis.pressure", "起手 {0} 次，检查收招空档。", window.attackStarts),
                CommentaryCue.Retreat when window.retreatSeconds >= .25f =>
                    DuelUi.Format("ai.analysis.retreat", "后撤 {0:F1} 秒，核对追击距离。", window.retreatSeconds),
                CommentaryCue.Dodge when window.dodges > 0 =>
                    DuelUi.Format("ai.analysis.dodge", "闪避 {0} 次，核对落点。", window.dodges),
                _ => text
            };
        }

        private void Accept(string content, int step, int latency, int dispatch, DuelFighter player, double requestedAt)
        {
            Proposal proposal;
            try
            {
                proposal = requestedWindow.focusedStyle ? ReadPair(content) : JsonUtility.FromJson<Proposal>(content);
            }
            catch (ArgumentException)
            {
                Reject(step, "Malformed strategy JSON", latency, dispatch);
                return;
            }
            Offer offer = Array.Find(requestedWindow.goals, item => item.goal == proposal?.goal);
            if (offer == null || proposal.branches?.Length is not (>= 2 and <= 4))
            {
                Reject(step, "Invalid strategy", latency, dispatch);
                return;
            }
            var used = new HashSet<string>();
            var moves = new DuelTacticMove[proposal.branches.Length];
            for (int i = 0; i < proposal.branches.Length; i++)
            {
                string branch = proposal.branches[i];
                if (Array.IndexOf(offer.branches, branch) < 0 || !used.Add(branch))
                {
                    Reject(step, "Invalid strategy branch", latency, dispatch);
                    return;
                }
                moves[i] = BranchMoves[branch];
            }
            SelectedCount++;
            Log("selected", step, requestId, requestedWindow.number, goal: offer.goal, branches: proposal.branches,
                latency: latency, dispatch: dispatch, pattern: offer.pattern, evidence: offer.evidence);
            if (requestedWindow != sealedWindow || offer.goal == "read_style" && !StillValid(requestedWindow.lesson) ||
                !FreshReply(offer.goal, requestedWindow.afterMiss?.revision ?? -1) ||
                !PremiseHolds(offer.goal, offer.pattern, player, windows.Distance, windows.Threat))
            {
                Reject(step, "Strategy premise changed", latency, dispatch);
                return;
            }
            if (HasContradictingResponse(offer.pattern))
            {
                Reject(step, "Player already changed response", latency, dispatch);
                return;
            }

            var candidate = new Strategy
            {
                Id = requestId, Window = requestedWindow.number, Goal = offer.goal, Names = proposal.branches,
                Lesson = requestedWindow.lesson,
                GroundPair = requestedWindow.groundPair,
                BeatRevision = requestedWindow.style?.beatRevision ?? 0,
                AirExample = requestedWindow.style?.airExample ?? 0,
                ReplyRevision = requestedWindow.afterMiss?.revision ?? -1,
                Branches = moves, Pattern = offer.pattern, ReplayPending = offer.repeatOpener,
                Requested = requestedAt, Expires = fightTime + WindowSeconds
            };
            if (offer.goal == ReplyGoal && plan != null && plan.Goal != "read_style" &&
                plan.PauseReason == null && routePlan == null && !windows.Threat)
                EndPlan(step, "New repeated counter");
            // Preserve a reason for every accepted proposal that never became active.
            DiscardQueued(step, "Superseded by newer proposal");
            bool defer = plan != null;
            Log(defer ? "queued" : "accepted", step, candidate.Id, candidate.Window, goal: candidate.Goal, branches: candidate.Names,
                latency: latency, dispatch: dispatch, pattern: offer.pattern, evidence: offer.evidence,
                basis: offer.repeatOpener ? "repeat_opener" : offer.evidence.Length > 1 ? "matched_responses" :
                    offer.evidence.Length == 1 ? "timing_counter" : null);
#if UNITY_WEBGL && !UNITY_EDITOR
            Debug.Log($"[DuelWeb] decision plan={candidate.Id} goal={candidate.Goal} branches={string.Join(",", candidate.Names)} latencyMs={latency}");
#endif
            if (defer)
            {
                queuedPlan = candidate;
                Status = "Next strategy queued";
                return;
            }
            Activate(candidate, step);
        }

        private void DiscardQueued(int step, string reason)
        {
            if (queuedPlan == null) return;
            Log("discarded", step, queuedPlan.Id, queuedPlan.Window, reason: reason,
                goal: queuedPlan.Goal, branches: queuedPlan.Names);
            queuedPlan = null;
        }

        private bool Usable(Strategy candidate, DuelFighter player) =>
            fightTime < candidate.Expires && FreshReply(candidate.Goal, candidate.ReplyRevision) &&
            (candidate.Goal != "read_style" || StillValid(candidate.Lesson)) &&
            PremiseHolds(candidate.Goal, candidate.Pattern, player, windows.Distance, windows.Threat) &&
            !HasContradictingResponse(candidate.Pattern);

        private void ActivateQueued(int step, DuelFighter player)
        {
            if (plan != null || queuedPlan == null)
                return;
            if (!Usable(queuedPlan, player) || queuedPlan.LiveMove && !FreshMove(queuedPlan, step))
            {
                DiscardQueued(step, "Queued strategy became stale");
                return;
            }
            var candidate = queuedPlan;
            queuedPlan = null;
            Activate(candidate, step);
            Log("activated", step, candidate.Id, candidate.Window, goal: candidate.Goal, branches: candidate.Names);
        }

        private bool HasContradictingResponse(Sample pattern)
        {
            foreach (Sample sample in samples)
                if (sample.id > pattern.id && Contradicts(pattern, sample))
                    return true;
            return false;
        }

        private void Activate(Strategy candidate, int step)
        {
            AppliedCount++;
            plan = candidate;
            BeginTravel(candidate, step);
            // A forecast is attached to a particular beat. Waiting in the queue
            // must not buy three extra seconds to use it after the fact.
            if (!candidate.LiveMove && (candidate.Goal != "read_style" || candidate.Names[0] is not (GuardEcho or BeatStep)))
                plan.Expires = fightTime + WindowSeconds;
            Status = "Strategy active";
            DecisionSummary = $"Chose {candidate.Goal} for {StrategyRemaining:0.#} seconds.";
            int applied = Math.Max(0, (int)((Time.realtimeSinceStartupAsDouble - candidate.Requested) * 1000));
            Log("strategy_applied", step, candidate.Id, candidate.Window, goal: candidate.Goal,
                branches: candidate.Names, applied: applied);
            if (routePlan == null && Array.Exists(candidate.Names, IsNamedRoute))
            {
                routePlan = candidate;
                routePlan.RouteExpires = fightTime + RouteSeconds;
                Log("branch_intent_waiting", step, candidate.Id, candidate.Window, tactic: PendingRoute);
            }
            if (localInterruption != null)
                Interrupt(localInterruption, step);
        }

        private static string BuildSchema(Offer[] goals)
        {
            string goalsJson = string.Join(",", Array.ConvertAll(goals, option => Quote(option.goal)));
            var names = new SortedSet<string>();
            foreach (Offer option in goals)
                names.UnionWith(option.branches);
            string branches = string.Join(",", Array.ConvertAll(new List<string>(names).ToArray(), Quote));
            return "{\"type\":\"object\",\"properties\":{\"goal\":{\"type\":\"string\",\"enum\":[" + goalsJson +
                "]},\"branches\":{\"type\":\"array\",\"minItems\":2,\"maxItems\":4,\"items\":{\"type\":\"string\",\"enum\":[" +
                branches + "]}}},\"required\":[\"goal\",\"branches\"],\"additionalProperties\":false}";

            static string Quote(string value) => "\"" + value + "\"";
        }

        internal void ReviewStrategy(DuelFighter player, DuelFighter demon, float distance, bool threat,
            bool imminent, int step)
        {
            ExpireStrategy(step);
            ReviewRoute(player, distance, step);
            ReviewReturn(step, player, demon);
            if (demon.Phase is FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Down)
            {
                Interrupt(demon.Phase == FighterPhase.Broken ? "Posture broken" : "Hit reaction", step);
                return;
            }
            if (demon.CanAct && !imminent)
                localInterruption = null;
            if (plan == null)
                return;
            if (Travel != null || LiveBlink)
            {
                if (Mirror?.Engaged != true)
                {
                    EndPlan(step, "Player disengaged");
                    return;
                }
                if (threat)
                {
                    Interrupt("entry_reacting", step);
                    return;
                }
                if (player.IsAirborne || demon.IsAirborne || player.Phase == FighterPhase.Down)
                {
                    EndPlan(step, "entry_air");
                    return;
                }
                if (LiveBlink && !demon.CanIntercept(player))
                {
                    EndPlan(step, player.Phase == FighterPhase.Guard ? "entry_guard" :
                        !demon.CanBlinkAt(player) ? "entry_blink" : "entry_escaping");
                    return;
                }
            }
            if (plan.PauseReason != null)
            {
                if (!demon.CanAct || imminent)
                    return;
                if (!PlanContextHolds())
                {
                    EndPlan(step, "Strategy premise changed");
                    return;
                }
                Log("resumed", step, plan.Id, plan.Window, reason: plan.PauseReason, goal: plan.Goal);
                plan.PauseReason = null;
                Status = "Strategy active";
            }
            else if (!PlanContextHolds())
                EndPlan(step, "Strategy premise changed");

            bool PlanContextHolds() => plan.Goal == "read_style" ? OwnsPendingStep || OwnsReturn || StillValid(plan.Lesson) :
                plan.Goal == ReplyGoal ? FreshReply(plan.Goal, plan.ReplyRevision) &&
                    PremiseHolds(plan.Goal, plan.Pattern, player, distance, threat) :
                player.IsAirborne && demon.IsAirborne && demon.AirStyle != null &&
                Array.IndexOf(plan.Names, StyleBranchName(Array.IndexOf(demon.Loadout.Styles, demon.AirStyle), true)) >= 0 ||
                PremiseHolds(plan.Goal, plan.Pattern, player, distance, threat);
        }

        private void ReviewRoute(DuelFighter player, float distance, int step)
        {
            if (routePlan == null)
                return;
            // Route expiry is independent of the strategy timer. A route still waiting for
            // its first action must not outlive the player preference that selected it.
            if (Mirror?.Personality != null && style != null && routePlan.RouteTactic == null &&
                routePlan.Lesson.Asset != style.Candidate.Asset)
            {
                CloseRoute(step, "opener_preference_changed");
                return;
            }
            if (player.Phase == FighterPhase.Down || fightTime >= routePlan.RouteExpires)
            {
                CloseRoute(step, "intended_opener_expired");
                return;
            }
            if (routePlan.Pattern.response != null && HasContradictingResponse(routePlan.Pattern))
            {
                CloseRoute(step, "player_changed_response");
                return;
            }

            bool disengaged = distance > 3.8f && (retreatSpeed > .65f || separationSpeed > .65f) ||
                routePlan.Goal == "break_guard" && routePlan.Pattern.response == null && player.Phase != FighterPhase.Guard;
            if (!disengaged)
                routePlan.OffContextSince = -1f;
            else if (routePlan.OffContextSince < 0f)
                routePlan.OffContextSince = fightTime;
            else if (fightTime - routePlan.OffContextSince >= .35f)
                CloseRoute(step, "target_left_opener_context");
        }

        private static bool GoalInRange(string goal, float distance) => goal switch
        {
            "contain_pressure" => distance <= PressureRange,
            "flank" => distance <= FlankRange,
            "break_guard" => distance <= GuardRange,
            _ => true
        };

        private bool PremiseHolds(string goal, Sample pattern, DuelFighter player, float distance, bool threat) => goal switch
        {
            "contain_pressure" => GoalInRange(goal, distance) && (pressureStarts.Count != 0 || threat),
            ReplyGoal => player != null && !player.IsAirborne && player.Phase != FighterPhase.Down &&
                distance <= 4.2f && !IsRecheckingAt(OpponentModel.Band(distance)),
            "pursue" => !IsRecheckingAt(OpponentModel.Band(distance)) && (distance > 2.15f || !threat &&
                (fightTime - retreatAt <= 1.15f || CurrentRead(pattern, distance))),
            "flank" => GoalInRange(goal, distance) && player?.Phase != FighterPhase.Guard,
            "break_guard" => !IsRecheckingAt(OpponentModel.Band(distance)) && GoalInRange(goal, distance) &&
                (player?.Phase == FighterPhase.Guard || CurrentRead(pattern, distance)),
            "test_stillness" or "press_stillness" or "test_timing" => stationarySeconds >= DuelHotUpdate.Tactics.StationarySeconds && !threat &&
                (StandingInPlace(player) || ForcedGroundRecovery(player)),
            _ => true
        };

        private bool CurrentRead(Sample pattern, float distance) => pattern.response != null &&
            fightTime - pattern.time <= HabitMemorySeconds && pattern.range == RangeName(OpponentModel.Band(distance));

        private static bool StandingInPlace(DuelFighter player) => player != null && player.CanAct &&
            player.Phase == FighterPhase.Ready && !player.IsAirborne && !player.WantsMovement &&
            player.ActualVelocity.sqrMagnitude <= .0625f;

        private static bool ForcedGroundRecovery(DuelFighter player) => player != null && !player.IsAirborne &&
            player.Phase is FighterPhase.Stagger or FighterPhase.Broken;

        internal void Interrupt(string reason, int step)
        {
            localInterruption = reason;
            if (plan == null || plan.PauseReason == reason)
                return;
            plan.PauseReason = LastInterruption = reason;
            Travel?.Interrupt(reason);
            Status = reason;
            Log("interrupted", step, plan.Id, plan.Window, reason: reason, goal: plan.Goal);
        }

        internal void NoteLateralWait(int id, int step, LateralWait reason)
        {
            if (plan?.Id != id || (plan.WaitReasons & reason) != 0)
                return;
            plan.WaitReasons |= reason;
            Log("waiting", step, id, plan.Window, reason: reason.ToString(), goal: plan.Goal);
        }

        internal void NoteGroundContinuation(int step, int actionVersion, string clip, string tactic,
            DuelFighter.ContinuationCheck check)
        {
            if (plan == null)
                return;
            if (plan.ContinuationActionVersion != actionVersion)
            {
                plan.ContinuationActionVersion = actionVersion;
                plan.ContinuationResults = 0;
            }
            int flag = 1 << (int)check.Result;
            if ((plan.ContinuationResults & flag) != 0)
                return;
            plan.ContinuationResults |= flag;
            Log("ground_continuation", step, plan.Id, plan.Window, tactic: tactic, reason: check.Result.ToString(),
                goal: plan.Goal, basis: clip, context: JsonUtility.ToJson(check));
        }

        internal void NoteBranchExecution(int id, int step, string tactic, string kind, string reason = null)
        {
            if (kind == "branch_setup_started" && routePlan?.Id == id)
                routePlan.StartedActions.Add(tactic);
            int window = routePlan?.Id == id ? routePlan.Window : plan?.Id == id ? plan.Window : 0;
            if (routePlan?.Id == id && kind != "branch_cancelled")
                routePlan.RouteTactic = tactic;
            Log(kind, step, id, window, tactic: tactic, reason: reason);
            if (kind == "branch_started")
            {
                Commit(id, step, Time.realtimeSinceStartupAsDouble, tactic);
                if (routePlan?.Id == id)
                    routePlan = null;
            }
        }

        internal void NoteRouteWait(int step, string tactic, string reason)
        {
            if (routePlan == null || tactic == null)
                return;
            routePlan.LastRouteBlock = reason;
            if (routePlan.RouteWaits.Add((tactic, reason)))
                Log("branch_intent_blocked", step, routePlan.Id, routePlan.Window, tactic: tactic, reason: reason);
        }

        internal static bool IsTrackedAction(string tactic) =>
            tactic is "launch_recovery" or "slide_intercept" or DuelApproach.Blink or ReplyBranch or PairEcho or SequenceEcho ||
            DuelApproach.Locomotion(tactic) || BranchStyle(tactic, true) >= 0;

        internal void NoteActionCheck(int step, string tactic, string state)
        {
            var owner = BranchStyle(tactic, true) >= 0 && routePlan != null &&
                Array.IndexOf(routePlan.Names, tactic) >= 0 ? routePlan : plan;
            if (owner == null || owner.StartedActions.Contains(tactic))
                return;
            owner.LastActionCheck[tactic] = state;
            if (owner.ActionChecks.Add((tactic, state)))
                Log("action_window", step, owner.Id, owner.Window, tactic: tactic, reason: state, goal: owner.Goal);
        }

        internal void CancelRouteSetup(int id, int step, string reason)
        {
            if (id != 0 && routePlan?.Id == id)
                CloseRoute(step, reason);
        }

        private void CloseRoute(int step, string reason)
        {
            if (routePlan == null)
                return;
            string block = routePlan.LastRouteBlock;
            Log("branch_intent_closed", step, routePlan.Id, routePlan.Window, tactic: PendingRoute,
                reason: block == null ? reason : reason + "/" + block);
            foreach (string tactic in routePlan.Names)
                if (BranchStyle(tactic, true) >= 0)
                    LogUnstartedAction(routePlan, tactic, step, reason);
            routePlan = null;
        }

        public void Commit(int id, int step, double now, string tactic)
        {
            if (id == 0 || plan?.Id != id)
                return;
            if (tactic == "repeat_setup")
                plan.ReplayPending = false;
            if ((plan.LiveMove || IsTrackedAction(tactic)) && !plan.StartedActions.Add(tactic) && Travel != null)
                return;
            if (tactic == DuelApproach.Draw && moveReport != null)
            {
                // One visible feint spends this opportunity. The ongoing
                // shield alone cannot earn a second copy of the same read.
                spacing.drewAgainst = moveReport.History.LastAttackStep;
                spacing.requested = spacing.drewAgainst;
            }
            DecisionSummary = $"Executed {tactic} under {plan.Goal}.";
            Log("used", step, id, plan.Window, tactic: tactic, goal: plan.Goal,
                latency: (int)((now - plan.Requested) * 1000), pattern: plan.Pattern);
            if (plan.BeforeCover != null)
            {
                RestoreAfterDefense(step, now, tactic);
                return;
            }
            if (tactic == RecoveryBranch && OwnsReturn)
            {
                var row = ReturnChoice;
                row.baitCounterAt = step;
                row.baitCounterVersion = row.baitWatchVersion;
                Log("style_return", step, id, plan.Window, tactic: tactic, goal: plan.Goal,
                    evidence: new[] { row.usedAt, row.baitWatchStep, row.baitWatchVersion });
                EndPlan(step, "Counter committed");
            }
            else if (tactic == ReplyBranch) EndPlan(step, "Counter committed");
            else if (tactic == DuelApproach.Blink && plan.LiveMove) EndPlan(step, "entry_takeoff");
        }

        private void ExpireStrategy(int step)
        {
            if (plan != null && StrategyRemaining <= 0f)
                EndPlan(step, "Strategy window ended");
        }

        private void EndPlan(int step, string reason)
        {
            if (plan == null)
                return;
            EndTravel(step, reason);
            DropCoveredAnswer(step, "cover_not_started");
            if (ReturnChoice is { usedAt: > 0, baitCounterAt: 0 } row)
                row.baitCounterReason = reason;
            foreach (string tactic in plan.Names)
                if (tactic is "launch_recovery" or "slide_intercept" or ReplyBranch or PairEcho or SequenceEcho ||
                    plan.LiveMove && (tactic is "bait_step" or DuelApproach.Blink || DuelApproach.Locomotion(tactic)))
                    LogUnstartedAction(plan, tactic, step, reason);
            Log("ended", step, plan.Id, plan.Window, reason: reason, goal: plan.Goal, pattern: plan.Pattern);
            if (reason is "Strategy premise changed" or "Player changed response")
                LastInterruption = reason;
            plan = null;
            Status = reason;
        }

        private void LogUnstartedAction(Strategy owner, string tactic, int step, string endReason)
        {
            if (owner.StartedActions.Contains(tactic))
                return;
            owner.LastActionCheck.TryGetValue(tactic, out string state);
            Log("action_not_started", step, owner.Id, owner.Window, tactic: tactic, goal: owner.Goal,
                reason: endReason, basis: state ?? "not_evaluated");
        }

        private void Reject(int step, string reason, int latency, int dispatch)
        {
            Status = reason;
            DecisionSummary = "Waiting for the next observation window.";
            Log("rejected", step, requestId, requestedWindow?.number ?? 0, reason: reason, latency: latency, dispatch: dispatch);
        }

        private void RecordSpectatorRequest(string result, int latency, int dispatch, bool validated = false, bool adopted = false)
        {
            if (spectatorRequests == null)
                return;
            spectatorRequests.Add(new SpectatorRequestTiming
            {
                id = requestId, window = requestedWindow.number, sentAt = request?.Started ?? Time.realtimeSinceStartupAsDouble,
                latencyMs = latency, dispatchMs = dispatch, serverMs = request?.ServerMs ?? -1,
                modelLoadMs = request?.ModelLoadMs ?? -1, timeoutPhase = request?.TimeoutPhase, result = result,
                queueMs = requestQueueMs, firstThinkingMs = request?.FirstThinkingMs ?? -1,
                tacticValidated = validated, tacticAdopted = adopted, thinking = request?.ThinkingText
            });
        }

        private void CloseRequest()
        {
            if (request?.ThinkingText is { } trace)
                lastThinkingText = trace;
            request?.Dispose();
            request = null;
            requestedWindow = null;
            PendingCommentaryLine = null;
        }

        private void StartWarmup(int step)
        {
            if (settingsError != null)
                return;
            if (PerMove)
            {
                if (settings.MoveBackend.Prepare(settings)) return;
                if (settings.OnDevice)
                {
                    Status = settingsError = "On-device model unavailable";
                    return;
                }
            }
            warmup = LlmTacticsRequest.StartOllamaWarmup(settings);
            if (warmup == null)
                return;
            warmupStarted = Time.realtimeSinceStartupAsDouble;
            Status = "Warming up Ollama";
            Log("warmup_started", step);
        }

        private void Log(string kind, int step, int id = 0, int window = 0,
            string tactic = null, string reason = null, string goal = null, int latency = 0, int dispatch = 0,
            string[] branches = null, string[] offers = null, Sample pattern = default, string before = null, int[] evidence = null,
            string basis = null, int applied = -1, string context = null)
        {
            AuditRevision++;
            if (audit.Count == AuditLimit)
            {
                audit.Dequeue();
                DroppedEvents++;
            }
            bool response = kind is "accepted" or "rejected" or "queued";
            moveReport?.Update(id, step, kind, reason, tactic, basis);
            var live = response ? measuring?.answer : null;
            audit.Enqueue(new LlmTacticsEvent
            {
                requestId = id, step = step, kind = kind, tactic = tactic, reason = reason, goal = goal, window = window,
                branches = branches, offers = offers, range = pattern.range, opener = pattern.opener, clip = pattern.clip,
                before = before, after = pattern.response, evidence = evidence, basis = basis, latencyMs = latency, dispatchMs = dispatch,
                timeSeconds = Time.realtimeSinceStartupAsDouble, observedSeconds = fightTime, remainingSeconds = StrategyRemaining,
                stationarySeconds = stationarySeconds,
                distanceMetres = windows.Distance, separationSpeed = separationSpeed, retreatSpeed = retreatSpeed,
                transport = measuring != null ? measuring.answer?.backend ??
                    (settings?.MoveBackend?.Name ?? "ollama") : request?.Transport,
                timeoutPhase = response ? request?.TimeoutPhase : null,
                serverMs = response ? live?.serverMs ?? request?.ServerMs ?? -1 : -1,
                modelLoadMs = response ? live?.loadMs ?? request?.ModelLoadMs ?? -1 : -1,
                inferenceMs = response ? live?.generateMs ?? request?.InferenceMs ?? -1 : -1,
                serverCreatedMs = response ? request?.ServerCreatedMs ?? -1 : -1,
                headersMs = response ? request?.HeadersMs ?? -1 : -1,
                firstByteMs = response ? request?.FirstByteMs ?? -1 : -1,
                bodyMs = response ? request?.BodyMs ?? -1 : -1,
                polledMs = response ? measuring?.polledMs ?? request?.PollMs ?? -1 : -1,
                decodedMs = response ? request?.DecodedMs ?? -1 : -1,
                appliedMs = applied,
                contextJson = kind == "request" ? JsonUtility.ToJson(requestedWindow) : context,
                modelContext = kind == "request" ? context : null,
                launchState = kind == "request" ? requestedWindow.launchState : windows.LaunchState,
                namedAirState = kind == "request" ? requestedWindow.namedAirState : windows.NamedAirState,
                slideState = kind == "request" ? requestedWindow.slideState : windows.SlideState,
                attackIn = AuditWindow(windows.AttackIn), evadeIn = AuditWindow(windows.DodgeIn),
                hitIn = windows.Threat ? AuditWindow(windows.HitIn) : -1f, sideStepIn = AuditWindow(windows.SideStepIn),
                circleIn = AuditWindow(windows.CircleIn), pressureStarts = pressureStarts.Count,
                requestBytes = kind == "request" ? measuring?.Ticket.Bytes ?? request.RequestBytes : 0,
                sampleCount = kind == "request" && !requestedWindow.focusedStyle ? requestedWindow.samples.Length : 0,
                citedSamples = evidence?.Length ?? 0, promptTokens = response ? live?.inputTokens ?? request?.PromptTokens ?? 0 : 0,
                completionTokens = response ? live?.outputTokens ?? request?.CompletionTokens ?? 0 : 0
            });
        }

        private static float AuditWindow(float seconds) => float.IsInfinity(seconds) ? -1f : Mathf.Max(0f, seconds);

        private static bool SameContext(Sample first, Sample second) =>
            first.opener == second.opener && first.clip == second.clip && first.range == second.range;

        private static bool MatchesReaction(Sample first, Sample second) => first.response != null &&
            first.response == second.response && (second.response != "Wait" || first.result == "Hit" && second.result == "Hit");

        private static bool Contradicts(Sample pattern, Sample sample) =>
            pattern.response != null && SameContext(pattern, sample) && pattern.response != sample.response;

        internal static string TacticName(DuelTacticMove move) => move switch
        {
            DuelTacticMove.FastStrike => "quick_probe", DuelTacticMove.DelayedStrike => "delay_probe",
            DuelTacticMove.Thrust => "thrust_probe", DuelTacticMove.GroundChain => "ground_chain",
            DuelTacticMove.AirChain => "air_chain", DuelTacticMove.Guard => "guard",
            DuelTacticMove.FightAvoid => "fight_avoid", DuelTacticMove.Avoid => "avoid", DuelTacticMove.Dodge => "dodge",
            DuelTacticMove.Slide => "slide", DuelTacticMove.Chase => "chase", DuelTacticMove.Circle => "circle",
            DuelTacticMove.BlinkStrike => "blink_strike",
            DuelTacticMove.Retreat => "retreat",
            _ => null
        };

        private static string RangeName(DuelDistance range) => range switch
        {
            DuelDistance.Near => "near", DuelDistance.Mid => "mid", _ => "far"
        };
    }
}
