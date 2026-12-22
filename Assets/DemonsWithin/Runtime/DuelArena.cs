using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DemonsWithin
{
    public sealed partial class DuelArena : MonoBehaviour
    {
        [SerializeField] private DuelFighter player;
        [SerializeField] private DuelFighter demon;
        [SerializeField] private DuelOpponent opponent;
        [SerializeField] private Transform playerSpawn;
        [SerializeField] private Transform demonSpawn;
        [SerializeField] private Camera duelCamera;
        [SerializeField] private InputActionAsset controls;
        [SerializeField] private bool comboTraining;

        private static readonly (DuelAction Action, string Binding)[] CombatBindings =
        {
            (DuelAction.AirDive, "Guard"), (DuelAction.Dodge, "Dodge"), (DuelAction.Jump, "Jump"), (DuelAction.Mikiri, "Mikiri"), (DuelAction.Parry, "Parry"),
            (DuelAction.Thrust, "Thrust"), (DuelAction.Delayed, "Delayed"), (DuelAction.BlinkStrike, "BlinkStrike"),
            (DuelAction.AirOpener, "AirOpener"), (DuelAction.ComboOpener, "ComboOpener"), (DuelAction.Quick, "Quick")
        };
        private static readonly string[] StyleBindings = { "StyleOne", "StyleTwo", "StyleThree", "StyleFour" };
        private const string WebGuardKey = "F";

        private DuelCameraRig rig;
        private DuelCombatEffects effects;
        private InputActionAsset inputInstance;
        private InputActionMap input;
        private readonly DuelRecording recording = new();
        private DuelMatchRules roundRules = DuelMatchRules.Default;
        private DuelObservation observation;
        private int combatStep;
        private string exportStatus;
        private Vector2 movement;
        private bool guard, sprintHeld, walkHeld, resetPressed, showDetails, hideHud;
        private DuelAction bufferedAction;
        private int airInputVersion = -1;
        private DuelAction quickPress = DuelAction.Quick;
        private float bufferTime;
        private int breakDefenseVersion = -1;
        private bool heldBreakReply;
#if UNITY_EDITOR
        private bool legacyBreakInput;
#endif
        private float hitStopRemaining;
        private readonly DuelHitString leftString = new(), rightString = new();
        private string lastExchange;
        private GUIStyle label;
        private GUIStyle title;
        private GUIStyle healthNumber, healthStatus;
        private GUIStyle roundTitle, menuLabel;
        private DuelRoundTotals roundTotals;
        private DuelLucyPanel lucyPanel;
        private bool lucyDemo, lucyPair;
        private LucyCombatEntry playerFinisher, demonFinisher;
        private DuelFighter finishingFighter;
        private int trainingChain, trainingBest, trainingHits;
        private bool roundCounted;
        private int styleSlot;
        private bool styleSaved;

        private bool quitPending, quitReady;

        public DuelFighter Player => player;
        public DuelFighter Demon => demon;
        public DuelCameraRig CameraRig => rig;
        public bool Finished => player.Health == 0 || demon.Health == 0 || SpectatorTimeUp;
        public bool IsComboTraining => comboTraining;
        public string LastExchange => lastExchange ?? DuelUi.Text("combat.ready", "准备就绪");
        public DuelOpportunity LastOpportunity => observation?.LastOpportunity;

        private void SaveStyle()
        {
            if (styleSlot == 0 || styleSaved || comboTraining || IsSpectating || filmPath != null || lucyDemo ||
                opponent == null || player == null || !opponent.Imitating || opponent.Imitation.Count < 3) return;
            styleSaved = DuelStyleMemory.Save(styleSlot, opponent.Imitation, player);
        }

        private void Awake()
        {
            (filmPath, openComparison) = DuelNavigation.ConsumeReplayEntry(gameObject.scene);
            comboTraining |= DuelNavigation.ConsumeTrainingEntry(gameObject.scene);
            InputActionAsset source = controls != null ? controls : Resources.Load<InputActionAsset>("DuelControls");
            if (source == null)
            {
                Debug.LogError("The duel needs a DuelControls Input Action asset.", this);
                enabled = false;
                return;
            }

            inputInstance = Instantiate(source);
            input = inputInstance.FindActionMap("Duel", true);
            if (Application.platform == RuntimePlatform.WebGLPlayer)
                input["Guard"].ApplyBindingOverride("<Keyboard>/f", path: "<Mouse>/rightButton");
            input.actionTriggered += RecordActionChange;
            observation = new DuelObservation(opponent.Model, recording);
            observation.Completed += opponent.Tactics.Observe;
            if (!duelCamera.TryGetComponent(out rig))
                rig = duelCamera.gameObject.AddComponent<DuelCameraRig>();
            rig.Bind(player, demon);
            InitializeSpectator();
            effects = gameObject.AddComponent<DuelCombatEffects>();
            effects.Bind(duelCamera, player, demon);
        }

        private void OnEnable()
        {
            if (filmPath == null) input?.Enable();
        }

        private void OnDisable()
        {
            ClearStick();
            comparisonHud?.Visible(false);
            SaveStyle();
            SaveFilm();
            EndPause(restoreInput: false);
            CloseCameraSettings();
            input?.Disable();
            hitStopRemaining = 0f;
            SetImpactPause(false);
            effects?.Clear();
            Cursor.lockState = CursorLockMode.None;
            if (lucyPanel != null && lucyPanel.IsOpen)
                lucyPanel.Toggle();
            SetLucyPair(false);
            if (opponent != null)
                opponent.Tactics.Stop("Arena disabled", combatStep);
            if (leftOpponent != null)
                leftOpponent.Tactics.Stop("Arena disabled", combatStep);
        }

        private void OnDestroy()
        {
            Application.wantsToQuit -= OnQuitRequested;
            if (input != null)
                input.actionTriggered -= RecordActionChange;
            if (inputInstance != null)
                Destroy(inputInstance);
            if (observation != null && opponent != null)
                observation.Completed -= opponent.Tactics.Observe;
            if (leftObservation != null && leftOpponent != null)
                leftObservation.Completed -= leftOpponent.Tactics.Observe;
        }

        private void Start()
        {
            if (player.Loadout == null || demon.Loadout == null)
            {
                Debug.LogError("The duel needs a fighter loadout. Use Tools > Demons Within > Create Missing Prototype Assets.", this);
                enabled = false;
                return;
            }
            if (filmPath != null)
            {
                StartPlayback();
                return;
            }
            if (IsSpectating)
                ConfigureSpectator();
            else if (!comboTraining)
                styleSlot = DuelStyleMemory.Selected;
            ResetDuel();
#if UNITY_WEBGL && !UNITY_EDITOR
            Debug.Log($"[DuelWeb] arena={gameObject.scene.name} training={comboTraining} player={player.MaxHealth} demon={demon.MaxHealth} rules={DuelHotUpdate.Rules.Version}");
#endif
            if (!comboTraining && !IsSpectating)
            {
                DuelTelemetry.EnsureUploader();
                opponent.EnableLlmMode(combatStep);
                if (!Application.isEditor && Application.platform != RuntimePlatform.WebGLPlayer)
                    Application.wantsToQuit += OnQuitRequested;
            }
        }

        private string RecordUnfinishedRound(string reason)
        {
            if (comboTraining || IsSpectating || lucyDemo || roundCounted || combatStep == 0 || Finished || !DuelTelemetry.UploadEnabled)
                return null;

            opponent.Tactics.Stop("Duel abandoned", combatStep);
            string path = DuelTelemetry.QueueRound(this, recording, opponent, "abandoned", combatStep, reason);
            roundCounted = path != null;
            return path;
        }

        private bool OnQuitRequested()
        {
            SaveStyle();
            if (quitReady)
                return true;
            if (quitPending)
                return false;

            string path = RecordUnfinishedRound("quit");
            if (opponent != null && opponent.Tactics.PerMove)
                opponent.Tactics.Stop("Quit", combatStep);
            if (path == null && !DuelMoveReport.Saving)
                return true;

            quitPending = true;
            Application.runInBackground = true;
            StartCoroutine(QuitAfterUpload(path));
            return false;
        }

        private IEnumerator QuitAfterUpload(string path)
        {
            if (path != null) yield return DuelTelemetry.TryUploadBeforeQuit(path);
            // Keep the launcher and its loopback model alive for the last move.
            double deadline = Time.realtimeSinceStartupAsDouble + 4.0;
            while (DuelMoveReport.Saving && Time.realtimeSinceStartupAsDouble < deadline)
                yield return null;
            quitReady = true;
            Application.Quit();
        }

        private void ReplayRound(bool compare = false)
        {
            if (loadingReplay || !Finished || roundReplay == null) return;
            if (!File.Exists(roundReplay))
            {
                roundReplay = null;
                return;
            }
            loadingReplay = DuelNavigation.ReplayLastFight(roundReplay, compare && comparisons.Count > 0);
        }

        private void Update()
        {
            CollectFilmSave();
            if (filmPath != null)
            {
                UpdatePlayback();
                return;
            }
            if (quitPending)
                return;
            if (Pressed("ReleaseCursor"))
            {
                if (paused)
                    EndPause(restoreInput: true);
                else
                    BeginPause();
                return;
            }
            if (paused || pauseInputFrame == Time.frameCount)
                return;
            if (loadingReplay) return;
            if (Finished && UseMatchHud && !hideHud && roundReplay != null && Keyboard.current is { } keys)
            {
                bool compare = comparisons.Count > 0 && keys.mKey.wasPressedThisFrame;
                if (compare || keys.pKey.wasPressedThisFrame)
                {
                    ReplayRound(compare);
                    return;
                }
            }

            if (Pressed("ToggleHud"))
            {
                hideHud = !hideHud;
                if (hideHud)
                {
                    CloseCameraSettings();
                    if (lucyPanel != null && lucyPanel.IsOpen)
                        lucyPanel.Toggle();
                }
            }

            if (IsSpectating)
            {
                UpdateSpectator();
                return;
            }

            if (!hideHud && Pressed("LucyLibrary"))
            {
                CloseCameraSettings();
                ToggleLucyLibrary();
            }
            if (lucyPanel != null && lucyPanel.IsOpen)
            {
                if (usingAnalog) ClearStick(recordRelease: true);
                return;
            }
            if (lucyDemo)
            {
                movement = input["Move"].ReadValue<Vector2>();
                resetPressed |= Pressed("Reset");
                return;
            }

            bool wasEditingCamera = cameraSettingsOpen;
            if (!hideHud && Pressed("CameraSettings"))
                ToggleCameraSettings();

            ReadHeldInputs();
            resetPressed |= Pressed("Reset");
            if (!Finished && player.StyleCount > 0)
            {
                for (int i = 0; i < StyleBindings.Length && i < player.StyleCount; i++)
                    if (Pressed(StyleBindings[i]))
                        player.SelectStyle(i);
                if (Pressed("ComboOpener"))
                    player.CycleStyle();
            }

            if (Pressed("Lock") && !Finished)
                rig.SetLocked(!rig.LockRequested);
            if (Pressed("Details"))
                showDetails = !showDetails;
            if (comboTraining && !cameraSettingsOpen && Pressed("Adaptation"))
            {
                CyclePractice();
                return;
            }
            if (!comboTraining && !cameraSettingsOpen && Keyboard.current?.f6Key.wasPressedThisFrame == true)
                showTree = !showTree;
            if (!comboTraining && !cameraSettingsOpen && showTree && !hideHud &&
                Keyboard.current?.f7Key.wasPressedThisFrame == true)
                ToggleLocalSlideRule();
            if (!comboTraining && !IsSpectating && !cameraSettingsOpen && showTree && !hideHud &&
                Keyboard.current?.f8Key.wasPressedThisFrame == true)
                opponent.ImitationEnabled = !opponent.ImitationEnabled;
            if (!comboTraining && Pressed("Adaptation"))
            {
                opponent.CycleMode(combatStep);
                exportStatus = null;
            }
            if (!comboTraining && !Finished && !resetPressed)
                opponent.Tactics.Tick(Time.realtimeSinceStartupAsDouble, combatStep, player, demon);
            if (cameraSettingsOpen || wasEditingCamera)
                return;
            if (Pressed("ExportDuel"))
                ExportRecording();
            if (Pressed("Quick") || Pressed("Lock"))
                Cursor.lockState = CursorLockMode.Locked;
            if (Cursor.lockState == CursorLockMode.Locked)
                rig.Look(input["Look"].ReadValue<Vector2>());

            foreach (var binding in CombatBindings)
            {
                if (binding.Action == DuelAction.ComboOpener && player.StyleCount > 0)
                    continue;
                if (binding.Action == DuelAction.AirDive && !player.IsAirborne)
                    continue;
                if (!Pressed(binding.Binding))
                    continue;
                DuelAction action = binding.Action == DuelAction.Quick && player.StyleCount > 0
                    ? quickPress : binding.Action;
                if (!Finished)
                {
                    if (bufferedAction != DuelAction.None)
                        recording.RecordInput(combatStep, bufferedAction.ToString(), "Superseded");
                    recording.RecordInput(combatStep, action.ToString(), "Buffered");
                }
                BufferCombatAction(action);
                break;
            }
        }

        private bool Pressed(string action) => input.FindAction(action)?.WasPressedThisFrame() == true;

        private bool RecoveringFromBreakCounter => player.ActionVersion == breakDefenseVersion &&
            player.Phase is FighterPhase.Parry or FighterPhase.Mikiri;

        private void BufferCombatAction(DuelAction action)
        {
            bufferedAction = action;
            airInputVersion = player.CanBufferAirInput(action) ? player.ActionVersion : -1;
            bufferTime = airInputVersion >= 0 ? .46f : .16f;
            // Only an explicit primary attack AFTER the successful defense can wait for recovery.
            heldBreakReply = action == DuelAction.Quick && !guard && demon.IsPostureBroken &&
                RecoveringFromBreakCounter && !player.IsAirborne && !Finished;
#if UNITY_EDITOR
            if (legacyBreakInput) heldBreakReply = false;
#endif
        }

        // An early tap may survive this hit's recovery, never the following
        // attack. Only a confirmed link can extend the normal buffer duration.
        private void CheckAirInput()
        {
            if (airInputVersion < 0) return;
            if (bufferedAction == DuelAction.None) { airInputVersion = -1; return; }
            if (!Finished && player.ActionVersion == airInputVersion && player.CanBufferAirInput(bufferedAction))
                return;
            if (!Finished && player.ReadyForAirLink(airInputVersion,bufferedAction))
            {
                airInputVersion = -1;
                bufferTime = Time.fixedDeltaTime;
                return;
            }
            CancelAirInput();
        }

        private void CancelAirInput()
        {
            if (bufferedAction != DuelAction.None)
                recording.RecordInput(combatStep, bufferedAction.ToString(), "Canceled");
            bufferedAction = DuelAction.None;
            airInputVersion = -1;
            heldBreakReply = false;
        }

        private void ToggleLucyLibrary()
        {
            if (lucyPanel == null)
            {
                LucyCombatLibrary library = LucyCombatLibrary.Load();
                if (library == null)
                    return;
                lucyPanel = gameObject.AddComponent<DuelLucyPanel>();
                lucyPanel.Bind(this, library);
            }
            lucyPanel.Toggle();
        }

        private void RecordActionChange(InputAction.CallbackContext context)
        {
            if (IsSpectating || paused || lostFocus || appPaused || pauseInputFrame == Time.frameCount)
                return;
            if (context.performed && context.action.name == "Quick")
            {
                quickPress = DuelAction.Quick;
                if (input.FindAction("ComboBranchModifier")?.IsPressed() == true)
                {
                    float side = usingAnalog ? movement.x : input["Move"].ReadValue<Vector2>().x;
                    quickPress = side < -.25f ? DuelAction.BranchLeft :
                        side > .25f ? DuelAction.BranchRight : DuelAction.Branch;
                }
            }
            if (Finished || lucyDemo || (lucyPanel != null && lucyPanel.IsOpen) ||
                (!context.performed && !context.canceled))
                return;
            string action = context.action.name;
            if (usingAnalog && action is "Move" or "Sprint" or "Walk" or "Run") return;
            if (action is "Look" or "Lock" or "Reset" or "ReleaseCursor" or "Details" or "Adaptation" or "ExportDuel" or "LucyLibrary" or "CameraSettings" or "ToggleHud" ||
                cameraSettingsOpen && action is not ("Move" or "Sprint" or "Run" or "Walk"))
                return;
            Vector2 direction = action == "Move" ? context.ReadValue<Vector2>() : Vector2.zero;
            recording.RecordInput(combatStep, action, context.performed ? "Performed" : "Canceled", direction);
        }

        public string ExportRecording()
        {
            if (IsSpectating)
                return ExportSpectator(download: true);
            try
            {
                string path = recording.Export(combatStep, opponent.IsAdaptive, opponent.Model.EligibleCount,
                    observation.Pending, opponent.IsLlmMode, opponent.Tactics.Audit());
                exportStatus = DuelUi.Format("combat.exported", "Exported: {0}", Path.GetFileName(path));
                Debug.Log("Duel recording exported to " + path, this);
                return path;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                exportStatus = DuelUi.Text("combat.export_failed", "Duel export failed");
                Debug.LogWarning(error.Message, this);
                return null;
            }
        }

#if UNITY_EDITOR || (DEMONS_FILM_CHECK && UNITY_STANDALONE_WIN)
        private Action<int, int> inspectStarts;
#endif
        private void FixedUpdate()
        {
#if DEMONS_FILM_CHECK && UNITY_STANDALONE_WIN
            modelInput?.Invoke();
#endif
            if (filmPath != null || quitPending)
                return;
            if (resetPressed)
            {
                SaveStyle();
                ResetDuel();
                return;
            }

            bool stopped = hitStopRemaining > 0f;
            CheckAirInput();
            if (heldBreakReply)
            {
                if (bufferedAction != DuelAction.Quick)
                    heldBreakReply = false;
                else if (guard || Finished || !demon.IsPostureBroken || player.IsAirborne ||
                    !(RecoveringFromBreakCounter || player.CanAct && player.ActionVersion == breakDefenseVersion + 1))
                {
                    recording.RecordInput(combatStep, bufferedAction.ToString(), "Canceled");
                    bufferedAction = DuelAction.None;
                    heldBreakReply = false;
                }
                else if (player.CanAct && !stopped)
                {
                    // Give the queued press one chance, never an extra buffer after recovery.
                    bufferTime = Time.fixedDeltaTime;
                    heldBreakReply = false;
                }
            }
            if (AdvanceFrame(movement, bufferedAction, guard, Time.fixedDeltaTime, sprintHeld, walkHeld))
            {
                recording.RecordInput(combatStep, bufferedAction.ToString(), "Consumed");
                bufferedAction = DuelAction.None;
                airInputVersion = -1;
                heldBreakReply = false;
            }

            if (stopped || heldBreakReply || airInputVersion >= 0 && player.ConfirmedAirLink(airInputVersion))
                return;
            bufferTime -= Time.fixedDeltaTime;
            if (bufferTime <= 0f && bufferedAction != DuelAction.None)
            {
                if (!Finished)
                    recording.RecordInput(combatStep, bufferedAction.ToString(), "Expired");
                bufferedAction = DuelAction.None;
                airInputVersion = -1;
            }
        }

        public bool Advance(Vector2 movement, DuelAction action, bool blocking, float delta, bool running = false, bool walking = false) =>
            AdvanceFrame(movement, action, blocking, delta, running, walking);

        private bool AdvanceFrame(Vector2 movement, DuelAction action, bool blocking, float delta,
            bool running, bool walking)
        {
            if (paused || filmPath != null)
                return false;
            if (hitStopRemaining > 0f)
            {
                hitStopRemaining = Mathf.Max(0f, hitStopRemaining - delta);
                if (hitStopRemaining <= .0001f)
                {
                    hitStopRemaining = 0f;
                    SetImpactPause(false);
                }
                return false;
            }

            if (lucyDemo)
            {
                TurnPerformancePair(movement, delta);
                Vector2 steering = !lucyPair && player.CurrentAction != null ? movement : Vector2.zero;
                player.Step(demon, steering, DuelAction.None, false, delta, targeted: false, cameraForward: rig.MovementForward);
                if (!comboTraining)
                    demon.Step(player, Vector2.zero, DuelAction.None, false, delta);
                return false;
            }

            if (quitPending) return false;
            if (Finished)
            {
                TurnPerformancePair(movement, delta);
                player.AdvanceDefeat(delta, demon);
                demon.AdvanceDefeat(delta, player);
                if (finishingFighter != null && finishingFighter.CurrentAction != null)
                    finishingFighter.Step(finishingFighter == player ? demon : player,
                        Vector2.zero, DuelAction.None, false, delta);
                return false;
            }

            combatStep++;
            if (PracticeActive && combatStep < practiceStart)
                return action != DuelAction.None;
            if (PracticeActive && practiceResult != null)
            {
                action = DuelAction.None;
                movement = Vector2.zero;
            }
            if (IsSpectating)
                spectatorSeconds = Mathf.Min(SpectatorRoundSeconds, spectatorSeconds + delta);
            Vector3 playerBefore = player.transform.position;
            Vector3 demonBefore = demon.transform.position;
            int playerVersionBefore = player.ActionVersion;
            var previousMove = player.Move;
            var previousResult = player.CurrentStrikeResult;
            float freeTime = player.CanAct && !player.IsAirborne ? delta : 0f;
            int demonBeforeAction = demon.ActionVersion;
            FighterPhase guardBefore = demon.Phase;

            bool sprint = ShouldSprint(movement, blocking, running);
            DuelGait gait = sprint ? DuelGait.Sprint : walking ? DuelGait.Walk : DuelGait.Run;
            var intent = comboTraining ? default : opponent.Decide(player, delta, combatStep);
            if (!comboTraining && !IsSpectating && opponent.Tactics.PerMove)
                opponent.TracePressure(player, intent, combatStep, delta);
            var decision = !comboTraining && !IsSpectating && opponent.TraceEnabled
                ? opponent.TraceSelection(intent) : null;
            bool targeted = rig.LockRequested && (!sprint || action != DuelAction.None || player.Move != null);
            var leftIntent = IsSpectating ? leftOpponent.Decide(demon, delta, combatStep) : default;
            bool rightFirst = IsSpectating && (combatStep & 1) == 0;
            bool demonConsumed = rightFirst && StepBot(demon, player, intent, delta);
            bool consumed = IsSpectating ? StepBot(player, demon, leftIntent, delta) :
                player.Step(demon, movement, action, blocking, delta, targeted, cameraForward: rig.MovementForward,
                    gait: gait, playerControlled: true, manualAttackSteering: true, slideOnly: true);
            rig.RefreshLockView();
            if (comboTraining)
            {
                if (PracticeActive)
                {
                    StepPractice(delta);
                    return consumed;
                }
                // Passive training still needs a motor step to resolve launches and landings.
                demon.Step(player, Vector2.zero, DuelAction.None, false, delta);
                StrikeResult result = player.AssessStrike(demon);
                if (result != StrikeResult.None)
                {
                    CountTrainingStrike(result);
                    ApplyStrike(player, demon, result, player.Move, player.LastResolvedStrikeIndex);
                }
                return consumed;
            }

            if (!IsSpectating && playerVersionBefore != player.ActionVersion && player.Move != null)
            {
                filmedStartVersion = player.ActionVersion;
                filmedStartStep = combatStep;
                recording.RecordPlayerStart(combatStep, player);
            }
            if (!IsSpectating && opponent.Imitating)
            {
                float distance = Vector3.ProjectOnPlane(playerBefore - demonBefore, Vector3.up).magnitude;
                opponent.Imitation.Observe(player, playerVersionBefore, combatStep, freeTime, previousMove, previousResult, distance);
            }
            if (!rightFirst)
            {
                demonBeforeAction = demon.ActionVersion;
                demonConsumed = StepBot(demon, player, intent, delta);
            }
            if (!IsSpectating) opponent.MeasureTravel(player, intent, combatStep, delta);
            var behavior = opponent.RecordStep(intent, demonBeforeAction, demonConsumed, combatStep, out var selection);
            if (demon.ActionVersion != demonBeforeAction &&
                ((demon.Move != null && !opponent.SamePairOpener && opponent.LastLesson.Asset == demon.Move &&
                  (opponent.LastLesson.Step > 0 || opponent.LastLesson.FromRound > 0)) ||
                 (demon.IsSliding && opponent.SlideSource == DuelSlideSource.Imitation)))
                effects?.Sound?.Answer(demon.transform.position);
            recording.Mirror = opponent.Mirror;
            if (recording.Mirror?.Personality is DuelPersonality profile)
            {
                profile.RecordExecution(demon, demonBeforeAction, combatStep,
                    opponent.LastLesson.FromRound == 0 && opponent.LastLesson.Asset == demon.Move);
                profile.Observe(player, demon, opponent.Imitation, playerVersionBefore, combatStep, delta);
            }
            recording.Mirror?.Observe(player, demon, playerVersionBefore, demonBeforeAction, combatStep, delta,
                opponent.LiveTree.Threat);
            if (!IsSpectating && !lucyDemo)
            {
                recap.Step(player, demon, opponent, playerVersionBefore, demonBeforeAction);
                if (!recap.Engaged && (movement.sqrMagnitude > .01f || blocking || consumed ||
                    demon.Move != null || player.IsAirborne))
                    recap.Engaged = true;
                recap.GuardHeld = blocking;
                NoteCopiedGuard(guardBefore);
                recording.Launches.Track(combatStep,player,demon,playerVersionBefore,playerBefore,demonBefore,
                    guardBefore,opponent);
            }
            if (!IsSpectating)
                recording.Replies.Track(combatStep, demon, player, demonBeforeAction, opponent.LastChoice,
                    opponent.CurrentBehavior, opponent.LiveTree.Threat);
#if UNITY_EDITOR || (DEMONS_FILM_CHECK && UNITY_STANDALONE_WIN)
            inspectStarts?.Invoke(playerVersionBefore, demonBeforeAction);
#endif
            if (decision != null)
            {
                decision.started = demon.ActionVersion != demonBeforeAction && demon.CurrentAction != null;
                decision.input = movement;
                decision.press = action.ToString();
                decision.blocking = blocking;
            }
            if (selection.branchState != null)
            {
                recording.RecordBehavior(selection);
                RecordLearningBehavior(selection);
            }
            if (behavior.move != null)
            {
                recording.RecordBehavior(behavior);
                RecordLearningBehavior(behavior);
#if UNITY_WEBGL && !UNITY_EDITOR
                if (behavior.source == "LLM" && behavior.planId != 0 &&
                    demon.ActionVersion != demonBeforeAction && demon.Move != null && behavior.clip != null)
                    Debug.Log($"[DuelWeb] attack plan={behavior.planId} tactic={intent.PlanTactic ?? behavior.move} clip={behavior.clip} step={combatStep} side=right");
#endif
            }
            observation.ObserveStep(combatStep, delta, player, demon, playerBefore, demonBefore,
                playerVersionBefore, opponent.LastChoice);
            if (IsSpectating)
            {
                var leftBehavior = leftOpponent.RecordStep(leftIntent, playerVersionBefore, consumed, combatStep, out var leftSelection);
                if (leftSelection.branchState != null)
                    leftRecording.RecordBehavior(leftSelection);
                if (leftBehavior.move != null)
                    leftRecording.RecordBehavior(leftBehavior);
#if UNITY_WEBGL && !UNITY_EDITOR
                if (leftBehavior.source == "LLM" && leftBehavior.planId != 0 &&
                    player.ActionVersion != playerVersionBefore && player.Move != null && leftBehavior.clip != null)
                    Debug.Log($"[DuelWeb] attack plan={leftBehavior.planId} tactic={leftIntent.PlanTactic ?? leftBehavior.move} clip={leftBehavior.clip} step={combatStep} side=left");
#endif
                leftObservation.ObserveStep(combatStep, delta, demon, player, demonBefore, playerBefore,
                    demonBeforeAction, leftOpponent.LastChoice);
                CountSpectatorAttack(ref leftScore, player, playerVersionBefore, leftBehavior);
                CountSpectatorAttack(ref rightScore, demon, demonBeforeAction, behavior);
            }

            DuelActionAsset playerMove = player.Move;
            DuelActionAsset demonMove = demon.Move;
            StrikeResult playerStrike = player.AssessStrike(demon, out var openingCheck);
            recording.Launches.Measure(combatStep, openingCheck);
            StrikeResult demonStrike = demon.AssessStrike(player);
            if (!IsSpectating)
                opponent.Tactics.ObserveActions(combatStep, delta, player, demon,
                    playerVersionBefore, demonBeforeAction, playerStrike, demonStrike, behavior, opponent.StepCooldownMs);
#if UNITY_EDITOR
            profileCheck?.Observe(combatStep, delta, player, demon,
                playerVersionBefore, demonBeforeAction, playerStrike, demonStrike);
            profileCheck?.NoteSequence(recording.Mirror?.Sequences.Learned);
#endif
            opponent.Perception.Contact(player.ActionVersion, playerStrike);
            if (!IsSpectating) opponent.ObservePressure(player, combatStep, delta, playerStrike, demonStrike);
            if (!IsSpectating) opponent.SequenceContact(combatStep, playerStrike, demonStrike);
            opponent.RecordOpening(player, playerStrike);
            recording.Mirror?.Cadence.AnswerContact(demon.ActionVersion, demonStrike);
            recording.Mirror?.Air.Contact(player.ActionVersion, playerStrike);
            recording.Mirror?.Sequences.Contact(player.ActionVersion, playerStrike);
            recording.Mirror?.Air.Resolved(demon.ActionVersion, demonStrike, combatStep);
            if (IsSpectating) leftOpponent.Perception.Contact(demon.ActionVersion, demonStrike);
            recording.Mirror?.Personality?.Results(playerStrike, demonStrike, combatStep);
            if (!IsSpectating)
            {
                opponent.ObserveMissReply(player, combatStep, delta, demonStrike);
                recording.Replies.Observe(combatStep, opponent.MissReplies);
                opponent.Tactics.ObserveBait(player, demon, playerVersionBefore, combatStep, delta, playerStrike);
            }
            if (playerStrike != StrikeResult.None)
            {
                filmLeftHit = playerStrike;
                filmLeftMove = playerMove;
                filmLeftSource = filmedStartVersion == player.ActionVersion ? filmedStartStep : 0;
            }
            if (demonStrike != StrikeResult.None)
            {
                filmRightHit = demonStrike;
                filmRightMove = demonMove;
                filmRightVersion = demon.ActionVersion;
            }
            int demonStrikeIndex = demon.LastResolvedStrikeIndex;
            int demonVersion = demon.ActionVersion;
            int playerStrikeVersion = player.ActionVersion;
            // Decide the exchange before applying either reaction. The second attack
            // has already earned its contact even if the first one interrupts its owner.
            bool crossedLaunch = playerStrike == StrikeResult.Hit && demonStrike == StrikeResult.Hit &&
                (playerMove?.Space == ActionSpace.GroundLaunch || demonMove?.Space == ActionSpace.GroundLaunch);
            int hpBefore = player.Health, otherHpBefore = demon.Health;
            ApplyStrike(player, demon, playerStrike, playerMove, player.LastResolvedStrikeIndex, crossedLaunch);
            ApplyStrike(demon, player, demonStrike, demonMove, demonStrikeIndex, crossedLaunch);
            if (crossedLaunch)
            {
                leftString.Stop();
                rightString.Stop();
                if (airInputVersion >= 0) CancelAirInput();
            }
            recording.Launches.AfterStep(combatStep,player,Finished);
            if (!IsSpectating)
                recording.Replies.Result(combatStep, demon, player, demonVersion, demonStrike, Finished);
            if (demonStrike != StrikeResult.None)
                observation.Close(combatStep, demonStrike);
            else if (demonVersion != demon.ActionVersion || Finished)
                observation.Close(combatStep, StrikeResult.None, interrupted: true);
            if (!IsSpectating)
                opponent.Tactics.AfterMovement(combatStep, delta, demonVersion != demonBeforeAction && demonMove != null,
                    playerStrike == StrikeResult.Hit, otherHpBefore - demon.Health, opponent.Thumb);
            opponent.ObserveTacticalStep(player, combatStep, delta);
            if (!IsSpectating) opponent.Tactics.FinishMoveStep(combatStep,
                playerStrikeVersion, playerStrike, otherHpBefore - demon.Health, player.ActionVersion,
                demonVersion, demonStrike, hpBefore - player.Health, demon.ActionVersion);
            if (!IsSpectating && playerStrike == StrikeResult.Guarded && demon.Phase == FighterPhase.Guard)
                opponent.Tactics.RememberBlock(combatStep, demon.ActionVersion, playerStrikeVersion, delta);
            if (decision != null)
                recording.Trace(decision, player, demon, demonConsumed, delta);
            if (IsSpectating)
            {
                CloseSpectatorStep(delta, playerStrike, playerStrikeVersion);
                return false;
            }
            if (Finished)
            {
                SaveStyle();
                opponent.CancelPair(combatStep, "round_ended");
                opponent.EndSequence(combatStep, "round_ended");
                opponent.Tactics.Stop("Duel finished", combatStep);
                if (!roundCounted && !lucyDemo)
                {
                    roundCounted = true;
                    string outcome = player.Health == demon.Health ? "draw" : demon.Health == 0 ? "win" : "loss";
                    DuelTelemetry.Complete(this, recording, opponent, outcome, combatStep);
#if UNITY_WEBGL && !UNITY_EDITOR
                    Debug.Log($"[DuelWeb] round ended outcome={outcome} player={player.Health} demon={demon.Health} step={combatStep}");
#endif
                    roundTotals = DuelTelemetry.Totals;
                }
                BeginLucyFinisher();
            }
#if UNITY_WEBGL && !UNITY_EDITOR
            else if (Time.realtimeSinceStartupAsDouble >= nextWebCheckpoint)
            {
                nextWebCheckpoint = Time.realtimeSinceStartupAsDouble + 3d;
                DuelTelemetry.CheckpointWeb(this, recording, opponent, combatStep);
            }
#endif
            return consumed;
        }

        private static bool StepBot(DuelFighter fighter, DuelFighter target, OpponentIntent intent, float delta)
        {
            // Player-controlled blink supports a free dash. A bot must still
            // have a legal target when the motor starts, after either actor moved.
            if (intent.Action == DuelAction.BlinkStrike && !fighter.CanBlinkAt(target))
            {
                fighter.Step(target, Vector2.zero, DuelAction.None, false, delta);
                return false;
            }
            if (intent.IsAttack && intent.StyleIndex >= 0)
                fighter.SelectStyle(intent.StyleIndex);
            return fighter.Step(target, intent.Movement, intent.Action, intent.Guard, delta, gait: intent.Gait,
                playerControlled: true, longDodge: intent.LongDodge, useStyleRoute: intent.UsesStyle,
                cancelIntoFootwork: intent.PlanId != 0 && intent.Move == DuelTacticMove.Circle, lockAttackTarget: true,
                committedEvasion: intent.Move is DuelTacticMove.FightAvoid or DuelTacticMove.Dodge);
        }

        private bool ShouldSprint(Vector2 direction, bool blocking, bool held) =>
            held && !blocking && direction.sqrMagnitude > .01f && !player.IsAirborne &&
            (player.CanAct || player.CurrentAction?.CanCancelRecovery(player.ActionFrame) == true);

        private void CountTrainingStrike(StrikeResult result)
        {
            if (result == StrikeResult.Hit)
            {
                trainingHits++;
                trainingChain = player.ComboLength > 1 ? trainingChain + 1 : 1;
                trainingBest = Mathf.Max(trainingBest, trainingChain);
            }
            else
                trainingChain = 0;
        }

        public void ResetDuel()
        {
            if (filmPath != null) return;
            ClearStick();
            SaveFilm();
#if UNITY_WEBGL && !UNITY_EDITOR
            RecordUnfinishedRound("reset");
            nextWebCheckpoint = 0d;
#endif
            effects?.Clear();
            hitStopRemaining = 0f;
            lucyDemo = false;
            finishingFighter = null;
            SetLucyPair(false);
            roundCounted = false;
            roundTotals = DuelTelemetry.Totals;
            Vector3 playerPosition = playerSpawn.position, demonPosition = demonSpawn.position;
            if (comboTraining)
            {
                Vector3 axis = Vector3.ProjectOnPlane(demonPosition - playerPosition, Vector3.up).normalized;
                Vector3 center = (playerPosition + demonPosition) * .5f;
                float halfGap = practice == Practice.Counter ? .8f :
                    practice is Practice.Retreat or Practice.ReadReply ? 2f : .65f;
                playerPosition = new Vector3(center.x, playerPosition.y, center.z) - axis * halfGap;
                demonPosition = new Vector3(center.x, demonPosition.y, center.z) + axis * halfGap;
            }
            roundRules = DuelHotUpdate.Rules;
            if (!comboTraining && !IsSpectating && !lucyDemo && DuelMatchPreference.EqualDamage)
                roundRules = roundRules.WithEqualDamage();
            player.SetRoundRules(roundRules);
            demon.SetRoundRules(roundRules);
            player.ResetFighter(playerPosition, playerSpawn.rotation);
            demon.ResetFighter(demonPosition, demonSpawn.rotation);
            opponent.ResetOpponent();
            styleSaved = false;
            if (styleSlot != 0)
                opponent.Imitation.Recall(DuelStyleMemory.Recall(styleSlot, player));
            opponent.Tactics.Reset(combatStep);
            recording.Reset(roundRules.Version);
            recording.Mirror = null;
            opponent.ReplyLog = IsSpectating || comboTraining ? null : recording.Replies;
#if UNITY_EDITOR || UNITY_STANDALONE
            opponent.TraceEnabled = !comboTraining && !IsSpectating &&
                (Environment.GetEnvironmentVariable("DEMONS_DECISION_TRACE") == "1" ||
                 Array.IndexOf(Environment.GetCommandLineArgs(), "-duelTrace") >= 0);
#endif
            observation.Reset();
            ResetLearningReadout();
            ResetSpectator();
            combatStep = 0;
            hudElapsed = 0f;
            recap = new RoundRecap();
            leftString.Reset();
            rightString.Reset();
            roundReplay = null;
            comparisons.Clear();
            loadingReplay = false;
            trainingChain = trainingBest = trainingHits = 0;
            exportStatus = null;
            Physics.SyncTransforms();
            bufferedAction = DuelAction.None;
            bufferTime = 0f;
            airInputVersion = -1;
            breakDefenseVersion = -1;
            heldBreakReply = false;
            resetPressed = false;
            lastExchange = null;
            rig.ResetRig();
            PreparePractice();
            BeginFilm();
            if (!lucyDemo) effects?.Sound?.Enter();
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private double nextWebCheckpoint;
#endif

        internal void EquipLucy(LucyCombatEntry entry, bool useDemon)
        {
            if (!entry.CanEquip || (comboTraining && (useDemon || entry.Partner != null)))
                return;
            if (entry.Kind == LucyCombatKind.Execution)
            {
                if (useDemon)
                    demonFinisher = entry;
                else
                    playerFinisher = entry;
            }
            else
                (useDemon ? demon : player).EquipLucy(entry);
            ResetDuel();
        }

        internal void ClearLucy()
        {
            player.ClearLucy();
            demon.ClearLucy();
            playerFinisher = demonFinisher = null;
            ResetDuel();
        }

        internal void DemonstrateLucy(LucyCombatEntry entry, bool useDemon)
        {
            if (comboTraining && (useDemon || entry.Partner != null))
                return;
            ResetDuel();
            lucyDemo = true;
            DuelFighter lead = useDemon ? demon : player;
            DuelFighter other = useDemon ? player : demon;
            if (entry.Partner != null)
            {
                Vector3 midpoint = (playerSpawn.position + demonSpawn.position) * 0.5f;
                Quaternion rotation = playerSpawn.rotation;
                PlaceLucyPair(lead, other, midpoint, rotation, entry.Take);
                other.StartLucyPerformance(entry.Partner);
            }
            lead.StartLucyPerformance(entry.Action, entry.Direction);
        }

        private void BeginLucyFinisher()
        {
            if (player.Health == demon.Health)
                return;

            DuelFighter winner = player.Health > 0 ? player : demon;
            DuelFighter loser = winner == player ? demon : player;
            LucyCombatEntry entry = winner == player ? playerFinisher : demonFinisher;
            if (entry?.Partner == null)
                return;

            Vector3 direction = Vector3.ProjectOnPlane(loser.transform.position - winner.transform.position, Vector3.up);
            Quaternion orientation = direction.sqrMagnitude > 0.01f ? Quaternion.LookRotation(direction) : winner.transform.rotation;
            Vector3 midpoint = (winner.transform.position + loser.transform.position) * 0.5f;
            midpoint.y = Mathf.Min(winner.transform.position.y, loser.transform.position.y);
            PlaceLucyPair(winner, loser, midpoint, orientation, entry.Take);
            finishingFighter = winner;
            winner.StartLucyPerformance(entry.IsExecutionReceiver ? entry.Partner : entry.Action);
            loser.StartLucyPerformance(entry.IsExecutionReceiver ? entry.Action : entry.Partner, defeated: true);
        }

        private void PlaceLucyPair(DuelFighter lead, DuelFighter other, Vector3 midpoint, Quaternion rotation, LucyTake take)
        {
            bool sample = take == LucyTake.Sample;
            Vector3 offset = sample ? Vector3.zero : rotation * Vector3.forward * 0.48f;
            lead.PlaceForPerformance(midpoint - offset, rotation);
            other.PlaceForPerformance(midpoint + offset, sample ? rotation : rotation * Quaternion.Euler(0f, 180f, 0f));
            SetLucyPair(true);
            Physics.SyncTransforms();
        }

        private void SetLucyPair(bool paired)
        {
            if (lucyPair == paired)
                return;
            lucyPair = paired;
            Physics.IgnoreCollision(player.GetComponent<CharacterController>(), demon.GetComponent<CharacterController>(), paired);
        }

        private void TurnPerformancePair(Vector2 inputDirection, float delta)
        {
            if (!lucyPair || player.Phase == FighterPhase.Down ||
                player.CurrentAction?.CanTurnAt(player.ActionFrame) != true || inputDirection.sqrMagnitude <= .01f)
                return;

            Vector3 forward = rig.MovementForward;
            Vector3 wish = forward * inputDirection.y + Vector3.Cross(Vector3.up, forward) * inputDirection.x;
            float yaw = player.TurnAmount(wish, delta);
            if (Mathf.Abs(yaw) <= .01f)
                return;

            Quaternion rotation = Quaternion.AngleAxis(yaw, Vector3.up);
            Vector3 midpoint = (player.transform.position + demon.transform.position) * .5f;
            TurnAround(player, midpoint, rotation);
            TurnAround(demon, midpoint, rotation);
            Physics.IgnoreCollision(player.GetComponent<CharacterController>(), demon.GetComponent<CharacterController>());
            Physics.SyncTransforms();
        }

        private static void TurnAround(DuelFighter fighter, Vector3 pivot, Quaternion turn) =>
            fighter.PlaceForPerformance(pivot + turn * (fighter.transform.position - pivot), turn * fighter.transform.rotation);

        private void ApplyStrike(DuelFighter attacker, DuelFighter target, StrikeResult result, DuelActionAsset move,
            int strikeIndex, bool crossedLaunch = false)
        {
            if (result == StrikeResult.None)
                return;
            bool fromPlayer = attacker == player;
            int beforeHealth = target.Health;
            int attackingVersion = attacker.ActionVersion;
            if (result != StrikeResult.Hit)
                effects?.WithdrawSwing(attacker, attackingVersion, strikeIndex, result);
            var sequence = fromPlayer ? leftString : rightString;
            if (result == StrikeResult.Hit)
            {
                sequence.BeginHit(combatStep, attacker, move, Time.fixedDeltaTime);
                (fromPlayer ? rightString : leftString).Stop();
            }
            else sequence.Stop();
            bool perfect = result == StrikeResult.Dodged && target.PerfectDodge;
            if (perfect)
                effects.PerfectDodge(target);

            bool broken = false;
            bool counter = result is StrikeResult.Parried or StrikeResult.Mikiri;
            if (counter)
            {
                broken = attacker.AddPosturePressure(result == StrikeResult.Parried ? 32f : 45f);
                if (broken && target == player && !IsSpectating && (!comboTraining || PracticeActive) && !lucyDemo)
                    breakDefenseVersion = player.ActionVersion;
                if (!broken)
                    attacker.Interrupt();
            }
            else if (result is StrikeResult.Hit or StrikeResult.Guarded)
            {
                int hits = move.StrikeCount;
                int totalDamage = roundRules.ScaleDamage(move.Damage, fromPlayer && !IsSpectating);
                if (result == StrikeResult.Hit) totalDamage = sequence.ForAction(totalDamage);
                int damage = totalDamage / hits + (strikeIndex < totalDamage % hits ? 1 : 0);
                if (!comboTraining || PracticeActive || move.Space != ActionSpace.Ground)
                {
                    float lift = crossedLaunch && move.Space == ActionSpace.GroundLaunch
                        ? DuelFighter.UnpairedLift(move.TargetLiftSpeed) : move.TargetLiftSpeed;
                    target.ReceiveStrike(result, comboTraining && !PracticeActive ? 0 : damage,
                        attacker.transform.position - target.transform.position,
                        lift, move.Space == ActionSpace.Ground
                            ? move.HitstunForStrike(strikeIndex) : GroundHitstun.Light);
                    if (result == StrikeResult.Hit) target.ReactOnGround(attacker, move, strikeIndex);
                }
                float pressure = result == StrikeResult.Hit ? move.PressureOnHit : move.PressureOnGuard;
                broken = target.AddPosturePressure(pressure / hits);
                if (!crossedLaunch && result == StrikeResult.Hit && move.Space is ActionSpace.GroundLaunch or ActionSpace.Air)
                    target.FollowAirHit(attacker);
            }

            // The high arc is earned by a confirmed hit. On a dodge, a whiff or
            // a block, shed the remaining launch root and plant where the swing
            // ended. Never overwrite stagger or a trade resolved on this step.
            if (move.Space == ActionSpace.GroundLaunch && attacker.Move == move &&
                result is StrikeResult.Guarded or StrikeResult.Dodged or StrikeResult.Miss &&
                attacker.CurrentStrikeResult != StrikeResult.Hit &&
                (result == StrikeResult.Guarded || strikeIndex + 1 >= move.StrikeCount))
            {
                if (fromPlayer && (attacker.CanBufferAirInput(bufferedAction) || bufferedAction == DuelAction.AirDive))
                    CancelAirInput();
                attacker.RecoverFailedLaunch();
            }

            if (fromPlayer && move.Space == ActionSpace.GroundLaunch)
            {
                if (airInputVersion >= 0 && !player.ConfirmedAirLink(airInputVersion))
                    CancelAirInput();
                recap.CountLaunch(attackingVersion, result);
                int opportunities = recording.Launches.Opportunities;
                recording.Launches.Resolve(combatStep,result,target,crossedLaunch,attacker.CarryingAirTarget);
                if (!IsSpectating && recording.Launches.Opportunities > opportunities)
                {
                    opponent.Tactics.NoteLift(attackingVersion);
#if UNITY_EDITOR
                    profileCheck?.NoteLift(attackingVersion);
#endif
                }
            }
            var pose = result == StrikeResult.Hit && move.Action != DuelAction.AirDive
                ? new DuelContactSample { requested = true, targetFrame = move.ContactFrame(strikeIndex),
                    activeFrom = move.StrikeWindow(strikeIndex).x, activeTo = move.StrikeWindow(strikeIndex).y } : null;
            PlayImpact(attacker, target, move, result, broken, counter, strikeIndex, pose);
            if (IsSpectating && result == StrikeResult.Hit)
            {
                if (fromPlayer) leftScore.hits++;
                else rightScore.hits++;
            }
            if (!fromPlayer)
                RecordLearningStrike(result, perfect);
            string opposite = comboTraining ? SparringHudName : DemonHudName;
            string first = IsSpectating ? SpectatorName(true) : PlayerHudName;
            if (IsSpectating)
                opposite = SpectatorName(false);
            string name = fromPlayer ? first : opposite;
            lastExchange = broken
                ? DuelUi.Format("combat.exchange_break", "{0} · 破防", (counter ? attacker : target) == player ? first : opposite)
                : perfect ? DuelUi.Text("combat.perfect_dodge", "完美闪避") :
                    DuelUi.Format("combat.exchange", "{0} · {1}", name, StrikeLabel(result));
            int lost = beforeHealth - target.Health;
            if (fromPlayer && move.Space != ActionSpace.GroundLaunch)
                recording.Launches.LinkResult(combatStep, attackingVersion, result, lost);
            if (result == StrikeResult.Hit) sequence.Record(combatStep, lost);
            if (!IsSpectating && !comboTraining && !lucyDemo)
                recap.Exchange(combatStep, fromPlayer, move, result, broken, perfect, sequence, lost, crossedLaunch);
            recording.RecordStrike(combatStep, fromPlayer, move.Action, result, player.Health, demon.Health,
                move.name, move.Space, strikeIndex, lost, sequence.Hits, sequence.Scale, pose);
        }

        private void PlayImpact(DuelFighter attacker, DuelFighter target, DuelActionAsset move, StrikeResult result,
            bool broken, bool counter, int strikeIndex, DuelContactSample pose)
        {
            (ImpactCue cue, float seconds) = result switch
            {
                _ when broken => (ImpactCue.Break, .10f),
                StrikeResult.Hit => move.HeavyImpact ? (ImpactCue.Heavy, .06f) : (ImpactCue.Light, .04f),
                StrikeResult.Guarded => (ImpactCue.Guard, move.HeavyImpact ? .04f : .02f),
                StrikeResult.Parried => (ImpactCue.Parry, .06f),
                StrikeResult.Mikiri => (ImpactCue.Mikiri, .08f),
                _ => (ImpactCue.Light, 0f)
            };
            if (seconds <= 0f)
                return;

            bool final = target.Health == 0 && !comboTraining && !lucyDemo;
            bool lift = result == StrikeResult.Hit && move.Space == ActionSpace.GroundLaunch;
            bool slam = result == StrikeResult.Hit && move.Action == DuelAction.AirDive;
            if (final) seconds = .14f;
            else if (slam) seconds = Mathf.Max(seconds, .10f);
            else if (lift) seconds = Mathf.Max(seconds, .08f);
            rig.Impact(attacker, target, cue, lift, slam, final);
            attacker.MarkContact(move, strikeIndex, result == StrikeResult.Hit ? target : null);
            effects.Sound?.Contact(target, move, cue, lift, slam, final, target == demon);
            effects.Hit(attacker, target, move, cue, broken && counter ? attacker : target, strikeIndex, pose,
                strikeBreak: broken && result == StrikeResult.Hit);
            hitStopRemaining = Mathf.Max(hitStopRemaining, seconds);
            SetImpactPause(true);
        }

        private void SetImpactPause(bool paused)
        {
            if (player != null) player.ImpactPaused = paused;
            if (demon != null) demon.ImpactPaused = paused;
        }

        private void OnGUI()
        {
            if (filmPath != null)
            {
                DrawPlayback();
                return;
            }
            if (!hideHud && !UseMatchHud)
                DrawFightHud();
            if (!hideHud && !paused && !Finished && !IsSpectating) touchStick.Draw();
            if (paused)
                DrawPauseMenu();
        }

        internal static string PlayerHudName => DuelUi.Text("name.player", "玩家");
        internal static string DemonHudName => DuelUi.Text("name.demon", "心魔");
        internal static string SparringHudName => DuelUi.Text("name.sparring", "陪练");

        private void DrawFightHud()
        {
            label ??= DuelInterface.Text(13, DuelInterface.Ivory, TextAnchor.MiddleLeft);
            title ??= DuelInterface.Text(19, DuelInterface.Ivory, TextAnchor.MiddleLeft, true);
            healthNumber ??= DuelInterface.Text(15, DuelInterface.Ivory, TextAnchor.MiddleRight);
            healthStatus ??= DuelInterface.Text(12, DuelInterface.Ivory, TextAnchor.MiddleLeft);
            roundTitle ??= DuelInterface.Text(23, DuelInterface.Ivory, TextAnchor.MiddleCenter, true);
            menuLabel ??= DuelInterface.Text(13, DuelInterface.Ivory, TextAnchor.MiddleCenter, true);
            float scale = Mathf.Min(DuelHudSkin.Scale, Mathf.Max(.1f, (Screen.width - 24f) / 972f));
            float width = 972f * scale, top = 25f * scale, cardBottom = top + 92f * scale;
            float x = (Screen.width - width) * 0.5f;
            if (DuelUi.Visible("combat.status"))
            {
                using var layout = new DuelUi.Layout("combat.status", new Rect(x, top, width, showDetails ? 172f : 130f));
                string style = player.Style?.Name;
                if (style == "Fist")
                    style = DuelUi.Text("combat.style.fist", "拳势");
                if (player.AirWindow > 0f)
                    style = DuelUi.Format("combat.air", "{0}   AIR {1:0.0}s", player.AirStyle?.Name ?? style, player.AirWindow);
                DrawHealth(new Rect(x, top, 469f * scale, 92f * scale), IsSpectating ? "左方 AI" : PlayerHudName, player, LastExchange, scale);
                DrawHealth(new Rect(x + 483f * scale, top, 489f * scale, 92f * scale),
                    IsSpectating ? "右方 AI" : comboTraining ? SparringHudName : DemonHudName, demon, style, scale, true);
                if (PracticeActive)
                    DrawPractice(new Rect(x, cardBottom + 35f, width, 24));
                else if (comboTraining)
                {
                    GUI.Label(new Rect(x, cardBottom + 5f, width, 28), DuelUi.Format("training.score", "连击 {0}    最佳 {1}    命中 {2}", trainingChain, trainingBest, trainingHits) + "     F2  反击练习", title);
                    string feedback = DescribeCombo(player);
                    if (string.IsNullOrEmpty(feedback) && player.StyleCount == 4)
                        feedback = player.Style == player.Loadout.Styles[0] ? "1  拳势    起手快，适合抢攻" :
                            player.Style == player.Loadout.Styles[1] ? "2  弹踢    单次压架势，适合对付格挡" :
                            player.Style == player.Loadout.Styles[2] ? "3  旋踢    两段攻击，适合拦截横移" :
                            "4  扫踢    追得远，落空后收招慢";
                    if (feedback != null)
                        GUI.Label(new Rect(x, cardBottom + 32f, width, 24), feedback, label);
                }
                DrawFightCue(new Rect(x, cardBottom + 5f, width, 30));

                if (showDetails)
                {
                    GUI.Label(new Rect(x, cardBottom + (comboTraining ? 56f : 44f), width, 24), $"{PlayerHudName} · {Describe(player)}", label);
                    if (!comboTraining)
                        GUI.Label(new Rect(x, cardBottom + 68f, width, 24), $"{DemonHudName} · {Describe(demon)}", label);
                }
            }
            if (IsSpectating)
                DrawSpectatorHud(cardBottom + 12f);
            else if (!comboTraining && !lucyDemo && !cameraSettingsOpen && DuelUi.Visible("combat.ai"))
                DrawLearningReadout();

            if (Finished && DuelUi.Visible("combat.result"))
            {
                string result = player.Health == demon.Health ? DuelUi.Text("result.draw", "平局") : demon.Health == 0 ? DuelUi.Text("result.win", "胜利") : DuelUi.Text("result.loss", "落败");
                if (IsSpectating && SpectatorWinner != "draw")
                    result = SpectatorWinner == "left" ? "左方获胜" : "右方获胜";
                float resultWidth = Mathf.Min(300, width);
                var resultPanel = new Rect((Screen.width - resultWidth) / 2, Screen.height * .42f, resultWidth, 74);
                using var layout = new DuelUi.Layout("combat.result", resultPanel);
                DuelInterface.Panel(resultPanel, demon.Health == 0 ? DuelInterface.Cyan : DuelInterface.Coral);
                GUI.Label(new Rect(resultPanel.x, resultPanel.y + 6, resultWidth, 36), result, roundTitle);
                GUI.Label(new Rect(resultPanel.x, resultPanel.y + 43, resultWidth, 22), DuelUi.Text("result.rematch", "R  再战"), menuLabel);
                if (IsSpectating && !paused)
                {
                    var export = new Rect(resultPanel.center.x - 64f, resultPanel.yMax + 8f, 128f, 30f);
                    DuelInterface.Panel(export, DuelInterface.Cyan);
                    if (GUI.Button(export, "导出对练记录", menuLabel))
                        ExportSpectator(download: true);
                }
            }

            if (!IsSpectating)
                DrawControlHints();
            if (cameraSettingsOpen)
                DrawCameraSettings();
        }

        private enum FightCue { None, Thrust, Vulnerable, Opening, Buffered, Broken }

        private FightCue CurrentFightCue()
        {
            if (paused || cameraSettingsOpen || comboTraining && (!PracticeActive || practiceResult != null) || lucyDemo || IsSpectating || Finished ||
                filmPath != null || hideHud) return FightCue.None;
            if (player.IsPostureBroken) return FightCue.Vulnerable;
            if (demon.IsPostureBroken)
            {
                if (heldBreakReply && bufferedAction == DuelAction.Quick && !guard) return FightCue.Buffered;
                if (RecoveringFromBreakCounter && !guard && bufferedAction == DuelAction.None)
                    return FightCue.Opening;
                return FightCue.Broken;
            }
            return demon.Phase == FighterPhase.Windup && demon.Move?.IsThrust == true
                ? FightCue.Thrust : FightCue.None;
        }

        private static string ThrustCueText()
        {
            const string legacy = "THRUST  /  MIKIRI";
            string hint = DuelUi.Text("combat.thrust", legacy);
            return hint == legacy ? DuelUi.Format("combat.thrust_hint", "突刺   ·   {0} 识破", DuelUi.Text("controls.x", "X")) : hint;
        }

        private GUIStyle cueText;

        private static string CueLabel(FightCue cue) => cue switch
            {
                FightCue.Thrust => ThrustCueText(),
                FightCue.Vulnerable => DuelUi.Text("combat.vulnerable", "你已破防"),
                FightCue.Opening => DuelUi.Text("combat.opening", "心魔破防   ·   左键追击"),
                FightCue.Buffered => DuelUi.Text("combat.buffered", "心魔破防   ·   已准备追击"),
                _ => DuelUi.Text("combat.enemy_broken", "心魔破防")
            };

        private void DrawFightCue(Rect area)
        {
            var cue = CurrentFightCue();
            if (cue == FightCue.None) return;
            cueText ??= DuelInterface.Text(16, DuelInterface.Ivory, TextAnchor.MiddleCenter, true);
            string text = CueLabel(cue);
            float width = Mathf.Min(area.width, Mathf.Max(200f, cueText.CalcSize(new GUIContent(text)).x + 40f));
            var panel = new Rect(area.center.x - width * .5f, area.y, width, area.height);
            Color accent = cue is FightCue.Thrust or FightCue.Vulnerable ? DuelInterface.Coral : DuelInterface.Cyan;
            Fill(panel, DuelInterface.Ink);
            var bar = new Rect(panel.x, panel.yMax - 3f, width, 3f);
            Fill(bar, DuelInterface.Border);
            if (cue != FightCue.Thrust)
            {
                var broken = cue == FightCue.Vulnerable ? player : demon;
                bar.width *= Mathf.Clamp01(broken.SecondsUntilCanDefend / roundRules.PostureBreakDuration);
            }
            Fill(bar, accent);
            panel.height -= 3f;
            GUI.Label(panel, text, cueText);
        }

        private void DrawHealth(Rect card, string name, DuelFighter fighter, string caption, float scale, bool mind = false)
        {
            DuelHudSkin.HealthCard(card, mind);
            float x = card.x + (mind ? 112f : 126f) * scale;
            float width = (mind ? 337f : 306f) * scale;
            float split = Mathf.Min(width * .45f, Mathf.Max(75f * scale, title.CalcSize(new GUIContent(name)).x + 8f));
            var nameRect = new Rect(x, card.y + 8f * scale, split, 32f * scale);
            string status = fighter.IsPostureBroken ? DuelUi.Text("combat.broken", "  ·  破防") : "";
            const string combinedHealthFormat = "{0}   {1}/{2}{3}";
            if (DuelUi.Text("combat.health", combinedHealthFormat) == combinedHealthFormat)
            {
                GUI.Label(nameRect, name, title);
                float numberWidth = Mathf.Min(width - split, 119f * scale);
                GUI.Label(new Rect(x + split, nameRect.y, numberWidth, nameRect.height),
                    DuelUi.Format("combat.health_value", "{0}/{1}", fighter.Health, fighter.MaxHealth), healthNumber);
            }
            else
            {
                nameRect.width = width;
                GUI.Label(nameRect, DuelUi.Format("combat.health", combinedHealthFormat, name, fighter.Health, fighter.MaxHealth, status), title);
            }
            DuelHudSkin.HealthBar(new Rect(x, card.y + 39f * scale, width, 18f * scale),
                fighter.Health / (float)fighter.MaxHealth, mind);
            GUI.Label(new Rect(x, card.y + 56f * scale, width - 12f * scale, 20f * scale), caption + status, healthStatus);
            var posture = new Rect(x, card.y + 78f * scale, width - 12f * scale, Mathf.Max(1f, scale * 2f));
            Fill(posture, DuelInterface.Border);
            posture.width *= Mathf.Clamp01(fighter.Posture / fighter.CurrentMaxPosture);
            Fill(posture, fighter.IsPostureBroken ? DuelHudSkin.MindAccent : DuelInterface.Ivory);
        }

        private static void Fill(Rect rect, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        private static string StrikeLabel(StrikeResult result) => result switch
        {
            StrikeResult.Hit => DuelUi.Text("combat.strike.hit", "命中"),
            StrikeResult.Miss => DuelUi.Text("combat.strike.miss", "打空"),
            StrikeResult.Guarded => DuelUi.Text("combat.strike.guard", "格挡"),
            StrikeResult.Parried => DuelUi.Text("combat.strike.parry", "弹反"),
            StrikeResult.Mikiri => DuelUi.Text("combat.strike.mikiri", "识破"),
            StrikeResult.Dodged => DuelUi.Text("combat.strike.dodge", "闪避"),
            _ => result.ToString()
        };

        private static string Describe(DuelFighter fighter) =>
            $"{fighter.CurrentAction?.name ?? "-"} | {fighter.Phase} | {Mathf.FloorToInt(fighter.ActionFrame)}f" +
            $" | Defence {(fighter.ParryWindow || fighter.MikiriWindow || fighter.DodgeWindow ? "OPEN" : "-")}" +
            $" | Turn {(fighter.CurrentAction?.CanTurnAt(fighter.ActionFrame) == true ? "OPEN" : "-")}" +
            $" | Cancel {(fighter.CurrentAction?.CanCancelRecovery(fighter.ActionFrame) == true ? "OPEN" : "-")}" +
            $" | {(fighter.IsAirborne ? "Air" : fighter.Gait.ToString())}" +
            $" | Chain {fighter.QueuedCombo ?? "-"}";

        private static string DescribeCombo(DuelFighter fighter)
        {
            string message = fighter.LastComboFeedback switch
            {
                ComboFeedback.Buffered => DuelUi.Text("combo.queued", "Buffered"),
                ComboFeedback.Branched => DuelUi.Format("combo.next", "Follow-up: {0}", fighter.LastComboTarget.name),
                ComboFeedback.TooEarly => DuelUi.Text("combo.early", "Too early"),
                ComboFeedback.TooLate => DuelUi.Text("combo.late", "Too late"),
                ComboFeedback.OutcomeMismatch => DuelUi.Format("combo.result", "Result does not allow follow-up ({0})", fighter.LastComboResult),
                ComboFeedback.Interrupted => DuelUi.Text("combo.interrupted", "Interrupted"),
                ComboFeedback.WrongSpace => DuelUi.Text("combo.space", "Follow-up requires a different combat space"),
                _ => null
            };
            return message == null ? null : $"{DuelCombo.InputLabel(fighter.LastComboInput)}   |   {message}";
        }
    }
}
