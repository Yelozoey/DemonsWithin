using Animancer;
using System.Collections.Generic;
using UniVRM10;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Rendering;

namespace DemonsWithin
{
    [DefaultExecutionOrder(80)]
    public sealed class FighterPresentation : MonoBehaviour
    {
        [SerializeField] private DuelFighter fighter;
        [SerializeField] private AnimancerComponent animancer;
        [SerializeField] private string avatarResource;
        [SerializeField, Range(0f, 25f)] private float idleSkirtAngle;
        [SerializeField] private bool skirtArmCollision;
        [SerializeField] private bool suppressShadowCasting;
        [SerializeField] private bool useCourtyardLighting;
        [SerializeField, Min(0f)] private float soleOffset = .012f;
        [SerializeField] private UnityEvent<string> namedEvent = new();

        private enum LocomotionPhase { Idle, Start, Loop, Stop, CombatIdle, CombatExit, Turn, Settle }
        private enum QuietExit { None, Guard, Reaction, Landing }
        private QuietExit quietExit;
        private float stalledFor;
        private float airFollowThroughUntil;

        private DuelAnimationProfile profile;
        private Vrm10Instance vrm;
        private LocomotionClips locomotion;
        private LocomotionPhase locomotionPhase;
        private DuelGait locomotionGait;
        private float locomotionUntil;
        private Vector3 lastStride;
        private bool shortStop;
        private float stopStart;
        private float animationTime;
        private bool pausedForImpact;
        private DuelActionAsset contactMove;
        private int contactWindow;
        private DuelFighter contactTarget;
        private readonly DuelContactReach contactReach = new();
        private bool samplingContact;
        private bool refreshContact;
        private float contactLead;
        private int arcTrials;
        private float authoredGap, heldFrame;
        private bool restoreRate;
        private float actionSpeed;
        private Renderer[] blinkRenderers;
        private bool[] blinkRendererVisibility;
        private AnimancerState state;
        private AnimationClip currentClip;
        private int presentedAction = -1;
        private int presentedMotion = -1;
        private int observedActionVersion = -1;
        private int observedAttackRecovery = -1;
        private int recoveryRootVersion = -1;
        private RecoveryFootPlacement recoveryFeet;
        private DuelSkirtFit skirtFit;
        private readonly List<AirMotionSample> airMotionSamples = new();
        private AnimancerState rootJumpState;
        private Quaternion lastRenderRotation;
        private Attachment modelAttachment;
        private float groundedModelOffset;

        private readonly struct AirMotionSample
        {
            public readonly AnimancerState State;
            private readonly DuelActionAsset action;
            private readonly ActionMotion motion;
            private readonly int endFrame;

            public AirMotionSample(AnimancerState state, DuelActionAsset action, int index)
            {
                State = state;
                this.action = action;
                motion = action.Motions[index];
                endFrame = action.MotionEnd(index);
            }

            public float WeightedHeight
            {
                get
                {
                    float progress = Mathf.InverseLerp(motion.ClipTime(0f), motion.ClipTime(1f), (float)State.Time);
                    float frame = Mathf.Lerp(motion.Frame, endFrame, progress);
                    return State.Weight * DuelFighter.AirVisualOffsetAt(action, frame);
                }
            }
        }

        private readonly struct Attachment
        {
            private readonly Transform item;
            private readonly Vector3 offset;
            private readonly Quaternion rotation;

            public Attachment(Transform item, Transform fighter)
            {
                this.item = item;
                offset = item == null ? Vector3.zero : fighter.InverseTransformPoint(item.position);
                rotation = item == null ? Quaternion.identity : Quaternion.Inverse(fighter.rotation) * item.rotation;
            }

            public void Apply(Pose pose, Vector3 scale)
            {
                if (item != null)
                    item.SetPositionAndRotation(pose.position + pose.rotation * Vector3.Scale(offset, scale),
                        pose.rotation * rotation);
            }
        }

        public AnimationClip PlayingClip => currentClip;
        internal bool TryGetActionFrame(DuelActionAsset move, out float frame)
        {
            frame = 0f;
            if (move == null || state == null || presentedMotion < 0 || presentedMotion >= move.Motions.Count)
                return false;
            ActionMotion motion = move.Motions[presentedMotion];
            if (motion.Clip != currentClip || currentClip == null) return false;
            float time = Mathf.InverseLerp(motion.ClipTime(0), motion.ClipTime(1), (float)state.Time);
            frame = Mathf.Lerp(motion.Frame, move.MotionEnd(presentedMotion), time);
            return true;
        }
        public GameObject AvatarPrefab => string.IsNullOrEmpty(avatarResource) ? null : Resources.Load<GameObject>(avatarResource);
        public Animator VisualAnimator => animancer != null ? animancer.Animator : null;
        public float IdleSkirtAngle => idleSkirtAngle;
        public bool SkirtLimbCollision => skirtArmCollision;
        public bool SuppressesShadowCasting => suppressShadowCasting;
        public bool UsesCourtyardLighting => useCourtyardLighting;

