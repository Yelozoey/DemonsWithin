#if DEMONS_FILM_CHECK && UNITY_STANDALONE_WIN
using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DemonsWithin
{
    // Explicit opt-in graphics smoke test in a development player, isolated from real replays.
    internal sealed class DuelFilmCheck : MonoBehaviour
    {
        internal static string Output { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-duelFilmCheck") < 0) return;
            string path = Environment.GetEnvironmentVariable("DEMONS_FILM_TEST_OUTPUT");
            if (string.IsNullOrWhiteSpace(path) || Directory.Exists(path)) return;
            Output = Directory.CreateDirectory(path).FullName;
            Application.runInBackground = true;
            Application.targetFrameRate = 60;
            var go = new GameObject("Replay test");
            DontDestroyOnLoad(go);
            go.AddComponent<DuelFilmCheck>();
        }

        private float deadline;
        private void Update()
        {
            if (Time.realtimeSinceStartup > deadline && deadline > 0) Application.Quit(2);
        }

        private IEnumerator Start()
        {
            deadline = Time.realtimeSinceStartup + 180;
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-duelMemoryReload") >= 0)
            {
                Check(DuelStyleMemory.Selected == 1 && DuelStyleMemory.Load(1)?.rounds == 2 &&
                    DuelStyleMemory.Load(1).Best(out _)?.kind == DuelTacticMove.Thrust, "Restart lost profile");
                for (int i = 0; i <= 3; i++) PlayerPrefs.DeleteKey(DuelStyleMemory.Key(i));
                PlayerPrefs.Save();
                File.WriteAllText(Path.Combine(Output, "persisted.txt"), "Two matches restored after restart");
                Application.Quit();
                yield break;
            }
            var navigation = FindAnyObjectByType<DuelNavigation>();
            var fight = GameObject.Find("Fight");
            while (fight == null || !fight.GetComponent<MainMenuButton>().interactable)
            {
                yield return null;
                fight = GameObject.Find("Fight");
            }
            yield return new WaitForSeconds(.5f);
            bool baitSample = Array.IndexOf(Environment.GetCommandLineArgs(), "-baitReplay") >= 0;
            if (baitSample || Array.IndexOf(Environment.GetCommandLineArgs(), "-chainReplay") >= 0)
            {
                var demos = DuelFilm.ListFilms(demosOnly: true);
                string sample = Path.Combine(Path.GetDirectoryName(Application.dataPath), baitSample ? "Bait.dwm" : "Sample.dwm");
                Check(demos.Exists(entry => entry.demo && entry.path == sample) && DuelFilm.ListFilms().Count == 0,
                    "Demo mixed into personal film slots");
                navigation.PlayFilm(sample);
                while (FindAnyObjectByType<DuelArena>() == null) yield return null;
                yield return new WaitForSeconds(.8f);
                yield return FindAnyObjectByType<DuelArena>().CheckReplay(!baitSample, baitSample);
                File.WriteAllText(Path.Combine(Output, "passed.txt"), "Sample, seek, camera and drag verified");
                Application.Quit();
                yield break;
            }
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-duelModelCheck") >= 0)
            {
                deadline = Time.realtimeSinceStartup + 300;
                navigation.StartFight();
                while (FindAnyObjectByType<DuelArena>() == null) yield return null;
                yield return null;
                yield return FindAnyObjectByType<DuelArena>().CheckModel();
                Application.Quit();
                yield break;
            }
            yield return Shot("menu");
            GameObject.Find("Replays").GetComponent<MainMenuButton>().onClick.Invoke();
            yield return Shot("empty");
            DuelNavigation.OpenMenu();
            yield return null;
            yield return new WaitForSeconds(.6f);
            navigation = FindAnyObjectByType<DuelNavigation>();
            GameObject.Find("Spectator").GetComponent<MainMenuButton>().onClick.Invoke();
            yield return Shot("setup");
            navigation.StartSpectator(new DuelSpectatorSetup { Mode = DuelSpectatorMode.Local });
            while (FindAnyObjectByType<DuelArena>() == null) yield return null;
            yield return new WaitForSeconds(12);
            yield return Shot("fight");
            var arena = FindAnyObjectByType<DuelArena>();
            arena.SendMessage("BeginPause");
            yield return new WaitForSecondsRealtime(.25f);
            arena.SendMessage("LeavePausedRound");
            yield return null;
            yield return new WaitForSeconds(.5f);
            navigation = FindAnyObjectByType<DuelNavigation>();
            navigation.OpenReplays();
            yield return Shot("list");
            var entries = DuelFilm.ListFilms();
            Check(entries.Count == 1 && entries[0].bots && entries[0].duration > 8, "No recording");
            navigation.PlayFilm(entries[0].path);
            while (FindAnyObjectByType<DuelArena>() == null) yield return null;
            yield return new WaitForSeconds(.8f);
            arena = FindAnyObjectByType<DuelArena>();
            yield return arena.CheckReplay();
            DuelNavigation.OpenMenu();
            yield return new WaitForSeconds(.5f);
            Check(DuelFilm.ListFilms().Count == 1, "Playback wrote a new recording");
            navigation = FindAnyObjectByType<DuelNavigation>();
            navigation.OpenSettings();
            navigation.SendMessage("SelectMemory", 1);
            yield return null;
            navigation.SendMessage("CloseSettings");
            Check(DuelStyleMemory.Selected == 1 && DuelStyleMemory.Load(1).rounds == 0, "Memory selection failed");
            navigation.StartFight();
            while (FindAnyObjectByType<DuelArena>() == null) yield return null;
            arena = FindAnyObjectByType<DuelArena>();
            arena.CheckSlideToggle();
            yield return arena.DemonstrateStyle();
            arena = FindAnyObjectByType<DuelArena>();
            arena.SendMessage("BeginPause");
            yield return new WaitForSecondsRealtime(.25f);
            arena.SendMessage("LeavePausedRound");
            yield return new WaitForSeconds(.6f);
            navigation = FindAnyObjectByType<DuelNavigation>();
            entries = DuelFilm.ListFilms();
            Check(entries.Count == 2 && !entries[0].bots, "No player film");
            navigation.PlayFilm(entries[0].path);
            while (FindAnyObjectByType<DuelArena>() == null) yield return null;
            yield return new WaitForSeconds(.8f);
            yield return FindAnyObjectByType<DuelArena>().CheckReplay();
            Check(DuelFilm.ListFilms().Count == 2, "Player replay added a duplicate");
            DuelNavigation.OpenMenu();
            yield return new WaitForSeconds(.6f);
            Check(DuelStyleMemory.Load(1).rounds == 1, "First match not saved exactly once");
            navigation = FindAnyObjectByType<DuelNavigation>();
            navigation.StartFight();
            while (FindAnyObjectByType<DuelArena>() == null) yield return null;
            arena = FindAnyObjectByType<DuelArena>();
            yield return null;
            yield return arena.DemonstrateStyle(true);
            arena.SendMessage("BeginPause");
            yield return new WaitForSecondsRealtime(.25f);
            arena.SendMessage("LeavePausedRound");
            yield return new WaitForSeconds(.6f);
            entries = DuelFilm.ListFilms();
            Check(entries.Count == 3 && DuelStyleMemory.Load(1).rounds == 2, "Second match not saved exactly once");
            string before = PlayerPrefs.GetString(DuelStyleMemory.Key(1));
            navigation = FindAnyObjectByType<DuelNavigation>();
            navigation.PlayFilm(entries[0].path);
            while (FindAnyObjectByType<DuelArena>() == null) yield return null;
            yield return new WaitForSeconds(.8f);
            FindAnyObjectByType<DuelArena>().CheckMemoryReplay();
            DuelNavigation.OpenMenu();
            yield return new WaitForSeconds(.6f);
            Check(PlayerPrefs.GetString(DuelStyleMemory.Key(1)) == before && DuelFilm.ListFilms().Count == 3,
                "Playback mutated style or recordings");
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DEMONS_MEMORY_TEST_ID")))
            {
                for (int i = 0; i <= 3; i++) PlayerPrefs.DeleteKey(DuelStyleMemory.Key(i));
                PlayerPrefs.Save();
            }
            File.WriteAllText(Path.Combine(Output,"passed.txt"), "Replay checks passed");
            Application.Quit();
        }

        internal static void Check(bool ok, string message)
        {
            if (ok) return;
            Debug.LogError(message);
            Application.Quit(1);
            throw new InvalidOperationException(message);
        }

        internal static IEnumerator Shot(string name)
        {
            yield return new WaitForEndOfFrame();
            var camera = Camera.main ?? FindAnyObjectByType<Camera>();
            bool temp = camera == null;
            if (temp) camera = new GameObject("Offscreen").AddComponent<Camera>();
            var output = RenderTexture.GetTemporary(1280,720,24);
            var original = camera.targetTexture;
            var previous = RenderTexture.active;
            var menu = FindAnyObjectByType<MainMenuView>();
            var canvas = menu == null ? null : menu.GetComponentInParent<Canvas>();
            var mode = canvas != null ? canvas.renderMode : default;
            var worldCamera = canvas != null ? canvas.worldCamera : null;
            camera.targetTexture = output;
            if (canvas != null)
            {
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = camera;
                Canvas.ForceUpdateCanvases();
            }
            camera.Render();
            RenderTexture.active = output;
            var capture = new Texture2D(1280,720,TextureFormat.RGB24,false);
            capture.ReadPixels(new Rect(0,0,1280,720),0,0);
            capture.Apply();
            RenderTexture.active = previous;
            camera.targetTexture = original;
            if (canvas != null)
            {
                canvas.worldCamera = worldCamera;
                canvas.renderMode = mode;
            }
            if (temp) Destroy(camera.gameObject);
            RenderTexture.ReleaseTemporary(output);
            File.WriteAllBytes(Path.Combine(Output,name+".png"),capture.EncodeToPNG());
            Destroy(capture);
        }
    }

    public sealed partial class DuelArena
    {
        internal void CheckSlideToggle()
        {
            DuelFilmCheck.Check(opponent.SlideRule == DuelSlideRule.Original, "Unexpected slide default");
            ToggleLocalSlideRule();
            DuelFilmCheck.Check(opponent.SlideRule == DuelSlideRule.Once, "Slide toggle failed");
            ToggleLocalSlideRule();
        }

        internal IEnumerator DemonstrateStyle(bool returning = false)
        {
            if (opponent.IsLlmMode) opponent.CycleMode(combatStep);
            rig.SetLocked(true);
            if (returning) DuelFilmCheck.Check(opponent.Imitation.Remembered.Asset == player.GetMove(DuelAction.Thrust),
                "Stored opener not resolved in next scene");
            int next = returning ? 180 : combatStep;
            while (!Finished && combatStep < (returning ? 1050 : 850))
            {
                if (combatStep >= next)
                {
                    bufferedAction = DuelAction.Thrust;
                    bufferTime = .16f;
                    next = combatStep + 50;
                }
                yield return null;
            }
        }

        internal void CheckMemoryReplay()
        {
            SeekFilm(0);
            CompareImitation();
            var first = film.frames[currentFrame];
            DuelFilmCheck.Check(first.tactic == OpponentTactic.Remembered && first.learnedFrom == 0 &&
                first.imitation == DuelTacticMove.Thrust && first.exampleNumber == 1, "False memory label");
            int prior = currentFrame;
            CompareImitation();
            DuelFilmCheck.Check(currentFrame > prior && film.frames[currentFrame].learnedFrom > 0 &&
                returnToCopy < 0, "No local copy or historical step collision");
            Debug.Log($"Memory verified: historical frame {prior}, current frame {currentFrame}");
        }

        internal IEnumerator CheckReplay(bool chain = false, bool bait = false)
        {
            DuelFilmCheck.Check(film != null && highlights.Count > 0 && combatStep == 0, "No playback data");
            string prefix = film.info.bots ? "bots-" : "duel-";
            if (bait)
            {
                int index = film.frames.FindLastIndex(f => f.tactic == OpponentTactic.ModelBait);
                DuelFilmCheck.Check(index > 0, "Missing bait in sample");
                playing = false;
                SeekFilm(film.frames[index].time);
                DuelFilmCheck.Check(currentFrame == index, "Cannot seek to bait");
                yield return DuelFilmCheck.Shot("bait");
            }
            else if (chain)
            {
                int copy = imitations.Find(i => film.frames[i].tactic == OpponentTactic.Continuation);
                DuelFilmCheck.Check(copy > 0, "Missing copied link");
                SeekFilm(film.frames[copy].time);
                var action = film.frames[copy];
                DuelFilmCheck.Check(action.exampleNumber >= 2 && action.learnedFrom > 0, "Invalid copied link");
                CompareImitation();
                DuelFilmCheck.Check(!playing && currentFrame < copy &&
                    film.frames[currentFrame].demonstration == action.learnedFrom, "Wrong link source");
                Debug.Log($"Chain verified: source {playhead:F2}s, response {action.time:F2}s");
                yield return DuelFilmCheck.Shot("original");
                CompareImitation();
                DuelFilmCheck.Check(currentFrame == copy && returnToCopy < 0, "Wrong link return frame");
                yield return DuelFilmCheck.Shot("copy");
            }
            else if (!film.info.bots)
            {
                DuelFilmCheck.Check(!film.frames.Exists(f => f.slide != DuelSlideSource.None), "Unseen slide");
                DuelFilmCheck.Check(imitations.Count > 0, "Missing imitation in duel film");
                SeekFilm(0);
                CompareImitation();
                int copy = currentFrame;
                var learned = film.frames[copy];
                DuelFilmCheck.Check(learned.tactic == OpponentTactic.Imitation && learned.exampleNumber >= 2 &&
                    learned.imitation == DuelTacticMove.Thrust, "Wrong imitation metadata");
                CompareImitation();
                DuelFilmCheck.Check(!playing && currentFrame < copy && film.frames[currentFrame].demonstration ==
                    learned.learnedFrom && learned.learnedFrom > 0, "Wrong demonstration");
                Debug.Log($"Imitation verified: {imitations.Count} copies, source frame {currentFrame}, response {copy}");
                CompareImitation();
                DuelFilmCheck.Check(currentFrame == copy && returnToCopy == -1, "Did not return to copy");
                string demo = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Sample.dwm");
                if (File.Exists(demo))
                {
                    var previous = DuelFilm.Load(demo, skeleton);
                    DuelFilmCheck.Check(previous.frames.Count > 1, "Cannot load packaged sample");
                    Debug.Log($"Loaded demo: {previous.frames.Count} frames");
                }
            }
            overhead = true;
            playing = false;
            SeekFilm(0);
            JumpFilm(1);
            var a = currentFrame;
            yield return DuelFilmCheck.Shot(prefix+"above");
            var hip = leftVisual.VisualAnimator.GetBoneTransform(HumanBodyBones.Hips);
            var pos = hip.position;
            var camera = duelCamera.transform.position;
            yaw += 35f;
            zoom = .8f;
            yield return DuelFilmCheck.Shot(prefix+"orbit");
            DuelFilmCheck.Check(Vector3.Distance(camera,duelCamera.transform.position) > .5f, "Orbit did not move");
            overhead = false;
            StepFilm(1);
            DuelFilmCheck.Check(currentFrame == a + 1, "Frame advance");
            SeekFilm(film.info.duration);
            yield return DuelFilmCheck.Shot(prefix+"end");
            SeekFilm(film.frames[a].time);
            yield return DuelFilmCheck.Shot(prefix+"player");
            DuelFilmCheck.Check(Vector3.Distance(pos, hip.position) < .001f && currentFrame == a &&
                Vector3.Distance(duelCamera.transform.position,camera) > .2f && combatStep == 0, "Pose or camera mismatch");
            DuelFilmCheck.Check(Vector3.Distance(duelCamera.transform.position, film.frames[a].camera.position) < .001f,
                "Recorded camera mismatch");
            VerifyScrub(new Rect(46,438,868,24));
            DuelFilmCheck.Check(!playing && Mathf.Abs(playhead-film.info.duration*.25f) < .001f, "Scrub failed");
            Debug.Log($"Film checked {film.frames.Count} frames, {highlights.Count} exchanges, {skeleton.Size} pose bytes");
        }

        private void VerifyScrub(Rect track)
        {
            playing = true;
            Send(EventType.MouseDown, .45f);
            Send(EventType.MouseDrag, .8f);
            DuelFilmCheck.Check(draggingFilm && !playing && Mathf.Abs(playhead-film.info.duration*.8f)<.001f, "Drag failed");
            Send(EventType.MouseDrag, .25f);
            Send(EventType.MouseUp, .25f);
            DuelFilmCheck.Check(!draggingFilm, "Pointer remained captured");

            void Send(EventType type, float fraction)
            {
                HandleTrackPointer(track,type,new Vector2(track.x + fraction*track.width,track.center.y));
            }
        }
    }
}
#endif
