using System;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelFighter
    {
        private const float LiftThreshold = .035f;
        private const float Gravity = 10.5f;
        // Both fighters connected on the same simulation step. With no carrier to
        // follow, a launcher still pops the opponent up but cannot earn hang time.
        internal static float UnpairedLift(float authoredSpeed) =>
            Mathf.Min(authoredSpeed, Mathf.Sqrt(2f * Gravity * .46f));
        private const float MaxJuggleSegment = 1.85f;
        private const float FollowupContactGrace = .52f;
        private const float AirTurnSmoothTime = .16f;
        private const float AirTurnSpeed = 190f;
        private const float DiveTurnSpeed = 720f;
        private float verticalSpeed;
        private DuelFighter landingRival;
        private Vector3 landingExit;

        private Vector3 SteerLanding(Vector3 travel, float delta)
        {
            var other = landingRival;
            Vector3 gap = Planar(transform.position - other.transform.position);
            float clearance = CapsuleRadius + other.CapsuleRadius + .06f;
            float top = other.transform.TransformPoint(other.motor.center).y +
                .5f * other.motor.height * other.transform.lossyScale.y;
            float sole = transform.TransformPoint(motor.center).y - .5f * motor.height * transform.lossyScale.y;
            if (sole + travel.y > top + .55f || sole < top - clearance ||
                (gap + Planar(travel)).sqrMagnitude >= clearance * clearance)
            {
                landingExit = Vector3.zero;
                return travel;
            }

            // Pick one exit on descent, so opposite steering cannot pin the capsule on a head.
            if (landingExit == Vector3.zero)
                landingExit = gap.sqrMagnitude > .01f ? gap.normalized :
                    Planar(travel).sqrMagnitude > .0001f ? Planar(travel).normalized : -other.transform.forward;
            Vector3 escape = landingExit * clearance - gap;
            return Vector3.up * travel.y + Vector3.ClampMagnitude(escape, 6f * delta);
        }
        private float rootJumpTime = -1f;
        private bool rootJumpInterrupted;
        private Quaternion rootJumpHeading;
        private Vector3 rootJumpVelocity;
        private float airTurnVelocity;
        private bool isRehearsal;
        private bool blockedLift;
        private float diveScale, diveClipRate, diveReleaseTime, diveForwardPerDrop, diveDownSpeed;
        private DuelActionAsset airRecoveryDodge;
        private DuelFighter juggleSource;
        private int juggleHitActionVersion;
        private float juggleHoldRemaining;
        private float juggleAge;
        private DuelFighter airChainTarget;
        private DuelFighter diveRival;
        private float airWindowAfterAction;
        private bool endsAirBranch;
        private DuelActionAsset previousAirMove;
        private int previousAirComboLength;
        private StrikeResult previousAirResult;

        public bool IsAirborne { get; private set; }
        public float AirWindow { get; private set; }
        public DuelStyle AirStyle { get; private set; }
        private bool HasRootJump => rootJumpTime >= 0f;
        internal bool PlayingRootJump => HasRootJump && !rootJumpInterrupted;
        internal float RootJumpRenderTime => Mathf.Max(0f, rootJumpTime - (1f - RenderAlpha) * Time.fixedDeltaTime);
        internal float RootJumpScale { get; private set; } = 1f;
        internal event Action<Vector3, Vector3> Jumped;
        internal event Action<Vector3, Vector3> AirDiveLanded;
        private bool AwaitingAirChainWindow => airWindowAfterAction > 0f;
        // A planned launcher may buffer an input, but only a confirmed lift earns hang time.
        private bool PreparingLaunch => AirStyle != null && Move?.Space == ActionSpace.GroundLaunch;
        private bool UsesPostActionAirChain => PreparingLaunch || AwaitingAirChainWindow || styleChain && Move?.Space == ActionSpace.Air;
        private bool HoldingAirChainHeight => AirWindow > 0f || AwaitingAirChainWindow;
        internal bool CarryingAirTarget => airChainTarget != null && airChainTarget.juggleSource == this &&
            airChainTarget.IsAirborne && HoldingAirChainHeight;
        internal bool CarriedByHit => juggleSource != null && CanFollowJuggleSource();
        internal bool RecoveringFromFailedLaunch => IsAirborne && Phase == FighterPhase.Recovery && CurrentAction == null;
        internal bool CanBufferAirInput(DuelAction input) => (PreparingLaunch || AwaitingAirChainWindow) &&
            (input == DuelAction.Quick || DuelCombo.IsBranchInput(input));
        internal bool ConfirmedAirLink(int sourceVersion) => CarryingAirTarget &&
            airChainTarget.juggleHitActionVersion == sourceVersion;
        internal bool ReadyForAirLink(int sourceVersion, DuelAction input) =>
            ActionVersion == sourceVersion + 1 && CanAct && IsAirborne &&
            ConfirmedAirLink(sourceVersion) && AirContinuation(input)?.To != null;
        private bool IsAirDiving => IsAirborne && CurrentAction != null && CurrentAction == Loadout.Air?.Dive;
        internal bool AirDiveLooping => IsAirDiving && ActionFrame + FrameTolerance >= CurrentAction.Motions[1].Frame;

        private bool TryStartJump()
        {
            if (HasRootJump || IsAirborne || !motor.isGrounded || Loadout.Air?.Jump is not { IsValid: true })
                return false;

            Vector3 takeoffVelocity = velocity;
            BeginAction(null, FighterPhase.Ready);
            ClearAirRoute();
            velocity = Vector3.zero;
            RootJumpScale = VisualRootScale();
            rootJumpHeading = transform.rotation;
            rootJumpVelocity = takeoffVelocity;
            rootJumpTime = 0f;
            return true;
        }

        private float VisualRootScale()
        {
            Animator visual = GetComponent<FighterPresentation>()?.VisualAnimator;
            return visual != null ? visual.humanScale * Mathf.Abs(visual.transform.lossyScale.y) : 1f;
        }

        private void TurnInAir(Vector3 direction, float delta)
        {
            float yaw = transform.eulerAngles.y;
            float target = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            float next = Mathf.SmoothDampAngle(yaw, target, ref airTurnVelocity, AirTurnSmoothTime, AirTurnSpeed, delta);
            float limit = AirTurnSpeed * delta;
            transform.Rotate(0f, Mathf.Clamp(Mathf.DeltaAngle(yaw, next), -limit, limit), 0f, Space.Self);
        }

        private bool TryStartAirDive(Vector3 wish, DuelFighter target)
        {
            var air = Loadout.Air;
            var dive = air?.Dive;
            if (!IsAirborne || IsAirDiving || (!CanAct && Move == null) ||
                dive == null || dive.Motions.Count < 2 || air.DiveLanding == null ||
                !PrepareDiveMotion(dive))
                return false;

            bool linked = CarryingAirTarget || Move?.Space == ActionSpace.Air && strikeResult == StrikeResult.Hit;
            ClearAirRoute();
            diveRival = linked ? target : null;
            ClearAirHitHold();
            verticalSpeed = 0f;
            styleChain = false;
            if (wish.sqrMagnitude > .01f && dive.CanTurnAt(0f))
                transform.rotation = Quaternion.LookRotation(wish);
            BeginAction(dive, FighterPhase.Windup);
            return true;
        }

        private bool PrepareDiveMotion(DuelActionAsset dive)
        {
            var track = dive.DiveStartRoot;
            var motion = dive.Motions[0];
            int loopFrame = dive.Motions[1].Frame;
            if (track is not { IsValid: true } || motion.Clip != track.Clip || loopFrame <= 0)
                return false;

            int from = dive.DiveReleaseFrames.x;
            int to = dive.DiveReleaseFrames.y;
            if (from < 0 || to <= from || to >= track.Samples.Length)
                return false;

            float sampleDelta = track.Duration / (track.Samples.Length - 1);
            float releaseSourceTime = to * sampleDelta;
            float clipStart = motion.ClipTime(0f);
            float clipEnd = motion.ClipTime(1f);
            Vector3 impulse = track.Samples[to] - track.Samples[from];
            if (releaseSourceTime <= clipStart || releaseSourceTime > clipEnd || impulse.y >= -.001f)
                return false;

            diveScale = VisualRootScale() * dive.RootMotionScale;
            diveClipRate = (clipEnd - clipStart) * dive.Rate / loopFrame;
            diveReleaseTime = (releaseSourceTime - clipStart) / diveClipRate;
            diveForwardPerDrop = Mathf.Max(0f, impulse.z) / -impulse.y;
            diveDownSpeed = -impulse.y * diveClipRate * diveScale / ((to - from) * sampleDelta);
            return true;
        }

        private void AimAirDive(Vector3 wish, float delta)
        {
            if (wish.sqrMagnitude <= .01f || AirDiveLooping)
                return;
            Vector2Int window = CurrentAction.TurnWindow;
            float from = Mathf.Max(ActionFrame, window.x);
            float to = Mathf.Min(ActionFrame + delta * CurrentAction.Rate, window.y);
            if (to > from)
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(wish),
                    DiveTurnSpeed * (to - from) / CurrentAction.Rate);
        }

        private float DiveClearance(DuelFighter other) => Mathf.Max(1.07f, CapsuleRadius + other.CapsuleRadius + .14f);

        private void StepAirDive(float delta)
        {
            var motion = CurrentAction.Motions[0];
            var track = CurrentAction.DiveStartRoot;
            float time = ActionFrame / CurrentAction.Rate;
            float startup = Mathf.Clamp(diveReleaseTime - time, 0f, delta);
            Vector3 travel = Vector3.zero;
            if (startup > 0f)
            {
                float source = motion.ClipTime(0f) + time * diveClipRate;
                Vector3 root = track.SignedPositionAt(source + startup * diveClipRate) - track.SignedPositionAt(source);
                travel = transform.TransformDirection(root * diveScale);
            }

            Vector3 heading = transform.forward;
            float falling = delta - startup;
            if (falling > 0f)
            {
                float nextDownSpeed = diveDownSpeed + Gravity * falling;
                float drop = (diveDownSpeed + nextDownSpeed) * .5f * falling;
                travel += (heading * diveForwardPerDrop - Vector3.up) * drop;
                diveDownSpeed = nextDownSpeed;
            }
            verticalSpeed = travel.y / Mathf.Max(.0001f, delta);
            if (diveRival != null && diveRival.Phase != FighterPhase.Down)
            {
                // A confirmed aerial string can finish in front of the rival. Remove only
                // excess forward travel, retaining gravity, manual redirection and free dives.
                Vector3 offset = Planar(diveRival.transform.position - transform.position);
                float distance = offset.magnitude;
                if (distance > .01f && distance < 2.7f)
                {
                    Vector3 axis = offset / distance;
                    float extra = Vector3.Dot(travel, axis) - Mathf.Max(0f, distance - DiveClearance(diveRival));
                    if (extra > 0f) travel -= extra * axis;
                }
            }
            CollisionFlags contacts = MoveCapsule(travel, delta, animatedHeight: true);
            if ((contacts & CollisionFlags.Below) == 0 || time + delta + FrameTolerance < diveReleaseTime)
                return;

            IsAirborne = false;
            verticalSpeed = 0f;
            Vector3 contact = transform.position;
            if (TryGetSurfaceAt(contact, out float floor))
                contact.y = floor;
            BeginAction(Loadout.Air.DiveLanding, FighterPhase.Landing);
            AirDiveLanded?.Invoke(contact, heading);
        }

        private bool TryAirRecoveryDodge(Vector3 wish)
        {
            if (Loadout.Air?.FallLoop is not AnimationClip falling)
                return false;

            if (airRecoveryDodge == null)
            {
                airRecoveryDodge = ScriptableObject.CreateInstance<DuelActionAsset>();
                airRecoveryDodge.hideFlags = HideFlags.HideAndDontSave;
                airRecoveryDodge.name = "Air Recovery Dodge";
                airRecoveryDodge.Action = DuelAction.Dodge;
                airRecoveryDodge.Space = ActionSpace.Air;
                airRecoveryDodge.Duration = 24;
                airRecoveryDodge.DodgeDistance = .95f;
                airRecoveryDodge.DodgeTravelSeconds = .22f;
                airRecoveryDodge.DefenseStart = 1;
                airRecoveryDodge.DefenseEnd = 11;
                airRecoveryDodge.Motions.Add(new ActionMotion { Clip = falling, Fade = .10f });
            }

            ClearDodge();
            dodgeDirection = wish.sqrMagnitude > .01f ? wish.normalized : -transform.forward;
            dodgeFacingOffset = Vector3.SignedAngle(dodgeDirection, transform.forward, Vector3.up);
            BeginAction(airRecoveryDodge, FighterPhase.Dodge);
            return true;
        }

        // Lucy bakes vertical displacement into the pose. Transfer the launcher curve to the motor once.
        internal bool UsesAirHeightCorrection => !isRehearsal;

        internal static float AirVisualOffsetAt(DuelActionAsset action, float frame) => action.Space switch
        {
            ActionSpace.GroundLaunch => LaunchHeight(action, frame),
            ActionSpace.Air => action.AirPoseOffset,
            _ => 0f
        };

        private DuelActionAsset ResolveStarter(DuelAction input, Vector3 wish, Vector3 basis, DuelStyle style)
        {
            DuelAirMoves moves = Loadout.Air;
            if (IsAirborne)
            {
                if (style != null)
                    return input == DuelAction.Quick ? Loadout.StyleChains.AirFollowup(style.Launch) : null;
                return input switch
                {
                    DuelAction.Quick => moves?.Quick,
                    DuelAction.Delayed => moves?.Delayed,
                    DuelAction.Thrust => moves?.Finisher,
                    _ => null
                };
            }
            if (style != null && input is DuelAction.Quick or DuelAction.AirOpener)
                return input == DuelAction.Quick ? style.Ground : style.Launch;
            if (input is DuelAction.AirOpener or DuelAction.ComboOpener)
            {
                Vector2 relative = new(Vector3.Dot(wish, Vector3.Cross(Vector3.up, basis)), Vector3.Dot(wish, basis));
                if (input == DuelAction.AirOpener)
                    return moves?.Launch(relative);
                DuelActionAsset starter = Loadout.Combo?.GroundOpener(relative);
                return starter != null && starter.Attack ? starter : null;
            }
            return GetMove(input);
        }

        private bool CanBeginInSpace(DuelActionAsset move) =>
            move.Space == ActionSpace.Air ? IsAirborne : !IsAirborne;

        internal DuelAction LegalAirEcho(DuelActionAsset clip, float distance)
        {
            if (clip == null || !IsAirborne || IsAirDiving || distance > clip.Reach + .12f) return DuelAction.None;
            if (clip.Action == DuelAction.AirDive)
                return clip == Loadout.Air?.DiveLanding && (CarryingAirTarget ||
                    Move?.Space == ActionSpace.Air && strikeResult == StrikeResult.Hit)
                    ? DuelAction.AirDive : DuelAction.None;
            if (!CanAct || !CarryingAirTarget || AirWindow <= 0f || AirStyle == null) return DuelAction.None;
            if (AirContinuation(DuelAction.Quick)?.To == clip) return DuelAction.Quick;
            if (AirContinuation(DuelAction.Branch)?.To == clip) return DuelAction.Branch;
            if (AirContinuation(DuelAction.BranchLeft)?.To == clip) return DuelAction.BranchLeft;
            if (AirContinuation(DuelAction.BranchRight)?.To == clip) return DuelAction.BranchRight;
            return DuelAction.None;
        }

        private ComboLink AirContinuation(DuelAction input)
        {
            if (AirWindow <= 0f || previousAirMove == null)
                return null;

            DuelCombo combo = Loadout.StyleChains;
            ComboLink link = combo.AirLink(previousAirMove, input, previousAirResult);
            if (link == null && input is DuelAction.BranchLeft or DuelAction.BranchRight)
                link = combo.AirLink(previousAirMove, DuelAction.Branch, previousAirResult);
            return link;
        }

        private void AdvanceAirRoute(DuelActionAsset move, DuelStyle starterStyle = null, bool linked = false)
        {
            if (move.Space == ActionSpace.GroundLaunch)
            {
                AirStyle = System.Array.Find(Loadout.Styles, style => style?.Launch == move);
                airChainTarget = null;
                AirWindow = 0f;
                airWindowAfterAction = 0f;
            }
            else if (move.Space == ActionSpace.Air)
            {
                if (starterStyle != null)
                    AirStyle = starterStyle;
                // Only an authored continuation may renew height. Repeated free swings cannot fly.
                airWindowAfterAction = linked ? roundRules.AirFollowupWindow : 0f;
                AirWindow = 0f;
            }
        }

        private void ClearAirRoute()
        {
            diveRival = null;
            AirStyle = null;
            AirWindow = airWindowAfterAction = 0f;
            previousAirMove = null;
            airChainTarget = null;
            StopRootJump();
            airTurnVelocity = 0f;
        }

        private void StopRootJump()
        {
            rootJumpTime = -1f;
            rootJumpInterrupted = false;
            rootJumpVelocity = Vector3.zero;
        }

        private void LiftFromHit(float speed)
        {
            IsAirborne = true;
            verticalSpeed = Mathf.Max(verticalSpeed, speed);
        }

        internal void RecoverFailedLaunch()
        {
            // The first contact frame precedes takeoff on all four styles. In that case
            // go straight to the grounded recovery, without manufacturing a jump.
            if (!IsAirborne)
            {
                LandFromFlight();
                return;
            }
            // Leave the attack clip and discard its queued root delta. Stay committed
            // until floor contact, so a buffered attack or dive cannot restart the lift.
            ClearAirRoute();
            BeginAction(null, FighterPhase.Recovery);
            verticalSpeed = Mathf.Min(verticalSpeed, -3.2f);
        }

        internal void FollowAirHit(DuelFighter attacker)
        {
            if (!IsAirborne || Phase == FighterPhase.Down)
                return;

            if (attacker.IsAirborne)
            {
                float heightError = attacker.transform.position.y - transform.position.y;
                verticalSpeed = attacker.verticalSpeed + Mathf.Clamp(heightError * 3f, -2.4f, 2.4f);
            }
            if (attacker.PreparingLaunch)
                attacker.airWindowAfterAction = attacker.roundRules.AirOpenerWindow;
            if (attacker.HoldingAirChainHeight && attacker.Move is DuelActionAsset move)
            {
                // On contact, end recovery at the actual link gate, never before the final strike.
                var next = attacker.Loadout.StyleChains.AirLink(move, DuelAction.Quick, StrikeResult.Hit);
                if (next == null || attacker.endsAirBranch)
                {
                    attacker.airWindowAfterAction = 0f;
                    attacker.airChainTarget = null;
                    verticalSpeed = Mathf.Min(verticalSpeed, 0f);
                    return;
                }
                attacker.actionLengthOverride = Mathf.Clamp(next.OpenFrame, move.LastHitEnd, move.Length);
                if (move.Space == ActionSpace.Air)
                    attacker.verticalSpeed = .95f;
                attacker.airChainTarget = this;
                juggleSource = attacker;
                juggleHitActionVersion = attacker.ActionVersion;
                juggleAge = 0f;
                juggleHoldRemaining = Mathf.Min(MaxJuggleSegment,
                    attacker.ActionTimeRemaining + attacker.airWindowAfterAction + FollowupContactGrace);
            }
        }

        private void ClearAirHitHold()
        {
            juggleSource = null;
            juggleHitActionVersion = 0;
            juggleHoldRemaining = 0f;
        }

        private bool CanFollowJuggleSource()
        {
            if (juggleSource == null || juggleSource.airChainTarget != this ||
                !juggleSource.HoldingAirChainHeight || juggleSource.Phase == FighterPhase.Down)
                return false;
            if (juggleSource.ActionVersion == juggleHitActionVersion || juggleSource.CurrentAction == null)
                return true;

            // Carry through a new swing only until its last possible contact. A hit renews the link.
            return juggleSource.Move?.Space == ActionSpace.Air &&
                !float.IsPositiveInfinity(juggleSource.SecondsUntilStrike);
        }

        private Vector3 ConstrainAirChainTravel(Vector3 rootDelta, float delta)
        {
            if (!CarryingAirTarget || airChainTarget.Phase == FighterPhase.Down)
                return rootDelta;

            Vector3 separation = Planar(airChainTarget.transform.position - transform.position);
            float distance = separation.magnitude;
            if (distance <= .001f)
                return rootDelta;

            // Ease the attacker into striking range, using the capsule for the entire path.
            // Do not move the victim horizontally or extend the hit box.
            Vector3 toward = separation / distance;
            // A confirmed lift pairs the two bodies at arm's length. Keep the
            // horizontal clearance independent from take-off and attack range.
            float stop = Mathf.Max(.79f, CapsuleRadius + airChainTarget.CapsuleRadius + .08f);
            if (distance > 2.7f || HasWallBetween(airChainTarget))
            {
                airChainTarget = null;
                return rootDelta;
            }
            float error = distance - stop;
            float step = Mathf.Clamp(error * (1f - Mathf.Exp(-9f * delta)), -1.2f * delta, 3.6f * delta);
            float advance = Mathf.Clamp(Vector3.Dot(rootDelta, toward), step, Mathf.Min(4.5f * delta, Mathf.Max(step, error)));
            Vector3 tangent = Vector3.ProjectOnPlane(rootDelta, toward);
            return toward * advance + Vector3.ClampMagnitude(tangent, .85f * delta);
        }

        private void StepFlight(Vector3 planar, float delta)
        {
            if (HasRootJump)
            {
                StepRootJump(planar, delta);
                return;
            }
            bool wasAirborne = IsAirborne;
            float beforeY = transform.position.y;
            float carryTime = 0f;
            if (juggleSource != null && !CanFollowJuggleSource())
                ClearAirHitHold();
            if (juggleSource != null)
            {
                carryTime = Mathf.Min(delta, juggleHoldRemaining);
                juggleHoldRemaining -= carryTime;
                juggleAge += carryTime;
            }
            float travelY;
            if (!blockedLift && CurrentAction?.Space == ActionSpace.GroundLaunch && CurrentAction.LaunchHeight != null &&
                ActionFrame < CurrentAction.Length)
            {
                float now = LaunchHeight(CurrentAction, ActionFrame);
                float next = LaunchHeight(CurrentAction, Mathf.Min(CurrentAction.Length, ActionFrame + delta * CurrentAction.Rate));
                if (!IsAirborne && next < LiftThreshold)
                {
                    MoveCapsule(planar, delta);
                    return;
                }
                travelY = IsAirborne ? next - now : next;
                if (IsAirborne && HoldingAirChainHeight && next <= now)
                {
                    blockedLift = true;
                    travelY = 0f;
                }
                else if (IsAirborne && next < LiftThreshold && next <= now)
                {
                    blockedLift = true;
                    travelY = Mathf.Min(travelY, -.06f);
                }
                IsAirborne = true;
                verticalSpeed = travelY / Mathf.Max(.0001f, delta);
            }
            else if (IsAirborne && HoldingAirChainHeight)
            {
                // A short arc on contact, easing into descent when the player waits to continue.
                float next = AirWindow > 0f ? Mathf.Max(-.85f, verticalSpeed - 2.8f * delta) :
                    CarryingAirTarget && CurrentAction?.Space == ActionSpace.Air ?
                        Mathf.Max(-.45f, verticalSpeed - 2.2f * delta) : 0f;
                travelY = .5f * (verticalSpeed + next) * delta;
                verticalSpeed = next;
            }
            else if (IsAirborne && carryTime > 0f && juggleSource.IsAirborne)
            {
                float recoil = .16f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(juggleAge / .38f));
                float heightError = juggleSource.transform.position.y + recoil - beforeY;
                float fallTime = delta - carryTime;
                verticalSpeed = -Gravity * fallTime;
                travelY = Mathf.Clamp(heightError * 13f, -6.5f, 8.6f) * carryTime + verticalSpeed * .5f * fallTime;
            }
            else if (IsAirborne)
            {
                float next = verticalSpeed - Gravity * delta;
                travelY = (verticalSpeed + next) * .5f * delta;
                verticalSpeed = next;
            }
            else
            {
                MoveCapsule(planar, delta);
                return;
            }

            CollisionFlags contacts = MoveCapsule(planar + Vector3.up * travelY, delta, animatedHeight: true);
            if (juggleSource != null && juggleHoldRemaining <= .0001f)
                ClearAirHitHold();
            if ((contacts & CollisionFlags.Above) != 0)
            {
                verticalSpeed = 0f;
                blockedLift = true;
            }
            if (!wasAirborne && IsAirborne)
                IsAirborne = transform.position.y > beforeY + .001f;
            else if (AirWindow > 0f)
            {
                AirWindow = AirWindow > delta + .0001f ? AirWindow - delta : 0f;
                if (AirWindow == 0f)
                    airChainTarget = null;
            }

            if (!IsAirborne || (contacts & CollisionFlags.Below) == 0 || travelY >= 0f)
                return;

            LandFromFlight();
        }

        private void StepRootJump(Vector3 planar, float delta)
        {
            DuelJumpMotion jump = Loadout.Air.Jump;
            Vector3 before = jump.PositionAt(rootJumpTime);
            rootJumpTime = Mathf.Min(jump.Duration, rootJumpTime + delta);
            Vector3 next = jump.PositionAt(rootJumpTime);
            Vector3 rootDelta = (next - before) * RootJumpScale;
            if (PlayingRootJump && Phase != FighterPhase.Landing)
                planar += rootJumpHeading * Planar(rootDelta);

            if (Phase == FighterPhase.Landing || (!IsAirborne && next.y <= 0f))
            {
                MoveCapsule(Phase == FighterPhase.Landing ? Vector3.zero : planar, delta);
                if (rootJumpTime >= jump.Duration)
                {
                    StopRootJump();
                    BeginAction(null, FighterPhase.Ready);
                }
                return;
            }

            bool wasAirborne = IsAirborne;
            Vector3 takeoff = transform.position;
            if (!wasAirborne && TryGetSurfaceAt(takeoff, out float ground))
                takeoff.y = ground;
            float beforeY = transform.position.y;
            float travelY = rootDelta.y;
            if (next.y <= 0f && travelY <= 0f)
                travelY -= .02f;
            if (Phase == FighterPhase.Dodge)
                rootJumpVelocity = Vector3.zero;
            planar += rootJumpVelocity * delta;
            CollisionFlags contacts = MoveCapsule(planar + Vector3.up * travelY, delta, animatedHeight: true);
            IsAirborne |= transform.position.y > beforeY + .001f;
            if (!wasAirborne && IsAirborne)
                Jumped?.Invoke(takeoff, rootJumpVelocity.sqrMagnitude > .01f ? rootJumpVelocity.normalized : transform.forward);
            if ((contacts & CollisionFlags.Sides) != 0)
                rootJumpVelocity = Vector3.zero;
            verticalSpeed = rootDelta.y / delta;
            if ((contacts & CollisionFlags.Above) != 0)
            {
                StopRootJump();
                verticalSpeed = 0f;
                if (!IsAirborne)
                    LandFromFlight();
                return;
            }

            if (travelY > 0f)
                return;
            if ((contacts & CollisionFlags.Below) != 0)
            {
                // Play the source clip's own landing when its foot contact matches the floor.
                if (PlayingRootJump && next.y * RootJumpScale <= .06f)
                {
                    IsAirborne = false;
                    verticalSpeed = 0f;
                    rootJumpVelocity = velocity = Vector3.zero;
                    airTurnVelocity = 0f;
                    Phase = FighterPhase.Landing;
                }
                else
                    LandFromFlight();
            }
            else if (next.y <= 0f)
                StopRootJump();
        }

        private void LandFromFlight()
        {
            landingExit = Vector3.zero;
            IsAirborne = false;
            verticalSpeed = 0f;
            velocity = Vector3.zero;
            ClearAirRoute();
            ClearAirHitHold();
            if (Phase is not (FighterPhase.Down or FighterPhase.Stagger or FighterPhase.Broken))
            {
                var landing = Loadout.Air?.Landing;
                BeginAction(landing, landing != null ? FighterPhase.Landing : FighterPhase.Ready);
            }
        }

        private static float LaunchHeight(DuelActionAsset action, float frame) =>
            action.LaunchHeight?.Evaluate(frame) ?? 0f;
    }
}
