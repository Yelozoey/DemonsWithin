using System;
using UnityEngine;

namespace DemonsWithin
{
    internal enum DuelSlideSource : byte { None, Approach, Retreat, Plan, Other, Habit, Imitation }
    internal enum DuelSlideRule { Original, Pursuit, Once, Habit }

    internal enum DuelTacticMove
    {
        None, FastStrike, DelayedStrike, Thrust, GroundChain, AirChain,
        Guard, FightAvoid, Avoid, Dodge, Slide, Chase, Circle, BlinkStrike, Retreat
    }

    internal struct DuelTacticalWindows
    {
        public float Distance, AttackIn, DodgeIn, HitIn;
        public float SideStepIn, CircleIn, GroundChainReach;
        public string GroundBranch, AirBranch;
        public string LaunchState, NamedAirState, SlideState;
        public float BranchRemaining;
        public bool Threat, Pursuit, Slide, Defend, LongDodge, Launch, LaunchNow, Blink;
        public DuelApproaches Approaches;
    }

    [Flags]
    internal enum LateralWait
    {
        None = 0, Committed = 1, Threat = 2, Spacing = 4, Cooldown = 8
    }

    internal readonly struct OpponentIntent
    {
        public readonly DuelTacticMove Move;
        public readonly Vector2 Movement;
        public readonly DuelAction Action;
        public readonly DuelGait Gait;
        public readonly int StyleIndex;
        public readonly int PlanId;
        public readonly string PlanTactic;
        public readonly bool ReplaysStyle;
        public readonly DuelActionAsset BranchTarget;
        public readonly string BranchReason;
        public readonly float BranchDistance, BranchWindow;
        public readonly int ExampleStep;

        public OpponentIntent(DuelTacticMove move, Vector2 movement = default, DuelAction action = DuelAction.None,
            DuelGait gait = DuelGait.Walk, int styleIndex = -1, int planId = 0, string planTactic = null,
            bool replaysStyle = false, DuelActionAsset branchTarget = null, string branchReason = null,
            float branchDistance = 0f, float branchWindow = 0f, int exampleStep = 0)
        {
            Move = move;
            Movement = movement;
            Action = action;
            Gait = gait;
            StyleIndex = styleIndex;
            PlanId = planId;
            PlanTactic = planTactic;
            ReplaysStyle = replaysStyle;
            BranchTarget = branchTarget;
            BranchReason = branchReason;
            BranchDistance = branchDistance;
            BranchWindow = branchWindow;
            ExampleStep = exampleStep;
        }

        public bool Guard => Move == DuelTacticMove.Guard;
        public bool LongDodge => Move == DuelTacticMove.Dodge;
        public bool UsesStyle => Move is DuelTacticMove.GroundChain or DuelTacticMove.AirChain;
        public bool IsAttack => Action is DuelAction.Quick or DuelAction.Delayed or DuelAction.Thrust or
            DuelAction.AirOpener or DuelAction.BlinkStrike;

        public OpponentIntent WithPlan(int id, string tactic) =>
            new(Move, Movement, Action, Gait, StyleIndex, id, tactic, ReplaysStyle,
                BranchTarget, BranchReason, BranchDistance, BranchWindow, ExampleStep);

        public OpponentIntent WithStick(DuelStick stick) =>
            new(Move, stick.Axis, Action, stick.Gait, StyleIndex, PlanId, PlanTactic, ReplaysStyle,
                BranchTarget, BranchReason, BranchDistance, BranchWindow, ExampleStep);
    }

    public sealed partial class DuelOpponent : MonoBehaviour
    {
        internal const float TacticalSlideMin = 2.8f;
        private const float BlinkTell = .20f;
        internal const float TacticalSlideMax = 5.25f;
        [SerializeField] private DuelFighter fighter;
        [SerializeField, Min(0)] private float pauseBetweenMoves = 0.48f;
        [SerializeField] private bool adaptToPlayer = true;
        [SerializeField] private DuelBehaviorTree behaviorTree;

        private static readonly DuelTacticMove[] Probes =
            { DuelTacticMove.DelayedStrike, DuelTacticMove.FastStrike, DuelTacticMove.Thrust };

        private static readonly DuelTacticMove[] Pressure =
            { DuelTacticMove.GroundChain, DuelTacticMove.AirChain, DuelTacticMove.FastStrike, DuelTacticMove.GroundChain };

        private static readonly System.Collections.Generic.List<DuelBehaviorNode> FallbackNodes =
            DuelBehaviorNode.CreateDefaultOrder();

        private DuelNodeState[] trace = Array.Empty<DuelNodeState>();
        private int attackCount, nextGroundStyle, nextAirStyle, lastReactedVersion = -1, evasions, reads;
        // A receipt for the *chosen intent*. Read only by post-decision diagnostics.
        internal string DefenseSource { get; private set; }
        internal int DefenseEvidence { get; private set; }
        internal int DefenseConfirmed { get; private set; }
        private OpponentIntent FromCue(OpponentIntent intent, string source, int evidence, int confirmed = 0)
        {
            if (intent.Guard || intent.Action == DuelAction.Dodge)
            {
                DefenseSource = source;
                DefenseEvidence = evidence;
                DefenseConfirmed = confirmed;
            }
            return intent;
        }
        private float wait, footworkCooldown, launchGrace, retreatPressure;
        internal int StepCooldownMs => Mathf.Max(0, Mathf.RoundToInt(footworkCooldown * 1000f));
        private bool llmMode;
        private OpponentChoice pendingChoice;
        internal readonly DuelMissReplies MissReplies = new();
        internal readonly DuelPerception Perception = new();
        private readonly DuelMirror mirror = new();
        private float guardRelease, plannedOrbit;
        private int orbitPlan;
        private string orbitTactic;
        private Vector2 orbitDirection;
        internal DuelMirror Mirror =>
#if UNITY_EDITOR
            LegacyInitiative ? null :
#endif
            adaptToPlayer && !spectating ? mirror : null;
        internal DuelReplyLog ReplyLog;
        private int rushVersion = -1, rushFollowVersion = -1, rushStep, lastMirrorLaunch;

        private void ResetReplies()
        {
            ResetPairs();
            ResetSequence();
            pressure.Clear();
            stopped = default;
            answerRetreat = default;
            Perception.Reset();
            MissReplies.Clear();
            mirror.Reset();
            Thumb.Reset();
            guardRelease = plannedOrbit = 0f;
            orbitPlan = 0;
            orbitTactic = null;
            ReplyLog?.Observe(0, MissReplies);
            rushVersion = rushFollowVersion = -1;
            lastMirrorLaunch = -1;
        }

        internal void ObserveMissReply(DuelFighter player, int step, float delta, StrikeResult strike)
        {
            if (!adaptToPlayer || spectating) return;
            if (strike == StrikeResult.Parried &&
                (fighter.ActionVersion == rushVersion || fighter.ActionVersion == rushFollowVersion))
            {
                MissReplies.Countered();
                return;
            }
            MissReplies.Tick(step, player.ActionVersion, player.Move?.Attack == true,
                strike == StrikeResult.Hit || player.IsPostureBroken || player.Phase == FighterPhase.Stagger, delta);
            if (strike != StrikeResult.Miss || !player.CanAct || player.IsAirborne || fighter.IsAirborne ||
                fighter.ComboLength > 1 || fighter.Move?.Space != ActionSpace.Ground ||
                fighter.Move.StrikeCount != 1 ||
                (player.transform.position - fighter.transform.position).sqrMagnitude > 4.2f * 4.2f) return;
            MissReplies.Begin(step, player.ActionVersion, fighter.ActionVersion == rushVersion);
        }
        private DuelSparringStyle sparringStyle;
        private bool spectating;

        public OpponentModel Model { get; } = new();
        public LlmTacticsPlanner Tactics { get; } = new();
        public OpponentChoice LastChoice { get; private set; }
        internal DuelTacticMove LiveMove { get; private set; }
        internal bool ModelBaitMoving { get; private set; }
        private Vector3 baitAway, baitStart;
        internal DuelSlideSource SlideSource { get; private set; }
        internal DuelSlideRule SlideRule;
        internal readonly DuelImitation Imitation = new();
        internal bool ImitationEnabled = true;
        internal bool Imitating => ImitationEnabled && adaptToPlayer && !spectating;
        internal bool CopyOpeners = true;
        internal int ContinuationExample { get; private set; }
        internal bool ClosingForStyle { get; private set; }
        private float closeTime;
        private DuelImitation.Lesson pendingLesson;
        internal DuelImitation.Lesson LastLesson { get; private set; }
        internal int SlideExample { get; private set; }
        private int pendingSlide, pendingSlideStep;
        private int lastSlideCount = -1;
        private DuelSlideSource approachReason;
        internal DuelBehaviorExecution CurrentBehavior { get; private set; }
        private int behaviorVersion, chainPlanId;
        private OpponentIntent pendingBranch;
        private OpponentIntent armedRoute;
        public bool IsAdaptive => adaptToPlayer;
        public bool IsLlmMode => llmMode;
        public string ModeName => llmMode ? "LLM" : adaptToPlayer ? "Adaptive" : "Fixed";
        public DuelBehaviorTree BehaviorTree => behaviorTree;
        public float CooldownRemaining => wait;
        public int ActiveNode { get; private set; } = -1;
        internal bool TraceEnabled;
        internal DuelRecording.Decision Decision;
        internal struct TreeView
        {
            public int Step;
            public float Distance, Wait;
            public bool Ready, Threat, CanReact, InRange, Started, Consumed;
            public DuelTacticMove Candidate, Intent;
            public string GuardAdjustment;
        }

        internal TreeView LiveTree;
        internal System.Collections.Generic.IReadOnlyList<DuelBehaviorNode> TreeNodes =>
            behaviorTree != null ? behaviorTree.Nodes : FallbackNodes;

        private void Awake()
        {
            if (behaviorTree == null)
                behaviorTree = Resources.Load<DuelBehaviorTree>("DemonBehaviorTree");
        }

        public void ToggleAdaptation()
        {
            ResetReplies();
            llmMode = false;
            adaptToPlayer = !adaptToPlayer;
            Tactics.SetActive(false, 0);
        }

        public void CycleMode(int step)
        {
            ResetReplies();
            if (llmMode)
                llmMode = false;
            else if (adaptToPlayer)
                adaptToPlayer = false;
            else
            {
                EnableLlmMode(step);
                return;
            }
            Tactics.SetActive(llmMode, step);
        }

        internal void EnableLlmMode(int step)
        {
            llmMode = adaptToPlayer = true;
            Tactics.SetActive(true, step);
        }

        internal void ConfigureSpectator(DuelFighter controlled, DuelBehaviorTree tree, bool model, DuelSparringStyle style)
        {
            fighter = controlled;
            behaviorTree = tree;
            sparringStyle = style;
            spectating = true;
            llmMode = adaptToPlayer = model;
            Tactics.SetActive(model, 0);
        }

        public DuelNodeState StateAt(int index) =>
            index >= 0 && index < trace.Length ? trace[index] : DuelNodeState.Skipped;

        public void ResetOpponent()
        {
            ResetInitiative();
            ResetReplies();
            LiveTree = default;
            Imitation.Reset();
            closeTime = 0;
            ContinuationExample = 0;
            ClosingForStyle = false;
            LastLesson = pendingLesson = default;
            SlideExample = pendingSlide = pendingSlideStep = 0;
            Decision = null;
            attackCount = nextGroundStyle = nextAirStyle = evasions = reads = 0;
            lastReactedVersion = -1;
            footworkCooldown = launchGrace = retreatPressure = 0f;
            wait = StrikeCooldown();
            LastChoice = pendingChoice = default;
            LiveMove = DuelTacticMove.None;
            ModelBaitMoving = false;
            SlideSource = DuelSlideSource.None;
            lastSlideCount = -1;
            CurrentBehavior = default;
            pendingBranch = default;
            armedRoute = default;
            behaviorVersion = -1;
            chainPlanId = 0;
            ActiveNode = -1;
            Array.Clear(trace, 0, trace.Length);
            Model.Reset();
        }

#if UNITY_EDITOR
        internal DuelTacticMove? ExperimentMove;
        internal OpponentIntent? ExperimentIntent;
        internal bool LegacyGroundRotation;
        internal bool LegacyInitiative;
        internal bool LegacyPersonality;
        internal int ChainTrial = -1;
        internal bool PursuitOnly, DisableRush, WideRush, PriorRush;
        internal System.Action<string> ReplyTrace;
        internal void PrepareGroundTrial()
        {
            wait = 0f;
            attackCount = 1;
            nextGroundStyle = 0;
            var source = OpponentTactic.LlmPlan;
            var intent = Attack(DuelTacticMove.GroundChain, 1f);
            DuelExperiment.Check(SelectGroundRole(null, intent, 1f, ref source).StyleIndex == intent.StyleIndex,
                "Overrode plan");
            source = OpponentTactic.Imitation;
            DuelExperiment.Check(SelectGroundRole(null, intent, 1f, ref source).StyleIndex == intent.StyleIndex,
                "Overrode imitation");
        }
        internal void UseBaitFixture()
        {
            llmMode = adaptToPlayer = ImitationEnabled = true;
            Tactics.SetBaitFixture(Imitation);
        }
        internal Func<int, DuelActionAsset, DuelActionAsset, DuelActionAsset, DuelTacticMove?> ExperimentChoice;
#endif
        internal OpponentIntent Decide(DuelFighter player, float delta, int step)
        {
            DefenseSource = null;
            DefenseEvidence = DefenseConfirmed = 0;
            Perception.Tick(player, fighter, step, delta, adaptToPlayer);
            Mirror?.Cadence.BeginStep(step, delta);
            guardRelease = Mathf.Max(0f, guardRelease - delta);
            plannedOrbit = Mathf.Max(0f, plannedOrbit - delta);
            var intent = ChooseIntent(player, delta, step);
            if (!fighter.CanAct || fighter.IsAirborne || player.Phase == FighterPhase.Down ||
                intent.Action != DuelAction.None || Perception.Thrust)
            {
                guardRelease = 0;
                return Steer(intent, player, delta);
            }
            if (intent.Guard)
            {
                if (fighter.Phase != FighterPhase.Guard) guardRelease = .36f;
                // A tiny alternating sidestep would replace Guard with locomotion on every contact.
                intent = new OpponentIntent(DuelTacticMove.Guard, planId: intent.PlanId, planTactic: intent.PlanTactic);
            }
            else if (guardRelease > 0 && fighter.Phase == FighterPhase.Guard && intent.PlanId == 0)
                intent = new OpponentIntent(DuelTacticMove.Guard);
            return Steer(intent, player, delta);
        }