        private void Awake()
        {
            Animator animator = BindAvatar(animancer.Animator);
            animator.updateMode = AnimatorUpdateMode.Normal;
            animator.applyRootMotion = true;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            if (!animator.TryGetComponent(out FighterRootMotion rootMotion))
                rootMotion = animator.gameObject.AddComponent<FighterRootMotion>();
            rootMotion.Bind(this);
            recoveryFeet = new RecoveryFootPlacement(animator);
            lastRenderRotation = fighter.transform.rotation;
            modelAttachment = new Attachment(animator.transform, fighter.transform);
            fighter.CueReached += PlayCue;
            fighter.ContactReached += OnContact;
        }

        private Animator BindAvatar(Animator original)
        {
            bool wantsAvatar = isActiveAndEnabled && !string.IsNullOrEmpty(avatarResource);
            GameObject source = wantsAvatar ? AvatarPrefab : null;
            Animator replacement = CreateAvatarVisual(source, original, suppressShadowCasting, useCourtyardLighting);
            if (replacement == null)
            {
                // VRM-equipped prefabs keep their legacy model inactive during scene loading.
                if (wantsAvatar)
                    original.gameObject.SetActive(true);
                if (suppressShadowCasting)
                    DisableShadowCasting(original);
                return original;
            }

            replacement.TryGetComponent(out vrm);
            if (skirtArmCollision)
                DuelSkirtFit.AttachLimbCollisions(replacement, vrm);
            skirtFit = new DuelSkirtFit(replacement, idleSkirtAngle);
            animancer.Animator = replacement;
            original.gameObject.SetActive(false);
            return replacement;
        }

        public static Animator CreateAvatarVisual(GameObject source, Animator original, bool suppressShadowCasting = false,
            bool useCourtyardLighting = false)
        {
            if (original == null || source == null || !source.TryGetComponent(out Animator imported) ||
                imported.avatar == null || !imported.avatar.isHuman || !imported.avatar.isValid)
                return null;

            Transform previous = original.transform;
            GameObject visual = Instantiate(source, previous.parent);
            visual.name = source.name;
            visual.transform.SetLocalPositionAndRotation(previous.localPosition, previous.localRotation);
            Animator animator = visual.GetComponent<Animator>();
            float scale = original.humanScale / Mathf.Max(.01f, animator.humanScale);
            visual.transform.localScale = previous.localScale * scale;
            if (visual.TryGetComponent(out Vrm10Instance instance))
                instance.UpdateType = Vrm10Instance.UpdateTypes.None;
            KeepSkinnedBoundsCurrent(animator);
            LucyAppearance.Attach(source, animator, useCourtyardLighting);
            if (suppressShadowCasting)
                DisableShadowCasting(animator);
            return animator;
        }

