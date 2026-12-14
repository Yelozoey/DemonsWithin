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
        private DuelAction quickPress = DuelAction.Quick;
        private float bufferTime;
        private float hitStopRemaining;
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
        private bool quitPending, quitReady;

        public DuelFighter Player => player;
        public DuelFighter Demon => demon;
        public DuelCameraRig CameraRig => rig;
        public bool Finished => player.Health == 0 || demon.Health == 0 || SpectatorTimeUp;
        public bool IsComboTraining => comboTraining;
        public string LastExchange => lastExchange ?? DuelUi.Text("combat.ready", "准备就绪");
        public DuelOpportunity LastOpportunity => observation?.LastOpportunity;

        private void Awake()
        {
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

        private void OnEnable() => input?.Enable();

        private void OnDisable()
        {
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
            if (IsSpectating)
                ConfigureSpectator();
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
            if (quitReady)
                return true;
            if (quitPending)
                return false;

            string path = RecordUnfinishedRound("quit");
            if (path == null)
                return true;

            quitPending = true;
            Application.runInBackground = true;
            StartCoroutine(QuitAfterUpload(path));
            return false;
        }

        private IEnumerator QuitAfterUpload(string path)
        {
            yield return DuelTelemetry.TryUploadBeforeQuit(path);
            quitReady = true;
            Application.Quit();
        }

        private void Update()
        {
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
                return;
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
            if (!comboTraining && !cameraSettingsOpen && Keyboard.current?.f6Key.wasPressedThisFrame == true)
                showTree = !showTree;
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
                bufferedAction = action;
                bufferTime = 0.16f;
                break;
            }
        }

        private bool Pressed(string action) => input.FindAction(action)?.WasPressedThisFrame() == true;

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
            if (IsSpectating || paused || pauseInputFrame == Time.frameCount)
                return;
            if (context.performed && context.action.name == "Quick")
            {
                quickPress = DuelAction.Quick;
                if (input.FindAction("ComboBranchModifier")?.IsPressed() == true)
                {
                    float side = input["Move"].ReadValue<Vector2>().x;
                    quickPress = side < -.25f ? DuelAction.BranchLeft :
                        side > .25f ? DuelAction.BranchRight : DuelAction.Branch;
                }
            }
            if (Finished || lucyDemo || (lucyPanel != null && lucyPanel.IsOpen) ||
                (!context.performed && !context.canceled))
                return;
            string action = context.action.name;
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

        private void FixedUpdate()
        {
            if (quitPending)
                return;
            if (resetPressed)
            {
                ResetDuel();
                return;
            }

            bool stopped = hitStopRemaining > 0f;
            if (AdvanceFrame(movement, bufferedAction, guard, Time.fixedDeltaTime, sprintHeld, walkHeld))
            {
                recording.RecordInput(combatStep, bufferedAction.ToString(), "Consumed");
                bufferedAction = DuelAction.None;
            }

            if (stopped)
                return;
            bufferTime -= Time.fixedDeltaTime;
            if (bufferTime <= 0f && bufferedAction != DuelAction.None)
            {
                if (!Finished)
                    recording.RecordInput(combatStep, bufferedAction.ToString(), "Expired");
                bufferedAction = DuelAction.None;
            }
        }

        public bool Advance(Vector2 movement, DuelAction action, bool blocking, float delta, bool running = false, bool walking = false) =>
            AdvanceFrame(movement, action, blocking, delta, running, walking);

        private bool AdvanceFrame(Vector2 movement, DuelAction action, bool blocking, float delta,
            bool running, bool walking)
        {
            if (paused)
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

            if (Finished)
            {
                TurnPerformancePair(movement, delta);
                player.AdvanceDefeat(delta);
                demon.AdvanceDefeat(delta);
                if (finishingFighter != null && finishingFighter.CurrentAction != null)
                    finishingFighter.Step(finishingFighter == player ? demon : player,
                        Vector2.zero, DuelAction.None, false, delta);
                return false;
            }

            combatStep++;
            if (IsSpectating)
                spectatorSeconds = Mathf.Min(SpectatorRoundSeconds, spectatorSeconds + delta);
            Vector3 playerBefore = player.transform.position;
            Vector3 demonBefore = demon.transform.position;
            int playerVersionBefore = player.ActionVersion;
            int demonBeforeAction = demon.ActionVersion;

            bool sprint = ShouldSprint(movement, blocking, running);
            DuelGait gait = sprint ? DuelGait.Sprint : walking ? DuelGait.Walk : DuelGait.Run;
            var intent = comboTraining ? default : opponent.Decide(player, delta, combatStep);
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
                demon.TickPosture(delta);
                StrikeResult result = player.AssessStrike(demon);
                if (result != StrikeResult.None)
                {
                    CountTrainingStrike(result);
                    ApplyStrike(player, demon, result, player.Move, player.LastResolvedStrikeIndex);
                }
                return consumed;
            }

            if (!rightFirst)
            {
                demonBeforeAction = demon.ActionVersion;
                demonConsumed = StepBot(demon, player, intent, delta);
            }
            var behavior = opponent.RecordStep(intent, demonBeforeAction, demonConsumed, combatStep, out var selection);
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
            StrikeResult playerStrike = player.AssessStrike(demon);
            StrikeResult demonStrike = demon.AssessStrike(player);
            int demonStrikeIndex = demon.LastResolvedStrikeIndex;
            int demonVersion = demon.ActionVersion;
            int playerStrikeVersion = player.ActionVersion;
            ApplyStrike(player, demon, playerStrike, playerMove, player.LastResolvedStrikeIndex);
            ApplyStrike(demon, player, demonStrike, demonMove, demonStrikeIndex);
            if (demonStrike != StrikeResult.None)
                observation.Close(combatStep, demonStrike);
            else if (demonVersion != demon.ActionVersion || Finished)
                observation.Close(combatStep, StrikeResult.None, interrupted: true);
            opponent.ObserveTacticalStep(player, combatStep, delta);
            if (decision != null)
                recording.Trace(decision, player, demon, demonConsumed, delta);
            if (IsSpectating)
            {
                CloseSpectatorStep(delta, playerStrike, playerStrikeVersion);
                return false;
            }
            if (Finished)
            {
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
            if (intent.IsAttack && intent.StyleIndex >= 0)
                fighter.SelectStyle(intent.StyleIndex);
            return fighter.Step(target, intent.Movement, intent.Action, intent.Guard, delta, gait: intent.Gait,
                playerControlled: true, longDodge: intent.LongDodge, useStyleRoute: intent.UsesStyle,
                cancelIntoFootwork: intent.PlanId != 0 && intent.Move == DuelTacticMove.Circle, lockAttackTarget: true);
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
                playerPosition = new Vector3(center.x, playerPosition.y, center.z) - axis * .65f;
                demonPosition = new Vector3(center.x, demonPosition.y, center.z) + axis * .65f;
            }
            roundRules = DuelHotUpdate.Rules;
            player.SetRoundRules(roundRules);
            demon.SetRoundRules(roundRules);
            player.ResetFighter(playerPosition, playerSpawn.rotation);
            demon.ResetFighter(demonPosition, demonSpawn.rotation);
            opponent.ResetOpponent();
            opponent.Tactics.Reset(combatStep);
            recording.Reset(roundRules.Version);