        private OpponentIntent ChooseIntent(DuelFighter player, float delta, int step)
        {
            bool learn = Mirror != null && Imitating;
#if UNITY_EDITOR
            learn &= !LegacyPersonality;
#endif
            mirror.Personality = learn ? mirror.Personality ?? new DuelPersonality() : null;
            Imitation.TrackSwitches = learn;
            Tactics.BindStyle(Imitating ? Imitation : null);
            ClosingForStyle = false;
            pendingChoice = default;
            pendingLesson = default;
            pairCandidate = default;
            var nodes = behaviorTree != null ? behaviorTree.Nodes : FallbackNodes;
            if (trace.Length != nodes.Count)
                trace = new DuelNodeState[nodes.Count];
            else
                Array.Clear(trace, 0, trace.Length);
            ActiveNode = -1;

            Vector3 separation = Vector3.ProjectOnPlane(player.transform.position - fighter.transform.position, Vector3.up);
            float distance = separation.magnitude;
            bool backingAway = !player.IsAirborne && Vector3.Dot(player.ActualVelocity, separation.normalized) >= 1.1f;
            retreatPressure = Mathf.Clamp(retreatPressure + delta * (backingAway ? 1f : -1.6f), 0f, .6f);
            bool ready = fighter.CanAct && player.Phase != FighterPhase.Down;
            if (ready && !fighter.IsAirborne)
                wait = Mathf.Max(0f, wait - delta);
            footworkCooldown = Mathf.Max(0f, footworkCooldown - delta);

            DuelDistance band = OpponentModel.Band(distance);
            bool threat = Perception.Incoming(player, distance, out float untilHit);
            LiveTree = new TreeView { Step = step, Distance = distance, Wait = wait, Threat = threat, Ready = ready };
            if (TraceEnabled)
            {
                var retreatSample = Model.RetreatAt(band);
                var earlySample = Model.EarlyParryAt(band);
                Decision = new DuelRecording.Decision
                {
                    step = step, mode = ModeName, distance = distance, ready = ready, threat = threat,
                    cueStep = Perception.Start, readDelay = Perception.Latency, seenFor = Perception.Age,
                    recognized = Perception.Recognized, similarStarts = Perception.Repeats,
                    poseAge = Perception.Timing.Age, poseSamples = Perception.Timing.Samples,
                    estimatedRecovery = Perception.Timing.Estimate(player.Phase,player.ActionVersion),
                    wait = wait, footwork = footworkCooldown, pressure = retreatPressure,
                    hitIn = float.IsFinite(untilHit) ? untilHit : -1f, eligible = Model.EligibleCount,
                    retreatP = retreatSample.Probability, retreatN = retreatSample.Evidence,
                    parryP = earlySample.Probability, parryN = earlySample.Evidence,
                    player = new DuelRecording.Body(player), demon = new DuelRecording.Body(fighter)
                };
            }
#if UNITY_EDITOR
            if (ExperimentIntent.HasValue) return ExperimentIntent.Value;
            if (ExperimentMove is DuelTacticMove forced)
                return ForMove(forced, player, distance, threat, untilHit);
#endif
            bool imminent = threat && untilHit <= .15f;
            bool canReact = (fighter.CanAct || fighter.Move?.CanCancelRecovery(fighter.ActionFrame) == true) &&
                Mirror?.Cadence.Recovering != true;
            LiveTree.CanReact = canReact;
            if (TraceEnabled)
                Decision.canReact = canReact;
            if (fighter.Phase is FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Down or FighterPhase.Dodge ||
                armedRoute.Move == DuelTacticMove.AirChain && !fighter.IsAirborne &&
                fighter.Move?.Space != ActionSpace.GroundLaunch ||
                armedRoute.Move == DuelTacticMove.GroundChain && fighter.ActiveAttackStyle == null)
                CloseArmedRoute(step, "chain_interrupted_or_ended");
            if (llmMode)
            {
                Tactics.ReviewStrategy(player, fighter, distance, threat, imminent, step);
                foreach (string selectedTactic in Tactics.StrategyBranches ?? Array.Empty<string>())
                {
                    if (selectedTactic == "bait_step" && Tactics.PerMove)
                        Tactics.NoteActionCheck(step, selectedTactic,
                            !ready || fighter.IsAirborne ? "fighter_committed" :
                            Tactics.BaitWindow(player, distance, untilHit));
                    else if (selectedTactic == "slide_intercept")
                        Tactics.NoteActionCheck(step, selectedTactic, SlideState(player, distance, threat, canReact));
                    else if (selectedTactic == "launch_recovery")
                        Tactics.NoteActionCheck(step, selectedTactic, LaunchState(player, distance, threat, ready));
                }
                if (armedRoute.PlanId != 0 && armedRoute.PlanId != Tactics.RoutePlanId)
                    armedRoute = default;
            }
            bool holding = false;
            OpponentIntent echo = default;
            if (Mirror != null)
            {
                bool retry = ReconsiderStopped(player, step, delta, distance, ready, threat, backingAway);
                holding = mirror.Hold(fighter, distance, rushVersion == fighter.ActionVersion, out echo, retry,
                    steering.MinSideStep);
                if (answerRetreat.Checking == step && echo.Move == DuelTacticMove.Retreat)
                    echo = default; // Let the other fighter's outward step set the distance.
                if (Pressing) holding = false;
                CheckPairOpportunity(step, player, distance, threat, holding);
                if (Imitating && mirror.Air.Choose(fighter, player.IsAirborne, distance, step, out var airEcho))
                {
                    if (TraceEnabled) Decision.tactic = "mirror_air_line";
                    return airEcho;
                }
                var rhythm = mirror.Cadence;
                rhythm.Returns.Pose(step, delta, player.Phase, !player.IsAirborne, distance);
                bool groundedReady = ready && !fighter.IsAirborne;
                // The motor already permits a dodge during marked recovery frames.
                // Only a precommitted step may use them, never a new guard.
                bool canBreakAway = TakesInitiative && canReact && !fighter.IsAirborne &&
                    fighter.Phase == FighterPhase.Recovery && fighter.QueuedCombo == null &&
                    armedRoute.PlanId == 0 && pendingBranch.BranchTarget == null;
                if ((groundedReady || canBreakAway) && rhythm.WaitingForStep &&
                    rhythm.ReleaseStep(llmMode && Imitating ? Tactics.PendingStepOwner : 0, out var dueStep))
                {
                    if (TraceEnabled) Decision.tactic = "predict_return";
                    return FromCue(dueStep, "forecast", rhythm.Recent.committed);
                }
                if (groundedReady && rhythm.KeepGuard)
                    return FromCue(new OpponentIntent(DuelTacticMove.Guard), "forecast", rhythm.Recent.committed);
                if (ready && !fighter.IsAirborne && Imitating && CopyOpeners && !threat &&
                    (rhythm.Preparing || rhythm.AnswerReady) && mirror.Engaged &&
                    Imitation.Candidate is { Matches: >= 2, FromRound: 0 } learnedMove &&
                    learnedMove.Asset != null && learnedMove.Asset == rhythm.Recent.anticipated &&
                    learnedMove.Asset.Action != DuelAction.BlinkStrike && distance <= 1.76f)
                {
                    if (rhythm.Preparing)
                        return FromCue(new OpponentIntent(DuelTacticMove.Guard), "hold_block", rhythm.Recent.contact);
                    var answer = MatchingProbe(learnedMove.Asset);
                    if (answer.IsAttack && CanStrike(answer, distance) && !player.IsAirborne)
                    {
                        for (int index = 0; index < nodes.Count; index++)
                        {
                            var node = nodes[index];
                            if (!node.Enabled || node.Type != DuelBehavior.Strike) continue;
                            pendingLesson = learnedMove;
                            var sourceOfAnswer = OpponentTactic.Imitation;
                            if (llmMode && Tactics.TryAnswer(rhythm.Recent,step,out var reservedLesson))
                            {
                                pendingLesson = reservedLesson;
                                answer = answer.WithPlan(rhythm.Recent.reserved,LlmTacticsPlanner.GuardEcho);
                                sourceOfAnswer = OpponentTactic.LlmPlan;
                            }
                            RegisterAttack(answer, Baseline(distance, player), sourceOfAnswer, band, false, node);
                            ActiveNode = index;
                            trace[index] = DuelNodeState.Success;
                            if (TraceEnabled) Decision.tactic = "echo_after_guard";
                            return answer;
                        }
                    }
                }
                bool landing = fighter.Phase == FighterPhase.Landing;
                bool canStep = footworkCooldown <= 0f && HasSideStep();
                bool weighing = llmMode && Imitating && rhythm.Forecast && (groundedReady || landing);
                if (weighing && !threat && armedRoute.PlanId == 0 && !holding)
                    Tactics.PrepareForecast(step, player, distance, landing, canStep);
                int reservation = weighing ? Tactics.EchoReservation(step, landing) : 0;
                bool timedRecovery = canBreakAway && canStep && rhythm.TimedOpening && reservation == 0;
                if (Imitating && rhythm.TryCommit(distance, groundedReady || timedRecovery, canStep, Side,
                        weighing ? Tactics.StepReservation(landing) : 0, out var wager, landing, TakesInitiative && reservation == 0))
                {
                    if (rhythm.Recent.choice == "guard") rhythm.Recent.reserved = reservation;
                    if (TraceEnabled) Decision.tactic = rhythm.Recent.pose > 0 ? "predict_return" : "predict_beat";
                    return ready ? FromCue(wager, "forecast", rhythm.Recent.committed) : default;
                }
            }
            if (TakesInitiative && ready && !threat && !fighter.IsAirborne && !player.IsAirborne &&
                mirror.Cadence.ReserveBeat(distance))
            {
                // Don't start a long windup when the next learned beat would
                // arrive before we can move again. Stay free to act or be baited.
                if (TraceEnabled) Decision.tactic = "reserve_beat";
                return echo.Guard ? default : echo;
            }
            if (threat || !ready || fighter.IsAirborne || !llmMode ||
                orbitPlan != Tactics.ActivePlanId || distance is < 1.15f or > 3.1f)
                plannedOrbit = 0f;
            // A demonstrated second impact can justify keeping a block.
            // It never initiates a guard, dodge or cancel by itself.
            if (llmMode && Imitating && ready && fighter.Phase == FighterPhase.Guard &&
                !player.IsAirborne && !fighter.IsAirborne && Perception.Recognized && !Perception.Thrust &&
                player.Move?.Space == ActionSpace.Ground && distance <= 2.18f &&
                Tactics.KeepLearnedGuard(player.ActionVersion, step, delta, out int lastImpact))
            {
                if (TraceEnabled) Decision.tactic = "guard_second_impact";
                return FromCue(new OpponentIntent(DuelTacticMove.Guard), "guard_second_impact", lastImpact, step);
            }
            if (TryLiftAfterReply(player, distance, threat, out var lift)) return lift;
            if (TryInitiative(player, distance, threat, delta, out var initiative))
                return initiative;
            if (RespondToString(step, delta, distance, ready && !player.IsAirborne, out var response))
                return response;
            if (mirror.Personality != null && mirror.Personality.Recover(ready && !fighter.IsAirborne,
                    mirror.Engaged, threat, delta, out var learned))
            {
                if (TraceEnabled) Decision.tactic = mirror.Personality.EchoLabel;
                return FromCue(learned, "after_hit", mirror.Personality.RecoveryExample);
            }
            // Even during a pause the opponent can defend against visible incoming strikes.
            if ((llmMode || holding) && !fighter.IsAirborne && canReact && imminent)
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    if (!nodes[i].Enabled || nodes[i].Type != DuelBehavior.ReadThreat)
                        continue;
                    if (TryVisibleDefense(player, step, delta, distance, out var chosen))
                    {
                        ActiveNode = i;
                        trace[i] = DuelNodeState.Running;
                        CloseArmedRoute(step, "recognized_defense");
                        return chosen;
                    }
                    var urgent = React(player, distance, untilHit);
                    if (urgent.Move == DuelTacticMove.None)
                        break;
                    ActiveNode = i;
                    trace[i] = DuelNodeState.Running;
                    // Holding the very same model guard is not an interruption.
                    bool maintaining = urgent.Guard && fighter.Phase == FighterPhase.Guard &&
                        pressure.Committed > 0 && pressure.Plan > 0 && pressure.Plan == Tactics.ActivePlanId &&
                        pressure.Committed >= Perception.Start;
                    if (llmMode && !maintaining) Tactics.Interrupt("Emergency defense", step);
                    CloseArmedRoute(step, "emergency_defense");
                    return FromCue(urgent,"recognized",Perception.Start,step);
                }
            }
            // No new read of the player's input. Stay in the backstep already
            // in progress while the visual cue is unrecognized. Existing
            // threat handling above still interrupts it on the same step.
            if (llmMode && ready && !imminent && !fighter.IsAirborne)
            {
                int owner = Tactics.OngoingProbe(step, delta, distance);
                if (owner != 0)
                {
                    baitStart = fighter.transform.position;
                    baitAway = -separation.normalized;
                    var heading = Vector2.down;
#if UNITY_EDITOR
                    if (Tactics.ProbeTrial != null) heading = Tactics.TrialHeading(step, delta, Side);
#endif
                    return new OpponentIntent(DuelTacticMove.Retreat, heading,
                        gait: DuelGait.Sprint).WithPlan(owner, "bait_step");
                }
            }
            if (plannedOrbit > 0f && Tactics.StrategyRemaining > 0f && Tactics.PauseReason == null)
                return new OpponentIntent(DuelTacticMove.Circle, orbitDirection).WithPlan(orbitPlan, orbitTactic);
            if (PlaySequence(player, step, distance, threat, holding, ready, out var lineIntent))
                return lineIntent;
            if (PlayPair(step, player, distance, threat, holding, out var pairIntent))
                return pairIntent;
            if (llmMode && PlannedTravel(player, distance, threat, ready, holding, echo.Guard, step, out var travel))
                return travel;
            if (llmMode && Tactics.LiveBlink && (holding || !ready || wait > 0f || threat))
                Tactics.NoteActionCheck(step, DuelApproach.Blink, threat ? "entry_reacting" :
                    holding ? "entry_mirror" : !ready ? "fighter_committed" : "entry_rest");
            if (holding)
            {
                if (TraceEnabled) Decision.tactic = mirror.Label;
                return FromCue(echo, "mirror_guard", mirror.GuardObservedAt, mirror.GuardConfirmedAt);
            }