        private static void DisableShadowCasting(Animator animator)
        {
            foreach (Renderer renderer in animator.GetComponentsInChildren<Renderer>(true))
                renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        public static void KeepSkinnedBoundsCurrent(Animator animator)
        {
            foreach (var mesh in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                mesh.updateWhenOffscreen = true;
        }

        private void Start() => profile = fighter.Loadout != null ? fighter.Loadout.Animation : null;

        private float FrameSeconds
        {
            get
            {
#if UNITY_EDITOR
                if (manualFrame > 0f) return manualFrame;
#endif
                return Time.deltaTime;
            }
        }

#if UNITY_EDITOR
        private float manualFrame;
        internal string ObservedLocomotion => locomotionPhase.ToString();
        internal float ObservedSpeed => state?.Speed ?? 0f;
        internal float BlendWeight => state?.Weight ?? 0f;
        internal float Cycle => state?.NormalizedTime ?? 0f;

        // Advance the real Animancer graph and OnAnimatorMove callbacks
        // between headless combat steps, including the final pose pass.
        internal void StepAnimation(float dt)
        {
            if (profile == null) Start();
            manualFrame = dt;
            try
            {
                Update();
                animancer.Graph.Evaluate(dt);
                LateUpdate();
            }
            finally { manualFrame = 0f; }
        }

        internal void SampleFlow(float delta)
        {
            if (profile == null) Start();
            animationTime += delta - Time.deltaTime;
            Update();
        }
#endif

        private void OnDisable() => SetBlinkVisibility(false);

        internal void FreezeForFilm()
        {
            enabled = false;
            animancer.Graph.IsGraphPlaying = false;
            VisualAnimator.enabled = false;
        }

        internal void ReplayHidden(bool hidden) => SetBlinkVisibility(hidden);

        private void OnDestroy()
        {
            fighter.CueReached -= PlayCue;
            fighter.ContactReached -= OnContact;
        }

        private void OnContact(DuelActionAsset move, int window, DuelFighter target)
        {
            contactMove = move;
            contactWindow = window;
            contactTarget = target;
            arcTrials = 0;
            authoredGap = heldFrame = 0f;
        }

        internal void RecordArc(DuelContactSample sample)
        {
            if (arcTrials == 0) return;
            sample.probes = arcTrials;
            sample.gapBefore = authoredGap;
            sample.chosenFrame = heldFrame;
        }

        // The same spinning kick contacts a leaning shoulder later than an
        // upright torso. Search only the already-resolved active window. Time
        // sampling is silent: the graph is paused and ApplyRootMotion rejects
        // these poses. Only the final MoveTime advances the motor.
        private float KickContactFrame(DuelActionAsset move, ActionMotion motion, int end, float authored)
        {
            if (contactTarget == null || move.Space != ActionSpace.Ground || move.Action == DuelAction.AirDive ||
                move.ResolveWind() is not (StrikeWind.Kick or StrikeWind.Heel) ||
                !TryGetActionFrame(move, out float last)) return authored;
            Vector2Int window = move.StrikeWindow(contactWindow);
            float first = Mathf.Max(window.x, last);
            float limit = Mathf.Min(window.y - 1, end);
            if (first >= limit || last > authored + 2f) return authored;
            Animator target = contactTarget.GetComponent<FighterPresentation>()?.VisualAnimator;
            if (target == null) return authored;

            float saved = (float)state.Time;
            float basis = Mathf.Max(authored, first);
            heldFrame = basis;
            try
            {
                if (!Sample(basis, out authoredGap) || authoredGap < .16f) return basis;
                float best = authoredGap - .04f;
                float mid = Mathf.Min(limit, basis + 2.5f);
                Consider(mid);
                if (best > .09f && limit > mid + .5f) Consider(Mathf.Min(limit, basis + 3.75f));
                if (best > .09f && first < basis - .5f) Consider(first);
                else if (best > .20f && limit > basis + 4.25f)
                {
                    // A high kick can skim over a crouched sidestep until
                    // the descending half of the arc. The fourth probe is
                    // shared with the earlier edge, never an extra evaluation.
                    Consider(Mathf.Min(limit, basis + 5.6f));
                }
                return heldFrame;

                void Consider(float frame)
                {
                    if (!Sample(frame, out float gap)) return;
                    float score = Mathf.Max(0f, gap) + Mathf.Abs(frame - basis) * .008f;
                    if (score >= best) return;
                    best = score;
                    heldFrame = frame;
                }

                bool Sample(float frame, out float gap)
                {
                    gap = 0;
                    float time = motion.ClipTime(Mathf.InverseLerp(motion.Frame, end, frame));
                    float advance = (time - saved) / Mathf.Max(.01f, actionSpeed);
                    if (advance < -.0001f || advance > .125f) return false;
                    state.Time = time;
                    animancer.Graph.Evaluate(0f);
                    if (!DuelContactSurface.Find(VisualAnimator, target, true, out var contact)) return false;
                    gap = contact.Gap;
                    arcTrials++;
                    return true;
                }
            }
            finally
            {
                state.Time = saved;
                animancer.Graph.Evaluate(0f);
            }
        }

        // Hit stop can begin between animation evaluations. Land on the strike
        // pose once, then hold it. MoveTime keeps the intervening root motion.
        private void SampleContact()
        {
            DuelActionAsset move = contactMove;
            if (move == null || presentedMotion < 0 || presentedMotion >= move.Motions.Count ||
                state == null || state.Speed <= 0f || contactWindow < 0 || contactWindow >= move.StrikeCount)
                return;
            ActionMotion motion = move.Motions[presentedMotion];
            if (motion.Clip != currentClip || currentClip == null) return;
            int end = move.MotionEnd(presentedMotion);
            float frame = move.ContactFrame(contactWindow);
            if (frame < motion.Frame || frame > end) return;
            frame = KickContactFrame(move, motion, end, frame);
            float desired = motion.ClipTime(Mathf.InverseLerp(motion.Frame, end, frame));
            float lead = (desired - (float)state.Time) / Mathf.Max(.01f, actionSpeed);
            if (arcTrials > 0 && Mathf.Abs(lead) < .0001f) refreshContact = true;
            if (lead <= 0f || lead > .125f) return;
            samplingContact = true;
            try
            {
                state.MoveTime(desired, false);
                animancer.Graph.Evaluate(0f);
                contactLead = Mathf.Max(contactLead, 0f) + lead;
                refreshContact = true;
            }
            finally { samplingContact = false; }
        }

        private void Update()
        {
            if (profile == null)
                return;
            if (fighter.ImpactPaused != pausedForImpact)
            {
                pausedForImpact = fighter.ImpactPaused;
                animancer.Graph.IsGraphPlaying = !pausedForImpact;
                if (pausedForImpact) SampleContact();
            }
            if (pausedForImpact)
                return;
            contactMove = null;
            contactTarget = null;

            if (observedActionVersion != fighter.ActionVersion)
            {
                observedActionVersion = fighter.ActionVersion;
                recoveryFeet.Clear();
                if (locomotionPhase is LocomotionPhase.Start or LocomotionPhase.Loop or LocomotionPhase.Stop)
                {
                    locomotionPhase = LocomotionPhase.Idle;
                    locomotion = null;
                }
            }
            animationTime += FrameSeconds;
            DuelActionAsset action = fighter.CurrentAction;
            if (action != null && !(fighter.CarriedByHit && fighter.Phase == FighterPhase.Stagger &&
                fighter.ActionFrame >= action.Length))
                PlayAction(action);
            else
                PlayLocomotion();
        }

        public void ApplyRootMotion(Vector3 deltaPosition, Quaternion deltaRotation)
        {
            if (fighter.ImpactPaused && !samplingContact)
                return;
            Quaternion toSimulation = fighter.transform.rotation * Quaternion.Inverse(lastRenderRotation);
            if (presentedMotion >= 0 && presentedAction == fighter.ActionVersion)
                fighter.QueueRootMotion(toSimulation * deltaPosition, deltaRotation);
            else if (fighter.WantsMovement && locomotionPhase is LocomotionPhase.Start or LocomotionPhase.Loop &&
                currentClip != null && currentClip.averageSpeed.sqrMagnitude > .01f)
            {
                float stride = Vector3.ProjectOnPlane(deltaPosition, Vector3.up).magnitude;
                fighter.SampleStride(stride, FrameSeconds);
            }
            else if (recoveryRootVersion >= 0 && recoveryRootVersion == fighter.ActionVersion)
            {
                recoveryFeet.AddBlockedOffset(fighter.ApplyRecoveryRootMotion(toSimulation * deltaPosition, attackRecovery: true));
                if (state.Weight >= 1f)
                    recoveryRootVersion = -1;
            }
            else if (locomotionPhase == LocomotionPhase.Stop)
            {
                Vector3 step = toSimulation * deltaPosition;
                float elapsed = animationTime - stopStart;
                if (shortStop && elapsed < .22f)
                {
                    // The animated root jumps between two clip origins as the
                    // weights change. Decelerate from the last physical step and
                    // hand back to the authored heel plant as the blend ends.
                    float dt = FrameSeconds;
                    float t = Mathf.Clamp01((elapsed + dt * .5f) / .22f);
                    var end = Vector3.ClampMagnitude(Vector3.ProjectOnPlane(step, Vector3.up), .66f * dt);
                    if (Vector3.Dot(end, lastStride) < 0f) end = Vector3.zero;
                    step = lastStride * (dt * (1f - t) * (1f - t)) + end * t;
                }
                fighter.ApplyRecoveryRootMotion(step);
            }
            else if (locomotionPhase == LocomotionPhase.CombatExit)
                fighter.ApplyRecoveryRootMotion(toSimulation * deltaPosition, attackRecovery: true);
        }

        private void LateUpdate()
        {
            SetBlinkVisibility(fighter.BlinkHidden);
            if (fighter.ImpactPaused && !refreshContact)
                return;
            refreshContact = false;
            Pose pose = fighter.GetRenderPose();
            lastRenderRotation = pose.rotation;
            Vector3 scale = fighter.transform.lossyScale;
            Pose modelPose = pose;
            if (fighter.TryGetSurfaceAt(pose.position, out float surface))
            {
                modelPose.position.y = surface + soleOffset * scale.y;
                groundedModelOffset = modelPose.position.y - pose.position.y;
            }
            else if (fighter.IsAirborne)
                modelPose.position.y += groundedModelOffset;
            if (rootJumpState != null)
            {
                if (rootJumpState != state && rootJumpState.Weight <= 0f)
                    rootJumpState = null;
                else
                    modelPose.position.y -= rootJumpState.Weight * fighter.RootJumpScale *
                        fighter.Loadout.Air.Jump.PositionAt((float)rootJumpState.Time).y;
            }
            for (int i = airMotionSamples.Count - 1; i >= 0; i--)
            {
                AirMotionSample sample = airMotionSamples[i];
                if (sample.State.Weight <= 0f && sample.State != state)
                    airMotionSamples.RemoveAt(i);
                else
                    modelPose.position.y -= sample.WeightedHeight;
            }
            modelAttachment.Apply(modelPose, scale);
            if (fighter.ImpactPaused)
            {
                if (contactTarget != null && contactMove != null && fighter.Move == contactMove &&
                    contactMove.Action != DuelAction.AirDive)
                {
                    var wind = contactMove.ResolveWind();
                    bool foot = wind is StrikeWind.Kick or StrikeWind.Heel;
                    var target = contactTarget.GetComponent<FighterPresentation>()?.VisualAnimator;
                    if (DuelContactSurface.Find(VisualAnimator, target, foot, out var body))
                        contactReach.Land(VisualAnimator, presentedAction, body, foot,
                            wind == StrikeWind.RisingFist && contactMove.Space == ActionSpace.GroundLaunch);
                }
                contactMove = null;
                contactTarget = null;
            }
            else if (FrameSeconds > 0f)
                contactReach.Release(presentedAction, FrameSeconds);
            // During a side stop the previous support may be opposite to the
            // one in the authored clip. Transfer it before returning to idle.
            bool grounded = !fighter.IsAirborne && fighter.CurrentAction == null && !fighter.PlayingRootJump;
            if (grounded && locomotionPhase == LocomotionPhase.Idle && state != null && state.Weight >= .99f)
                recoveryFeet.ObserveIdle(modelPose.position.y);
            recoveryFeet.Plant(grounded && locomotionPhase is LocomotionPhase.Start or LocomotionPhase.Loop,
                grounded && locomotionPhase is LocomotionPhase.Stop or LocomotionPhase.Turn,
                FrameSeconds, fighter.ActualVelocity.magnitude,
                shortStop && locomotionPhase == LocomotionPhase.Stop ? animationTime - stopStart : -1f,
                modelPose.position.y);
            bool transfer = !fighter.IsAirborne && !fighter.PlayingRootJump && !fighter.BlinkHidden &&
                (fighter.WantsMovement || fighter.Phase is FighterPhase.Guard or FighterPhase.Windup or FighterPhase.Dodge);
            recoveryFeet.BlendRelease(transfer, FrameSeconds, fighter.transform.position);
            if (fighter.CurrentAction != null || fighter.WantsMovement || fighter.IsAirborne || fighter.PlayingRootJump)
                recoveryFeet.Clear();
            else
                recoveryFeet.Apply(recoveryRootVersion == fighter.ActionVersion, animationTime);
            skirtFit?.Apply(fighter.CurrentAction == null && !fighter.IsAirborne && !fighter.WantsMovement &&
                currentClip == profile?.Idle, FrameSeconds);
            if (vrm != null)
                vrm.Runtime.Process();
            skirtFit?.FitBesideHands();
        }

        private void SetBlinkVisibility(bool hidden)
        {
            if (hidden == (blinkRenderers != null))
                return;
            if (hidden)
            {
                blinkRenderers = VisualAnimator.GetComponentsInChildren<Renderer>(true);
                blinkRendererVisibility = new bool[blinkRenderers.Length];
                for (int i = 0; i < blinkRenderers.Length; i++)
                {
                    blinkRendererVisibility[i] = blinkRenderers[i].forceRenderingOff;
                    blinkRenderers[i].forceRenderingOff = true;
                }
                return;
            }

            for (int i = 0; i < blinkRenderers.Length; i++)
                if (blinkRenderers[i] != null)
                    blinkRenderers[i].forceRenderingOff = blinkRendererVisibility[i];
            blinkRenderers = null;
            blinkRendererVisibility = null;
        }

        private void PlayAction(DuelActionAsset action)
        {
            int index = action.MotionAt(fighter.ActionFrame);
            if (presentedAction == fighter.ActionVersion && presentedMotion == index)
            {
                if (index >= 0 && fighter.ActionFrame >= action.Length && state.Speed != 0f && !fighter.AirDiveLooping)
                {
                    state.Time = fighter.ReactionClip != null ? ReactionEnd(action) : action.Motions[index].ClipTime(1f);
                    state.Speed = 0f;
                    contactLead = 0f;
                    restoreRate = false;
                }
                else if (contactLead > 0f && FrameSeconds > 0f)
                {
                    // Ease back into the clip's original clock without rewinding.
                    float repay = Mathf.Min(contactLead, FrameSeconds * .42f);
                    state.Speed = actionSpeed * (1f - repay / FrameSeconds);
                    contactLead -= repay;
                    restoreRate = true;
                }
                else if (restoreRate)
                {
                    restoreRate = false;
                    state.Speed = actionSpeed;
                }
                return;
            }
            presentedAction = fighter.ActionVersion;
            presentedMotion = index;
            quietExit = QuietExit.None;
            recoveryRootVersion = -1;
            fighter.HasRootStop = false;
            locomotionPhase = LocomotionPhase.Idle;
            locomotion = null;
            if (index < 0)
            {
                Play(profile.Idle, profile.LocomotionFade);
                return;
            }

            ActionMotion motion = action.Motions[index];
            float frames = action.MotionEnd(index) - motion.Frame;
            AnimationClip reaction = fighter.ReactionClip;
            if (action == fighter.Loadout.Air?.Landing)
                quietExit = QuietExit.Landing;
            else if (action.Action == DuelAction.Guard)
                quietExit = QuietExit.Guard;
            else if (action.Action == DuelAction.HitStun && reaction != null && !fighter.IsAirborne)
                quietExit = QuietExit.Reaction;
            float start = reaction != null ? 0f : motion.ClipTime(0f);
            float end = reaction != null ? ReactionEnd(action) : motion.ClipTime(1f);
            AnimancerState actionState = Play(reaction != null ? reaction : motion.Clip, motion.Fade, start);
            actionState.Speed = actionSpeed = (end - start) * action.Rate / frames;
            contactLead = 0f;
            restoreRate = false;
            if (fighter.UsesAirHeightCorrection && !action.ExtractedAirHeight && reaction == null &&
                action.Space is ActionSpace.GroundLaunch or ActionSpace.Air)
                airMotionSamples.Add(new AirMotionSample(actionState, action, index));
        }

        private float ReactionEnd(DuelActionAsset action) =>
            Mathf.Min(fighter.ReactionClip.length, (float)action.Length / action.Rate);

        // The action clock stops at the first playable tick. A stationary character
        // can finish unloading the planted leg without adding any combat lockout.
        // This path is entered only after actions, turns, air and movement declined.
        private bool SettleToIdle(bool wasAction, AnimationClip idle)
        {
            if (wasAction && state != null && currentClip != null && !currentClip.isLooping)
            {
                float played = Mathf.Clamp((float)state.Time, 0f, currentClip.length);
                float remaining = currentClip.length - played;
                switch (quietExit)
                {
                    case QuietExit.Guard when played > .015f:
                        state.Speed = -1f;
                        locomotionUntil = animationTime + Mathf.Min(.17f, played);
                        break;
                    case QuietExit.Reaction when remaining > .22f:
                        state.Speed = 1f;
                        locomotionUntil = animationTime + .205f;
                        break;
                    case QuietExit.Landing when remaining > .02f:
                        state.Speed = Mathf.Max(1f, remaining / .25f);
                        locomotionUntil = animationTime + remaining / state.Speed;
                        break;
                    default:
                        return false;
                }
                locomotionPhase = LocomotionPhase.Settle;
            }
            if (locomotionPhase != LocomotionPhase.Settle) return false;
            if (animationTime < locomotionUntil) return true;
            bool reaction = quietExit == QuietExit.Reaction;
            state.Speed = reaction ? .12f : 0f;
            locomotionPhase = LocomotionPhase.Idle;
            Play(idle, reaction ? .16f : profile.LocomotionFade);
            return true;
        }

        private void PlayLocomotion()
        {
            bool wasAction = presentedAction >= 0;
            presentedAction = -1;
            presentedMotion = -1;
            int recovery = fighter.AttackRecoveryVersion;
            bool attackFinished = recovery != observedAttackRecovery && recovery == fighter.ActionVersion;
            if (recovery < 0 && locomotionPhase is LocomotionPhase.CombatIdle or LocomotionPhase.CombatExit)
                locomotionPhase = LocomotionPhase.Idle;
            observedAttackRecovery = recovery;
            if (fighter.TurnMotion != null)
            {
                recoveryRootVersion = -1;
                if (locomotionPhase != LocomotionPhase.Turn || currentClip != fighter.TurnMotion)
                {
                    locomotion = null;
                    locomotionPhase = LocomotionPhase.Turn;
                    var clip = fighter.TurnMotion;
                    float rate = clip.length / fighter.TurnDuration;
                    Play(clip, .075f, fighter.TurnAge * rate).Speed = rate;
                }
                return;
            }
            var air = fighter.Loadout.Air;
            if (fighter.PlayingRootJump)
            {
                recoveryRootVersion = -1;
                if (rootJumpState == null || currentClip != air.Jump.Clip)
                {
                    rootJumpState = Play(air.Jump.Clip, .06f, fighter.RootJumpRenderTime);
                    rootJumpState.Speed = 0f;
                }
                rootJumpState.Time = fighter.RootJumpRenderTime;
                locomotion = null;
                locomotionPhase = LocomotionPhase.Idle;
                return;
            }
            if (fighter.IsAirborne && air?.FallLoop is AnimationClip flight)
            {
                recoveryRootVersion = -1;
                // Keep the outgoing clip between buffered attacks instead of flashing FallLoop.
                if (wasAction && fighter.CarryingAirTarget && fighter.AirWindow > 0)
                    airFollowThroughUntil = animationTime + .12f;
                if (fighter.CarryingAirTarget && fighter.AirWindow > 0 && animationTime < airFollowThroughUntil)
                    return;
                if (currentClip != flight)
                {
                    // A completed or cancelled attack still fades out from its sampled airborne pose.
                    if (wasAction && state != null)
                        state.Speed = 0f;
                    Play(flight, fighter.RecoveringFromFailedLaunch ? Mathf.Min(.08f, profile.AirRecoveryFade) : profile.AirRecoveryFade);
                }
                locomotion = null;
                locomotionPhase = LocomotionPhase.Idle;
                return;
            }
            bool moving = fighter.WantsMovement && fighter.ActualVelocity.sqrMagnitude > 0.01f;
            stalledFor = moving || !fighter.WantsMovement ? 0f : stalledFor + FrameSeconds;
            if (fighter.WantsMovement && !moving && stalledFor < .14f &&
                locomotionPhase is LocomotionPhase.Start or LocomotionPhase.Loop)
                return;
            LocomotionClips alternate = moving && !fighter.Running ? fighter.LucyFootwork(fighter.Movement) : null;
            LocomotionClips next = moving ? alternate ?? profile.Select(fighter.Movement, fighter.Gait, locomotion) : null;
            if (moving && next != null)
            {
                recoveryRootVersion = -1;
                if (next != locomotion || locomotionPhase == LocomotionPhase.Stop || locomotionPhase == LocomotionPhase.Idle)
                {
                    bool startFromRest = locomotionPhase is not (LocomotionPhase.Start or LocomotionPhase.Loop);
                    float cycle = locomotionPhase == LocomotionPhase.Loop && state != null
                        ? Mathf.Repeat(state.NormalizedTime, 1f) : 0f;
                    locomotion = next;
                    locomotionGait = fighter.Gait;
                    if (startFromRest && next.Start != null)
                        SetLocomotion(LocomotionPhase.Start, next.Start);
                    else
                        SetLocomotion(LocomotionPhase.Loop, next.Loop, cycle);
                }
                else if (locomotionPhase == LocomotionPhase.Start && state != null && state.NormalizedTime >= .94f)
                    SetLocomotion(LocomotionPhase.Loop, next.Loop);
                if (locomotionPhase is LocomotionPhase.Start or LocomotionPhase.Loop && state != null)
                {
                    float authored = Vector3.ProjectOnPlane(currentClip.averageSpeed, Vector3.up).magnitude;
                    float reference = authored > .1f ? authored * VisualAnimator.humanScale * Mathf.Abs(VisualAnimator.transform.lossyScale.x) :
                        next.ReferenceSpeed > 0.01f ? next.ReferenceSpeed :
                        fighter.Gait == DuelGait.Sprint ? 8.2f : fighter.Running ? 6.2f : 2.75f;
                    float playback = Mathf.Clamp(fighter.RequestedSpeed / reference,
                        locomotionPhase == LocomotionPhase.Start ? .9f : .35f, 1.8f);
                    state.Speed = Mathf.MoveTowards(state.Speed, playback, 10f * FrameSeconds);
                }
                lastStride = fighter.ActualVelocity;
                fighter.HasRootStop = profile.StopFor(locomotion, locomotionGait) != null;
                return;
            }

            if (!fighter.WantsMovement && (locomotionPhase is LocomotionPhase.Loop or LocomotionPhase.Start) &&
                profile.StopFor(locomotion, locomotionGait) is AnimationClip stop)
            {
                recoveryFeet.Clear();
                // These side stops include an entire travelling stride before
                // braking. Enter the final step at the speed we actually had.
                shortStop = stop.length >= .7f && (stop == profile.Left?.Stop || stop == profile.Right?.Stop);
                float remaining = shortStop ? Mathf.Min(stop.length, .37f + .024f * Mathf.Min(6f, lastStride.magnitude)) : stop.length;
                stopStart = animationTime;
                SetLocomotion(LocomotionPhase.Stop, stop, shortStop ? 1f - remaining / stop.length : 0f);
                return;
            }

            if (locomotionPhase == LocomotionPhase.Stop && animationTime < locomotionUntil)
                return;

            AnimationClip idle = fighter.LucyIdle != null ? fighter.LucyIdle : profile.Idle;
            if (!attackFinished && !fighter.WantsMovement && SettleToIdle(wasAction, idle))
                return;
            if (attackFinished && idle == profile.Idle && (fighter.WonRound || !profile.ReturnsToIdle(fighter.AttackRecoveryMotion)) &&
                profile.CombatIdle != null && profile.CombatToIdle != null)
            {
                float fade = profile.FadeBetween(currentClip, profile.CombatIdle, profile.LocomotionFade);
                SetLocomotion(LocomotionPhase.CombatIdle, profile.CombatIdle);
                locomotionUntil = animationTime + (fighter.WonRound ? .55f : fade);
                if (fighter.AttackRecoveryMotion != null && !fighter.WonRound)
                    recoveryRootVersion = fighter.ActionVersion;
                return;
            }
            if (locomotionPhase is LocomotionPhase.CombatIdle or LocomotionPhase.CombatExit)
            {
                if (animationTime < locomotionUntil || recoveryRootVersion == fighter.ActionVersion)
                    return;
                if (locomotionPhase == LocomotionPhase.CombatIdle)
                {
                    SetLocomotion(LocomotionPhase.CombatExit, profile.CombatToIdle);
                    return;
                }
            }
            if (locomotionPhase != LocomotionPhase.Idle || currentClip != idle)
            {
                // Root Stop has already moved the capsule. Its fade only blends the authored poses.
                SetLocomotion(LocomotionPhase.Idle, idle);
                if (attackFinished && idle == profile.Idle && fighter.AttackRecoveryMotion != null)
                    recoveryRootVersion = fighter.ActionVersion;
            }
            locomotion = null;
        }

        private void SetLocomotion(LocomotionPhase phase, AnimationClip clip, float normalizedTime = 0f)
        {
            recoveryRootVersion = -1;
            fighter.HasRootStop = phase == LocomotionPhase.Stop;
            locomotionPhase = phase;
            clip = clip != null ? clip : profile.Idle;
            if (clip == null)
                return;
            float fade = phase == LocomotionPhase.Stop && shortStop ?
                Mathf.Max(.20f, profile.LocomotionFade) : profile.LocomotionFade;
            Play(clip, fade, clip.length * normalizedTime);
            locomotionUntil = animationTime + (phase == LocomotionPhase.Stop ?
                clip.length * (1f - normalizedTime) : clip.length);
        }

        private AnimancerState Play(AnimationClip clip, float fade, float start = 0f)
        {
            if (clip == null)
                return state;
            state = animancer.Play(clip, profile.FadeBetween(currentClip, clip, fade), FadeMode.FromStart);
            airMotionSamples.RemoveAll(sample => sample.State == state);
            state.Time = start;
            state.Speed = 1f;
            currentClip = clip;
            return state;
        }

        private void PlayCue(DuelActionAsset action, ActionCue cue)
        {
            Vector3 position = transform.TransformPoint(cue.LocalOffset);
            switch (cue.Track)
            {
                case ActionTrack.Event:
                    namedEvent.Invoke(cue.Event);
                    break;
                case ActionTrack.Audio when cue.Audio != null:
                    AudioSource.PlayClipAtPoint(cue.Audio, position, DuelAudioSettings.Effects);
                    break;
                case ActionTrack.Effect when cue.Effect != null:
                    Destroy(Instantiate(cue.Effect, position, transform.rotation), Mathf.Max(0.1f, cue.EffectLifetime));
                    break;
            }
        }
    }
}
