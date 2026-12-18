using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private string filmPath, filmError;
        private DuelFilm film;
        private DuelFilm.Skeleton skeleton;
        private DuelFilmSampler sampler;
        private StrikeResult filmLeftHit, filmRightHit;
        private DuelActionAsset filmLeftMove, filmRightMove;
        private int filmLeftSource, filmRightVersion;
        private double filmStart, nextSample, endAt;
        private bool filmComplete;
        private string roundReplay;
        private bool loadingReplay, openComparison;
        private System.Threading.Tasks.Task<string> pendingFilmSave;
        private int playbackOpeningFrame = -1;
        private FighterPresentation leftVisual, rightVisual;
        private int filmedStartVersion, filmedStartStep, lastFilmedLeft, lastFilmedRight;

        private bool playing, overhead, cleanView;
        private int speedIndex = 2, currentFrame, latestMark;
        private float playhead, yaw = 15f, pitch = 60f, zoom = 1f;
        private static readonly float[] Speeds = { .25f, .5f, 1f, 2f };
        private readonly List<int> highlights = new();
        private readonly List<int> imitations = new();
        private readonly Dictionary<int, int> examples = new();
        private int returnToCopy = -1;

        private void BindFilm()
        {
            if (sampler == null)
            {
                sampler = gameObject.AddComponent<DuelFilmSampler>();
                sampler.arena = this;
            }
            skeleton ??= new DuelFilm.Skeleton(player, demon);
        }

        private void BeginFilm()
        {
            if (comboTraining || (Application.isBatchMode && Environment.GetEnvironmentVariable("DEMONS_FILM_QA") == null))
                return;
            try
            {
                BindFilm();
                film = new DuelFilm(skeleton, IsSpectating, player.MaxHealth, demon.MaxHealth);
                filmedStartVersion = lastFilmedLeft = lastFilmedRight = -1;
                filmedStartStep = 0;
                filmStart = nextSample = endAt = 0;
                filmComplete = false;
                filmLeftHit = filmRightHit = StrikeResult.None;
                filmLeftMove = filmRightMove = null;
                filmLeftSource = filmRightVersion = 0;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("Replay capture unavailable: " + ex);
            }
        }

        private void CollectFilmSave(bool wait = false)
        {
            var pending = pendingFilmSave;
            if (pending == null || !wait && !pending.IsCompleted) return;
            pendingFilmSave = null;
            try { roundReplay = pending.GetAwaiter().GetResult(); }
            catch (Exception ex) { Debug.LogWarning("Could not save replay: " + ex); }
        }

        private void SaveFilm(bool background = false)
        {
            // Settle the previous round before leaving or resetting the scene.
            // Only normal end-of-round capture can schedule a deferred write.
            if (!background) CollectFilmSave(wait: true);
            if (filmPath != null || film == null) return;
            var recorded = film;
            film = null;
            try
            {
                recorded.CloseRing();
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                if (background) pendingFilmSave = recorded.SaveInBackground(filmComplete);
                else
#endif
                    roundReplay = recorded.Save(filmComplete);
                if (filmComplete && UseMatchHud) IndexPlayback(recorded);
            }
            catch (Exception ex) { Debug.LogWarning("Could not save replay: " + ex); }
        }

        private void IndexPlayback(DuelFilm source)
        {
            highlights.Clear();
            examples.Clear();
            imitations.Clear();
            for (int i = 0; i < source.frames.Count; i++)
            {
                var sample = source.frames[i];
                if (sample.Highlight) highlights.Add(i);
                if (sample.demonstration > 0) examples.TryAdd(sample.demonstration, i);
                if (sample.tactic is OpponentTactic.Remembered or OpponentTactic.ModelMemory
                    ? i == 0 || source.frames[i-1].tactic != sample.tactic
                    : sample.learnedFrom > 0 && (i == 0 || source.frames[i-1].learnedFrom != sample.learnedFrom))
                    imitations.Add(i);
            }
            DuelFilmComparison.Collect(source,examples,imitations,comparisons);
        }

        internal void RenderFilm()
        {
            if (film == null) return;
            if (filmPath != null)
            {
                ApplySample();
                return;
            }
            if (paused || lucyDemo) return;
            double now = Time.timeAsDouble;
            bool first = film.frames.Count == 0;
            if (first) filmStart = nextSample = now;
            bool strike = filmLeftHit != StrikeResult.None || filmRightHit != StrikeResult.None;
            bool opening = !IsSpectating && (player.Move != null && player.ActionVersion != lastFilmedLeft ||
                demon.Move != null && demon.ActionVersion != lastFilmedRight);
            if (!first && now < nextSample && !strike && !opening && (filmComplete || !Finished)) return;
            if (Finished && !filmComplete)
            {
                filmComplete = true;
                endAt = now + 2.8;
            }
            if (now >= nextSample) nextSample = Math.Max(now, nextSample + 1d/24);
            var frame = film.Append();
            lastFilmedLeft = player.ActionVersion;
            lastFilmedRight = demon.ActionVersion;
            frame.step = combatStep;
            // A block may switch to Landing in the same tick. Keep the
            // responsible move with its result, even after this transition.
            var leftMove = filmLeftMove != null ? filmLeftMove : player.Move;
            var rightMove = filmRightMove != null ? filmRightMove : demon.Move;
            frame.leftAction = film.ActionId(leftMove);
            frame.rightAction = film.ActionId(rightMove);
            frame.leftKind = DuelFilm.Describe(leftMove);
            frame.sourceLaunch = 0;
            frame.leftForm = 0;
            var style = player.ActiveAttackStyle;
            if (style != null)
                for (int i = 0; i < Mathf.Min(4,player.StyleCount); i++)
                    if (player.Loadout.Styles[i] == style) { frame.leftForm = (byte)(i+1); break; }
            frame.time = (float)(now - filmStart);
            frame.left = new Pose(player.transform.position, player.transform.rotation);
            frame.right = new Pose(demon.transform.position, demon.transform.rotation);
            frame.camera = new Pose(duelCamera.transform.position, duelCamera.transform.rotation);
            frame.fov = duelCamera.fieldOfView;
            frame.hpLeft = player.Health;
            frame.hpRight = demon.Health;
            frame.stateLeft = player.Phase;
            frame.stateRight = demon.Phase;
            frame.slide = demon.IsSliding && demon.Phase == FighterPhase.Dodge ?
                opponent.SlideSource : DuelSlideSource.None;
            frame.tactic = rightMove != null ? opponent.LastChoice.Tactic : OpponentTactic.Baseline;
            if (frame.tactic == OpponentTactic.LlmPlan)
                frame.tactic = opponent.LastChoice.PlanTactic switch
                {
                    "mirror_opener" or LlmTacticsPlanner.GuardEcho =>
                        opponent.LastLesson.FromRound > 0 ? OpponentTactic.ModelMemory : OpponentTactic.ModelImitation,
                    LlmTacticsPlanner.PairEcho when !opponent.SamePairOpener &&
                        opponent.LastLesson.Asset == rightMove => OpponentTactic.ModelImitation,
                    "punish_recovery" => OpponentTactic.ModelCounter,
                    LlmTacticsPlanner.ReplyBranch => OpponentTactic.ModelRush,
                    _ => frame.tactic
                };
            else if (opponent.ModelBaitMoving)
                frame.tactic = OpponentTactic.ModelBait;
            var memory = opponent.Imitation;
            frame.demonstration = filmLeftMove != null ? filmLeftSource :
                player.Move != null && filmedStartVersion == player.ActionVersion ? filmedStartStep :
                memory.ObservedVersion != player.ActionVersion ? 0 :
                player.IsSliding && player.Phase == FighterPhase.Dodge ? memory.SlideStep :
                player.Move != null && memory.Continuations.Demonstration > 0 ? memory.Continuations.Demonstration :
                player.Move != null ? memory.OpenerStep : 0;
            bool slideCopy = frame.slide == DuelSlideSource.Imitation;
            bool attackCopy = frame.tactic is (OpponentTactic.Imitation or OpponentTactic.ModelImitation) &&
                opponent.LastLesson.Asset == rightMove && opponent.LastLesson.FromRound == 0;
            frame.learnedFrom = slideCopy ? memory.UsedSlideStep : attackCopy ? opponent.LastLesson.Step : 0;
            bool recalled = frame.tactic is OpponentTactic.Remembered or OpponentTactic.ModelMemory;
            // A previous round has no local step. Never link it to a coincident step in this film.
            frame.exampleNumber = recalled ? opponent.LastLesson.FromRound :
                slideCopy ? opponent.SlideExample : attackCopy ? opponent.LastLesson.Number : 0;
            frame.imitation = slideCopy ? DuelTacticMove.Slide : attackCopy || recalled ? opponent.LiveMove : DuelTacticMove.None;
            if (frame.tactic == OpponentTactic.Continuation)
            {
                frame.learnedFrom = opponent.ContinuationExample;
                frame.exampleNumber = demon.ComboLength;
                frame.imitation = DuelTacticMove.GroundChain;
                int version = filmRightMove != null ? filmRightVersion : demon.ActionVersion;
                if (opponent.Mirror?.Air.Applied(version) is { } link && link.example == frame.learnedFrom)
                {
                    frame.exampleNumber = link.ordinal;
                    frame.sourceLaunch = link.originalLaunch;
                    frame.imitation = DuelTacticMove.AirChain;
                }
            }
            frame.hidden = (byte)((player.BlinkHidden ? 1 : 0) | (demon.BlinkHidden ? 2 : 0));
            frame.intent = opponent.LiveTree.Intent == DuelTacticMove.None && demon.Move != null
                ? opponent.LiveMove : opponent.LiveTree.Intent;
            int node = opponent.ActiveNode;
            frame.node = node < 0 || node >= opponent.TreeNodes.Count ? -1 : (int)opponent.TreeNodes[node].Type;
            frame.hitLeft = filmLeftHit;
            frame.hitRight = filmRightHit;
            filmLeftHit = filmRightHit = StrikeResult.None;
            filmLeftMove = filmRightMove = null;
            skeleton.Capture(frame.joints);
            if (filmComplete && now >= endAt) SaveFilm(background: true);
        }

        private void StartPlayback()
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            rig.enabled = false;
            if (duelCamera.TryGetComponent<Unity.Cinemachine.CinemachineBrain>(out var brain)) brain.enabled = false;
            try
            {
                BindFilm();
                leftVisual = player.GetComponentInChildren<FighterPresentation>();
                rightVisual = demon.GetComponentInChildren<FighterPresentation>();
                leftVisual.FreezeForFilm();
                rightVisual.FreezeForFilm();
                player.GetComponent<CharacterController>().enabled = false;
                demon.GetComponent<CharacterController>().enabled = false;
                film = DuelFilm.Load(filmPath, skeleton);
                IndexPlayback(film);
                playbackOpeningFrame = Time.frameCount;
                overhead = film.info.bots;
                playing = true;
                SeekFilm(0);
                ApplySample();
                if (openComparison && comparisons.Count > 0) StartComparison(preferSequence: true);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("Could not open replay: " + ex);
                film = null;
                filmError = "录像已损坏或与当前角色版本不兼容";
            }
        }

        private void SeekFilm(float time, bool continuous = false)
        {
            int from = currentFrame;
            playhead = Mathf.Clamp(time, 0, film.info.duration);
            currentFrame = film.IndexAt(playhead);
            if (effects?.Sound is DuelSound sound)
            {
                if (!continuous || currentFrame < from) sound.Clear();
                else for (int f = from+1; f <= currentFrame; ++f)
                    sound.Replay(film.frames[f-1],film.frames[f]);
            }
            int mark = highlights.BinarySearch(currentFrame);
            latestMark = mark >= 0 ? mark : ~mark - 1;
            if (playhead >= film.info.duration) playing = false;
        }

        private void CompareImitation()
        {
            int target;
            if (returnToCopy >= 0)
            {
                target = returnToCopy;
                returnToCopy = -1;
            }
            else if (examples.TryGetValue(film.frames[currentFrame].learnedFrom, out target) && target < currentFrame)
                returnToCopy = currentFrame;
            else
            {
                if (imitations.Count == 0) return;
                int index = imitations.BinarySearch(currentFrame);
                index = index < 0 ? ~index : index + 1;
                target = imitations[index % imitations.Count];
            }
            playing = false;
            SeekFilm(film.frames[target].time);
        }

        private void StepFilm(int direction)
        {
            playing = false;
            int next = currentFrame + direction;
            if (direction < 0 && playhead > film.frames[currentFrame].time + .001f) next++;
            SeekFilm(film.frames[Mathf.Clamp(next, 0, film.frames.Count-1)].time);
        }

        private void JumpFilm(int direction)
        {
            int target = latestMark + (direction > 0 ? 1 : 0);
            if (direction < 0 && target >= 0 && playhead-film.frames[highlights[target]].time < .06f) target--;
            playing = false;
            SeekFilm(target < 0 ? 0 : target >= highlights.Count ? film.info.duration : film.frames[highlights[target]].time);
        }

        private void ToggleFilm()
        {
            if (playhead >= film.info.duration) SeekFilm(0);
            playing = !playing;
        }

        private void UpdatePlayback()
        {
            if (Time.frameCount == playbackOpeningFrame) return;
            var keys = Keyboard.current;
            if (comparison != null) { UpdateComparison(keys); return; }
            if (keys?.escapeKey.wasPressedThisFrame == true)
            {
                DuelNavigation.OpenMenu();
                return;
            }
            if (film == null) return;
            if (keys != null)
            {
                if (keys.mKey.wasPressedThisFrame && comparisons.Count > 0)
                {
                    StartComparison();
                    return;
                }
                if (keys.spaceKey.wasPressedThisFrame) ToggleFilm();
                if (keys.leftArrowKey.wasPressedThisFrame) StepFilm(-1);
                if (keys.rightArrowKey.wasPressedThisFrame) StepFilm(1);
                if (keys.cKey.wasPressedThisFrame) overhead = !overhead;
                if (keys.hKey.wasPressedThisFrame) cleanView = !cleanView;
            }
            if (overhead && Mouse.current is Mouse mouse)
            {
                if (mouse.rightButton.isPressed)
                {
                    var d = mouse.delta.ReadValue();
                    yaw += d.x * .25f;
                    pitch = Mathf.Clamp(pitch - d.y * .2f, 25f, 87f);
                }
                zoom = Mathf.Clamp(zoom * Mathf.Exp(-Mathf.Clamp(mouse.scroll.ReadValue().y, -120, 120)*.001f), .55f, 2f);
            }
            if (playing) SeekFilm(playhead + Time.unscaledDeltaTime * Speeds[speedIndex], continuous:true);
        }

        private void ApplySample()
        {
            if (comparison != null) { ApplyComparison(); return; }
            var a = film.frames[currentFrame];
            var b = film.frames[Math.Min(currentFrame + 1, film.frames.Count-1)];
            float t = Mathf.InverseLerp(a.time,b.time,playhead);
            SetRoot(player.transform, a.left, b.left, (a.hidden & 1) != 0 ? 0 : t);
            SetRoot(demon.transform, a.right, b.right, (a.hidden & 2) != 0 ? 0 : t);
            skeleton.Apply(a.joints, b.joints, t);
            leftVisual.ReplayHidden((a.hidden & 1) != 0);
            rightVisual.ReplayHidden((a.hidden & 2) != 0);
            if (!overhead)
            {
                SetRoot(duelCamera.transform, a.camera, b.camera, t);
                duelCamera.fieldOfView = Mathf.Lerp(a.fov,b.fov,t);
                return;
            }
            var left = player.transform.position;
            var right = demon.transform.position;
            var focus = (left+right)*.5f + Vector3.up*.8f;
            var rotation = Quaternion.Euler(pitch,yaw,0);
            float distance = Mathf.Max(5.8f, 3.1f + Vector3.Distance(left,right)*1.38f) * zoom;
            duelCamera.fieldOfView = 49f;
            duelCamera.transform.SetPositionAndRotation(focus - rotation*Vector3.forward*distance, rotation);

            static void SetRoot(Transform target, Pose p, Pose q, float alpha) =>
                target.SetPositionAndRotation(Vector3.Lerp(p.position,q.position,alpha), Quaternion.Slerp(p.rotation,q.rotation,alpha));
        }
    }
}