            if (!imminent && ChooseBranch(player, distance, step) is { BranchTarget: not null } branch &&
                (!threat || untilHit > .25f || branch.PlanId != 0))
                return branch;

            // Commit on the opener, before the first punch resolves. A later visible threat can cancel.
            if (rushVersion == fighter.ActionVersion && step == rushStep && !threat &&
                fighter.Move != null && fighter.Phase == FighterPhase.Windup && !player.IsAirborne &&
                armedRoute.PlanId == 0 && !Tactics.CanUseStyle)
                return new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick);

            var baseline = Baseline(distance, player);
            if (TraceEnabled)
                Decision.baseline = baseline.Move.ToString();
            var attack = baseline;
            OpponentTactic source = OpponentTactic.Baseline;
            bool baselineProbe = IsProbeTurn;
            bool rechecking = llmMode && Tactics.IsRecheckingAt(band);
            bool repeating = false;

            if (llmMode && !rechecking)
            {
                var opener = Tactics.CanStartRoute
                    ? ChooseRouteOpener(player, distance, threat, untilHit, ready, step) : default;
                if (!opener.IsAttack && ready && !threat)
                    opener = ChooseRecoveryAttack(player, distance);
                if (opener.IsAttack)
                {
                    for (int index = 0; index < nodes.Count; index++)
                    {
                        var node = nodes[index];
                        if (!node.Enabled || node.Type != DuelBehavior.Strike)
                            continue;
                        RegisterAttack(opener, baseline, OpponentTactic.LlmPlan, band, false, node);
                        ActiveNode = index;
                        trace[index] = DuelNodeState.Success;
                        return opener;
                    }
                    if (LlmTacticsPlanner.IsNamedRoute(opener.PlanTactic))
                        Tactics.NoteRouteWait(step, opener.PlanTactic, "strike_disabled");
                    else if (opener.PlanTactic == "launch_recovery")
                        Tactics.NoteActionCheck(step, opener.PlanTactic, "strike_disabled");
                }
            }

            if (llmMode && ready && player.CanAct && wait <= 0f && !threat && !fighter.IsAirborne && !player.IsAirborne)
            {
                DuelActionAsset focus = Tactics.RecheckMove(band);
                bool verifyingChange = focus != null;
                focus ??= Tactics.StrategyReplay(band);
                if (focus != null)
                {
                    var repeat = MatchingProbe(focus);
                    if (repeat.IsAttack && CanStrike(repeat, distance) &&
                        (repeat.Move != DuelTacticMove.BlinkStrike || fighter.CanBlinkAt(player)))
                    {
                        repeating = baselineProbe = true;
                        attack = verifyingChange ? repeat : repeat.WithPlan(Tactics.ActivePlanId, "repeat_setup");
                        if (!verifyingChange)
                            source = OpponentTactic.LlmPlan;
                    }
                }
            }

            if (llmMode && !fighter.IsAirborne && !repeating)
            {
                int planId = Tactics.ActivePlanId;
                for (int i = 0; i < Tactics.ActiveBranches.Length; i++)
                {
                    DuelTacticMove move = Tactics.ActiveBranches[i];
                    string tactic = Tactics.StrategyBranches[i];
                    // Per-move steering was either issued or deliberately
                    // deferred above. Do not fall through to the legacy route.
                    if (Tactics.Travel != null) continue;
                    if (tactic == LlmTacticsPlanner.ReplyBranch)
                    {
                        string block = !Tactics.CanUseReply ? "stale" :
                            threat ? "incoming_attack" : rechecking || armedRoute.PlanId != 0 ? "reserved" :
                            !ready || wait > 0f ? "fighter_committed" :
                            !player.CanAct || player.IsAirborne || player.Phase != FighterPhase.Ready || MissReplies.Pending
                                ? "wait_player" : fighter.StyleCount != 4 ||
                            !(CanStrike(ReplyFist, distance) || CanStepIn(player, distance)) ? "out_of_reach" : null;
                        Tactics.NoteActionCheck(step, tactic, block ?? "ready");
                        if (block != null) continue;
                        attack = ReplyFist.WithPlan(planId, tactic);
                        source = OpponentTactic.LlmPlan;
                        baselineProbe = false;
                        break;
                    }
                    if (Tactics.StrategyGoal == "read_style")
                    {
                        if (!Tactics.CanUseStyle || !ready || player.IsAirborne || rechecking) continue;
                        if (tactic == "bait_step" && Tactics.TryBait(player, distance, untilHit))
                        {
                            baitStart = fighter.transform.position;
                            baitAway = -separation.normalized;
                            return new OpponentIntent(DuelTacticMove.Retreat, Vector2.down,
                                gait: DuelGait.Sprint).WithPlan(planId, tactic);
                        }
                        if (threat || wait > 0 || player.Phase == FighterPhase.Guard) continue;
                        if (tactic == LlmTacticsPlanner.RecoveryBranch && player.Phase == FighterPhase.Recovery &&
                            Tactics.MayPunish(player, Perception))
                        {
                            var counter = Attack(DuelTacticMove.FastStrike);
                            if (!CanStrike(counter, distance)) counter = Attack(DuelTacticMove.Thrust);
                            if (!CanStrike(counter, distance)) continue;
                            attack = counter.WithPlan(planId, tactic);
                        }
                        else if (tactic == LlmTacticsPlanner.PairEcho &&
                            TryPair(planId, step, player, distance, attack, out var pairAttack))
                        {
                            if (!pairAttack.IsAttack) return pairAttack;
                            attack = pairAttack;
                            pendingLesson = Tactics.PairLesson;
                        }
                        else if (tactic == "mirror_opener" && TryMirror(player, distance, attack, out var mirror))
                        {
                            attack = mirror.WithPlan(planId, tactic);
                            pendingLesson = Imitation.Candidate;
                        }
                        else continue;
                        source = OpponentTactic.LlmPlan;
                        baselineProbe = false;
                        break;
                    }
                    if (IsLateral(move))
                    {
                        var blocked = CheckLateralWindow(move, player, distance, threat, ready);
                        if (blocked == LateralWait.None)
                        {
                            if (fighter.Move?.Space == ActionSpace.Ground)
                            {
                                var check = fighter.TimeGroundContinuation(player, distance,
                                    Perception.Timing.Estimate(player.Phase,player.ActionVersion),out var followup);
                                Tactics.NoteGroundContinuation(step, fighter.ActionVersion, fighter.Move.name, tactic, check);
                                if (check.Result is DuelFighter.ContinuationResult.Ready or DuelFighter.ContinuationResult.BufferedBranchReady)
                                    return new OpponentIntent(LiveMove, action: followup);
                            }
                            if (move == DuelTacticMove.Circle)
                            {
                                orbitDirection = Vector2.right;
                                orbitPlan = planId;
                                orbitTactic = tactic;
                                plannedOrbit = Mathf.Min(3f, Tactics.StrategyRemaining);
                                return new OpponentIntent(move, orbitDirection).WithPlan(planId, tactic);
                            }
                            var sidestep = new OpponentIntent(move, Side, DuelAction.Dodge);
                            return FromCue(sidestep.WithPlan(planId, tactic),"model_spacing",0);
                        }
                        Tactics.NoteLateralWait(planId, step, blocked);
                        continue;
                    }

                    if (!canReact)
                        continue;
                    if (move == DuelTacticMove.AirChain || LlmTacticsPlanner.IsNamedRoute(tactic))
                        continue;
                    var proposed = PlannedMove(move, player, distance, threat, untilHit);
                    if (proposed.IsAttack)
                    {
                        if (ready && wait <= 0f && !threat && CanStrike(proposed, distance))
                        {
                            attack = proposed.WithPlan(planId, tactic);
                            source = OpponentTactic.LlmPlan;
                            break;
                        }
                    }
                    else if (proposed.Move != DuelTacticMove.None &&
                        (ready || proposed.Action == DuelAction.Dodge))
                        return proposed.WithPlan(planId, tactic);

                    if (ready && !threat && move == DuelTacticMove.Slide && !fighter.Sprinting &&
                        distance >= TacticalSlideMin && distance < TacticalSlideMax && footworkCooldown <= .15f)
                        return new OpponentIntent(DuelTacticMove.Chase, Vector2.up, gait: DuelGait.Sprint);
                }
            }

            // Don't buffer a second light attack over a confirmed launch opportunity.
            if (Pressing && liftTime > 0f && fighter.Move != null && fighter.ActionVersion == riposteVersion &&
                distance <= 1.84f && !threat && !player.IsAirborne &&
                player.Phase is not (FighterPhase.Guard or FighterPhase.Dodge)) return default;
            var chain = fighter.ChooseComboInput(distance, player.IsAirborne, fighter.IsAirborne ? 4 : 3);
            if (chain != DuelAction.None)
                return new OpponentIntent(LiveMove, action: chain, styleIndex: -1);

            if (fighter.IsAirborne)
                return ready && fighter.CanContinueAirChain(player, distance)
                    ? new OpponentIntent(DuelTacticMove.AirChain, distance > 1f ? Vector2.up * .5f : Vector2.zero,
                        DuelAction.Quick) : default;
            HabitEstimate early = Model.EarlyParryAt(band);
            HabitEstimate retreat = Model.RetreatAt(band);
            if (ready && adaptToPlayer && !rechecking && !baselineProbe && source != OpponentTactic.LlmPlan)
            {
                bool guard = player.Phase == FighterPhase.Guard || Tactics.HasRecentGuard(band);
                var delayed = Attack(DuelTacticMove.DelayedStrike);
                var thrust = Attack(DuelTacticMove.Thrust);
                if (guard && CanStrike(delayed, distance) && attack.Move is DuelTacticMove.FastStrike or DuelTacticMove.Thrust)
                {
                    attack = delayed;
                    LiveTree.GuardAdjustment = player.Phase == FighterPhase.Guard ? "currentGuard" : "recentGuard";
                    if (TraceEnabled)
                        Decision.guardAdjustment = LiveTree.GuardAdjustment;
                }
                else if (!Tactics.HasRecentGuard(band) && retreat.Weight > early.Weight && CanStrike(thrust, distance) &&
                    (attack.Move != DuelTacticMove.GroundChain || !CanStrike(attack, distance)))
                {
                    attack = thrust;
                    source = OpponentTactic.ThrustAgainstRetreat;
                }
                else if (early.Weight > 0f && CanStrike(delayed, distance))
                {
                    attack = delayed;
                    source = OpponentTactic.DelayAgainstEarlyParry;
                }
            }
            if (ready && adaptToPlayer && !rechecking && source != OpponentTactic.LlmPlan && !threat && wait <= 0f &&
                retreatPressure >= BlinkTell && fighter.CanIntercept(player))
            {
                attack = Attack(DuelTacticMove.BlinkStrike);
                source = OpponentTactic.BlinkAgainstRetreat;
            }

            if (ready && !threat && wait > 0f)
            {
                if (sparringStyle == DuelSparringStyle.Retreat && distance < 3.1f)
                    return new OpponentIntent(DuelTacticMove.Retreat, Vector2.down, gait: DuelGait.Run);
                if (sparringStyle == DuelSparringStyle.Flank && distance < 2.5f)
                    return footworkCooldown <= 0f && HasSideStep()
                        ? new OpponentIntent(DuelTacticMove.Avoid, Side, DuelAction.Dodge)
                        : new OpponentIntent(DuelTacticMove.Circle, Side, gait: DuelGait.Run);
            }

            // A recalled opener can go before the first probe. Keep that probe due on the next turn.
            bool beforeProbe = attackCount == 0 && Imitation.Remembered.Asset != null && !repeating;
            bool familiar = mirror.Personality?.Established == true && !repeating && !MissReplies.CanPredict;
            if (Imitating && CopyOpeners && !Tactics.CanUseStyle && ready && !threat && wait <= 0f &&
                (!baselineProbe || beforeProbe || familiar) && !rechecking &&
                source == OpponentTactic.Baseline && LiveTree.GuardAdjustment == null &&
                player.Phase != FighterPhase.Guard && !player.IsAirborne && Imitation.Candidate.Asset != null)
            {
                var lesson = Imitation.Candidate;
                if (TryMirror(player, distance, attack, out var copy))
                {
                    attack = copy;
                    baselineProbe = false;
                    source = lesson.FromRound > 0 ? OpponentTactic.Remembered : OpponentTactic.Imitation;
                    pendingLesson = lesson;
                }
            }
            bool freeChoice = ready && !threat && wait <= 0f && !baselineProbe && !rechecking;
            var original = attack;
            if (freeChoice)
                attack = SelectGroundRole(player, attack, distance, ref source);
            LiveTree.Candidate = attack.Move;
            LiveTree.InRange = CanStrike(attack, distance) ||
                (source == OpponentTactic.ExpectRush || attack.PlanTactic == LlmTacticsPlanner.ReplyBranch) &&
                CanStepIn(player, distance);
