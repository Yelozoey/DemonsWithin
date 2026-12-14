using System;
using UnityEngine;

namespace DemonsWithin
{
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

        public OpponentIntent(DuelTacticMove move, Vector2 movement = default, DuelAction action = DuelAction.None,
            DuelGait gait = DuelGait.Walk, int styleIndex = -1, int planId = 0, string planTactic = null,
            bool replaysStyle = false, DuelActionAsset branchTarget = null, string branchReason = null,
            float branchDistance = 0f, float branchWindow = 0f)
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
        }

        public bool Guard => Move == DuelTacticMove.Guard;
        public bool LongDodge => Move == DuelTacticMove.Dodge;
        public bool UsesStyle => Move is DuelTacticMove.GroundChain or DuelTacticMove.AirChain;
        public bool IsAttack => Action is DuelAction.Quick or DuelAction.Delayed or DuelAction.Thrust or
            DuelAction.AirOpener or DuelAction.BlinkStrike;

        public OpponentIntent WithPlan(int id, string tactic) =>
            new(Move, Movement, Action, Gait, StyleIndex, id, tactic, ReplaysStyle,
                BranchTarget, BranchReason, BranchDistance, BranchWindow);
    }

    public sealed class DuelOpponent : MonoBehaviour
    {
        internal const float TacticalSlideMin = 2.8f;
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
        private float wait, footworkCooldown, launchGrace, retreatPressure;
        private bool llmMode, avoidedBetweenAttacks;
        private OpponentChoice pendingChoice;
        private DuelSparringStyle sparringStyle;
        private bool spectating;

        public OpponentModel Model { get; } = new();
        public LlmTacticsPlanner Tactics { get; } = new();
        public OpponentChoice LastChoice { get; private set; }
        internal DuelTacticMove LiveMove { get; private set; }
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
            llmMode = false;
            adaptToPlayer = !adaptToPlayer;
            Tactics.SetActive(false, 0);
        }

        public void CycleMode(int step)
        {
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
            LiveTree = default;
            Decision = null;
            attackCount = nextGroundStyle = nextAirStyle = evasions = reads = 0;
            lastReactedVersion = -1;
            avoidedBetweenAttacks = false;
            footworkCooldown = launchGrace = retreatPressure = 0f;
            wait = StrikeCooldown();
            LastChoice = pendingChoice = default;
            LiveMove = DuelTacticMove.None;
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
        internal Func<int, DuelActionAsset, DuelActionAsset, DuelActionAsset, DuelTacticMove?> ExperimentChoice;
#endif
        internal OpponentIntent Decide(DuelFighter player, float delta, int step)
        {
            pendingChoice = default;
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
            bool threat = Incoming(player, distance, out float untilHit);
            LiveTree = new TreeView { Step = step, Distance = distance, Wait = wait, Threat = threat, Ready = ready };
            if (TraceEnabled)
            {
                var retreatSample = Model.RetreatAt(band);
                var earlySample = Model.EarlyParryAt(band);
                Decision = new DuelRecording.Decision
                {
                    step = step, mode = ModeName, distance = distance, ready = ready, threat = threat,
                    wait = wait, footwork = footworkCooldown, pressure = retreatPressure,
                    hitIn = float.IsFinite(untilHit) ? untilHit : -1f, eligible = Model.EligibleCount,
                    retreatP = retreatSample.Probability, retreatN = retreatSample.Evidence,
                    parryP = earlySample.Probability, parryN = earlySample.Evidence,
                    player = new DuelRecording.Body(player), demon = new DuelRecording.Body(fighter)
                };
            }
#if UNITY_EDITOR
            if (ExperimentMove is DuelTacticMove forced)
                return ForMove(forced, player, distance, threat, untilHit);
#endif
            bool imminent = threat && untilHit <= .15f;
            bool canReact = fighter.CanAct || fighter.Move?.CanCancelRecovery(fighter.ActionFrame) == true;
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
                    if (selectedTactic == "slide_intercept")
                        Tactics.NoteActionCheck(step, selectedTactic, SlideState(player, distance, threat, canReact));
                    else if (selectedTactic == "launch_recovery")
                        Tactics.NoteActionCheck(step, selectedTactic, LaunchState(player, distance, threat, ready));
                }
                if (armedRoute.PlanId != 0 && armedRoute.PlanId != Tactics.RoutePlanId)
                    armedRoute = default;
                // The low-level threat reaction always has first refusal on imminent contact.
                if (!fighter.IsAirborne && canReact && imminent)
                {
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        if (!nodes[i].Enabled || nodes[i].Type != DuelBehavior.ReadThreat)
                            continue;
                        var urgent = React(player, distance, untilHit);
                        if (urgent.Move == DuelTacticMove.None)
                            break;
                        ActiveNode = i;
                        trace[i] = DuelNodeState.Running;
                        Tactics.Interrupt("Emergency defense", step);
                        CloseArmedRoute(step, "emergency_defense");
                        return urgent;
                    }
                }
            }

            if (!imminent && ChooseBranch(player, distance, step) is { BranchTarget: not null } branch &&
                (!threat || untilHit > .25f || branch.PlanId != 0))
                return branch;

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
                    if (IsLateral(move))
                    {
                        var blocked = CheckLateralWindow(move, player, distance, threat, ready);
                        if (blocked == LateralWait.None)
                        {
                            if (fighter.Move?.Space == ActionSpace.Ground)
                            {
                                var check = fighter.TimeGroundContinuation(player, distance, out var followup);
                                Tactics.NoteGroundContinuation(step, fighter.ActionVersion, fighter.Move.name, tactic, check);
                                if (check.Result is DuelFighter.ContinuationResult.Ready or DuelFighter.ContinuationResult.BufferedBranchReady)
                                    return new OpponentIntent(LiveMove, action: followup);
                            }
                            var sidestep = move == DuelTacticMove.Avoid
                                ? new OpponentIntent(move, Side, DuelAction.Dodge)
                                : new OpponentIntent(move, Side * .85f, gait: DuelGait.Run);
                            return sidestep.WithPlan(planId, tactic);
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
                retreatPressure >= .20f && player.Phase != FighterPhase.Guard && fighter.CanBlinkAt(player))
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

            LiveTree.Candidate = attack.Move;
            LiveTree.InRange = CanStrike(attack, distance);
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
                        intent = React(player, distance, untilHit);
                        if (intent.Move != DuelTacticMove.None)
                            state = DuelNodeState.Running;
                        break;
                    case DuelBehavior.FinishCommitted when !ready:
                        state = DuelNodeState.Running;
                        break;
                    case DuelBehavior.Approach when ready && !LiveTree.InRange:
                        intent = Approach(distance, threat, Mathf.Clamp01(node.MoveInput), !spectating || backingAway);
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
            var link = fighter.ChooseStyleBranch(player, distance, input, float.PositiveInfinity, out _, out float window);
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
            LiveTree.Intent = intent.Move;
            LiveTree.Started = startedAction;
            LiveTree.Consumed = consumed;
            if (intent.BranchTarget != null && (consumed || startedAction))
            {
                pendingBranch = intent;
                selection = DescribeBranch(intent, step, "selected");
            }
            bool branchStarted = startedAction && pendingBranch.BranchTarget != null && pendingBranch.BranchTarget == fighter.Move;
            OpponentIntent branch = branchStarted ? pendingBranch : default;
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
            bool executed = intent.IsAttack || intent.Action != DuelAction.None ? startedAction && consumed :
                intent.Guard ? fighter.Phase == FighterPhase.Guard : stepped;

            if (startedAction && fighter.Move != null)
            {
                LastChoice = pendingChoice.Chosen != DuelAction.None && AttackAsset(intent) == fighter.Move ? pendingChoice :
                    new OpponentChoice(fighter.Move.Action, DuelAction.None,
                        branch.PlanId != 0 ? OpponentTactic.LlmPlan : OpponentTactic.Baseline,
                        default, default, adaptToPlayer, false, branch.PlanId, branch.PlanTactic, chosenClip: ClipName(fighter.Move));
                // A buffered continuation can start on a step with no new input.
                executed = true;
            }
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
            bool continuation = startedAction && fighter.Move != null && fighter.ComboLength > 1 &&
                pendingChoice.Chosen == DuelAction.None;
            if (continuation && LiveMove == DuelTacticMove.BlinkStrike && fighter.ActiveAttackStyle is DuelStyle blinkStyle)
                nextGroundStyle = (Array.IndexOf(fighter.Loadout.Styles, blinkStyle) + 1) % fighter.StyleCount;
            if (continuation || startedAction && fighter.Move != null && actual == DuelTacticMove.None)
                actual = fighter.Move.Space != ActionSpace.Ground ? DuelTacticMove.AirChain :
                    continuation ? DuelTacticMove.GroundChain : DuelTacticMove.FastStrike;
            if (actual != DuelTacticMove.None)
                LiveMove = actual;
            if (startedAction && fighter.Phase == FighterPhase.Dodge)
            {
                footworkCooldown = .95f;
                evasions++;
                avoidedBetweenAttacks |= actual == DuelTacticMove.Avoid;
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
            if (intent.IsAttack && pendingChoice.Chosen != DuelAction.None)
            {
                attackCount++;
                avoidedBetweenAttacks = false;
            }
            if (startedAction && fighter.Move?.Action == DuelAction.BlinkStrike)
                retreatPressure = 0f;
            string tactic = LlmTacticsPlanner.TacticName(actual);
            if (tactic == null)
                return default;

            int planId = actual == intent.Move && (!intent.IsAttack || LastChoice.PlanId == intent.PlanId) ? intent.PlanId : 0;
            if (branchStarted)
                planId = branch.PlanId;
            if (!startedAction && CurrentBehavior.move == tactic &&
                (planId == 0 || CurrentBehavior.planId == planId))
                return default;

            if (startedAction && fighter.Move != null && !continuation)
                chainPlanId = planId;
            CurrentBehavior = new DuelBehaviorExecution
            {
                step = step, move = tactic, source = planId != 0 ? "LLM" : "Local",
                planId = planId, parentPlanId = continuation ? chainPlanId : 0,
                segment = fighter.Move != null ? fighter.ComboLength : 0,
                clip = startedAction ? ClipName(fighter.CurrentAction) : null, gait = fighter.Gait.ToString(),
                style = startedAction ? fighter.ActiveAttackStyle?.Name : null
            };
            if (branchStarted)
            {
                var execution = DescribeBranch(branch, step, "started");
                execution.parentPlanId = chainPlanId;
                execution.segment = fighter.ComboLength;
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
            clip = ClipName(branch.BranchTarget), branchState = state, branchInput = DuelCombo.InputLabel(branch.Action),
            reason = branch.BranchReason, distance = branch.BranchDistance, windowSeconds = branch.BranchWindow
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

        private OpponentIntent MatchingProbe(DuelActionAsset focus)
        {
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
            bool threat = Incoming(player, distance, out float untilHit);
            bool grounded = !fighter.IsAirborne && !player.IsAirborne && player.Phase != FighterPhase.Down;
            float readyIn = ReadyIn(fighter);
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
            var groundChain = AttackAsset(Attack(DuelTacticMove.GroundChain, distance));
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
                SideStepIn = grounded && !threat && HasSideStep() && !fighter.HasDirectionalDodgeThreat(player) && wait > .15f
                    ? dodgeIn : float.PositiveInfinity,
                CircleIn = grounded && !threat && wait > .1f ? circleIn : float.PositiveInfinity,
                GroundChainReach = grounded && !threat && groundChain != null ? StrikeLimit(groundChain) : 0f,
                Pursuit = grounded && !threat && distance > 2.55f && readyIn <= .65f,
                Blink = grounded && !threat && readyIn <= .50f && attackIn <= .85f &&
                    fighter.CanBlinkAt(player, cooldownLead: .55f, rangeLead: .25f),
                Slide = grounded && !threat && slideClip && distance is > 2.50f and < 5.65f &&
                    readyIn <= .65f && footworkCooldown <= .5f,
                Defend = grounded && defenseClip && dodgeIn <= .58f && distance <= 2.3f,
                LongDodge = grounded && longClip && dodgeIn <= .4f && distance < 1.7f &&
                    (player.Move?.IsThrust == true || fighter.Posture > 55f),
                Launch = predictedOpening,
                LaunchNow = launchState == "ready"
            };
            bool airborne = fighter.IsAirborne;
            var style = airborne ? fighter.AirStyle : fighter.ActiveAttackStyle;
            var side = Side.x < 0f ? DuelAction.BranchLeft : DuelAction.BranchRight;
            if (style != null && fighter.ChooseStyleBranch(player, distance, side, float.PositiveInfinity,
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
                windows.GroundBranch ??= LlmTacticsPlanner.StyleBranchName(
                    StyleAttack(DuelTacticMove.GroundChain, distance, null).StyleIndex, false);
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
            Tactics.ObserveFrame(step, delta, player, fighter, separation.normalized, windows, Model.Responses);
            if (fighter.Phase is FighterPhase.Stagger or FighterPhase.Broken or FighterPhase.Down)
                Tactics.ReviewStrategy(player, fighter, distance, threat, threat && untilHit <= .15f, step);
        }

        internal static bool IsLateral(DuelTacticMove move) => move is DuelTacticMove.Avoid or DuelTacticMove.Circle;

        internal static bool InLateralRange(DuelTacticMove move, float distance) =>
            move == DuelTacticMove.Avoid ? distance < 1.55f : distance is > 1.45f and < 2.5f;

        private bool HasSideStep()
        {
            var clips = fighter.Loadout?.Dodges?.Avoid;
            int index = Side.x > 0f ? 1 : 3;
            return clips?.Length > index && clips[index] != null;
        }

        private LateralWait CheckLateralWindow(DuelTacticMove move, DuelFighter player, float distance, bool threat, bool ready)
        {
            bool avoid = move == DuelTacticMove.Avoid;
            if (threat || avoid && fighter.HasDirectionalDodgeThreat(player))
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

        private static float ReadyIn(DuelFighter subject)
        {
            if (subject.CanAct)
                return 0f;
            var action = subject.CurrentAction;
            return action == null || subject.Phase is FighterPhase.Broken or FighterPhase.Down
                ? float.PositiveInfinity : subject.ActionTimeRemaining;
        }

        private float RecoveryCancelIn()
        {
            var move = fighter.Move;
            if (move == null || fighter.ActionFrame >= move.RecoveryCancelWindow.y)
                return float.PositiveInfinity;
            return Mathf.Max(0f, move.RecoveryCancelWindow.x - fighter.ActionFrame) / move.Rate;
        }

        private static bool TargetLaunchOpening(DuelFighter player, DuelActionAsset launch, float attackIn)
        {
            var move = player.CurrentAction;
            float impactIn = attackIn + (float)launch.HitStart / launch.Rate;
            if (player.IsPostureBroken)
                return impactIn <= .55f;
            if (move == null)
                return false;
            float untilReady = ReadyIn(player);
            if (player.Phase == FighterPhase.Dodge)
            {
                float untilVulnerable = (move.DefenseEnd - player.ActionFrame) / move.Rate;
                return untilVulnerable <= impactIn - .035f && untilReady >= attackIn + .05f;
            }
            return player.Phase is FighterPhase.Recovery or FighterPhase.Stagger &&
                untilReady >= impactIn + .045f;
        }

        private static bool TargetRecoveryOpening(DuelFighter player, DuelActionAsset attack)
        {
            if (attack == null)
                return false;
            float impactIn = (float)attack.HitStart / attack.Rate;
            if (player.IsPostureBroken)
                return impactIn <= .55f;
            // A punish must still reach contact before the target can act again.
            return ReadyIn(player) >= impactIn + .045f && TargetLaunchOpening(player, attack, 0f);
        }

        private bool CanStartLaunch(DuelFighter player, DuelActionAsset launch) =>
            TargetLaunchOpening(player, launch, 0f) || player.Phase == FighterPhase.Ready && launchGrace > 0f;

        private bool CanPlanLaunch(DuelFighter player, DuelActionAsset launch, float attackIn)
        {
            if (TargetLaunchOpening(player, launch, attackIn) ||
                player.Phase == FighterPhase.Ready && launchGrace > attackIn)
                return true;
            var attack = player.Move;
            if (attack == null || player.Phase is not (FighterPhase.Windup or FighterPhase.Active))
                return false;
            float afterContact = (attack.LastHitEnd - player.ActionFrame) / attack.Rate + .04f;
            float openingIn = Mathf.Max(attackIn, afterContact);
            return openingIn <= .8f && ReadyIn(player) >= openingIn + (float)launch.HitStart / launch.Rate + .08f;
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

        private OpponentIntent PlannedMove(DuelTacticMove move, DuelFighter player, float distance, bool threat, float untilHit)
        {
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
            return ForMove(move, player, distance, threat, untilHit);
        }

        private OpponentIntent ForMove(DuelTacticMove move, DuelFighter player, float distance, bool threat, float untilHit)
        {
            if (move == DuelTacticMove.BlinkStrike)
                return !threat && player.Phase != FighterPhase.Guard && fighter.CanBlinkAt(player) ? Attack(move) : default;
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

            lastReactedVersion = player.ActionVersion;
            reads++;
            if (footworkCooldown <= 0f && player.Move.IsThrust && distance < 1.6f)
                return new OpponentIntent(DuelTacticMove.Dodge, (Side + Vector2.down).normalized, DuelAction.Dodge);
            if (footworkCooldown <= 0f && (player.Move.IsThrust || reads % 3 != 0 || fighter.Posture > 55f))
                return new OpponentIntent(DuelTacticMove.FightAvoid, Side, DuelAction.Dodge);
            return player.Move.IsThrust ? new OpponentIntent(DuelTacticMove.Circle, Side, gait: DuelGait.Run)
                : new OpponentIntent(DuelTacticMove.Guard, Side * .20f);
        }

        private static bool Incoming(DuelFighter player, float distance, out float untilHit)
        {
            var move = player.Move;
            untilHit = player.SecondsUntilStrike;
            return move != null && !float.IsPositiveInfinity(untilHit) && distance <= move.Reach + .32f && untilHit >= -.10f;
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
            if (!threat && !avoidedBetweenAttacks && footworkCooldown <= 0f &&
                distance < node.NearDistance && attackCount % 3 == 2 && wait > .22f)
                return new OpponentIntent(DuelTacticMove.Avoid, Side, DuelAction.Dodge);
            Vector2 movement = distance < node.NearDistance ? (Side * .7f + Vector2.down).normalized : Side;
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
            (sparringStyle == DuelSparringStyle.Pressure ? .55f : sparringStyle == DuelSparringStyle.Retreat ? 1.3f : 1f);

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
