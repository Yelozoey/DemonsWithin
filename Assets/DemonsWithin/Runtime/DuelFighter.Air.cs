using System;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelFighter
    {
        private const float LiftThreshold = .035f;
        private const float Gravity = 10.5f;
        private const float AirHitHoldSeconds = .7f;
        private const float AirTurnSmoothTime = .16f;
        private const float AirTurnSpeed = 190f;
        private const float DiveTurnSpeed = 720f;
        private float verticalSpeed;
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
        private DuelFighter airChainTarget;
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
        private bool UsesPostActionAirChain => AwaitingAirChainWindow || styleChain && Move?.Space == ActionSpace.Air;
        private bool HoldingAirChainHeight => AirWindow > 0f || AwaitingAirChainWindow;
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

        private bool TryStartAirDive(Vector3 wish)
        {
            var air = Loadout.Air;
            var dive = air?.Dive;
            if (!IsAirborne || IsAirDiving || (!CanAct && Move == null) ||
                dive == null || dive.Motions.Count < 2 || air.DiveLanding == null ||
                !PrepareDiveMotion(dive))
                return false;

            ClearAirRoute();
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

        private void AdvanceAirRoute(DuelActionAsset move, DuelStyle starterStyle = null)
        {
            if (move.Space == ActionSpace.GroundLaunch)
            {
                AirStyle = System.Array.Find(Loadout.Styles, style => style?.Launch == move);
                airChainTarget = null;
                AirWindow = 0f;
                airWindowAfterAction = AirStyle != null ? roundRules.AirOpenerWindow : 0f;
            }
            else if (move.Space == ActionSpace.Air)
            {
                if (starterStyle != null)
                    AirStyle = starterStyle;
                airWindowAfterAction = AirWindow > 0f ? roundRules.AirFollowupWindow : 0f;
                AirWindow = 0f;
            }
        }

        private void ClearAirRoute()
        {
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

        internal void FollowAirHit(DuelFighter attacker)
        {
            if (!IsAirborne || Phase == FighterPhase.Down)
                return;

            if (attacker.IsAirborne)
            {
                float heightError = attacker.transform.position.y - transform.position.y;
                verticalSpeed = attacker.verticalSpeed + Mathf.Clamp(heightError * 3f, -2.4f, 2.4f);
            }
            if (attacker.HoldingAirChainHeight)
            {
                juggleSource = attacker;
                juggleHitActionVersion = attacker.ActionVersion;
                juggleHoldRemaining = AirHitHoldSeconds;
                if (attacker.CurrentAction?.Space == ActionSpace.GroundLaunch)
                    attacker.airChainTarget = this;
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
            if (juggleSource == null || !juggleSource.HoldingAirChainHeight)
                return false;
            if (juggleSource.ActionVersion == juggleHitActionVersion || juggleSource.CurrentAction == null)
                return true;

            // Carry through a new swing only until its last possible contact. A hit renews the link.
            return juggleSource.Move?.Space == ActionSpace.Air &&
                !float.IsPositiveInfinity(juggleSource.SecondsUntilStrike);
        }

        private Vector3 ConstrainAirChainTravel(Vector3 rootDelta)
        {
            if (!HoldingAirChainHeight || airChainTarget == null || !airChainTarget.IsAirborne ||
                airChainTarget.Phase == FighterPhase.Down)
                return rootDelta;

            if (CurrentAction?.Space == ActionSpace.GroundLaunch)
                return Vector3.zero;

            Vector3 separation = Planar(airChainTarget.transform.position - transform.position);
            float distance = separation.magnitude;
            if (distance <= .001f)
                return rootDelta;

            // Clip the authored lunge along the launcher's target line without steering player input.
            Vector3 toward = separation / distance;
            float stop = Mathf.Max(.86f, CapsuleRadius + airChainTarget.CapsuleRadius + .05f);
            float excess = Mathf.Max(0f, Vector3.Dot(rootDelta, toward) - Mathf.Max(0f, distance - stop));
            return rootDelta - toward * excess;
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
                travelY = 0f;
                verticalSpeed = 0f;
            }
            else if (IsAirborne && carryTime > 0f && juggleSource.IsAirborne)
            {
                float heightError = juggleSource.transform.position.y - beforeY;
                float fallTime = delta - carryTime;
                verticalSpeed = -Gravity * fallTime;
                travelY = Mathf.Clamp(heightError * 8f, -4.2f, 4.2f) * carryTime + verticalSpeed * .5f * fallTime;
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
            IsAirborne = false;
            verticalSpeed = 0f;
            velocity = Vector3.zero;
            ClearAirRoute();
            ClearAirHitHold();
            if (Phase is not (FighterPhase.Down or FighterPhase.Stagger or FighterPhase.Broken) && Loadout.Air?.Landing is DuelActionAsset landing)
                BeginAction(landing, FighterPhase.Landing);
        }

        private static float LaunchHeight(DuelActionAsset action, float frame) =>
            action.LaunchHeight?.Evaluate(frame) ?? 0f;
    }
}
