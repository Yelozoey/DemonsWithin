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

        private enum LocomotionPhase { Idle, Start, Loop, Stop, CombatIdle, CombatExit }

        private DuelAnimationProfile profile;
        private Vrm10Instance vrm;
        private LocomotionClips locomotion;
        private LocomotionPhase locomotionPhase;
        private DuelGait locomotionGait;
        private float locomotionUntil;
        private float animationTime;
        private bool pausedForImpact;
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

        private void OnDisable() => SetBlinkVisibility(false);

        private void OnDestroy() => fighter.CueReached -= PlayCue;

        private void Update()
        {
            if (profile == null)
                return;
            if (fighter.ImpactPaused != pausedForImpact)
            {
                pausedForImpact = fighter.ImpactPaused;
                animancer.Graph.IsGraphPlaying = !pausedForImpact;
            }
            if (pausedForImpact)
                return;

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
            animationTime += Time.deltaTime;
            DuelActionAsset action = fighter.CurrentAction;
            if (action != null)
                PlayAction(action);
            else
                PlayLocomotion();
        }

        public void ApplyRootMotion(Vector3 deltaPosition, Quaternion deltaRotation)
        {
            if (fighter.ImpactPaused)
                return;
            Quaternion toSimulation = fighter.transform.rotation * Quaternion.Inverse(lastRenderRotation);
            if (presentedMotion >= 0 && presentedAction == fighter.ActionVersion)
                fighter.QueueRootMotion(toSimulation * deltaPosition, deltaRotation);
            else if (recoveryRootVersion >= 0 && recoveryRootVersion == fighter.ActionVersion)
            {
                recoveryFeet.AddBlockedOffset(fighter.ApplyRecoveryRootMotion(toSimulation * deltaPosition, attackRecovery: true));
                if (state.Weight >= 1f)
                    recoveryRootVersion = -1;
            }
            else if (locomotionPhase is LocomotionPhase.Stop or LocomotionPhase.CombatExit)
                fighter.ApplyRecoveryRootMotion(toSimulation * deltaPosition, attackRecovery: locomotionPhase == LocomotionPhase.CombatExit);
        }

        private void LateUpdate()
        {
            SetBlinkVisibility(fighter.BlinkHidden);
            if (fighter.ImpactPaused)
                return;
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
            if (fighter.CurrentAction != null || fighter.WantsMovement || fighter.IsAirborne || fighter.PlayingRootJump)
                recoveryFeet.Clear();
            else
                recoveryFeet.Apply(recoveryRootVersion == fighter.ActionVersion, animationTime);
            skirtFit?.Apply(fighter.CurrentAction == null && !fighter.IsAirborne && !fighter.WantsMovement &&
                currentClip == profile?.Idle, Time.deltaTime);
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
                }
                return;
            }
            presentedAction = fighter.ActionVersion;
            presentedMotion = index;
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
            float start = reaction != null ? 0f : motion.ClipTime(0f);
            float end = reaction != null ? ReactionEnd(action) : motion.ClipTime(1f);
            AnimancerState actionState = Play(reaction != null ? reaction : motion.Clip, motion.Fade, start);
            actionState.Speed = (end - start) * action.Rate / frames;
            if (fighter.UsesAirHeightCorrection && !action.ExtractedAirHeight && reaction == null &&
                action.Space is ActionSpace.GroundLaunch or ActionSpace.Air)
                airMotionSamples.Add(new AirMotionSample(actionState, action, index));
        }

        private float ReactionEnd(DuelActionAsset action) =>
            Mathf.Min(fighter.ReactionClip.length, (float)action.Length / action.Rate);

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
                if (currentClip != flight)
                {
                    // A completed or cancelled attack still fades out from its sampled airborne pose.
                    if (wasAction && state != null)
                        state.Speed = 0f;
                    Play(flight, profile.AirRecoveryFade);
                }
                locomotion = null;
                locomotionPhase = LocomotionPhase.Idle;
                return;
            }
            bool moving = fighter.WantsMovement && fighter.ActualVelocity.sqrMagnitude > 0.01f;
            LocomotionClips alternate = moving && !fighter.Running ? fighter.LucyFootwork(fighter.Movement) : null;
            LocomotionClips next = moving ? alternate ?? profile.Select(fighter.Movement, fighter.Gait, locomotion) : null;
            if (moving && next != null)
            {
                recoveryRootVersion = -1;
                if (next != locomotion || locomotionPhase == LocomotionPhase.Stop || locomotionPhase == LocomotionPhase.Idle)
                {
                    bool startFromRest = locomotionPhase is not (LocomotionPhase.Start or LocomotionPhase.Loop);
                    bool changeGait = locomotionGait != fighter.Gait;
                    float cycle = locomotionPhase == LocomotionPhase.Loop && state != null
                        ? Mathf.Repeat(state.NormalizedTime, 1f) : 0f;
                    locomotion = next;
                    locomotionGait = fighter.Gait;
                    if ((startFromRest || changeGait) && next.Start != null)
                        SetLocomotion(LocomotionPhase.Start, next.Start);
                    else
                        SetLocomotion(LocomotionPhase.Loop, next.Loop, cycle);
                }
                else if (locomotionPhase == LocomotionPhase.Start && animationTime >= locomotionUntil)
                    SetLocomotion(LocomotionPhase.Loop, next.Loop);
                if (locomotionPhase == LocomotionPhase.Loop && state != null)
                {
                    float reference = next.ReferenceSpeed > 0.01f ? next.ReferenceSpeed :
                        fighter.Gait == DuelGait.Sprint ? 8.2f : fighter.Running ? 6.2f : 2.75f;
                    float playback = Mathf.Clamp(fighter.ActualVelocity.magnitude / reference, 0.60f, 1.55f);
                    state.Speed = Mathf.MoveTowards(state.Speed, playback, 7f * Time.deltaTime);
                }
                fighter.HasRootStop = profile.StopFor(locomotion, locomotionGait) != null;
                return;
            }

            if (!fighter.WantsMovement && (locomotionPhase is LocomotionPhase.Loop or LocomotionPhase.Start) &&
                profile.StopFor(locomotion, locomotionGait) is AnimationClip stop)
            {
                recoveryFeet.Clear();
                SetLocomotion(LocomotionPhase.Stop, stop);
                return;
            }

            if (locomotionPhase == LocomotionPhase.Stop && animationTime < locomotionUntil)
                return;

            AnimationClip idle = fighter.LucyIdle != null ? fighter.LucyIdle : profile.Idle;
            if (attackFinished && idle == profile.Idle && !profile.ReturnsToIdle(fighter.AttackRecoveryMotion) &&
                profile.CombatIdle != null && profile.CombatToIdle != null)
            {
                float fade = profile.FadeBetween(currentClip, profile.CombatIdle, profile.LocomotionFade);
                SetLocomotion(LocomotionPhase.CombatIdle, profile.CombatIdle);
                locomotionUntil = animationTime + fade;
                if (fighter.AttackRecoveryMotion != null)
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
            Play(clip, profile.LocomotionFade, clip.length * normalizedTime);
            locomotionUntil = animationTime + clip.length;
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
                    AudioSource.PlayClipAtPoint(cue.Audio, position);
                    break;
                case ActionTrack.Effect when cue.Effect != null:
                    Destroy(Instantiate(cue.Effect, position, transform.rotation), Mathf.Max(0.1f, cue.EffectLifetime));
                    break;
            }
        }
    }
}