#if UNITY_EDITOR || UNITY_STANDALONE
            opponent.TraceEnabled = !comboTraining && !IsSpectating &&
                (Environment.GetEnvironmentVariable("DEMONS_DECISION_TRACE") == "1" ||
                 Array.IndexOf(Environment.GetCommandLineArgs(), "-duelTrace") >= 0);
#endif
            observation.Reset();
            ResetLearningReadout();
            ResetSpectator();
            combatStep = 0;
            trainingChain = trainingBest = trainingHits = 0;
            exportStatus = null;
            Physics.SyncTransforms();
            bufferedAction = DuelAction.None;
            bufferTime = 0f;
            resetPressed = false;
            lastExchange = null;
            rig.ResetRig();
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

        private void ApplyStrike(DuelFighter attacker, DuelFighter target, StrikeResult result, DuelActionAsset move, int strikeIndex)
        {
            if (result == StrikeResult.None)
                return;
            bool fromPlayer = attacker == player;
            bool perfect = result == StrikeResult.Dodged && target.PerfectDodge;
            if (perfect)
                effects.PerfectDodge(target);

            bool broken = false;
            bool counter = result is StrikeResult.Parried or StrikeResult.Mikiri;
            if (counter)
            {
                broken = attacker.AddPosturePressure(result == StrikeResult.Parried ? 32f : 45f);
                if (!broken)
                    attacker.Interrupt();
            }
            else if (result is StrikeResult.Hit or StrikeResult.Guarded)
            {
                int hits = move.StrikeCount;
                int totalDamage = roundRules.ScaleDamage(move.Damage, fromPlayer && !IsSpectating);
                int damage = totalDamage / hits + (strikeIndex < totalDamage % hits ? 1 : 0);
                if (!comboTraining)
                {
                    target.ReceiveStrike(result, damage, attacker.transform.position - target.transform.position,
                        move.TargetLiftSpeed, move.Space == ActionSpace.Ground
                            ? move.HitstunForStrike(strikeIndex) : GroundHitstun.Light);
                }
                float pressure = result == StrikeResult.Hit ? move.PressureOnHit : move.PressureOnGuard;
                broken = target.AddPosturePressure(pressure / hits);
                if (!comboTraining && result == StrikeResult.Hit && move.Space is ActionSpace.GroundLaunch or ActionSpace.Air)
                    target.FollowAirHit(attacker);
            }

            PlayImpact(attacker, target, move, result, broken, counter, strikeIndex);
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
            recording.RecordStrike(combatStep, fromPlayer, move.Action, result, player.Health, demon.Health);
        }

        private void PlayImpact(DuelFighter attacker, DuelFighter target, DuelActionAsset move, StrikeResult result,
            bool broken, bool counter, int strikeIndex)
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

            effects.Hit(attacker, target, move, cue, broken && counter ? attacker : target, strikeIndex);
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
            if (!hideHud)
                DrawFightHud();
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
                if (comboTraining)
                {
                    GUI.Label(new Rect(x, cardBottom + 5f, width, 28), DuelUi.Format("training.score", "连击 {0}    最佳 {1}    命中 {2}", trainingChain, trainingBest, trainingHits), title);
                    string feedback = DescribeCombo(player);
                    if (feedback != null)
                        GUI.Label(new Rect(x, cardBottom + 32f, width, 24), feedback, label);
                }
                if (demon.Move?.IsThrust == true && demon.Phase == FighterPhase.Windup)
                    GUI.Label(new Rect(x, cardBottom + 5f, width, 30),
                        DuelUi.Text("combat.thrust", "THRUST  /  MIKIRI"), title);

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