#if UNITY_EDITOR
            if (WideRush && source == OpponentTactic.ExpectRush && distance <= 3.6f)
                LiveTree.InRange = true;
#endif
            if (freeChoice && MissReplies.Read == DuelMissReplies.Pattern.Rush)
                ReplyLog?.Candidate(step, distance, source == OpponentTactic.LlmPlan ? baseline : original,
                    attack, LiveTree.InRange, original.IsAttack && CanStrike(original, distance),
                    fighter.StyleCount == 4 && CanStrike(ReplyFist, distance), CanStepIn(player, distance),
                    source == OpponentTactic.ExpectRush ||
                    attack.PlanTactic == LlmTacticsPlanner.ReplyBranch);
            // Approach a little farther for close-range demonstrations. Never increase reach or
            // postpone defense. Cap the extra time even when the target keeps moving away.
            // When a known pull stopped inside legal reach, the remaining
            // recovery window matters more than copying the original distance.
            if (LiveTree.InRange && answerRetreat.Released != step &&
                pendingLesson.Distance > 0 && closeTime < .36f &&
                attack.Move != DuelTacticMove.BlinkStrike && distance > Mathf.Max(.95f, pendingLesson.Distance + .10f))
            {
                ClosingForStyle = true;
                closeTime += delta;
                LiveTree.InRange = false;
            }
            if (TraceEnabled)
            {
                Decision.candidate = attack.Move.ToString();
                Decision.inRange = LiveTree.InRange;
                Decision.tactic = source.ToString();
                Decision.probe = baselineProbe;
            }
            for (int index = 0; index < nodes.Count; index++)
            {
                DuelBehaviorNode node = nodes[index];
                if (!node.Enabled)
                    continue;

                var intent = default(OpponentIntent);
                DuelNodeState state = DuelNodeState.Failure;
                switch (node.Type)
                {
                    case DuelBehavior.ReadThreat when threat && canReact:
                        intent = FromCue(React(player, distance, untilHit),"recognized",Perception.Start,step);
                        if (intent.Move != DuelTacticMove.None)
                            state = DuelNodeState.Running;
                        break;
                    case DuelBehavior.FinishCommitted when !ready:
                        state = DuelNodeState.Running;
                        break;
                    case DuelBehavior.Approach when ready && !LiveTree.InRange:
                        // Don't start a walk just to cancel it two or three ticks
                        // later. Wait only for a near, already visible retreat.
                        float setup = Mathf.Min(.08f, steering.MinSideStep);
                        if (Imitating && !fighter.WantsMovement && !threat && backingAway && !ClosingForStyle &&
                            source != OpponentTactic.LlmPlan && !rechecking && distance <= 2.1f &&
                            setup > 0f && wait <= setup && retreatPressure + setup >= BlinkTell &&
                            fighter.CanIntercept(player))
                        {
                            state = DuelNodeState.Running;
                            break;
                        }
                        approachReason = ApproachSlide(backingAway, retreat);
                        intent = Approach(distance, threat, Mathf.Clamp01(node.MoveInput),
                            approachReason != DuelSlideSource.None);
                        if (source == OpponentTactic.Baseline && !threat && !rechecking && !ClosingForStyle &&
                            intent.Move == DuelTacticMove.Chase && adaptToPlayer && !spectating && !Tactics.CanUseStyle)
                            intent = FollowLateralMotion(player, separation, intent);
                        state = DuelNodeState.Running;
                        break;
                    case DuelBehavior.RecoverSpacing when ready && wait > 0f:
                        intent = RecoverSpacing(distance, threat, node);
                        state = DuelNodeState.Running;
                        break;
                    case DuelBehavior.Strike when ready && wait <= 0f && LiveTree.InRange:
#if UNITY_EDITOR
                        if (ExperimentChoice != null && !llmMode && !threat && !fighter.IsAirborne &&
                            player.CanAct && player.Phase == FighterPhase.Ready && !player.IsAirborne)
                        {
                            var chase = Attack(DuelTacticMove.Thrust);
                            var slow = Attack(DuelTacticMove.DelayedStrike);
                            if (CanStrike(chase, distance) && CanStrike(slow, distance))
                            {
                                var pick = ExperimentChoice(step, AttackAsset(attack), AttackAsset(chase), AttackAsset(slow));
                                if (pick == DuelTacticMove.Thrust)
                                    attack = chase;
                                else if (pick == DuelTacticMove.DelayedStrike)
                                    attack = slow;
                            }
                        }
#endif
                        RegisterAttack(attack, baseline, source, band, baselineProbe, node);
                        intent = attack;
                        state = DuelNodeState.Success;
                        break;
                }
                trace[index] = state;
                if (state == DuelNodeState.Failure)
                    continue;

                ActiveNode = index;
                return intent;
            }
            return default;
        }

        internal DuelRecording.Decision TraceSelection(OpponentIntent intent)
        {
            var d = Decision;
            var nodes = behaviorTree != null ? behaviorTree.Nodes : FallbackNodes;
            d.nodes = new string[nodes.Count];
            d.states = new string[nodes.Count];
            for (int i = 0; i < nodes.Count; i++)
            {
                d.nodes[i] = nodes[i].Type.ToString();
                d.states[i] = nodes[i].Enabled ? trace[i].ToString() : "Disabled";
            }
            d.active = ActiveNode;
            d.move = intent.Move.ToString();
            d.action = intent.Action.ToString();
            d.gait = intent.Gait.ToString();
            d.steering = intent.Movement;
            d.intentPlan = intent.PlanId;
            d.defenseSource = DefenseSource;
            d.defenseEvidence = DefenseEvidence;
            d.defenseConfirmed = DefenseConfirmed;
            d.branch = intent.PlanTactic;
            if (llmMode)
            {
                d.pending = Tactics.IsRequestPending;
                d.plan = Tactics.ActivePlanId;
                d.planTime = Tactics.StrategyRemaining;
                d.windowTime = Tactics.ObservationRemaining;
                d.goal = Tactics.StrategyGoal;
                d.pause = Tactics.PauseReason;
                d.branches = Tactics.StrategyBranches == null ? null : (string[])Tactics.StrategyBranches.Clone();
            }
            return d;
        }

        private void RegisterAttack(OpponentIntent attack, OpponentIntent baseline, OpponentTactic source,
            DuelDistance band, bool baselineProbe, DuelBehaviorNode node)
        {
            var original = AttackAsset(baseline);
            var selected = AttackAsset(attack);
            pendingChoice = new OpponentChoice(selected.Action, original != null ? original.Action : DuelAction.None,
                source, Model.EarlyParryAt(band), Model.RetreatAt(band), adaptToPlayer, adaptToPlayer && baselineProbe,
                attack.PlanId, attack.PlanTactic, ClipName(original), ClipName(selected));
            wait = SparringCooldown(behaviorTree != null ? node.Cooldown : pauseBetweenMoves);
        }

        private OpponentIntent ChooseBranch(DuelFighter player, float distance, int step)
        {
            bool air = fighter.IsAirborne;
            DuelStyle style = air ? fighter.AirStyle : fighter.ActiveAttackStyle;
            if (style == null)
                return default;

            Vector3 right = fighter.transform.right;
            float lateral = Vector3.Dot(player.ActualVelocity, right);
            float offset = Vector3.Dot(player.transform.position - fighter.transform.position, right);
            float side = Mathf.Abs(lateral) >= .20f ? lateral : Mathf.Abs(offset) >= .12f ? offset : Side.x;
            int styleIndex = Array.IndexOf(fighter.Loadout.Styles, style);
            string tactic = LlmTacticsPlanner.StyleBranchName(styleIndex, air);
            int planId = llmMode && Tactics.PrefersBranch(tactic) ? Tactics.RoutePlanId :
                llmMode && Tactics.PauseReason == null && armedRoute.PlanTactic == tactic ? armedRoute.PlanId : 0;
            var input = side < 0f ? DuelAction.BranchLeft : DuelAction.BranchRight;
            var link = fighter.ChooseStyleBranch(player, distance, input, float.PositiveInfinity,
                Perception.Timing, out _, out float window);
            if (Imitating && !air && planId == 0 && link != null && fighter.Move != null)
            {
                var preferred = Imitation.Followup(fighter.Move, fighter.CurrentStrikeResult);
                if (preferred.To != null && preferred.To != link.To)
                {
                    bool legal;
                    if (preferred.Input == DuelAction.Quick)
                        legal = fighter.ChooseComboInput(distance, player.IsAirborne, 3) == DuelAction.Quick &&
                            fighter.CanCopyGroundLink(preferred.To, distance, player);
                    else
                    {
                        var alternative = fighter.ChooseStyleBranch(player, distance, preferred.Input,
                            float.PositiveInfinity, Perception.Timing, out _, out float alternativeWindow);
                        legal = alternative != null && alternative.Input == preferred.Input && alternative.To == preferred.To;
                        if (legal) window = alternativeWindow;
                    }
                    if (legal)
                        return new OpponentIntent(DuelTacticMove.GroundChain, action: preferred.Input,
                            branchTarget: preferred.To, branchReason: "learned_followup", branchDistance: distance,
                            branchWindow: window, exampleStep: preferred.Step);
                }
            }
            if (link == null)
            {
                if (planId != 0 && (fighter.CanAct || fighter.QueuedCombo != null))
                    Tactics.NoteRouteWait(step, tactic, fighter.QueuedCombo != null ? "input_already_buffered" :
                        air && !player.IsAirborne ? "target_landed" : "followup_window_unavailable");
                return default;
            }

            string reason = air ? "air_window" : player.Phase == FighterPhase.Guard ? "guard" :
                player.Phase is FighterPhase.Recovery or FighterPhase.Stagger or FighterPhase.Broken ? "recovery" :
                Mathf.Abs(lateral) >= .20f ? "strafe" : distance > 1.35f ? "reach" : "close";
            return new OpponentIntent(air ? DuelTacticMove.AirChain : DuelTacticMove.GroundChain, action: link.Input,
                planId: planId, planTactic: tactic, branchTarget: link.To,
                branchReason: reason, branchDistance: distance, branchWindow: window);
        }

        private OpponentIntent PlannedStyle(DuelTacticMove move, int index, DuelFighter player)
        {
            if (player.IsAirborne || index >= fighter.StyleCount)
                return default;
            bool air = move == DuelTacticMove.AirChain;
            DuelStyle style = fighter.Loadout.Styles[index];
            var opener = air ? style?.Launch : style?.Ground;
            if (opener == null || air && !CanStartLaunch(player, opener))
                return default;
            return new OpponentIntent(move, action: air ? DuelAction.AirOpener : DuelAction.Quick, styleIndex: index);
        }

        private OpponentIntent ChooseRecoveryAttack(DuelFighter player, float distance)
        {
            if (fighter.IsAirborne || player.IsAirborne)
                return default;
            bool flank = Tactics.StrategyGoal == "flank" && distance <= 2.05f;
            var branches = Tactics.ActiveBranches;
            for (int i = 0; i < branches.Length; i++)
            {
                string tactic = Tactics.StrategyBranches[i];
                var move = branches[i];
                OpponentIntent opener;
                if (tactic == "launch_recovery")
                    opener = StyleAttack(DuelTacticMove.AirChain, distance, player, requireRecovery: true);
                else if (flank && (tactic is "quick_safe" or "ground_safe"))
                {
                    opener = Attack(move, distance);
                    if (!TargetRecoveryOpening(player, AttackAsset(opener)))
                        continue;
                }
                else
                    continue;
                if (CanStrike(opener, distance))
                    return opener.WithPlan(Tactics.ActivePlanId, tactic);
            }
            return default;
        }

        private OpponentIntent ChooseRouteOpener(DuelFighter player, float distance, bool threat, float untilHit,
            bool ready, int step)
        {
            foreach (string tactic in Tactics.RouteOptions)
            {
                int index = LlmTacticsPlanner.BranchStyle(tactic, true);
                bool air = index >= 0;
                if (!air)
                    index = LlmTacticsPlanner.BranchStyle(tactic, false);
                if (index < 0)
                    continue;
                // A branch observed on an old combo may still be legal as a continuation.
                // Do not start that route anew after the player has established another preference.
                if (!air && ready && mirror.Personality?.Stable == true && CopyOpeners &&
                    Imitation.Favorite.Asset != null && player.Phase != FighterPhase.Guard &&
                    MatchingProbe(Imitation.Favorite.Asset) is { Move: DuelTacticMove.GroundChain } preferred &&
                    preferred.StyleIndex != index && CanStrike(preferred, distance))
                {
                    Tactics.NoteRouteWait(step, tactic, "different_learned_opener");
                    continue;
                }
                string blocked = RouteOpenerBlocker(player, distance, threat, untilHit, ready, index, air, out var opener);
                if (blocked != null)
                {
                    Tactics.NoteRouteWait(step, tactic, blocked);
                    if (air)
                        Tactics.NoteActionCheck(step, tactic, blocked);
                    continue;
                }
                if (air)
                    Tactics.NoteActionCheck(step, tactic, "ready");
                return opener.WithPlan(Tactics.RoutePlanId, tactic);
            }
            return default;
        }

        private string RouteOpenerBlocker(DuelFighter player, float distance, bool threat, float untilHit,
            bool ready, int index, bool air, out OpponentIntent opener)
        {
            opener = default;
            if (!ready || fighter.IsAirborne || player.IsAirborne)
                return fighter.QueuedCombo != null ? "input_already_buffered" : "waiting_for_grounded_ready";
            opener = PlannedStyle(air ? DuelTacticMove.AirChain : DuelTacticMove.GroundChain, index, player);
            var clip = AttackAsset(opener);
            if (clip == null)
                return air ? "no_launch_opening" : "opener_unavailable";
            if (!CanStrike(opener, distance))
                return "out_of_reach";
            // Named routes can bypass the spacing delay when the opener can land safely.
            float contactIn = (float)clip.HitStart / clip.Rate;
            return (threat && untilHit <= contactIn + .08f) || player.Phase is FighterPhase.Parry or FighterPhase.Mikiri
                ? "unsafe_opener" : null;
        }

        private void CloseArmedRoute(int step, string reason)
        {
            if (armedRoute.PlanId != 0)
                Tactics.CancelRouteSetup(armedRoute.PlanId, step, reason);
            armedRoute = default;
        }

        internal DuelBehaviorExecution RecordStep(OpponentIntent intent, int priorVersion, bool consumed, int step,
            out DuelBehaviorExecution selection)
        {
            selection = default;
            bool startedAction = fighter.ActionVersion != priorVersion && fighter.CurrentAction != null;
            Mirror?.Cadence.RecordExecution(step, fighter, startedAction, intent.PlanId);
            if (!fighter.IsSliding || fighter.Phase != FighterPhase.Dodge)
                SlideSource = DuelSlideSource.None;
            else if (startedAction)
            {
                // Attribute the resolved movement, not a proposal or a rejected plan.
                bool approach = ActiveNode >= 0 && ActiveNode < TreeNodes.Count &&
                    TreeNodes[ActiveNode].Type == DuelBehavior.Approach;
                SlideSource = intent.Move == DuelTacticMove.Slide && intent.PlanId != 0 &&
                    intent.PlanTactic == "slide_intercept" ? DuelSlideSource.Plan :
                    !approach || intent.Move != DuelTacticMove.Slide ? DuelSlideSource.Other :
                    approachReason;
                lastSlideCount = Model.EligibleCount;
                if (SlideSource == DuelSlideSource.Imitation)
                {
                    Imitation.UsedSlideStep = pendingSlideStep;
                    SlideExample = pendingSlide;
                }
            }
            LiveTree.Intent = intent.Move;
            LiveTree.Started = startedAction;
            LiveTree.Consumed = consumed;
            var landing = startedAction && Mirror != null ? mirror.Air.TrackDive(fighter, intent, step) : default;
            if (landing.BranchTarget != null)
                pendingBranch = landing;
            if (intent.BranchTarget != null && intent.Action != DuelAction.AirDive && (consumed || startedAction))
            {
                pendingBranch = intent;
                selection = DescribeBranch(intent, step, "selected");
            }
            bool branchStarted = startedAction && pendingBranch.BranchTarget != null && pendingBranch.BranchTarget == fighter.Move;
            OpponentIntent branch = branchStarted ? pendingBranch : default;
            if (startedAction)
            {
                closeTime = 0;
                ContinuationExample = branch.ExampleStep > 0 && (branch.BranchReason == "demonstrated_air" ||
                    fighter.ComboLength > 1 && fighter.LastComboFeedback == ComboFeedback.Branched &&
                    fighter.LastComboInput == branch.Action)
                    ? branch.ExampleStep : 0;
                if (branchStarted) Mirror?.Air.Started(fighter, step, branch);
            }
            if (startedAction || fighter.QueuedCombo == null)
            {
                if (llmMode && !branchStarted && pendingBranch.BranchTarget != null)
                {
                    string reason;
                    if (fighter.Phase is FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Down)
                        reason = "interrupted_by_hit";
                    else if (IsLateral(intent.Move) && intent.PlanId != 0)
                        reason = "elective_footwork";
                    else
                        reason = fighter.Phase == FighterPhase.Dodge ? "defensive_dodge" :
                            fighter.LastComboFeedback.ToString();
                    int cancelledPlan = pendingBranch.PlanId != 0 ? pendingBranch.PlanId : intent.PlanId;
                    Tactics.NoteBranchExecution(cancelledPlan, step, pendingBranch.PlanTactic, "branch_cancelled", reason);
                }
                pendingBranch = default;
            }
            bool moving = intent.Movement != Vector2.zero && fighter.WantsMovement && fighter.Gait == intent.Gait;
            bool stepped = moving && fighter.ActualVelocity.sqrMagnitude > .01f;
            if (Tactics.Travel is { } travel && intent.PlanId == travel.planId)
                stepped &= travel.lastStep == step;
            ModelBaitMoving = intent.PlanId != 0 && intent.PlanTactic == "bait_step" && stepped &&
                Vector3.Dot(fighter.ActualVelocity, baitAway) > .05f;
            bool executed = intent.IsAttack || intent.Action != DuelAction.None ? startedAction && consumed :
                intent.Guard ? fighter.Phase == FighterPhase.Guard : intent.PlanTactic == "bait_step" ? ModelBaitMoving : stepped;

            if (startedAction && fighter.Move != null)
            {
                if (priorVersion == rushVersion && fighter.ComboLength == 2 &&
                    fighter.LastComboInput == DuelAction.Quick)
                    rushFollowVersion = fighter.ActionVersion;
                LastChoice = pendingChoice.Chosen != DuelAction.None && AttackAsset(intent) == fighter.Move ? pendingChoice :
                    new OpponentChoice(fighter.Move.Action, DuelAction.None,
                        ContinuationExample != 0 ? OpponentTactic.Continuation :
                        branch.PlanId != 0 ? OpponentTactic.LlmPlan : OpponentTactic.Baseline,
                        default, default, adaptToPlayer, false, branch.PlanId, branch.PlanTactic, chosenClip: ClipName(fighter.Move));
                if (LastChoice.Tactic == OpponentTactic.ExpectRush || LastChoice.PlanTactic == LlmTacticsPlanner.ReplyBranch)
                {
                    MissReplies.SpendRead();
                    rushVersion = fighter.ActionVersion;
                    rushStep = step + 4;
                }
                LastLesson = LastChoice.Tactic is OpponentTactic.Imitation or OpponentTactic.Remembered ||
                    LastChoice.PlanTactic is "mirror_opener" or LlmTacticsPlanner.GuardEcho or LlmTacticsPlanner.PairEcho or LineTactic
                        ? pendingLesson : default;
                int echoPlan = LastChoice.PlanTactic == LlmTacticsPlanner.GuardEcho ? LastChoice.PlanId : 0;
                int airExample = echoPlan == 0 ? 0 : Tactics.EchoExample(echoPlan);
                if (playingLine != null && playingLine.opener == 0 && intent.ExampleStep == echoLine.Step)
                    airExample = echoLine.Step;
                if (LastLesson.Asset == fighter.Move && fighter.Move.Space == ActionSpace.GroundLaunch)
                {
                    lastMirrorLaunch = LastLesson.Step;
                    if (LastLesson.FromRound == 0) Mirror?.Air.Arm(fighter.Move, step, airExample);
                }
                if (LastLesson.Asset == fighter.Move && (LastChoice.Tactic == OpponentTactic.Imitation || echoPlan != 0))
                    Mirror?.Cadence.AnswerStarted(fighter,step,echoPlan,airExample);
                if (LastLesson.FromRound > 0) Imitation.RetirePrior();
                if (LastLesson.Rest >= 0f && LastLesson.Asset != null)
                    wait *= Mathf.Lerp(.65f, 1.35f, Mathf.InverseLerp(.08f, .85f, LastLesson.Rest));
                // A buffered continuation can start on a step with no new input.
                executed = true;
            }
            RecordPair(intent, step, startedAction, branchStarted);
            RecordSequence(intent, step, startedAction, branchStarted);
            if (!executed)
            {
                if (intent.PlanId != 0 && LlmTacticsPlanner.IsTrackedAction(intent.PlanTactic))
                    Tactics.NoteActionCheck(step, intent.PlanTactic, consumed ? "input_buffered" : "input_not_consumed");
                if ((fighter.CurrentAction == null || fighter.ActionVersion != behaviorVersion) &&
                    !(moving && CurrentBehavior.move == LlmTacticsPlanner.TacticName(intent.Move)))
                    CurrentBehavior = default;
                return default;
            }

            DuelTacticMove actual = intent.Action == DuelAction.Dodge && fighter.DirectionalDodgeMove != DuelTacticMove.None
                ? fighter.DirectionalDodgeMove : intent.Move;
            if (intent.PlanTactic == "slide_intercept" && actual != DuelTacticMove.Slide)
                Tactics.NoteActionCheck(step, intent.PlanTactic, "resolved_as_" + LlmTacticsPlanner.TacticName(actual));
            // A demonstrated dive changes to a ground landing asset with
            // ComboLength 1. Preserve only the verified execution's lineage.
            var airLink = branchStarted ? Mirror?.Air.Applied(fighter.ActionVersion) : null;
            bool continuation = airLink != null || startedAction && fighter.Move != null &&
                fighter.ComboLength > 1 && pendingChoice.Chosen == DuelAction.None;
            if (continuation && LiveMove == DuelTacticMove.BlinkStrike && fighter.ActiveAttackStyle is DuelStyle blinkStyle)
                nextGroundStyle = (Array.IndexOf(fighter.Loadout.Styles, blinkStyle) + 1) % fighter.StyleCount;
            if (continuation || startedAction && fighter.Move != null && actual == DuelTacticMove.None)
                actual = airLink != null || fighter.Move.Space != ActionSpace.Ground ? DuelTacticMove.AirChain :
                    continuation ? DuelTacticMove.GroundChain : DuelTacticMove.FastStrike;
            if (actual != DuelTacticMove.None)
                LiveMove = actual;
            if (startedAction && fighter.Phase == FighterPhase.Dodge)
            {
                footworkCooldown = .95f;
                evasions++;
            }
            if (startedAction && fighter.Move != null && intent.UsesStyle && !intent.ReplaysStyle &&
                intent.StyleIndex >= 0 && AttackAsset(intent) == fighter.Move)
            {
                int next = (intent.StyleIndex + 1) % fighter.StyleCount;
                if (intent.Move == DuelTacticMove.GroundChain)
                    nextGroundStyle = next;
                else if (intent.Move == DuelTacticMove.AirChain)
                    nextAirStyle = next;
            }
            if (intent.IsAttack && pendingChoice.Chosen != DuelAction.None && LastLesson.FromRound == 0)
                attackCount++;
            if (startedAction && fighter.Move?.Action == DuelAction.BlinkStrike)
                retreatPressure = 0f;
            string tactic = LlmTacticsPlanner.TacticName(actual);
            if (tactic == null)
                return default;

            int planId = actual == intent.Move && (!intent.IsAttack || LastChoice.PlanId == intent.PlanId) ? intent.PlanId : 0;
            if (branchStarted)
                planId = branch.PlanId;
            if (ModelBaitMoving && planId != 0)
                Tactics.TravelledBack(planId, step, Vector3.Dot(fighter.transform.position - baitStart, baitAway));
            if (!startedAction && CurrentBehavior.move == tactic &&
                (CurrentBehavior.planId == planId || planId == 0 && !moving))
                return default;

            if (startedAction && fighter.Move != null && !continuation)
                chainPlanId = planId;
            if ((startedAction && fighter.Move != null && LastChoice.PlanId == planId &&
                (intent.PlanTactic is "mirror_opener" or "punish_recovery" or LlmTacticsPlanner.GuardEcho ||
                    intent.PlanTactic is LlmTacticsPlanner.PairEcho or LineTactic && !continuation)) || ModelBaitMoving ||
                startedAction && actual == DuelTacticMove.Avoid && intent.PlanTactic == LlmTacticsPlanner.BeatStep)
                Tactics.RecordStyleAction(planId, step, intent.PlanTactic, ClipName(fighter.Move));
            CurrentBehavior = new DuelBehaviorExecution
            {
                step = step, move = tactic, source = planId != 0 ? "LLM" : "Local",
                planId = planId, parentPlanId = continuation ? chainPlanId : 0,
                segment = fighter.Move != null ? fighter.ComboLength : 0, exampleStep = intent.ExampleStep,
                clip = startedAction ? ClipName(fighter.CurrentAction) : null, gait = fighter.Gait.ToString(),
                actionAsset = startedAction ? fighter.Move?.name : null,
                style = startedAction ? fighter.ActiveAttackStyle?.Name : null
            };
            if (branchStarted)
            {
                var execution = DescribeBranch(branch, step, "started");
                execution.parentPlanId = chainPlanId;
                execution.segment = airLink?.ordinal ?? fighter.ComboLength;
                CurrentBehavior = execution;
                if (armedRoute.PlanTactic == branch.PlanTactic)
                    armedRoute = default;
            }
            bool armed = !branchStarted && startedAction && !continuation && planId != 0 &&
                intent.StyleIndex >= 0 && LlmTacticsPlanner.BranchStyle(intent.PlanTactic, intent.Move == DuelTacticMove.AirChain) >= 0;
            if (armed)
            {
                armedRoute = intent;
                Tactics.NoteBranchExecution(planId, step, intent.PlanTactic, "branch_setup_started");
            }
            behaviorVersion = fighter.ActionVersion;
            if (branchStarted && planId != 0)
                Tactics.NoteBranchExecution(planId, step, branch.PlanTactic, "branch_started");
            else if (planId != 0 && !armed)
                Tactics.Commit(planId, step, Time.realtimeSinceStartupAsDouble,
                    branchStarted ? branch.PlanTactic : intent.PlanTactic);
            return CurrentBehavior;
        }

        private DuelBehaviorExecution DescribeBranch(OpponentIntent branch, int step, string state) => new()
        {
            step = step, move = LlmTacticsPlanner.TacticName(branch.Move), source = branch.PlanId == 0 ? "Local" : "LLM",
            planId = branch.PlanId, style = (branch.Move == DuelTacticMove.AirChain ? fighter.AirStyle : fighter.Style)?.Name,
            clip = ClipName(branch.BranchTarget), actionAsset = branch.BranchTarget?.name,
            branchState = state, branchInput = DuelCombo.InputLabel(branch.Action),
            reason = branch.BranchReason, distance = branch.BranchDistance, windowSeconds = branch.BranchWindow,
            exampleStep = branch.ExampleStep
        };

        private bool IsProbeTurn => attackCount % ProbeInterval == 0;
        private int ProbeInterval => behaviorTree != null ? Mathf.Max(2, behaviorTree.BaselineProbeInterval) : 3;
        private Vector2 Side => (evasions % 2 == 0 ? Vector2.right : Vector2.left);

        private OpponentIntent Baseline(float distance, DuelFighter player)
        {
            if (sparringStyle == DuelSparringStyle.Pressure)
                return Attack(attackCount % 3 == 1 ? DuelTacticMove.FastStrike : DuelTacticMove.GroundChain, distance);
            var move = IsProbeTurn ? Probes[attackCount / ProbeInterval % Probes.Length] :
                Pressure[(attackCount - attackCount / ProbeInterval - 1 + Pressure.Length) % Pressure.Length];
            if (!IsProbeTurn && (player.IsPostureBroken || player.Phase == FighterPhase.Recovery) && distance < 1.4f)
                move = DuelTacticMove.GroundChain;
            var choice = Attack(move, distance, move == DuelTacticMove.AirChain ? player : null);
            return choice.IsAttack ? choice : Attack(DuelTacticMove.FastStrike);
        }

        private bool TryMirror(DuelFighter player, float distance, OpponentIntent original, out OpponentIntent copy)
        {
            var asset = Imitation.Candidate.Asset;
            copy = asset != null ? MatchingProbe(asset) : default;
            return copy.IsAttack && (AttackAsset(original) != asset ||
                mirror.Personality?.Stable == true && copy.UsesStyle && !original.UsesStyle) && CanStrike(copy, distance) &&
                (copy.Move != DuelTacticMove.AirChain || CanStartLaunch(player, asset) || CanEchoLaunch(player, distance)) &&
                (copy.Move != DuelTacticMove.BlinkStrike || fighter.CanBlinkAt(player));
        }

        private bool CanEchoLaunch(DuelFighter player, float distance)
        {
            // Repeating a demonstrated lift is a risky opener, not a guaranteed recovery punish.
            // It requires two independent examples and a fresh turn earned from the player.
            var lesson = Imitation.Candidate;
            return Imitating && Mirror?.Engaged == true && lesson.FromRound == 0 && lesson.Matches >= 2 &&
                lesson.Step > lastMirrorLaunch && lesson.Distance > 0f && distance <= lesson.Distance + .35f &&
                distance <= 1.72f && !fighter.IsAirborne && !player.IsAirborne && player.Phase == FighterPhase.Ready;
        }

        private OpponentIntent MatchingProbe(DuelActionAsset focus)
        {
            if (mirror.Personality?.Stable == true)
                for (int i = 0; i < fighter.StyleCount; i++)
                    if (fighter.Loadout.Styles[i]?.Ground == focus)
                        return new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: i, replaysStyle: true);
            if (focus.Action == DuelAction.BlinkStrike && fighter.GetMove(DuelAction.BlinkStrike) == focus)
                return Attack(DuelTacticMove.BlinkStrike);
            foreach (var probe in Probes)
            {
                var choice = Attack(probe);
                if (AttackAsset(choice) == focus)
                    return choice;
            }
            for (int i = 0; i < fighter.StyleCount; i++)
            {
                if (fighter.Loadout.Styles[i]?.Ground == focus)
                    return new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: i, replaysStyle: true);
                if (fighter.Loadout.Styles[i]?.Launch == focus)
                    return new OpponentIntent(DuelTacticMove.AirChain, action: DuelAction.AirOpener, styleIndex: i, replaysStyle: true);
            }
            return default;
        }

        private OpponentIntent Attack(DuelTacticMove move, float distance = 0f, DuelFighter launchTarget = null) => move switch
        {
            DuelTacticMove.FastStrike => new(move, action: DuelAction.Quick),
            DuelTacticMove.DelayedStrike => new(move, action: DuelAction.Delayed),
            DuelTacticMove.Thrust => new(move, action: DuelAction.Thrust),
            DuelTacticMove.BlinkStrike => BlinkAttack(),
            DuelTacticMove.GroundChain or DuelTacticMove.AirChain => StyleAttack(move, distance, launchTarget),
            _ => default
        };

        private OpponentIntent BlinkAttack()
        {
            var followup = StyleAttack(DuelTacticMove.GroundChain, 0f, null);
            return new OpponentIntent(DuelTacticMove.BlinkStrike, action: DuelAction.BlinkStrike,
                styleIndex: followup.IsAttack ? followup.StyleIndex : -1);
        }

        private OpponentIntent FollowLateralMotion(DuelFighter player, Vector3 separation, OpponentIntent chase)
        {
#if UNITY_EDITOR
            if (LegacyGroundRotation) return chase;
#endif
            if (player.IsAirborne || separation.sqrMagnitude < .01f || armedRoute.PlanId != 0) return chase;
            Vector3 right = Vector3.Cross(Vector3.up, separation.normalized);
            float lateral = Vector3.Dot(player.ActualVelocity, right);
            if (Mathf.Abs(lateral) < 2f || Mathf.Abs(lateral) < Mathf.Abs(Vector3.Dot(player.ActualVelocity, separation.normalized)))
                return chase;
            // Lead by a fraction of a second. Keep the same legal distances, speed limits and strike checks.
            float lead = Mathf.Clamp(lateral * .18f, -1.1f, 1.1f);
            var input = new Vector2(lead, separation.magnitude).normalized * chase.Movement.magnitude;
            return new OpponentIntent(DuelTacticMove.Chase, input, gait: DuelGait.Run);
        }

        private OpponentIntent SelectGroundRole(DuelFighter player, OpponentIntent original, float distance,
            ref OpponentTactic source)
        {
#if UNITY_EDITOR
            if (LegacyGroundRotation || PursuitOnly) return original;
            if (ReplyTrace != null && MissReplies.Read == DuelMissReplies.Pattern.Rush && player.CanAct)
            {
                var fist = new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: 0);
                ReplyTrace(FormattableString.Invariant($"{distance:F3},{source},{original.Move},{CanStrike(original, distance)},{CanStrike(fist, distance)}"));
            }
            // Stress comparison only. Do not expand production reach or preempt explicit plans.
            if (WideRush && adaptToPlayer && !spectating && MissReplies.Read == DuelMissReplies.Pattern.Rush &&
                source is OpponentTactic.Baseline or OpponentTactic.ThrustAgainstRetreat or OpponentTactic.BlinkAgainstRetreat &&
                original.PlanId == 0 && !original.ReplaysStyle && player.CanAct && !player.IsAirborne &&
                !fighter.IsAirborne && fighter.StyleCount == 4 && distance <= 3.6f &&
                !Tactics.CanUseStyle && armedRoute.PlanId == 0)
            {
                source = OpponentTactic.ExpectRush;
                return new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: 0);
            }
            if (DisableRush)
                return ChooseGroundVariant(player, original, distance, ref source, false);
            if (PriorRush) return ChooseGroundVariant(player, original, distance, ref source, true);
