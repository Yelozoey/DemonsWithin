using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    [RequireComponent(typeof(CharacterController))]
    public sealed partial class DuelFighter : MonoBehaviour
    {
        private const float FrameTolerance = .0001f;
        private const float AttackRootHeightScale = 2f;
        private const float BufferedBranchStartLimit = 6f / 60f;
        private const float BufferedBranchHorizon = 24f / 60f;
        private const float BufferedBranchLateralLead = 3f / 60f;
        [SerializeField, Min(1)] private int maxHealth = 300;
        [SerializeField, Min(0.1f)] private float moveSpeed = 3.3f;
        [SerializeField, Min(0.1f)] private float runSpeed = 6.2f;
        [SerializeField, Min(0.1f)] private float sprintSpeed = 8.2f;
        [SerializeField, Min(1)] private float turnSpeed = 820f;
        [SerializeField, Min(0.1f)] private float walkAcceleration = 20f;
        [SerializeField, Min(0.1f)] private float runAcceleration = 27f;
        [SerializeField, Min(0.1f)] private float braking = 34f;
        [SerializeField, Min(0.1f)] private float reversalAcceleration = 40f;
        [SerializeField] private DuelLoadout loadout;

        private DuelMatchRules roundRules = DuelMatchRules.Default;
        private CharacterController motor;
        private Vector3 velocity;
        private Vector3 dodgeDirection;
        private float dodgeFacingOffset;
        private Vector3 pendingRootDisplacement;
        private Vector3 defeatDirection;
        private float defeatTravel;
        private float pendingRootYaw;
        private Vector3 strideHeading;
        private float strideSpeed;
        private int strideVersion = -1, strideFrame;
        private DuelGait strideGait;
        internal float RequestedSpeed => velocity.magnitude;
        internal bool UsedStride { get; private set; }

        // Animancer evaluates per rendered frame. Transfer speed, not a displacement
        // per tick, so multiple physics steps never consume the same full stride.
        internal void SampleStride(float metres, float seconds)
        {
            if (seconds <= 0f || !WantsMovement || CurrentAction != null || IsAirborne) return;
            strideVersion = ActionVersion;
            strideFrame = Time.frameCount;
            strideHeading = velocity.normalized;
            strideSpeed = metres / seconds;
            strideGait = Gait;
        }
        private Pose previousPose;
        private float warpRemaining;
        private float warpYawRemaining;
        private DuelFighter lockedTravelTarget;
        private float lockedTravelStop;
        private int strikeIndex;
        private StrikeResult strikeResult;
        private float lastHitFrame;
        private float strikeStepStart;
        private float actionTime;
        private int actionLengthOverride;
        private DuelAction comboInput;
        private int comboInputFrame;
        private Vector2 comboOpenerDirection;
        private int styleIndex;
        private bool styleChain;
        private LucyCombatEntry lucyDodge, lucyHit, lucyKnockout, lucyGuard;
        private readonly Dictionary<int, LocomotionClips> lucyFootwork = new();

        public DuelLoadout Loadout { get; private set; }
        public int Health { get; private set; }
        public int MaxHealth => roundRules.MaxHealth(maxHealth);
        public FighterPhase Phase { get; private set; }
        public DuelActionAsset CurrentAction { get; private set; }
        public DuelActionAsset Move => CurrentAction != null && CurrentAction.Attack ? CurrentAction : null;
        internal bool IsGroundOpener => ComboLength == 1 && Move != null &&
            Move.Space != ActionSpace.Air && Move.Action != DuelAction.AirDive;
        internal int LastResolvedStrikeIndex => Mathf.Max(0, strikeIndex - 1);
        internal float SecondsUntilStrike
        {
            get
            {
                var attack = Move;
                if (attack == null)
                    return float.PositiveInfinity;
                for (int i = strikeIndex; i < attack.StrikeCount; i++)
                {
                    Vector2Int window = attack.StrikeWindow(i);
                    if (window.x < window.y && ActionFrame + FrameTolerance < window.y)
                        return (window.x - ActionFrame) / attack.Rate;
                }
                return float.PositiveInfinity;
            }
        }
        public float ActionFrame
        {
            get
            {
                DuelActionAsset action = CurrentAction;
                if (action == null)
                    return 0;
                float frame = actionTime * action.Rate;
                int length = ActionLength;
                return frame >= length - FrameTolerance ? length : frame;
            }
        }
        private int ActionLength => actionLengthOverride > 0 ? actionLengthOverride : CurrentAction?.Length ?? 0;
        internal float ActionTimeRemaining => CurrentAction == null ? 0f :
            Mathf.Max(0f, ActionLength - ActionFrame) / CurrentAction.Rate;

        internal float SecondsUntilCanDefend
        {
            get
            {
                if (CanAct)
                    return 0f;
                if (Phase == FighterPhase.Down)
                    return float.PositiveInfinity;
                if (Phase == FighterPhase.Broken)
                    return breakRemaining;
                if (Move != null && !IsAirborne)
                {
                    var cancel = Move.RecoveryCancelWindow;
                    if (cancel.x < cancel.y && ActionFrame < cancel.y)
                        return Mathf.Min(ActionTimeRemaining, Mathf.Max(0f, cancel.x - ActionFrame) / Move.Rate);
                }
                return ActionTimeRemaining;
            }
        }
        public int ActionVersion { get; private set; }
        internal bool WonRound { get; private set; }
        public Vector2 Movement { get; private set; }
        public Vector3 ActualVelocity { get; private set; }
        public bool WantsMovement { get; private set; }
        public DuelGait Gait { get; private set; }
        public bool Running => Gait != DuelGait.Walk;
        public bool Sprinting => Gait == DuelGait.Sprint;
        public bool CanAct => (Phase == FighterPhase.Ready || Phase == FighterPhase.Guard) &&
            (!HasRootJump || IsAirborne);
        public bool ParryWindow => Phase == FighterPhase.Parry && DefenseWindow();
        public bool MikiriWindow => Phase == FighterPhase.Mikiri && DefenseWindow();
        public bool DodgeWindow => Phase == FighterPhase.Dodge && DefenseWindow();
        public string QueuedCombo => comboInput == DuelAction.None ? null : DuelCombo.InputLabel(comboInput);
        public ComboFeedback LastComboFeedback { get; private set; }
        public DuelAction LastComboInput { get; private set; }
        public DuelActionAsset LastComboTarget { get; private set; }
        public StrikeResult LastComboResult { get; private set; }
        internal StrikeResult CurrentStrikeResult => strikeResult;
        public int ComboLength { get; private set; }
        public AnimationClip LucyIdle { get; private set; }
        public AnimationClip ReactionClip { get; private set; }
        public int StyleCount => Loadout?.Styles?.Length ?? 0;
        public DuelStyle Style => StyleCount > 0 ? Loadout.Styles[styleIndex] : null;
        internal DuelStyle ActiveAttackStyle => styleChain && Move != null ? Style : null;
        public int AttackRecoveryVersion { get; private set; } = -1;
        internal ActionMotion AttackRecoveryMotion { get; private set; }

        private DuelCombo PrimaryCombo => styleChain ? Loadout.StyleChains : Loadout.Combo;
        private DuelCombo SecondaryCombo => styleChain ? null : Loadout.AdditionalCombos;

        public event Action<DuelActionAsset, ActionCue> CueReached;
        internal event Action<DuelActionAsset, int, DuelFighter> ContactReached;
        internal void MarkContact(DuelActionAsset move, int index, DuelFighter landedOn) =>
            ContactReached?.Invoke(move, index, landedOn);
        internal event Action<DuelFighter, DuelActionAsset> SwingReached;
        internal event Action<DuelFighter, DuelActionAsset> SwingSoundReached;
        internal bool HasRootStop { get; set; }

        public void SelectStyle(int index)
        {
            if (StyleCount > 0)
                styleIndex = (index % StyleCount + StyleCount) % StyleCount;
        }

        public void CycleStyle() => SelectStyle(styleIndex + 1);

        public DuelActionAsset GetMove(DuelAction action)
        {
            if (action == DuelAction.ComboOpener)
            {
                DuelActionAsset opener = Loadout.Combo?.AlternateOpener;
                return opener != null && opener.Attack ? opener : null;
            }

            LucyCombatEntry variant = action switch
            {
                DuelAction.Dodge or DuelAction.DodgeBack => lucyDodge,
                DuelAction.HitStun => lucyHit,
                DuelAction.Knockout => lucyKnockout,
                DuelAction.Guard => lucyGuard,
                _ => null
            };
            return variant?.Action ?? Loadout.Find(action);
        }

        internal void EquipLucy(LucyCombatEntry entry)
        {
            switch (entry.Kind)
            {
                case LucyCombatKind.Dodge: lucyDodge = entry; break;
                case LucyCombatKind.Hit: lucyHit = entry; break;
                case LucyCombatKind.Knockout: lucyKnockout = entry; break;
                case LucyCombatKind.Stance when entry.IsIdle: LucyIdle = entry.Clip; break;
                case LucyCombatKind.Stance: lucyGuard = entry; break;
                case LucyCombatKind.Footwork:
                    lucyFootwork[entry.Direction] = new LocomotionClips { Loop = entry.Clip, ReferenceSpeed = 2.75f };
                    break;
            }
        }

        internal void ClearLucy()
        {
            lucyDodge = lucyHit = lucyKnockout = lucyGuard = null;
            LucyIdle = null;
            lucyFootwork.Clear();
        }

        internal LocomotionClips LucyFootwork(Vector2 direction) =>
            lucyFootwork.TryGetValue(DuelAnimationProfile.Heading(direction), out LocomotionClips clips) ? clips : null;

        internal void StartLucyPerformance(DuelActionAsset action, int direction = 0, bool defeated = false)
        {
            if (action.Action == DuelAction.Dodge)
            {
                dodgeDirection = transform.rotation * Quaternion.Euler(0f, direction * 45f, 0f) * Vector3.forward;
                dodgeFacingOffset = -direction * 45f;
                BeginAction(action, FighterPhase.Dodge, rehearsal: true);
                return;
            }
            BeginAction(action, defeated ? FighterPhase.Down : action.Attack ? FighterPhase.Windup : FighterPhase.Stagger,
                rehearsal: true);
        }

        private void Awake()
        {
            motor = GetComponent<CharacterController>();
            Loadout = loadout == null ? DuelLoadout.Default : loadout;
            Health = MaxHealth;
            WonRound = false;
            CapturePreviousPose();
        }

        private void OnDestroy()
        {
            if (airRecoveryDodge != null)
                Destroy(airRecoveryDodge);
        }

        internal void SetRoundRules(DuelMatchRules rules) => roundRules = rules;

        public void ResetFighter(Vector3 position, Quaternion rotation)
        {
            recoil = default;
            landingRival = null;
            defeatDirection = Vector3.zero;
            defeatTravel = 0f;
            landingExit = Vector3.zero;
            PlaceForPerformance(position, rotation);
            Health = MaxHealth;
            WonRound = false;
            Movement = Vector2.zero;
            ClearPosture();
            ActualVelocity = observedWalk = Vector3.zero;
            WantsMovement = false;
            HasRootStop = false;
            Gait = DuelGait.Walk;
            velocity = Vector3.zero;
            IsAirborne = false;
            verticalSpeed = 0f;
            ClearAirRoute();
            ClearAirHitHold();
            styleChain = false;
            blinkCooldown = 0f;
            AttackRecoveryVersion = -1;
            AttackRecoveryMotion = null;
            comboOpenerDirection = Vector2.zero;
            BeginAction(null, FighterPhase.Ready);
            ReportCombo(ComboFeedback.None, DuelAction.None);
            CapturePreviousPose();
        }

        internal void PlaceForPerformance(Vector3 position, Quaternion rotation)
        {
            motor.enabled = false;
            transform.SetPositionAndRotation(position, rotation);
            motor.enabled = true;
            CapturePreviousPose();
        }

        public bool Step(DuelFighter opponent, Vector2 input, DuelAction action, bool guard, float delta,
            bool targeted = true, bool run = false, Vector3 cameraForward = default, DuelGait? gait = null,
            bool playerControlled = false, bool longDodge = false, bool useStyleRoute = true, bool cancelIntoFootwork = false,
            bool manualAttackSteering = false, bool slideOnly = false, bool lockAttackTarget = false,
            bool? committedEvasion = null)
        {
            landingRival = opponent;
            if (!WantsMovement || Phase != FighterPhase.Ready) observedWalk = Vector3.zero;
            UsedStride = false;
            CapturePreviousPose();
            TickPosture(delta);
            blinkCooldown = Mathf.Max(0f, blinkCooldown - delta);
            strikeStepStart = float.PositiveInfinity;
            Movement = Vector2.zero;
            ActualVelocity = Vector3.zero;
            WantsMovement = false;
            Gait = DuelGait.Walk;
            if (!targeted || (input - comboOpenerDirection).sqrMagnitude > .01f)
                comboOpenerDirection = Vector2.zero;
            Vector3 opponentForward = Planar(opponent.transform.position - transform.position).normalized;
            bool lockedMovement = targeted && manualAttackSteering;
            bool lockedAim = lockedMovement || targeted && lockAttackTarget;
            if (!lockedAim)
                lockedTravelTarget = null;
            Vector3 cameraBasis = Planar(cameraForward).normalized;
            Vector3 basis = targeted ? (lockedMovement ? transform.forward : opponentForward) : cameraBasis;
            if (basis.sqrMagnitude < .01f)
                basis = transform.forward;
            Vector3 gaze = targeted && opponentForward.sqrMagnitude > .01f ? opponentForward : basis;
            Vector3 movementBasis = lockedMovement && cameraBasis.sqrMagnitude > .01f ? cameraBasis : basis;
            Vector3 wish = ToWorld(movementBasis, Vector2.ClampMagnitude(input, 1f));
            bool hasSteeringInput = wish.sqrMagnitude > .01f;
            bool autoFace = lockedAim || CarryingAirTarget || (manualAttackSteering || IsAirborne
                ? !hasSteeringInput
                : targeted || !hasSteeringInput || Vector3.Dot(wish.normalized, opponentForward) >= .65f);
            bool RecoveryOpen() => playerControlled && CurrentAction?.CanCancelRecovery(ActionFrame) == true;
            bool Start(DuelAction request) => TryBegin(request, opponent, basis, wish, opponentForward,
                targeted, playerControlled, longDodge, gait == DuelGait.Sprint, useStyleRoute, autoFace, manualAttackSteering,
                slideOnly, committedEvasion);

            if (cancelIntoFootwork && action == DuelAction.None && !IsAirborne && wish.sqrMagnitude > .01f &&
                RecoveryOpen() && Move?.Space == ActionSpace.Ground)
                BeginAction(null, FighterPhase.Ready);

            bool consumed = action == DuelAction.AirDive && TryStartAirDive(wish, opponent);
            if (consumed)
                action = DuelAction.None;
            else if (action == DuelAction.Dodge && RecoveryOpen() &&
                Start(action))
            {
                consumed = true;
                action = DuelAction.None;
            }
            else
            {
                consumed = Move != null && TryQueueCombo(action);
                if (TryChain())
                    action = DuelAction.None;
                else if (RecoveryOpen() && comboInput == DuelAction.None && !UsesPostActionAirChain)
                {
                    if (action is DuelAction.Quick or DuelAction.Delayed or DuelAction.Thrust or DuelAction.ComboOpener or
                        DuelAction.AirOpener or DuelAction.BlinkStrike or DuelAction.Jump && Start(action))
                    {
                        consumed = true;
                        action = DuelAction.None;
                    }
                    else if (action == DuelAction.None && wish.sqrMagnitude > .01f &&
                        (CurrentAction.Space != ActionSpace.GroundLaunch || blockedLift))
                        BeginAction(null, FighterPhase.Ready);
                }
            }
            consumed |= QueueDodgeCounter(action);
            bool counter = CanCounterAfterDodge;
            if (counter)
                action = DuelAction.Quick;

            if (CanAct || counter)
            {
                if (action != DuelAction.None && Start(action))
                {
                    consumed = true;
                    comboOpenerDirection = action == DuelAction.ComboOpener && targeted ? input : Vector2.zero;
                }
                else if (CanAct)
                {
                    if (lockAttackTarget && targeted && !IsAirborne && !guard &&
                        FollowThroughTurn(gaze, delta, hasSteeringInput))
                        return consumed;
                    if (!IsAirborne)
                        Walk(wish, gaze, targeted, guard, gait ?? (run ? DuelGait.Run : DuelGait.Walk), delta);
                    else if (targeted || wish.sqrMagnitude > .01f)
                        TurnTowards(targeted ? gaze : wish, delta);
                }
            }
            if (IsAirborne && CarryingAirTarget && opponentForward.sqrMagnitude > .01f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation,
                    Quaternion.LookRotation(opponentForward), 420f * delta);
            else if (IsAirDiving)
                AimAirDive(wish, delta);
            else if (!CanAct && comboOpenerDirection == Vector2.zero && activeBlink == null)
                SteerAction(lockedAim && Move != null ? Vector3.zero : wish, delta, autoFace);

            if (Phase == FighterPhase.Dodge)
                DriveDodge(delta);
            else if (CurrentAction != null || IsAirborne || HasRootJump)
                ApplyQueuedRootMotion(delta, opponent, CanAct && IsAirborne ? wish * (2.1f * delta) : Vector3.zero,
                    autoFace, lockedAim, targeted, lockAttackTarget && targeted);

            AdvanceAction(delta);
            return consumed;
        }

        private void SteerAction(Vector3 wish, float delta, bool autoFace)
        {
            if (CurrentAction == null || Phase == FighterPhase.Down || wish.sqrMagnitude <= 0.01f)
            {
                airTurnVelocity = 0f;
                return;
            }

            if (autoFace && Phase == FighterPhase.Windup && UsesYawWarp(CurrentAction))
                return;

            Vector2Int range = CurrentAction.TurnWindow;
            float frame = ActionFrame;
            float from = Mathf.Max(frame, range.x);
            float to = Mathf.Min(frame + delta * CurrentAction.Rate, range.y);
            if (to <= from)
            {
                airTurnVelocity = 0f;
                return;
            }
            delta = (to - from) / CurrentAction.Rate;
            if (Phase == FighterPhase.Dodge)
            {
                dodgeDirection = Vector3.RotateTowards(dodgeDirection, wish.normalized,
                    turnSpeed * Mathf.Deg2Rad * delta, 0f);
                Vector3 modelForward = Quaternion.Euler(0f, dodgeFacingOffset, 0f) * dodgeDirection;
                transform.rotation = Quaternion.LookRotation(modelForward);
                return;
            }
            TurnTowards(wish, delta);
        }

        internal float TurnAmount(Vector3 wish, float delta)
        {
            float angle = Vector3.SignedAngle(transform.forward, wish, Vector3.up);
            return Mathf.Clamp(angle, -turnSpeed * delta, turnSpeed * delta);
        }

        internal AnimationClip TurnMotion { get; private set; }
        internal float TurnDuration { get; private set; }
        internal float TurnAge { get; private set; }
        private float turnSign;

        private bool FollowThroughTurn(Vector3 gaze, float delta, bool moving)
        {
            if (gaze.sqrMagnitude < .001f) return false;
            float error = Vector3.SignedAngle(transform.forward, gaze, Vector3.up);
            if (TurnMotion == null)
            {
                if (Mathf.Abs(error) < (moving ? 55f : 38f)) return false;
                TurnMotion = Loadout.Animation?.TurnClip(error);
                if (TurnMotion == null) return false;
                turnSign = Mathf.Sign(error);
                TurnDuration = Mathf.Lerp(.30f, .50f, Mathf.InverseLerp(60f, 180f, Mathf.Abs(error)));
                TurnAge = 0;
                velocity = Vector3.zero;
                HasRootStop = false;
            }
            if (TurnAge >= TurnDuration || (error * turnSign < -1f && Mathf.Abs(error) < 165f))
            {
                TurnMotion = null;
                return false;
            }
            // Follow the live target, never the yaw sampled when the turn began.
            // Do not wrap to the other shoulder when it passes directly behind us.
            if (Mathf.Abs(error) > 165f && error * turnSign < 0f)
                error += turnSign * 360f;
            float previous = Mathf.SmoothStep(0f, 1f, TurnAge / TurnDuration);
            TurnAge = Mathf.Min(TurnAge + delta, TurnDuration);
            float progress = Mathf.SmoothStep(0f, 1f, TurnAge / TurnDuration);
            float step = error * Mathf.Clamp01((progress - previous) / Mathf.Max(.00001f, 1f - previous));
            transform.Rotate(0f, Mathf.Clamp(step, -600f * delta, 600f * delta), 0f);
            return true;
        }

        private void Walk(Vector3 wish, Vector3 gaze, bool targeted, bool guard, DuelGait gait, float delta)
        {
            bool moving = wish.sqrMagnitude > 0.01f;
            FighterPhase next = guard ? FighterPhase.Guard : FighterPhase.Ready;
            DuelActionAsset nextAction = guard && !moving ? GetMove(DuelAction.Guard) : null;
            if (Phase != next || CurrentAction != nextAction)
                BeginAction(nextAction, next);

            WantsMovement = moving;
            Gait = moving && !guard ? gait : DuelGait.Walk;
            float speed = guard ? moveSpeed * .45f : GaitSpeed(Gait);
            Vector3 desired = wish * speed;
            float acceleration = !moving ? braking :
                Vector3.Dot(velocity, desired) < 0f ? reversalAcceleration : Running ? runAcceleration : walkAcceleration;
            velocity = !moving && HasRootStop ? Vector3.zero :
                Vector3.MoveTowards(velocity, desired, acceleration * delta);

            Vector3 facing = targeted ? gaze : velocity.normalized;
            if (facing.sqrMagnitude > 0.01f)
            {
                if (targeted)
                    transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(facing),
                        Mathf.Min(turnSpeed * delta, Quaternion.Angle(transform.rotation, Quaternion.LookRotation(facing)) *
                            (1f - Mathf.Exp(-19f * delta))));
                else TurnTowards(facing, delta);
            }
            if (CurrentAction != null)
                return;

            Vector3 travel = velocity;
            if (moving && strideVersion == ActionVersion && strideGait == Gait &&
                Time.frameCount - strideFrame <= 1 && Vector3.Dot(strideHeading, velocity.normalized) > .86f)
            {
                // Only the distance comes from the feet. Keep input steering and wall collision.
                float pace = velocity.magnitude;
                travel = velocity.normalized * Mathf.Clamp(strideSpeed, Mathf.Min(.14f, pace), pace * 1.3f);
                UsedStride = true;
            }
            if (!moving) strideVersion = -1;
            MoveCapsule(travel * delta, delta);
            if (!UsedStride || ActualVelocity.sqrMagnitude < .25f * travel.sqrMagnitude)
                velocity = ActualVelocity;
            SampleWalk(delta);
            Vector3 local = transform.InverseTransformDirection(ActualVelocity);
            Movement = targeted ? new Vector2(local.x, local.z) : Vector2.up * ActualVelocity.magnitude;
        }

        private bool TryBegin(DuelAction action, DuelFighter opponent, Vector3 basis, Vector3 wish,
            Vector3 opponentForward, bool targeted, bool playerControlled, bool longDodge, bool sprint, bool useStyleRoute,
            bool autoFace, bool manualAttackSteering, bool slideOnly, bool? committedEvasion)
        {
            if (action == DuelAction.Jump)
                return TryStartJump();
            if (action == DuelAction.Dodge)
            {
                if (IsAirborne)
                    return !slideOnly && TryAirRecoveryDodge(wish);
                if (slideOnly)
                    return TryDirectionalDodge(opponent, targeted ? basis : transform.forward, wish,
                        longDodge: false, sprint: false, slideOnly: true);
            }
            if (action == DuelAction.Dodge && playerControlled && lucyDodge == null && !IsAirborne &&
                TryDirectionalDodge(opponent, targeted ? basis : transform.forward, wish, longDodge, sprint,
                    committedEvasion: committedEvasion))
                return true;

            bool backwardDodge = wish.sqrMagnitude < 0.01f ||
                (targeted && Vector3.Dot(wish, basis) < -0.35f);
            if (action == DuelAction.Dodge && backwardDodge)
                action = DuelAction.DodgeBack;

            DuelStyle style = playerControlled && useStyleRoute && Loadout.StyleChains != null
                ? (IsAirborne ? AirStyle ?? Style : Style) : null;
            ComboLink nextAirLink = IsAirborne && style != null && (action == DuelAction.Quick || DuelCombo.IsBranchInput(action))
                ? AirContinuation(action) : null;
            if (DuelCombo.IsBranchInput(action) && nextAirLink == null)
                return false;

            DuelActionAsset asset = nextAirLink?.To ?? ResolveStarter(action, wish, basis, style);
            if (asset == null || !CanBeginInSpace(asset))
                return false;
            if (action == DuelAction.BlinkStrike)
                return TryStartBlink(opponent, asset, targeted, manualAttackSteering);
            DuelBlinkApproach openerBlink = action == DuelAction.Quick && asset.Space == ActionSpace.Ground &&
                asset.HitStart >= 2 && style?.Ground == asset
                ? GetMove(DuelAction.BlinkStrike)?.Blink : null;

            FighterPhase phase = action switch
            {
                DuelAction.Parry => FighterPhase.Parry,
                DuelAction.Mikiri => FighterPhase.Mikiri,
                DuelAction.Dodge or DuelAction.DodgeBack => FighterPhase.Dodge,
                _ => FighterPhase.Windup
            };

            Vector3 facing = targeted ? opponentForward : wish.normalized;
            if (phase == FighterPhase.Dodge)
            {
                ClearDodge();
                dodgeDirection = action == DuelAction.DodgeBack
                    ? -(targeted ? basis : transform.forward)
                    : (wish.sqrMagnitude > 0.01f ? wish.normalized : transform.forward);
                dodgeFacingOffset = lucyDodge != null ? -lucyDodge.Direction * 45f :
                    action == DuelAction.DodgeBack ? 180f : 0f;
                facing = Quaternion.Euler(0f, dodgeFacingOffset, 0f) * dodgeDirection;
            }
            bool steerAttack = openerBlink != null || asset.Attack && (asset.Space == ActionSpace.Air ||
                playerControlled && (!autoFace || asset.CanYawWarp) || autoFace && UsesYawWarp(asset));
            if (facing.sqrMagnitude > 0.01f && !steerAttack)
                transform.rotation = Quaternion.LookRotation(facing);

            styleChain = style != null && asset.Attack;
            BeginAction(asset, phase);
            if (nextAirLink != null)
            {
                ComboLength = previousAirComboLength + 1;
                endsAirBranch = nextAirLink.EndsAirBranch;
                if (DuelCombo.IsBranchInput(action) || endsAirBranch)
                    ReportCombo(ComboFeedback.Branched, action, asset, previousAirResult);
            }
            if (openerBlink != null)
                BeginBlink(openerBlink, targeted ? opponent : null);
            if (styleChain)
                AdvanceAirRoute(asset, style, nextAirLink != null);
            return true;
        }

        private bool TryQueueCombo(DuelAction input)
        {
            bool branch = DuelCombo.IsBranchInput(input);
            if (input == DuelAction.None || (input == DuelAction.Quick || branch) && UsesPostActionAirChain)
                return false;
            int frame = Mathf.FloorToInt(ActionFrame);
            if (CurrentAction.Action == DuelAction.BlinkStrike && input == DuelAction.Quick)
                return QueueBlinkFollowup(frame);
            ComboFeedback status = PrimaryCombo?.ClassifyInput(CurrentAction, input, frame, roundRules.GroundComboWindowScale) ?? ComboFeedback.None;
            if (status == ComboFeedback.None && styleChain && input is DuelAction.BranchLeft or DuelAction.BranchRight)
            {
                input = DuelAction.Branch;
                status = PrimaryCombo.ClassifyInput(CurrentAction, input, frame, roundRules.GroundComboWindowScale);
            }
            if (status != ComboFeedback.Buffered && SecondaryCombo != null)
            {
                ComboFeedback alternate = SecondaryCombo.ClassifyInput(CurrentAction, input, frame, roundRules.GroundComboWindowScale);
                if (alternate != ComboFeedback.None)
                    status = alternate;
            }
            if (status == ComboFeedback.None)
                return false;
            if (status == ComboFeedback.Buffered)
            {
                comboInput = input;
                comboInputFrame = frame;
            }
            // A combo input belongs to this attack, including a rejected press.
            ReportCombo(status, input);
            return true;
        }

        internal DuelAction ChooseComboInput(float distance, bool targetAirborne, int maxLength)
        {
            int limit = styleChain && Loadout.StyleChains != null ? Loadout.StyleChains.Links.Count + 1 : maxLength;
            if (Move == null || UsesPostActionAirChain || comboInput != DuelAction.None || ComboLength >= limit ||
                Phase is not (FighterPhase.Active or FighterPhase.Recovery))
                return DuelAction.None;

            int frame = Mathf.FloorToInt(ActionFrame);
            if (Move.Action == DuelAction.BlinkStrike)
                return !targetAirborne && CanQueueBlinkFollowup(frame) && BlinkFollowup is DuelActionAsset next &&
                    distance <= next.Reach + .12f ? DuelAction.Quick : DuelAction.None;
            DuelAction input = FindInput(PrimaryCombo);
            return input != DuelAction.None ? input : FindInput(SecondaryCombo);

            DuelAction FindInput(DuelCombo combo)
            {
                if (combo == null)
                    return DuelAction.None;
                foreach (ComboLink link in combo.Links)
                {
                    if (!link.IsValid || link.From != Move || DuelCombo.IsBranchInput(link.Input) ||
                        !link.AllowsInput(frame, roundRules.GroundComboWindowScale) || !link.MatchesResult(strikeResult) ||
                        distance > link.To.Reach + .12f ||
                        (link.To.Space == ActionSpace.Air && !targetAirborne))
                        continue;
                    return link.Input;
                }
                return DuelAction.None;
            }
        }

        internal enum ContinuationResult
        {
            Ready, WrongSpace, NoConfirmedHit, DefenderInDefense, InputUnavailable,
            LinkUnavailable, CanDefendFirst, OutsideReach, BufferedBranchReady,
            BufferedBranchTooEarly, BufferedBranchTooSlow, BufferedBranchHitExpired,
            ProjectedBoxMiss, LateralEscape
        }

        [Serializable]
        internal struct ContinuationCheck
        {
            internal ContinuationResult Result;
            public float actionFrame, impactInFrames, defenseInFrames, distanceMetres, projectedDistanceMetres, reachMetres;
            public float lastConfirmedHitFrame;
            public float targetLateralSpeed;
            public int linkOpenFrame, linkCloseFrame, earliestCancelFrame, bufferOpenFrame, bufferCloseFrame, pressedFrame;
            public bool buffered;
            public DuelAction bufferedInput;
            public FighterPhase defenderPhase;
        }

        internal ContinuationCheck TimeGroundContinuation(DuelFighter target, float distance, float defendIn,
            out DuelAction request)
        {
            request = DuelAction.None;
            var check = new ContinuationCheck
            {
                Result = ContinuationResult.WrongSpace, actionFrame = ActionFrame, buffered = comboInput != DuelAction.None,
                bufferedInput = comboInput, defenderPhase = target.Phase,
                impactInFrames = -1f, defenseInFrames = float.IsInfinity(defendIn) ? -1f : defendIn * 60f,
                distanceMetres = distance, projectedDistanceMetres = -1f, reachMetres = -1f,
                lastConfirmedHitFrame = lastHitFrame,
                linkOpenFrame = -1, linkCloseFrame = -1, earliestCancelFrame = -1,
                bufferOpenFrame = -1, bufferCloseFrame = -1, pressedFrame = -1
            };
            if (Move == null || Move.Space != ActionSpace.Ground || IsAirborne || target.IsAirborne)
                return check;
            if (target.Phase is FighterPhase.Down or FighterPhase.Dodge or FighterPhase.Parry or FighterPhase.Mikiri)
            {
                check.Result = ContinuationResult.DefenderInDefense;
                return check;
            }
            if (strikeResult != StrikeResult.Hit)
            {
                check.Result = ContinuationResult.NoConfirmedHit;
                return check;
            }

            DuelAction input = check.buffered ? comboInput : ChooseComboInput(distance, false, 3);
            if (input == DuelAction.None)
                input = ChooseComboInput(0f, false, 3); // Resolve a plausible link for out-of-range diagnostics.
            if (input == DuelAction.None)
            {
                check.Result = ContinuationResult.InputUnavailable;
                return check;
            }
            bool bufferedBranch = check.buffered && DuelCombo.IsBranchInput(input);

            int frame = Mathf.FloorToInt(ActionFrame);
            int pressedFrame = check.buffered ? comboInputFrame : frame;
            check.pressedFrame = pressedFrame;
            int open = FindGroundContinuationFrame(PrimaryCombo, input, pressedFrame, frame);
            open = Mathf.Min(open, FindGroundContinuationFrame(SecondaryCombo, input, pressedFrame, frame));
            check.Result = ContinuationResult.LinkUnavailable;
            if (open == int.MaxValue)
                return check;

            float scale = roundRules.GroundComboWindowScale;
            var route = PrimaryCombo?.Resolve(Move, input, pressedFrame, open, strikeResult, out _, scale) ??
                SecondaryCombo?.Resolve(Move, input, pressedFrame, open, strikeResult, out _, scale);
            if (route == null || route.To.Space != ActionSpace.Ground || route.To.HitStart >= route.To.HitEnd)
                return check;

            float startsIn = Mathf.Max(0f, open - ActionFrame) / Move.Rate;
            float impactIn = startsIn + route.NextStrikeStartup;
            Vector3 offset = Planar(target.transform.position - transform.position);
            Vector3 relativeTravel = Planar(target.ActualVelocity - ActualVelocity) * impactIn;
            check.impactInFrames = impactIn * 60f;
            check.linkOpenFrame = route.OpenFrame;
            check.linkCloseFrame = route.RuntimeCloseFrame(scale);
            check.earliestCancelFrame = open;
            check.bufferOpenFrame = route.BufferFrom;
            check.bufferCloseFrame = route.RuntimeInputCloseFrame(scale);
            check.reachMetres = route.To.Reach;
            check.projectedDistanceMetres = (offset + relativeTravel).magnitude;
            bool winsDefenseRace = defendIn + FrameTolerance >= impactIn + ComboLink.DefenseLead;
            check.Result = EvaluateGroundContinuation(target, bufferedBranch, winsDefenseRace, startsIn, impactIn, check);
            if (check.Result == ContinuationResult.BufferedBranchReady)
            {
                var box = route.To.HitBoxForStrike(0);
                check.targetLateralSpeed = Vector3.Dot(Planar(target.ActualVelocity), transform.right);
                Vector3 lateralLead = transform.right * (check.targetLateralSpeed * BufferedBranchLateralLead);
                if (!box.IntersectsProjected(transform, target.motor, relativeTravel))
                    check.Result = ContinuationResult.ProjectedBoxMiss;
                else if (!box.IntersectsProjected(transform, target.motor, relativeTravel + lateralLead))
                    check.Result = ContinuationResult.LateralEscape;
            }
            if (check.Result is ContinuationResult.Ready or ContinuationResult.BufferedBranchReady)
                request = check.buffered ? DuelAction.None : input;
            return check;
        }

        private ContinuationResult EvaluateGroundContinuation(DuelFighter target, bool branch, bool winsDefenseRace,
            float startsIn, float impactIn, ContinuationCheck check)
        {
            // Elective footwork can wait for an imminent branch already queued after a recent hit.
            if (branch && startsIn > BufferedBranchStartLimit + FrameTolerance)
                return ContinuationResult.BufferedBranchTooEarly;
            if (!winsDefenseRace)
            {
                if (!branch || target.Phase is not (FighterPhase.Ready or FighterPhase.Stagger or FighterPhase.Broken))
                    return ContinuationResult.CanDefendFirst;
                if (impactIn > BufferedBranchHorizon + FrameTolerance)
                    return ContinuationResult.BufferedBranchTooSlow;
                if ((ActionFrame - lastHitFrame) / Move.Rate > BufferedBranchHorizon + FrameTolerance)
                    return ContinuationResult.BufferedBranchHitExpired;
            }
            if (check.distanceMetres > check.reachMetres || check.projectedDistanceMetres > check.reachMetres)
                return ContinuationResult.OutsideReach;
            return branch ? ContinuationResult.BufferedBranchReady : ContinuationResult.Ready;
        }

        private int FindGroundContinuationFrame(DuelCombo combo, DuelAction input, int pressedFrame, int frame)
        {
            int earliest = int.MaxValue;
            if (combo == null)
                return earliest;
            float scale = roundRules.GroundComboWindowScale;
            foreach (var link in combo.Links)
            {
                if (link == null || link.From != Move || link.Input != input || !link.IsValid ||
                    !link.AllowsInput(pressedFrame, scale) || !link.MatchesResult(strikeResult))
                    continue;
                int open = Mathf.Max(frame, link.OpenFrame);
                if (open < link.RuntimeCloseFrame(scale))
                    earliest = Mathf.Min(earliest, open);
            }
            return earliest;
        }

        internal bool CanCopyGroundLink(DuelActionAsset expected, float distance, DuelFighter target)
        {
            if (!styleChain || Move == null || target.Phase == FighterPhase.Dodge || target.IsAirborne ||
                target.Phase == FighterPhase.Down || Loadout.StyleChains == null) return false;
            foreach (var link in Loadout.StyleChains.Links)
            {
                if (link.From != Move || !link.IsValid || link.Input != DuelAction.Quick ||
                    !link.AllowsInput(Mathf.FloorToInt(ActionFrame), roundRules.GroundComboWindowScale) ||
                    !link.MatchesResult(strikeResult)) continue;
                return link.To == expected && distance <= expected.Reach + .12f;
            }
            return false;
        }

        internal ComboLink ChooseStyleBranch(DuelFighter target, float distance, DuelAction side,
            float planTime, DuelPoseTiming timing, out float executionIn, out float window)
        {
            executionIn = window = 0f;
            if (Loadout.StyleChains == null || target.Phase == FighterPhase.Down)
                return null;

            bool air = IsAirborne;
            DuelActionAsset from = air ? previousAirMove : Move;
            if (from == null || target.IsAirborne != air || (air ? !CanAct || AirWindow <= 0f
                : !styleChain || comboInput != DuelAction.None || Phase is not (FighterPhase.Active or FighterPhase.Recovery)))
                return null;

            float height = Mathf.Abs(target.transform.position.y - transform.position.y);
            if (air && height > 1.1f && target.juggleSource != this)
                return null;
            Vector3 radial = Planar(target.transform.position - transform.position).normalized;
            float separation = Vector3.Dot(target.ActualVelocity - ActualVelocity, radial);
            ComboLink best = null;
            float bestScore = float.NegativeInfinity;
            foreach (ComboLink link in Loadout.StyleChains.Links)
            {
                if (!link.IsValid || link.From != from || !DuelCombo.IsBranchInput(link.Input) ||
                    (link.To.Space == ActionSpace.Air) != air || !link.MatchesResult(air ? previousAirResult : strikeResult))
                    continue;
                if (!air && !link.AllowsInput(Mathf.FloorToInt(ActionFrame), roundRules.GroundComboWindowScale))
                    continue;

                float untilStart = air ? 0f : Mathf.Max(0f, link.OpenFrame - ActionFrame) / from.Rate;
                float closesIn = air ? AirWindow : (link.RuntimeCloseFrame(roundRules.GroundComboWindowScale) - ActionFrame) / from.Rate;
                if (closesIn <= untilStart || planTime < untilStart + .02f)
                    continue;
                float impactIn = untilStart + (float)link.To.HitStart / link.To.Rate;
                if (target.Phase == FighterPhase.Dodge &&
                    !timing.Opening(target.Phase,target.ActionVersion,untilStart,impactIn,false))
                    continue;

                float projected = distance + Mathf.Clamp(separation * impactIn, -.30f, .65f);
                if (projected > link.To.Reach + .12f)
                    continue;
                float score = (link.Input == side ? 1f : 0f) +
                    (target.Phase == FighterPhase.Guard ? (link.To.StrikeCount - 1) * .15f : 0f) - untilStart;
                if (score <= bestScore)
                    continue;
                best = link;
                bestScore = score;
                executionIn = untilStart;
                window = closesIn;
            }
            return best;
        }

        internal bool CanContinueAirChain(DuelFighter target, float distance)
        {
            if (!CanAct || AirWindow <= 0f || !target.IsAirborne || AirStyle == null)
                return false;
            var next = AirContinuation(DuelAction.Quick)?.To ?? Loadout.StyleChains.AirFollowup(AirStyle.Launch);
            return next != null && distance <= next.Reach + .12f &&
                (target.juggleSource == this || Mathf.Abs(target.transform.position.y - transform.position.y) <= 1.1f);
        }

        private bool TryChain()
        {
            if (comboInput == DuelAction.None)
                return false;
            int frame = Mathf.FloorToInt(ActionFrame);
            if (CurrentAction.Action == DuelAction.BlinkStrike)
                return TryBlinkFollowup(frame);
            ComboFeedback status = ComboFeedback.TooLate;
            ComboFeedback alternate = ComboFeedback.TooLate;
            ComboLink route = PrimaryCombo?.Resolve(CurrentAction, comboInput, comboInputFrame, frame,
                strikeResult, out status, roundRules.GroundComboWindowScale);
            route ??= SecondaryCombo?.Resolve(CurrentAction, comboInput, comboInputFrame, frame,
                strikeResult, out alternate, roundRules.GroundComboWindowScale);
            if (route == null)
            {
                if (status == ComboFeedback.Buffered || alternate == ComboFeedback.Buffered)
                    return false;
                bool rejected = status == ComboFeedback.OutcomeMismatch || alternate == ComboFeedback.OutcomeMismatch;
                ReportCombo(rejected ? ComboFeedback.OutcomeMismatch : ComboFeedback.TooLate, comboInput);
                comboInput = DuelAction.None;
                return false;
            }

            if (!CanBeginInSpace(route.To))
            {
                if (CurrentAction.Space == ActionSpace.GroundLaunch && route.To.Space == ActionSpace.Air && !IsAirborne)
                    return false;
                ReportCombo(ComboFeedback.WrongSpace, comboInput);
                comboInput = DuelAction.None;
                return false;
            }
            ReportCombo(ComboFeedback.Branched, comboInput, route.To);
            int previousLength = ComboLength;
            if (CurrentAction.Space == ActionSpace.GroundLaunch && route.To.Space == ActionSpace.Air)
                verticalSpeed = Mathf.Min(verticalSpeed, 4f);
            BeginAction(route.To, FighterPhase.Windup);
            if (styleChain)
                AdvanceAirRoute(route.To);
            ComboLength = previousLength + 1;
            return true;
        }

        private void ReportCombo(ComboFeedback feedback, DuelAction input, DuelActionAsset target = null,
            StrikeResult? result = null)
        {
            LastComboFeedback = feedback;
            LastComboInput = input;
            LastComboTarget = target;
            LastComboResult = result ?? (feedback == ComboFeedback.None ? StrikeResult.None : strikeResult);
        }

        private void AdvanceAction(float delta)
        {
            DuelActionAsset action = CurrentAction;
            if (action == null)
                return;

            float before = ActionFrame;
            int length = ActionLength;
            if (before >= length)
            {
                if (IsAirDiving || Phase == FighterPhase.Stagger && CarriedByHit)
                    return;
                if (Phase is not (FighterPhase.Guard or FighterPhase.Down or FighterPhase.Broken))
                {
                    bool completedAttack = !isRehearsal && action.Attack && action.Space == ActionSpace.Ground &&
                        action.Action != DuelAction.AirDive;
                    if (IsAirborne && AwaitingAirChainWindow)
                    {
                        AirWindow = airWindowAfterAction;
                        previousAirMove = endsAirBranch ? null : action;
                        previousAirComboLength = ComboLength;
                        previousAirResult = strikeResult;
                    }
                    BeginAction(null, FighterPhase.Ready);
                    if (completedAttack)
                    {
                        int motion = action.MotionAt(action.Length);
                        AttackRecoveryMotion = motion >= 0 ? action.Motions[motion] : null;
                        AttackRecoveryVersion = ActionVersion;
                    }
                }
                return;
            }

            actionTime = Mathf.Min(actionTime + delta, (float)length / action.Rate);
            float after = ActionFrame;
            EmitCues(action, before, after);

            if (action.Attack)
            {
                strikeStepStart = before;
                Phase = action.HasActiveStrike(after + FrameTolerance) ? FighterPhase.Active :
                    after + FrameTolerance < action.LastHitEnd ? FighterPhase.Windup : FighterPhase.Recovery;
            }
        }

        public void AdvanceDefeat(float delta, DuelFighter fallen = null)
        {
            CapturePreviousPose();
            if (Phase == FighterPhase.Down)
            {
                ApplyQueuedRootMotion(delta);
                AdvanceAction(delta);
                return;
            }

            if (isRehearsal)
                return;
            // The winner is no longer driven by Step(). Let the strike settle without
            // consuming buffered inputs, steering into the body or starting a second hit.
            if (!WonRound && Move?.Space == ActionSpace.Ground)
                actionLengthOverride = Mathf.Min(ActionLength, Mathf.CeilToInt(ActionFrame + Move.Rate * .84f));
            WonRound = true;
            Movement = Vector2.zero;
            ActualVelocity = velocity = Vector3.zero;
            WantsMovement = false;
            Gait = DuelGait.Walk;
            comboInput = DuelAction.None;
            pendingRootDisplacement = Vector3.zero;
            pendingRootYaw = 0f;
            if (IsAirborne || HasRootJump)
            {
                if (CurrentAction != null || Phase != FighterPhase.Ready)
                    BeginAction(null, FighterPhase.Ready);
                ClearAirRoute();
                ClearAirHitHold();
                verticalSpeed = Mathf.Min(verticalSpeed, 0f);
                StepFlight(Vector3.zero, delta);
            }
            else if (Move?.Space == ActionSpace.GroundLaunch)
                LandFromFlight();
            else if (Phase is FighterPhase.Guard or FighterPhase.Broken or FighterPhase.Dodge)
                BeginAction(null, FighterPhase.Ready);
            if (CurrentAction != null)
                AdvanceAction(delta);
            if (!IsAirborne && Phase == FighterPhase.Ready && AttackRecoveryVersion != ActionVersion)
            {
                // Finish the authored strike first. The same in-place clips as normal play
                // turn the winner back to the opponent before relaxing the fighting stance.
                if (fallen != null && fallen.Health == 0 && fallen.Phase == FighterPhase.Down &&
                    FollowThroughTurn(Planar(fallen.transform.position - transform.position), delta, false))
                    return;
                AttackRecoveryMotion = null;
                AttackRecoveryVersion = ActionVersion;
            }
        }

        internal enum Clearance { Unmeasured, Contact, Range, Side, Height, Behind, Wall }
        internal struct LaunchCheck
        {
            internal Clearance Axis;
            internal float Metres;
            internal void Observe(Vector3 gap, float radius, bool behind, bool touched, bool blocked)
            {
                float distance = touched ? 0f : Mathf.Max(0f, gap.magnitude - radius);
                if (Axis != Clearance.Unmeasured && Metres <= distance && !blocked) return;
                Metres = distance;
                Axis = blocked ? Clearance.Wall : touched ? Clearance.Contact :
                    gap.y > Mathf.Max(gap.x, gap.z) ? Clearance.Height :
                    gap.x > gap.z ? Clearance.Side : behind ? Clearance.Behind : Clearance.Range;
            }
        }

        public StrikeResult AssessStrike(DuelFighter target) => AssessStrike(target, out _);

        internal StrikeResult AssessStrike(DuelFighter target, out LaunchCheck check)
        {
            check = default;
            DuelActionAsset attack = Move;
            if (attack == null || float.IsPositiveInfinity(strikeStepStart))
                return StrikeResult.None;
            float frame = ActionFrame + FrameTolerance;
            while (strikeIndex < attack.StrikeCount)
            {
                Vector2Int window = attack.StrikeWindow(strikeIndex);
                if (frame < window.x)
                    return StrikeResult.None;
                bool inWindow = frame < window.y || strikeStepStart + FrameTolerance < window.x;
                if (window.x < window.y && inWindow)
                {
                    StrikeResult result = ResolveStrike(target, attack, strikeIndex, ref check);
                    if (result != StrikeResult.None)
                        return ConsumeStrike(result);
                    if (frame < window.y)
                        return StrikeResult.None;
                }
                strikeIndex++;
                if (strikeIndex == attack.StrikeCount && strikeResult == StrikeResult.None)
                    return strikeResult = StrikeResult.Miss;
            }
            return StrikeResult.None;
        }

        private StrikeResult ResolveStrike(DuelFighter target, DuelActionAsset attack, int index, ref LaunchCheck check)
        {
            if (blinkObstructed)
                return StrikeResult.Miss;
            Vector3 offset = Planar(target.transform.position - transform.position);
            bool intersects = attack.HitBoxForStrike(index).Test(transform, target.motor, Vector3.zero,
                out var gap, out float radius, out bool behind);
            bool blocked = intersects && (activeBlink != null || attack.Action == DuelAction.AirDive ||
                attack.Space != ActionSpace.Ground) && HasWallBetween(target);
            if (attack.Space == ActionSpace.GroundLaunch)
                check.Observe(gap, radius, behind, intersects, blocked);
            if (blocked)
                return StrikeResult.Miss;
            if (target.ConfirmPerfectDodge(this, intersects))
                return StrikeResult.Dodged;
            if (!intersects)
                return StrikeResult.None;

            bool facing = Vector3.Dot(target.transform.forward, -offset.normalized) >= 0.35f;
            if (target.DodgeWindow)
                return StrikeResult.Dodged;
            if (facing && attack.IsThrust && target.MikiriWindow)
                return StrikeResult.Mikiri;
            if (facing && !attack.IsThrust && target.ParryWindow)
                return StrikeResult.Parried;
            if (facing && !attack.IsThrust && target.Phase == FighterPhase.Guard)
                return StrikeResult.Guarded;
            return StrikeResult.Hit;
        }

        public void ReceiveStrike(StrikeResult result, int damage, Vector3 directionFromAttacker = default,
            float liftSpeed = 0f, GroundHitstun groundHitstun = GroundHitstun.Light)
        {
            if (result != StrikeResult.Hit && result != StrikeResult.Guarded)
                return;
            Health = Mathf.Max(0, Health - (result == StrikeResult.Guarded ? damage / 4 : damage));
            if (Health == 0)
            {
                ClearPosture();
                defeatDirection = -Planar(directionFromAttacker).normalized;
                defeatTravel = 0f;
                BeginAction(GetMove(DuelAction.Knockout), FighterPhase.Down);
            }
            else if (result == StrikeResult.Hit)
            {
                if (liftSpeed > 0f)
                    LiftFromHit(liftSpeed);
                Vector3 local = transform.InverseTransformDirection(directionFromAttacker);
                AnimationClip reaction = IsAirborne ? Loadout.Air?.Hit :
                    lucyHit == null ? Loadout.HitFrom(local) : null;
                var hitstun = GetMove(DuelAction.HitStun);
                BeginAction(hitstun, IsPostureBroken ? FighterPhase.Broken : FighterPhase.Stagger, reaction);
                if (hitstun != null && !IsAirborne && !IsPostureBroken && groundHitstun == GroundHitstun.Heavy)
                    actionLengthOverride = Mathf.Max(hitstun.Length,
                        Mathf.RoundToInt(DuelActionAsset.GroundHitstunFrames(groundHitstun) * hitstun.Rate / 60f));
            }
        }

        public void Interrupt()
        {
            if (Phase is not (FighterPhase.Down or FighterPhase.Broken))
                BeginAction(GetMove(DuelAction.CounterStun), FighterPhase.Stagger);
        }

        public Pose GetRenderPose()
        {
            if (ImpactPaused)
                return new Pose(transform.position, transform.rotation);
            float alpha = RenderAlpha;
            return new Pose(Vector3.Lerp(previousPose.position, transform.position, alpha),
                Quaternion.Slerp(previousPose.rotation, transform.rotation, alpha));
        }

        private static float RenderAlpha =>
            Mathf.Clamp01((float)((Time.timeAsDouble - Time.fixedTimeAsDouble) / Time.fixedDeltaTime));

        internal bool TryGetSurfaceAt(Vector3 position, out float height)
        {
            height = position.y;
            // Keep the visual contact plane independent of the capsule's skin and grounding slack.
            if (!motor.isGrounded || IsAirborne ||
                (CurrentAction?.ApplyRootHeight == true && (isRehearsal || CurrentAction.Space == ActionSpace.Ground)))
                return false;
            return TryFloor(position, out height);
        }

        private bool TryFloor(Vector3 position, out float height)
        {
            height = position.y;
            float sole = position.y + (motor.center.y - motor.height * 0.5f) * transform.lossyScale.y;
            float probe = motor.skinWidth + .12f;
            Vector3 origin = new(position.x, sole + probe, position.z);
            if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, probe * 2f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) || hit.normal.y < .5f ||
                hit.collider.GetComponentInParent<DuelFighter>() != null)
                return false;
            height = hit.point.y;
            return true;
        }

        private void CapturePreviousPose() => previousPose = new Pose(transform.position, transform.rotation);

        public void QueueRootMotion(Vector3 deltaPosition, Quaternion deltaRotation)
        {
            // A settled guard cannot inherit the previous loop's displacement
            // through the crossfade. Guarded movement is owned by Walk.
            if (CurrentAction == null || Phase is FighterPhase.Dodge or FighterPhase.Guard)
                return;
            // The fixed-step launch track already owns planar displacement.
            if (launchRoot != null) return;
            Vector3 translation = Planar(deltaPosition) * CurrentAction.RootTranslationScale(Loadout.AttackRootMotionMultiplier);
            if (Phase == FighterPhase.Stagger && !IsAirborne)
                translation = recoil.Sample(translation);
            if (CurrentAction.ApplyRootHeight && (isRehearsal || CurrentAction.Space == ActionSpace.Ground))
                translation.y = deltaPosition.y * CurrentAction.RootTranslationScale(AttackRootHeightScale);
            pendingRootDisplacement += transform.InverseTransformDirection(translation);
            pendingRootYaw += Mathf.DeltaAngle(0f, deltaRotation.eulerAngles.y);
        }

        internal Vector3 ApplyRecoveryRootMotion(Vector3 displacement, bool attackRecovery = false)
        {
            if (CurrentAction != null || Phase != FighterPhase.Ready || WantsMovement || IsAirborne || !motor.enabled)
                return Vector3.zero;

            Vector3 before = transform.position;
            Vector3 requested = Planar(displacement);
            Vector3 travel = attackRecovery && AttackRecoveryVersion == ActionVersion
                ? ConstrainLockedAttackTravel(requested) : requested;
            motor.Move(travel + Vector3.down * (2f * Time.deltaTime));
            Vector3 applied = transform.position - before;
            previousPose.position += applied;
            return requested - Planar(applied);
        }

        private bool UsesYawWarp(DuelActionAsset action) => !isRehearsal && action?.CanYawWarp == true &&
            IsAirborne == (action.Space == ActionSpace.Air) && action.MotionWarp?.CanWarpYaw == true;

        private Vector3 ConstrainLockedAttackTravel(Vector3 displacement)
        {
            if (lockedTravelTarget == null || lockedTravelTarget.IsAirborne || lockedTravelTarget.Phase == FighterPhase.Down)
                return displacement;

            return ConstrainAttackTravel(displacement, lockedTravelTarget, lockedTravelStop);
        }

        private Vector3 ConstrainAttackTravel(Vector3 displacement, DuelFighter target, float stopDistance)
        {
            Vector3 separation = Planar(target.transform.position - transform.position);
            float distance = separation.magnitude;
            Vector3 vertical = Vector3.up * displacement.y;
            if (distance <= stopDistance)
                return vertical;

            // Lock-on lunges advance along the target line. Tangential root motion would orbit the target.
            Vector3 toward = separation / distance;
            float advance = Mathf.Min(Vector3.Dot(displacement, toward), distance - stopDistance);
            return vertical + toward * advance;
        }

        private void ApplyQueuedRootMotion(float delta, DuelFighter opponent = null, Vector3 airSteering = default,
            bool autoFace = false, bool lockedAim = false, bool targeted = false, bool lockAirTravel = false)
        {
            DuelActionAsset action = CurrentAction;
            DuelMotionWarp warp = !isRehearsal && Phase == FighterPhase.Windup &&
                opponent != null && opponent.Phase != FighterPhase.Down ? action?.MotionWarp : null;
            float rootYaw = action?.ApplyRootYaw == true ? pendingRootYaw : 0f;
            float frame = ActionFrame;
            float nextFrame = frame + delta * (action?.Rate ?? 0);
            if (activeBlink != null && DriveBlink(action, targeted, frame, nextFrame, delta))
            {
                pendingRootDisplacement = Vector3.zero;
                pendingRootYaw = 0f;
                return;
            }
            float contactDistance = opponent != null ? CapsuleRadius + opponent.CapsuleRadius + .05f : 0f;
            if (autoFace && warp != null && (activeBlink == null || blinkTarget != null) &&
                (lockedAim || IsAirborne || !opponent.IsAirborne) && UsesYawWarp(action))
            {
                float yaw = warp.YawCorrection(action, frame, nextFrame, transform.position, transform.forward,
                    opponent.transform.position, contactDistance, rootYaw, ref warpYawRemaining, lockedAim);
                if (yaw != 0f)
                    transform.Rotate(0f, yaw, 0f, Space.Self);
            }

            Vector3 displacement = transform.TransformDirection(pendingRootDisplacement);
            if (Phase == FighterPhase.Down && !isRehearsal && defeatDirection.sqrMagnitude > .1f)
            {
                // The knockdown was authored on the floor. On an aerial finish its
                // lateral roll used to send the victim back across the attacker.
                // Keep the clip's timing and constrain travel to the impact side.
                float distance = Planar(displacement).magnitude;
                if (IsAirborne || defeatTravel > 0f)
                {
                    float drift = Mathf.Min(distance * .38f, Mathf.Max(0, .82f - defeatTravel));
                    displacement = defeatDirection * drift + Vector3.up * displacement.y;
                    defeatTravel += drift;
                }
                else
                {
                    float inbound = Vector3.Dot(displacement, defeatDirection);
                    if (inbound < 0f) displacement -= defeatDirection * inbound;
                }
            }
            if (IsAirDiving)
                StepAirDive(delta);
            else if (!isRehearsal && (HasRootJump || IsAirborne || action?.Space == ActionSpace.GroundLaunch))
            {
                // Launch roots already pass through StepFlight while both fighters
                // are grounded. At point-blank range, a wide lateral step in the
                // takeoff clip could carry the attacker around a stationary target.
                // Retain only its own forward progress. Never pull the target or
                // apply the ground lunge warp. After a hit the air chain takes over.
                if (launchRoot != null)
                    displacement = TakeoffStep(action, opponent, frame, nextFrame);
                else if (lockedAim && action?.Space == ActionSpace.GroundLaunch &&
                    !IsAirborne && opponent != null && !opponent.IsAirborne &&
                    opponent.Phase != FighterPhase.Down)
                    displacement = ConstrainAttackTravel(displacement, opponent, contactDistance);
                if (action?.CanMotionWarp == true && opponent != null && opponent.IsAirborne &&
                    opponent.Phase != FighterPhase.Down && Mathf.Abs(opponent.transform.position.y - transform.position.y) <= .75f)
                {
                    if (lockAirTravel && IsAirborne && action.Space == ActionSpace.Air)
                        displacement = ConstrainAttackTravel(displacement, opponent,
                            action.MotionWarp?.StopDistance(contactDistance) ?? contactDistance);
                    if (autoFace && warp?.Enabled == true)
                        displacement += warp.Correction(warp.Window(action), frame, nextFrame, transform.position,
                            transform.forward, opponent.transform.position, contactDistance, displacement, ref warpRemaining);
                }
                StepFlight(ConstrainAirChainTravel(Planar(displacement) + airSteering, delta), delta);
            }
            else
            {
                if (action?.Attack == true)
                {
                    lockedTravelTarget = activeBlink != null ? blinkTarget :
                        lockedAim && !isRehearsal && action.CanMotionWarp ? opponent : null;
                    lockedTravelStop = activeBlink != null && blinkTarget != null ? BlinkStopDistance(blinkTarget, activeBlink) :
                        action.MotionWarp?.StopDistance(contactDistance) ?? contactDistance;
                    if (action.Action == DuelAction.AirDive && diveRival != null)
                    {
                        lockedTravelTarget = diveRival;
                        lockedTravelStop = Mathf.Max(lockedTravelStop, DiveClearance(diveRival));
                    }
                    displacement = ConstrainLockedAttackTravel(displacement);
                }
                if (activeBlink == null && warp?.Enabled == true && !opponent.IsAirborne && action.CanMotionWarp)
                    displacement += warp.Correction(warp.Window(action), frame, nextFrame, transform.position,
                        transform.forward, opponent.transform.position, contactDistance, displacement, ref warpRemaining);
                MoveCapsule(displacement, delta, action?.ApplyRootHeight == true);
            }
            if (rootYaw != 0f)
                transform.Rotate(0f, rootYaw, 0f, Space.Self);
            pendingRootDisplacement = Vector3.zero;
            pendingRootYaw = 0f;
        }

        private void DriveDodge(float delta)
        {
            if (CurrentAction.ActiveDodgePath is DodgeRootPath path)
            {
                ActionMotion motion = CurrentAction.Motions[0];
                float duration = (float)CurrentAction.Length / CurrentAction.Rate;
                float end = Mathf.Max(motion.ClipIn, motion.ClipOut);
                Vector3 from = path.Evaluate(Mathf.Lerp(motion.ClipIn, end, actionTime / duration));
                Vector3 to = path.Evaluate(Mathf.Lerp(motion.ClipIn, end, (actionTime + delta) / duration));
                MoveCapsule(transform.TransformDirection(to - from), delta);
                return;
            }

            float startTime = DodgeStartTime;
            float travelTime = DodgeTravelTime;
            float before = DodgeProgress((actionTime - startTime) / travelTime);
            float after = DodgeProgress((actionTime + delta - startTime) / travelTime);
            float distance = playerDodgeTravel > 0f ? playerDodgeDistance : CurrentAction.DodgeDistance;
            Vector3 displacement = dodgeDirection * ((after - before) * distance);
            if (IsAirborne && !isRehearsal)
                StepFlight(displacement, delta);
            else
                MoveCapsule(displacement, delta);
        }

        private static float DodgeProgress(float normalized)
        {
            float remaining = 1f - Mathf.Clamp01(normalized);
            return 1f - remaining * remaining;
        }

        private CollisionFlags MoveCapsule(Vector3 displacement, float delta, bool animatedHeight = false)
        {
            Vector3 before = transform.position;
            if (animatedHeight && IsAirborne && displacement.y < 0f && landingRival != null)
                displacement = SteerLanding(displacement, delta);
            CollisionFlags flags = motor.Move(displacement + (animatedHeight ? Vector3.zero : Vector3.down * (2f * delta)));
            if (animatedHeight && IsAirborne && (flags & CollisionFlags.Below) != 0)
            {
                if (TryFloor(transform.position, out _))
                    landingExit = Vector3.zero;
                else
                {
                    // A controller can report Below on a character's cap. Never fire a floor event there.
                    flags &= ~CollisionFlags.Below;
                    if (landingExit != Vector3.zero && Planar(transform.position - before).magnitude < delta)
                        landingExit = Vector3.Cross(Vector3.up, landingExit);
                }
            }
            ActualVelocity = Planar(transform.position - before) / Mathf.Max(0.0001f, delta);
            return flags;
        }

        private StrikeResult ConsumeStrike(StrikeResult result)
        {
            strikeIndex++;
            if (result == StrikeResult.Hit)
                lastHitFrame = ActionFrame;
            if (result is StrikeResult.Parried or StrikeResult.Mikiri)
            {
                strikeIndex = Move.StrikeCount;
                if (comboInput != DuelAction.None)
                {
                    ReportCombo(ComboFeedback.Interrupted, comboInput);
                    comboInput = DuelAction.None;
                }
            }
            if (strikeResult != StrikeResult.Hit || result is StrikeResult.Parried or StrikeResult.Mikiri)
                strikeResult = result;
            return result;
        }

        private void BeginAction(DuelActionAsset action, FighterPhase phase, AnimationClip reaction = null, bool rehearsal = false)
        {
            recoil = default;
            if (comboInput != DuelAction.None && phase is FighterPhase.Stagger or FighterPhase.Down or FighterPhase.Broken)
                ReportCombo(ComboFeedback.Interrupted, comboInput);
            CurrentAction = action;
            launchRoot = !rehearsal && action?.Space == ActionSpace.GroundLaunch
                ? Loadout.Air?.LaunchRoot(action) : null;
            TurnMotion = null;
            actionLengthOverride = 0;
            if (action != null)
                lockedTravelTarget = null;
            if (action != null && HasRootJump)
                rootJumpInterrupted = true;
            ResetBlink();
            airWindowAfterAction = 0f;
            endsAirBranch = false;
            HasRootStop = false;
            warpRemaining = action?.MotionWarp?.MaxCorrection ?? 0f;
            warpYawRemaining = action?.MotionWarp?.YawBudget ?? 0f;
            if (phase != FighterPhase.Dodge)
                ClearDodge();
            if (phase is FighterPhase.Stagger or FighterPhase.Down or FighterPhase.Broken)
            {
                ClearAirRoute();
                ClearAirHitHold();
            }
            ReactionClip = reaction;
            isRehearsal = rehearsal;
            blockedLift = false;
            Phase = phase;
            actionTime = 0;
            strikeIndex = 0;
            ComboLength = Move != null ? 1 : 0;
            strikeResult = StrikeResult.None;
            lastHitFrame = -1f;
            strikeStepStart = float.PositiveInfinity;
            comboInput = DuelAction.None;
            comboOpenerDirection = Vector2.zero;
            ActionVersion++;
            pendingRootDisplacement = Vector3.zero;
            pendingRootYaw = 0f;
            if (action != null)
            {
                velocity = Vector3.zero;
                EmitCues(action, -1f, 0f);
            }
        }

        private void EmitCues(DuelActionAsset action, float before, float after)
        {
            if (WonRound && action.Attack) return;
            // A whoosh has an attack of its own. Its crest should precede contact
            // even when the corresponding visible trail starts just two frames early.
            if (SwingSoundReached != null && action.Attack && action.ResolveWind() != StrikeWind.Off)
            {
                float lead = action.Action == DuelAction.AirDive ? .165f :
                    action.Space == ActionSpace.GroundLaunch ? .118f : action.HeavyImpact ? .107f : .08f;
                for (int i = 0; i < action.StrikeCount; ++i)
                {
                    var window = action.StrikeWindow(i);
                    int prior = i == 0 ? 0 : action.StrikeWindow(i-1).y;
                    float frame = Mathf.Max(prior, window.x - action.Rate * lead);
                    if (window.x < window.y && before < frame && after >= frame)
                        SwingSoundReached.Invoke(this, action);
                }
            }
            if (action.Attack && before < action.StrikeWindFrame && after >= action.StrikeWindFrame)
                SwingReached?.Invoke(this, action);
            if (action.Attack && action.ResolveWind() != StrikeWind.Off)
                for (int i = 1; i < action.StrikeCount; i++)
                {
                    Vector2Int window = action.StrikeWindow(i);
                    int wind = Mathf.Max(action.StrikeWindow(i - 1).y, window.x - 2);
                    if (window.x < window.y && before < wind && after >= wind)
                        SwingReached?.Invoke(this, action);
                }
            foreach (ActionCue cue in action.Cues)
                if (cue.Frame > before && cue.Frame <= after)
                    CueReached?.Invoke(action, cue);
        }

        private bool DefenseWindow() => CurrentAction != null &&
            ActionFrame >= CurrentAction.DefenseStart && ActionFrame < CurrentAction.DefenseEnd;

        private void TurnTowards(Vector3 direction, float delta)
        {
            if (IsAirborne || CurrentAction?.Space == ActionSpace.GroundLaunch)
                TurnInAir(direction, delta);
            else
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(direction), turnSpeed * delta);
        }

        private static Vector3 ToWorld(Vector3 forward, Vector2 input) =>
            Vector3.Cross(Vector3.up, forward) * input.x + forward * input.y;

        private static Vector3 Planar(Vector3 vector) => Vector3.ProjectOnPlane(vector, Vector3.up);

        private float CapsuleRadius => motor.radius * Mathf.Max(Mathf.Abs(transform.lossyScale.x), Mathf.Abs(transform.lossyScale.z));
    }
}