#endif
            if (source is OpponentTactic.Baseline or OpponentTactic.ThrustAgainstRetreat or OpponentTactic.BlinkAgainstRetreat &&
                original.PlanId == 0 && !original.ReplaysStyle && CanStepIn(player, distance))
            {
                source = OpponentTactic.ExpectRush;
                return ReplyFist;
            }
            return ChooseGroundVariant(player, original, distance, ref source, true);
        }

        private static OpponentIntent ReplyFist =>
            new(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: 0);

        // Only the decision to begin moving is earlier. Contact still uses the authored hit frames and reach.
        private bool CanStepIn(DuelFighter player, float distance) =>
            adaptToPlayer && !spectating && MissReplies.ConsecutiveRush >= 3 && MissReplies.CanPredict &&
            player.CanAct && player.Phase == FighterPhase.Ready && !player.IsAirborne && !fighter.IsAirborne &&
            fighter.StyleCount == 4 && AttackAsset(ReplyFist) != null && distance <= DuelMissReplies.StepInRange &&
            !Tactics.CanUseStyle && armedRoute.PlanId == 0;

        private OpponentIntent ChooseGroundVariant(DuelFighter player, OpponentIntent original, float distance,
            ref OpponentTactic source, bool allowRush)
        {
            if (!adaptToPlayer || spectating || source != OpponentTactic.Baseline || original.PlanId != 0 ||
                original.ReplaysStyle || original.Move != DuelTacticMove.GroundChain || !original.IsAttack ||
                fighter.StyleCount != 4 || player.IsAirborne || fighter.IsAirborne || !CanStrike(original, distance) ||
                armedRoute.PlanId != 0 || Tactics.CanUseStyle) return original;
            Vector3 away = Vector3.ProjectOnPlane(player.transform.position - fighter.transform.position, Vector3.up).normalized;
            float back = Vector3.Dot(away, player.ActualVelocity);
            float side = Mathf.Abs(Vector3.Dot(Vector3.Cross(Vector3.up, away), player.ActualVelocity));
            int index;
            OpponentTactic reason;
            if (player.Phase == FighterPhase.Guard)
            {
                var snap = fighter.Loadout.Styles[1]?.Ground;
                if (snap == null || player.Posture + snap.PressureOnGuard < player.CurrentMaxPosture) return original;
                (index, reason) = (1, OpponentTactic.PressureGuard);
            }
            else if (player.IsPostureBroken || player.Phase == FighterPhase.Recovery)
                (index, reason) = (0, OpponentTactic.FastOpening);
            else if (allowRush && MissReplies.CanPredict && player.CanAct &&
                CanStrike(new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: 0), distance))
                (index, reason) = (0, OpponentTactic.ExpectRush);
            else if (back >= 1.1f && back > side)
                (index, reason) = (3, OpponentTactic.CatchRetreat);
            else if (side >= 1.1f)
                (index, reason) = (2, OpponentTactic.CoverSide);
            else return original;
            var candidate = new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: index);
            if (!CanStrike(candidate, distance)) return original;
            source = reason;
            return candidate;
        }

        private OpponentIntent StyleAttack(DuelTacticMove move, float distance, DuelFighter launchTarget, bool requireRecovery = false)
        {
            int count = fighter.StyleCount;
            if (count == 0 || fighter.Loadout.StyleChains == null)
                return default;

            bool air = move == DuelTacticMove.AirChain;
            int start = air ? nextAirStyle : nextGroundStyle;
            var fallback = default(OpponentIntent);
            float farthest = float.NegativeInfinity;
            for (int offset = 0; offset < count; offset++)
            {
                int index = (start + offset) % count;
                var style = fighter.Loadout.Styles[index];
                var asset = air ? style?.Launch : style?.Ground;
                if (asset == null || (launchTarget != null &&
                    !(requireRecovery ? TargetRecoveryOpening(launchTarget, asset) : CanStartLaunch(launchTarget, asset))))
                    continue;
                var intent = new OpponentIntent(move, action: air ? DuelAction.AirOpener : DuelAction.Quick, styleIndex: index);
                float reach = StrikeLimit(asset);
                if (distance <= reach)
                    return intent;
                if (reach > farthest)
                {
                    farthest = reach;
                    fallback = intent;
                }
            }
            return fallback;
        }

        internal void ObserveTacticalStep(DuelFighter player, int step, float delta)
        {
            Vector3 separation = Vector3.ProjectOnPlane(player.transform.position - fighter.transform.position, Vector3.up);
            float distance = separation.magnitude;
            bool threat = Perception.Incoming(player, distance, out float untilHit);
            bool grounded = !fighter.IsAirborne && !player.IsAirborne && player.Phase != FighterPhase.Down;
            float readyIn = OwnReadyIn();
            float dodgeIn = Mathf.Max(footworkCooldown, Mathf.Min(readyIn, RecoveryCancelIn()));
            float attackIn = readyIn + wait;
            float circleIn = fighter.Move?.Space == ActionSpace.Ground
                ? Mathf.Min(readyIn, RecoveryCancelIn()) : readyIn;
            var launch = AttackAsset(Attack(DuelTacticMove.AirChain, distance));
            bool canLaunch = grounded && launch != null;
            float launchLimit = canLaunch ? StrikeLimit(launch) : 0f;
            launchGrace = Mathf.Max(0f, launchGrace - delta);
            if (canLaunch && distance <= launchLimit + .20f && TargetLaunchOpening(player, launch, 0f))
                launchGrace = .48f;
            if (!llmMode)
                return;
            var dodges = fighter.Loadout?.Dodges;
            bool slideClip = dodges?.Slide?.Length > 0 && dodges.Slide[0] != null;
            bool longClip = dodges?.Long?.Length > 3;
            bool defenseClip = dodges?.Fight?.Length > 0;
            var groundIntent = PlannedGround(distance);
            var groundChain = AttackAsset(groundIntent);
            bool predictedOpening = canLaunch && distance <= launchLimit + .36f && readyIn <= .95f &&
                CanPlanLaunch(player, launch, readyIn);
            string launchState = LaunchState(player, distance, threat, fighter.CanAct && player.Phase != FighterPhase.Down,
                predictedOpening);
            var windows = new DuelTacticalWindows
            {
                Distance = distance, Threat = threat, HitIn = untilHit, AttackIn = attackIn, DodgeIn = dodgeIn,
                LaunchState = launchState,
                SlideState = SlideState(player, distance, threat,
                    fighter.CanAct || fighter.Move?.CanCancelRecovery(fighter.ActionFrame) == true),
                SideStepIn = grounded && !threat && HasSideStep() && wait > .15f
                    ? dodgeIn : float.PositiveInfinity,
                CircleIn = grounded && !threat && wait > .1f ? circleIn : float.PositiveInfinity,
                GroundChainReach = grounded && !threat && groundChain != null ? StrikeLimit(groundChain) : 0f,
                Pursuit = grounded && !threat && distance > 2.55f && readyIn <= .65f,
                Approaches = DuelApproach.Options(distance, grounded, threat, readyIn, attackIn,
                    player.Phase == FighterPhase.Guard, fighter.CanIntercept(player)),
                Blink = grounded && !threat && readyIn <= .50f && attackIn <= .85f &&
                    fighter.CanBlinkAt(player, cooldownLead: .55f, rangeLead: .25f),
                Slide = grounded && !threat && slideClip && distance is > 2.50f and < 5.65f &&
                    readyIn <= .65f && footworkCooldown <= .5f,
                Defend = grounded && defenseClip && dodgeIn <= .58f && distance <= 2.3f,
                LongDodge = grounded && longClip && dodgeIn <= .4f && distance < 1.7f &&
                    (threat && Perception.Thrust || fighter.Posture > 55f),
                Launch = predictedOpening,
                LaunchNow = launchState == "ready"
            };
            bool airborne = fighter.IsAirborne;
            var style = airborne ? fighter.AirStyle : fighter.ActiveAttackStyle;
            var side = Side.x < 0f ? DuelAction.BranchLeft : DuelAction.BranchRight;
            if (style != null && fighter.ChooseStyleBranch(player, distance, side, float.PositiveInfinity, Perception.Timing,
                out _, out float remaining) != null)
            {
                string option = LlmTacticsPlanner.StyleBranchName(Array.IndexOf(fighter.Loadout.Styles, style), airborne);
                if (airborne)
                {
                    windows.AirBranch = option;
                    windows.NamedAirState = "ready";
                }
                else
                    windows.GroundBranch = option;
                windows.BranchRemaining = remaining;
            }
            if (grounded && distance <= 2.45f && attackIn <= 1.85f)
                windows.GroundBranch ??= LlmTacticsPlanner.StyleBranchName(groundIntent.StyleIndex, false);
            if (windows.Launch || windows.LaunchNow ||
                grounded && distance <= launchLimit + .38f && attackIn <= 1.55f &&
                player.Phase is FighterPhase.Windup or FighterPhase.Active or FighterPhase.Recovery or FighterPhase.Stagger)
                windows.AirBranch ??= LlmTacticsPlanner.StyleBranchName(
                    StyleAttack(DuelTacticMove.AirChain, distance, null).StyleIndex, true);
            if (windows.AirBranch != null && windows.NamedAirState == null)
            {
                int index = LlmTacticsPlanner.BranchStyle(windows.AirBranch, true);
                string blocked = RouteOpenerBlocker(player, distance, threat, untilHit,
                    fighter.CanAct && player.Phase != FighterPhase.Down, index, true, out _);
                var opener = fighter.Loadout.Styles[index]?.Launch;
                bool openingSoon = grounded && opener != null && distance <= StrikeLimit(opener) &&
                    readyIn <= .8f && CanPlanLaunch(player, opener, readyIn);
                windows.NamedAirState = blocked == null ? "ready" : openingSoon ? "wait_recovery" : blocked;
            }
            var fist = fighter.StyleCount == 4 ? AttackAsset(ReplyFist) : null;
            Tactics.BindReplies(spectating ? null : MissReplies, fist != null, fist != null ? StrikeLimit(fist) : 0f);
            Tactics.Mirror = Mirror;
            Tactics.ObserveFrame(step, delta, player, fighter, separation.normalized, windows, Model.Responses);
            if (fighter.Phase is FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Down)
                Tactics.ReviewStrategy(player, fighter, distance, threat, threat && untilHit <= .15f, step);
        }

        internal static bool IsLateral(DuelTacticMove move) => move is DuelTacticMove.Avoid or DuelTacticMove.Circle;

        internal static bool InLateralRange(DuelTacticMove move, float distance) =>
            move == DuelTacticMove.Avoid ? distance < 1.55f : distance is > 1.45f and < 2.5f;

        private bool HasSideStep()
        {
            var steps = fighter.Loadout?.Dodges;
            int index = Side.x > 0f ? 1 : 3;
            if (steps?.Step(index) != null) return true;
            var clips = steps?.Avoid;
            return clips?.Length > index && clips[index] != null;
        }

        private LateralWait CheckLateralWindow(DuelTacticMove move, DuelFighter player, float distance, bool threat, bool ready)
        {
            bool avoid = move == DuelTacticMove.Avoid;
            if (threat)
                return LateralWait.Threat;
            if (fighter.IsAirborne || player.IsAirborne || player.Phase == FighterPhase.Down || avoid && !HasSideStep() ||
                !ready && (fighter.Move?.CanCancelRecovery(fighter.ActionFrame) != true ||
                    !avoid && fighter.Move.Space != ActionSpace.Ground))
                return LateralWait.Committed;
            if (!InLateralRange(move, distance))
                return LateralWait.Spacing;
            if (wait <= (avoid ? .15f : .1f) || avoid && footworkCooldown > 0f)
                return LateralWait.Cooldown;
            return LateralWait.None;
        }

        private float OwnReadyIn()
        {
            if (fighter.CanAct)
                return 0f;
            return fighter.CurrentAction == null || fighter.Phase is FighterPhase.Broken or FighterPhase.Down
                ? float.PositiveInfinity : fighter.ActionTimeRemaining;
        }

        private float RecoveryCancelIn()
        {
            var move = fighter.Move;
            if (move == null || fighter.ActionFrame >= move.RecoveryCancelWindow.y)
                return float.PositiveInfinity;
            return Mathf.Max(0f, move.RecoveryCancelWindow.x - fighter.ActionFrame) / move.Rate;
        }

        private bool TargetLaunchOpening(DuelFighter player, DuelActionAsset launch, float attackIn)
        {
            if (launch == null || player.IsAirborne) return false;
            float impactIn = attackIn + (float)launch.HitStart / launch.Rate;
            return Perception.Timing.Opening(player.Phase, player.ActionVersion, attackIn, impactIn, false);
        }

        private bool TargetRecoveryOpening(DuelFighter player, DuelActionAsset attack)
        {
            if (attack == null || player.IsAirborne) return false;
            float impactIn = (float)attack.HitStart / attack.Rate;
            return Perception.Timing.Opening(player.Phase, player.ActionVersion, 0f, impactIn, true);
        }

        private bool CanStartLaunch(DuelFighter player, DuelActionAsset launch) =>
            TargetLaunchOpening(player, launch, 0f) || player.Phase == FighterPhase.Ready && launchGrace > 0f;

        private bool CanPlanLaunch(DuelFighter player, DuelActionAsset launch, float attackIn)
        {
            if (TargetLaunchOpening(player, launch, attackIn) ||
                player.Phase == FighterPhase.Ready && launchGrace > attackIn)
                return true;
            var attack = player.Move;
            if (attack == null || !Perception.Recognized || player.Phase is not (FighterPhase.Windup or FighterPhase.Active))
                return false;
            // Only offer a potential punish. Execution rechecks an actual recovery opening.
            return attackIn <= .8f && launch != null && player.Phase == FighterPhase.Active;
        }

        private string LaunchState(DuelFighter player, float distance, bool threat, bool ready, bool predictedOpening = false)
        {
            if (fighter.IsAirborne || player.IsAirborne)
                return "waiting_for_grounded_ready";
            if (threat)
                return "incoming_threat";
            if (!ready)
                return predictedOpening ? "wait_recovery" : "attack_gate";
            var opener = StyleAttack(DuelTacticMove.AirChain, distance, player, requireRecovery: true);
            if (!opener.IsAttack)
                return predictedOpening ? "wait_recovery" : "no_launch_opening";
            return CanStrike(opener, distance) ? "ready" : "out_of_reach";
        }

        private string SlideState(DuelFighter player, float distance, bool threat, bool canReact)
        {
            if (fighter.IsAirborne)
                return "waiting_for_grounded_ready";
            if (threat)
                return "incoming_threat";
            if (!canReact || player.Phase == FighterPhase.Down)
                return "fighter_committed";
            if (fighter.Loadout?.Dodges?.Slide is not { Length: > 0 } clips || clips[0] == null)
                return "slide_clip_unavailable";
            if (distance < TacticalSlideMin || distance >= TacticalSlideMax)
                return "out_of_reach";
            if (footworkCooldown > 0f)
                return "footwork_cooldown";
            return fighter.Sprinting ? "ready" : "needs_sprint";
        }

        private OpponentIntent PlannedGround(float distance)
        {
            if (mirror.Personality?.Stable == true && CopyOpeners && Imitation.Favorite.Asset != null)
            {
                var learned = MatchingProbe(Imitation.Favorite.Asset);
                if (learned.Move == DuelTacticMove.GroundChain && CanStrike(learned, distance)) return learned;
            }
            return Attack(DuelTacticMove.GroundChain, distance);
        }

        private OpponentIntent PlannedMove(DuelTacticMove move, DuelFighter player, float distance, bool threat, float untilHit)
        {
            if (move == DuelTacticMove.Chase && Tactics.CanUseReply && !threat && !player.IsAirborne &&
                fighter.StyleCount == 4 && !CanStrike(ReplyFist, distance) && !CanStepIn(player, distance) &&
                Array.IndexOf(Tactics.StrategyBranches, LlmTacticsPlanner.ReplyBranch) >= 0)
                return new OpponentIntent(move, Vector2.up * .7f, gait: DuelGait.Run);
            if (move == DuelTacticMove.Chase && !threat && distance >= TacticalSlideMin && distance < TacticalSlideMax &&
                Array.IndexOf(Tactics.StrategyBranches, "slide_intercept") >= 0)
            {
                // Preserve chase as the run-up even if it was listed ahead of slide.
                if (fighter.Sprinting && footworkCooldown <= 0f)
                    return default;
                return new OpponentIntent(move, Vector2.up, gait: DuelGait.Sprint);
            }
            DuelTacticMove probe = Tactics.StrategyGoal switch
            {
                "test_stillness" => DuelTacticMove.FastStrike,
                "press_stillness" => DuelTacticMove.GroundChain,
                "test_timing" => DuelTacticMove.DelayedStrike,
                _ => DuelTacticMove.None
            };
            if (probe != DuelTacticMove.None && !player.CanAct)
                return default;
            if (move == DuelTacticMove.DelayedStrike && probe == move)
                return Attack(move);
            if (move == DuelTacticMove.Chase && probe != DuelTacticMove.None && !threat && !CanStrike(Attack(probe), distance))
                return new OpponentIntent(move, Vector2.up * .7f, gait: distance > 2.6f ? DuelGait.Run : DuelGait.Walk);
            if (move == DuelTacticMove.GroundChain && !player.IsAirborne)
                return PlannedGround(distance);
            return ForMove(move, player, distance, threat, untilHit);
        }

        private OpponentIntent ForMove(DuelTacticMove move, DuelFighter player, float distance, bool threat, float untilHit)
        {
            if (move == DuelTacticMove.BlinkStrike)
                return !threat && fighter.CanIntercept(player) ? Attack(move) : default;
            var attack = Attack(move, distance, move == DuelTacticMove.AirChain ? player : null);
            if (attack.IsAttack && !player.IsAirborne &&
                (move != DuelTacticMove.DelayedStrike || player.Phase == FighterPhase.Guard || Tactics.HasRecentGuard(OpponentModel.Band(distance))))
                return attack;

            return move switch
            {
                DuelTacticMove.FightAvoid when threat && untilHit is > .15f and <= .40f && footworkCooldown <= 0f =>
                    new(move, Side, DuelAction.Dodge),
                DuelTacticMove.Dodge when threat && player.Move.IsThrust && distance < 1.65f &&
                    untilHit is > .15f and <= .32f && footworkCooldown <= 0f =>
                    new(move, (Side + Vector2.down).normalized, DuelAction.Dodge),
                DuelTacticMove.Slide when !threat && fighter.Sprinting && footworkCooldown <= 0f &&
                    distance >= TacticalSlideMin && distance < TacticalSlideMax =>
                    new(move, Vector2.up, DuelAction.Dodge, DuelGait.Sprint),
                DuelTacticMove.Chase when !threat && distance > 2.55f =>
                    new(move, Vector2.up, gait: distance > 3.25f ? DuelGait.Sprint : DuelGait.Run),
                _ => default
            };
        }

        private OpponentIntent React(DuelFighter player, float distance, float untilHit)
        {
            if (lastReactedVersion == player.ActionVersion)
                return fighter.Phase == FighterPhase.Guard && !player.Move.IsThrust
                    ? new OpponentIntent(DuelTacticMove.Guard, Side * .20f) : default;

            if (untilHit > .15f)
                return new OpponentIntent(DuelTacticMove.Circle, Side * .52f, gait: DuelGait.Run);

#if UNITY_EDITOR
            if (ChainTrial >= 0 && ChainTrial != 1 && footworkCooldown <= 0f &&
                mirror.Personality?.ReadChain(player, fighter) == true)
            {
                if (ChainTrial >= 7 && untilHit > .08f && fighter.CanAct)
                    return new OpponentIntent(DuelTacticMove.Guard);
                lastReactedVersion = player.ActionVersion;
                reads++;
                if (ChainTrial == 0)
                    return fighter.CanAct && fighter.Posture + player.Move.PressureOnGuard < fighter.CurrentMaxPosture * .75f
                        ? new OpponentIntent(DuelTacticMove.Guard)
                        : new OpponentIntent(DuelTacticMove.Dodge, (Side + Vector2.down).normalized, DuelAction.Dodge);
                int variant = (ChainTrial - 2) % 5;
                var direction = variant is 0 or 2 ? Vector2.down : variant == 4 ? Side : (Side + Vector2.down).normalized;
                return new OpponentIntent(variant < 2 ? DuelTacticMove.FightAvoid : DuelTacticMove.Dodge,
                    direction, DuelAction.Dodge);
            }
#endif
            lastReactedVersion = player.ActionVersion;
            reads++;
            if (ReadEvasion(player, distance, out var evasion)) return evasion;
            if (footworkCooldown <= 0f &&
#if UNITY_EDITOR
                ChainTrial != 1 &&
#endif
                mirror.Personality?.ReadChain(player, fighter) == true)
                return new OpponentIntent(DuelTacticMove.Dodge, Side, DuelAction.Dodge);
            if (footworkCooldown <= 0f && player.Move.IsThrust && distance < 1.6f)
                return new OpponentIntent(DuelTacticMove.Dodge, (Side + Vector2.down).normalized, DuelAction.Dodge);
            if (footworkCooldown <= 0f && (player.Move.IsThrust || reads % 3 != 0 || fighter.Posture > 55f))
                return new OpponentIntent(DuelTacticMove.FightAvoid, Side, DuelAction.Dodge);
            return player.Move.IsThrust ? new OpponentIntent(DuelTacticMove.Circle, Side, gait: DuelGait.Run)
                : new OpponentIntent(DuelTacticMove.Guard, Side * .20f);
        }

        private DuelSlideSource ApproachSlide(bool backingAway, HabitEstimate retreat)
        {
            if (spectating) return backingAway ? DuelSlideSource.Retreat : DuelSlideSource.None;
            if (Imitating)
            {
                if (!Imitation.CanSlide) return DuelSlideSource.None;
                if (SlideRule != DuelSlideRule.Original)
                {
                    if (!backingAway || retreatPressure < .20f || lastSlideCount == Model.EligibleCount)
                        return DuelSlideSource.None;
                }
                pendingSlide = Imitation.Slides;
                pendingSlideStep = Imitation.SlideStep;
                return DuelSlideSource.Imitation;
            }
            if (SlideRule == DuelSlideRule.Original) return DuelSlideSource.Approach;
            if (!backingAway || (SlideRule != DuelSlideRule.Pursuit && lastSlideCount == Model.EligibleCount))
                return DuelSlideSource.None;
            if (retreatPressure >= .20f) return DuelSlideSource.Retreat;
            // Cite history only when the short-term signal alone could not have allowed this slide.
            return SlideRule == DuelSlideRule.Habit && adaptToPlayer && retreat.Weight > 0f
                ? DuelSlideSource.Habit : DuelSlideSource.None;
        }

        private OpponentIntent Approach(float distance, bool threat, float input, bool canSlide)
        {
            if (canSlide && !threat && footworkCooldown <= 0f && fighter.Sprinting && distance is > 3.25f and < 4.7f)
                return new OpponentIntent(DuelTacticMove.Slide, Vector2.up, DuelAction.Dodge, DuelGait.Sprint);
            return new OpponentIntent(DuelTacticMove.Chase, Vector2.up * input,
                gait: distance > 3.35f ? DuelGait.Sprint : distance > 2.1f ? DuelGait.Run : DuelGait.Walk);
        }

        private OpponentIntent RecoverSpacing(float distance, bool threat, DuelBehaviorNode node)
        {
            float input = Mathf.Clamp01(node.MoveInput);
            if (sparringStyle == DuelSparringStyle.Pressure && !threat)
                return distance > 1.3f ? new OpponentIntent(DuelTacticMove.Chase, Vector2.up, gait: DuelGait.Run) : default;
            // A recovery can leave only 60–80 ms before our next opening.
            // Stand through that beat instead of starting a run we cannot finish.
            // Preserve an ongoing stride and any actual evasive response.
            if (Imitating && !threat && !fighter.WantsMovement && wait <= steering.MinSideStep) return default;
            // Regaining space is ordinary footwork. A dodge must come from
            // a reaction, a committed prediction or a deliberate tactic.
            Vector2 movement = distance < node.NearDistance ? (Side * .7f + Vector2.down).normalized : Side;
            if (!threat && mirror.Personality is { Side: not 0 } profile)
                movement.x = Mathf.Abs(movement.x) * profile.Side;
            return new OpponentIntent(DuelTacticMove.Circle, movement * input, gait: DuelGait.Run);
        }

        private float StrikeCooldown()
        {
            if (behaviorTree != null)
                foreach (DuelBehaviorNode node in behaviorTree.Nodes)
                    if (node.Enabled && node.Type == DuelBehavior.Strike)
                        return SparringCooldown(node.Cooldown);
            return SparringCooldown(pauseBetweenMoves);
        }

        private float SparringCooldown(float seconds) => Mathf.Max(0f, seconds) *
            (Pressing ? .37f : sparringStyle == DuelSparringStyle.Pressure ? .55f : sparringStyle == DuelSparringStyle.Retreat ? 1.3f : 1f);

        private DuelActionAsset AttackAsset(OpponentIntent intent) => intent.Move switch
        {
            DuelTacticMove.GroundChain when intent.StyleIndex >= 0 => fighter.Loadout.Styles[intent.StyleIndex]?.Ground,
            DuelTacticMove.AirChain when intent.StyleIndex >= 0 => fighter.Loadout.Styles[intent.StyleIndex]?.Launch,
            _ when intent.IsAttack => fighter.GetMove(intent.Action),
            _ => null
        };

        private bool CanStrike(OpponentIntent intent, float distance)
        {
            DuelActionAsset move = AttackAsset(intent);
            if (move?.Action == DuelAction.BlinkStrike)
                return distance >= move.Blink.MinRange && distance <= move.Blink.MaxRange;
            return move != null && distance <= StrikeLimit(move);
        }

        private float StrikeLimit(DuelActionAsset move) =>
            move.Reach - (behaviorTree != null ? behaviorTree.AttackRangeMargin : .15f);

        private static string ClipName(DuelActionAsset move) =>
            move?.Motions.Count > 0 && move.Motions[0].Clip != null ? move.Motions[0].Clip.name : move?.name;
    }
}
