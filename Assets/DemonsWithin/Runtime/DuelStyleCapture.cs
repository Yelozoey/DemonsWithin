#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DemonsWithin
{
    // Graphics batch mode only. Exercise the same fighters, swing callbacks, contact tests and
    // combat camera for both roles, without running a live opponent, saving a replay or editing the scene.
    [DefaultExecutionOrder(250)]
    internal sealed class DuelStyleCapture : MonoBehaviour
    {
        private const string OutputKey = "DemonsWithin.DuelStyleCapture";
        private const int PreRoll = 22, Frames = 64;
        private string reel;
        private bool traceOnly;
        private readonly List<string> routeTrace = new()
        {
            "take,step,move,frame,phase,targetMove,posture,attackerX,attackerY,attackerZ,targetX,targetY,targetZ,gap,carry,result"
        };
        private string[] selection;
        private bool Gallery => reel == "cues";
        private bool FullCombo => !Gallery && !string.IsNullOrEmpty(reel);
        private bool HighRes => FullCombo || Gallery;
        // One editor load can cover all authored routes. The first two sets of four
        // retain the original shot numbers within their set. Extra takes exercise
        // each branch with real inputs, ending when the final action releases.
        private static readonly (int Style, string Keys)[] Branches =
        {
            (0, "QB"), (0, "VQB"), (1, "QBQ"), (1, "VL"), (1, "VR"),
            (2, "QB"), (2, "VL"), (2, "VR"), (3, "QBL"), (3, "QBR"), (3, "VQB")
        };
        private bool Series => reel is "series" or "branches";
        private bool BranchTake => Series && take >= 8;
        private int StyleIndex => BranchTake ? Branches[take - 8].Style : take % 4;
        private int TakeCount => Gallery ? (int)Demo.Quick + 1 : Series ? 8 + Branches.Length : FullCombo ? 4 : 20;
        private DuelAction BranchKey(int at) => Branches[take - 8].Keys[at] switch
        {
            'Q' => DuelAction.Quick, 'V' => DuelAction.AirOpener, 'B' => DuelAction.Branch,
            'L' => DuelAction.BranchLeft, 'R' => DuelAction.BranchRight,
            _ => throw new InvalidOperationException("Unknown branch key.")
        };
        private enum Demo { Blink, Slide, Step, Jump, Guard, Parry, Mikiri, Break, Perfect, Delayed, Thrust, Quick }
        private Demo Example => (Demo)take;
        private bool eventConfirmed;
        private int missingEvents;
        private bool EarlyDive => Series ? take < 4 : (selection == null ? reel : selection[take]) == "finish";
        private readonly List<DuelActionAsset> route = new();
        private int played, lastVersion, finishAt;
        private bool diving;
        private Vector3 shotFocus;
        private Vector3 shotLine;
        private float shotDistance;
        private DuelArena arena;
        private DuelFighter actor, target;
        private DuelCombatEffects effects;
        private Camera view;
        private RenderTexture frame;
        private Texture2D readback;
        private string output;
        private Vector3 center, axis;
        private int take, step, stopped, strikes, swings, maxVertices;
        private MeshFilter brush;
        private MeshRenderer brushRenderer;
        private bool Guarding => !HighRes && take is >= 12 and < 16;
        private bool OutOfReach => !HighRes && take >= 16;
        private bool sawStroke;
        private bool saveFrame;
        private int previousStep;
        private int lastSwing;
        private int sweepChecks;
        private float maxSweepGap;
        private readonly List<Vector3> traceVertices = new();
        private readonly List<string> trace = new()
        {
            "take,step,windAge,leftX,leftY,leftZ,rightX,rightY,rightZ,nearestVertexM"
        };

        public static void Run()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Use Unity graphics batch mode.");
            string path = Environment.GetEnvironmentVariable("DEMONS_STYLE_CAPTURE");
            if (string.IsNullOrWhiteSpace(path) || Directory.Exists(path))
                throw new ArgumentException("DEMONS_STYLE_CAPTURE must point to a new directory.");
            EditorSceneManager.OpenScene("Assets/DemonsWithin/Scenes/OlympianSkyArenaDuskPolished.unity");
            SessionState.SetString(OutputKey, Directory.CreateDirectory(path).FullName);
            EditorApplication.EnterPlaymode();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (!Application.isBatchMode) return;
            string folder = SessionState.GetString(OutputKey, "");
            if (folder.Length == 0) return;
            SessionState.EraseString(OutputKey);
            try
            {
                var arena = FindAnyObjectByType<DuelArena>();
                arena.enabled = false;
                arena.gameObject.AddComponent<DuelStyleCapture>().Begin(arena, folder);
            }
            catch (Exception e) { Fail(e); }
        }

        private static void Fail(Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(1);
        }

        private void Begin(DuelArena scene, string folder)
        {
            arena = scene;
            output = folder;
            reel = Environment.GetEnvironmentVariable("DEMONS_STYLE_REEL");
            traceOnly = reel == "lock" && Environment.GetEnvironmentVariable("DEMONS_ROUTE_TRACE_ONLY") == "1";
            if (reel == "branches") take = 8;
            if (FullCombo && reel.Contains(','))
            {
                selection = reel.Split(',');
                if (selection.Length != 4 || Array.Exists(selection, s => s is not ("finish" or "player" or "-")))
                    throw new ArgumentException("Provide four comma-separated reel slots: finish, player or -.");
                take = Array.FindIndex(selection, s => s != "-");
                if (take < 0) throw new ArgumentException("No reel slots selected.");
            }
            int width = traceOnly ? 480 : HighRes ? 1920 : 1280, height = width * 9 / 16;
            Time.captureDeltaTime = Time.fixedDeltaTime;
            effects = arena.GetComponent<DuelCombatEffects>();
            brush = effects.transform.Find("Style strokes").GetComponent<MeshFilter>();
            brushRenderer = brush.GetComponent<MeshRenderer>();
            view = arena.CameraRig.GetComponent<Camera>();
            frame = new RenderTexture(width, height, 24);
            view.targetTexture = frame;
            readback = new Texture2D(width, height, TextureFormat.RGB24, false);
            Vector3 a = GameObject.Find("Player Spawn").transform.position;
            Vector3 b = GameObject.Find("Demon Spawn").transform.position;
            center = (a + b) * .5f;
            axis = Vector3.ProjectOnPlane(b - a, Vector3.up).normalized;
            if (FullCombo && reel != "lock")
            {
                // Use the existing arena edge to contain knockback in a long demonstration.
                // Placement is set once before each take. The motors drive all subsequent motion.
                Transform edge = GameObject.Find("Boundary 01").transform;
                axis = Vector3.ProjectOnPlane(edge.forward, Vector3.up).normalized;
                if (reel == "mirror") axis = -axis;
                center = new Vector3(edge.position.x, center.y, edge.position.z) - edge.forward * 2.68f;
            }
            arena.Player.SwingReached += Swing;
            arena.Demon.SwingReached += Swing;
            StartTake();
        }

        private void StartTake()
        {
            effects.Clear();
            if (brushRenderer.enabled) throw new InvalidOperationException("Uncleared style mesh");
            bool mirror = FullCombo ? reel == "mirror" : !Gallery && take >= 4 && take < 8;
            actor = mirror ? arena.Demon : arena.Player;
            target = mirror ? arena.Player : arena.Demon;
            float halfDistance = OutOfReach ? 3.5f : .78f;
            if (Gallery) halfDistance = Example switch
            {
                Demo.Blink => 1.56f, Demo.Slide => 3.05f, Demo.Jump => 1.46f, _ => .78f
            };
            // Give the long advancing spin enough room to finish before reaching the wall.
            Vector3 origin = FullCombo && StyleIndex == 2 && reel != "lock" ? center - axis * (mirror ? -3f : 3f) : center;
            arena.Player.ResetFighter(origin - axis * halfDistance, Quaternion.LookRotation(axis));
            arena.Demon.ResetFighter(origin + axis * halfDistance, Quaternion.LookRotation(-axis));
            Physics.SyncTransforms();
            // Present the same opening punch against each guard response.
            actor.SelectStyle(Gallery ? 0 : StyleIndex);
            if (take == 4 || Gallery || FullCombo && reel != "lock") arena.CameraRig.SetSpectating();
            arena.CameraRig.ResetRig();
            arena.CameraRig.SetLocked(true);
            step = -PreRoll;
            strikes = swings = stopped = 0;
            sawStroke = false;
            finishAt = Frames;
            if (FullCombo) PrepareRoute();
            if (Gallery)
            {
                shotFocus = center + Vector3.up * 1.04f;
                shotLine = axis;
                shotDistance = 4.4f;
                finishAt = Example switch { Demo.Jump => 124, Demo.Slide => 78, Demo.Step => 62, _ => 65 };
                if (Example == Demo.Break) target.AddPosturePressure(target.CurrentMaxPosture - 1f);
                eventConfirmed = false;
                Debug.Log($"[Demo] {take} {Example} {finishAt}");
            }
        }

        // Build the actual ordinary attack route, taking V only after the last ground
        // move. Stops at the final aerial attack so Quick cannot restart a fresh string.
        private void PrepareRoute()
        {
            route.Clear();
            var chains = actor.Loadout.StyleChains;
            var move = BranchTake && BranchKey(0) == DuelAction.AirOpener ? actor.Style.Launch : actor.Style.Ground;
            while (move != null)
            {
                if (route.Contains(move)) throw new InvalidOperationException("Cycle in ordinary style route.");
                route.Add(move);
                if (BranchTake)
                {
                    if (route.Count == Branches[take - 8].Keys.Length) break;
                    var input = BranchKey(route.Count);
                    var link = chains.Links.Find(l => l.From == move && l.IsValid && l.Input == input);
                    if (link == null) throw new InvalidOperationException($"Missing {input} link from {move.name}.");
                    move = link.To;
                    continue;
                }
                if (EarlyDive && move.Space == ActionSpace.Air) break;
                var next = chains.Links.Find(l => l.From == move && l.IsValid && l.Input == DuelAction.Quick);
                if (next == null && move.Space == ActionSpace.Ground)
                    next = chains.Links.Find(l => l.From == move && l.IsValid && l.Input == DuelAction.AirOpener);
                move = next?.To;
            }
            played = 0;
            lastVersion = actor.ActionVersion;
            diving = false;
            finishAt = 750;
            shotFocus = (actor.transform.position + target.transform.position) * .5f + Vector3.up * 1.04f;
            shotLine = axis;
            shotDistance = 4.4f;
        }

        // Keep both fighters and the crest of a rising attack in shot, including the
        // first few fast frames of the launch. Only the batch camera is repositioned.
        private void FrameCombo()
        {
            Vector3 a = arena.Player.GetRenderPose().position;
            Vector3 b = arena.Demon.GetRenderPose().position;
            Vector3 mid = (a + b) * .5f;
            Vector3 focus = mid + Vector3.up * (1.04f + .16f * Mathf.Abs(a.y - b.y));
            Vector3 delta = Vector3.Lerp(shotFocus, focus, 1f - Mathf.Exp(-14f * Time.deltaTime)) - focus;
            delta.y = Mathf.Clamp(delta.y, -.16f, .2f);
            shotFocus = focus + delta;
            Vector3 line = Vector3.ProjectOnPlane(b - a, Vector3.up);
            // Only the long spinning kick changes the duel axis far enough to need
            // an orbit. Holding the other shots side-on avoids nearby pillars.
            if (StyleIndex == 2 && line.sqrMagnitude > .16f)
                shotLine = Vector3.RotateTowards(shotLine, line.normalized, 3.7f * Time.deltaTime, 0);
            float height = Mathf.Max(1.72f + .58f * Mathf.Abs(a.y - b.y), (line.magnitude + 2f) * .31f);
            float distance = height / Mathf.Tan(view.fieldOfView * .5f * Mathf.Deg2Rad);
            shotDistance = Mathf.Max(distance, Mathf.Lerp(shotDistance, distance, 1f - Mathf.Exp(-7f * Time.deltaTime)));
            Vector3 arm = (Vector3.Cross(Vector3.up, shotLine) - shotLine * .24f + Vector3.up * .25f).normalized;
            view.transform.SetPositionAndRotation(shotFocus + arm * shotDistance, Quaternion.LookRotation(-arm, Vector3.up));
        }

        private DuelAction NextInput(out Vector2 movement)
        {
            movement = Vector2.zero;
            if (step < 0 || diving) return DuelAction.None;
            if (played == 0) return BranchTake ? BranchKey(0) : DuelAction.Quick;
            if (BranchTake && played == route.Count) return DuelAction.None;
            if (played == route.Count)
            {
                // A finisher has no link window. Cancel its recovery into the dive after contact.
                if (!EarlyDive && actor.IsAirborne && actor.Move?.Space == ActionSpace.Air &&
                    actor.ActionFrame >= actor.Move.LastHitEnd + 4f)
                {
                    movement = Vector2.up;
                    return DuelAction.AirDive;
                }
                if (!actor.CanAct || actor.AirWindow <= 0) return DuelAction.None;
                // Allow the dive's forward travel to reach the floor in front of the
                // opponent. Press back during the existing hover window to make room.
                Vector3 gap = Vector3.ProjectOnPlane(target.transform.position - actor.transform.position, Vector3.up);
                if (EarlyDive && gap.magnitude < 1.72f && actor.AirWindow > .06f)
                {
                    movement = Vector2.down;
                    return DuelAction.None;
                }
                if (EarlyDive && gap.magnitude > 2.03f && actor.AirWindow > .06f)
                {
                    movement = Vector2.up;
                    return DuelAction.None;
                }
                movement = Vector2.up;
                return DuelAction.AirDive;
            }
            var next = route[played];
            if (next.Space == ActionSpace.Air)
                return actor.CanAct && actor.AirWindow > 0 ? (BranchTake ? BranchKey(played) : DuelAction.Quick) : DuelAction.None;
            if (actor.Move == null || actor.QueuedCombo != null || actor.ActionFrame < 4f) return DuelAction.None;
            if (BranchTake) return BranchKey(played);
            return next.Space == ActionSpace.GroundLaunch ? DuelAction.AirOpener : DuelAction.Quick;
        }

        private void RecordComboStep()
        {
            // The dive's startup and falling loop are a non-attacking action. Only the
            // separate landing animation has a hitbox, so start the label on CurrentAction.
            if (!diving && actor.CurrentAction != null && lastVersion != actor.ActionVersion)
            {
                lastVersion = actor.ActionVersion;
                diving = actor.CurrentAction == actor.Loadout.Air.Dive;
                if (!diving)
                {
                    if (played >= route.Count || route[played] != actor.CurrentAction)
                        throw new InvalidOperationException($"Unexpected action {actor.CurrentAction.name} in take {take} step {step}.");
                    played++;
                }
                string phase = diving ? "Dive" : actor.Move.Space.ToString();
                Debug.Log($"[Reel] {take} {step} {phase} {actor.CurrentAction.name}");
            }
            if (finishAt == 750 && actor.CanAct && (BranchTake ? played == route.Count : diving && !actor.IsAirborne))
            {
                finishAt = step + 22;
                Debug.Log($"[Reel] {take} {step} Ready {finishAt}");
            }
        }

        private void Swing(DuelFighter fighter, DuelActionAsset move)
        {
            swings++;
            lastSwing = step;
            Debug.Log($"[Style] take {take} wind {step} {move.name} index {move.StrikeIndexAt(fighter.ActionFrame)}");
        }

        // Independent check against the rendered pose, after both the animation and VFX updates.
        private void TraceSweep()
        {
            if (take % 4 != 3 || swings == 0 || step - lastSwing > 14) return;
            var rig = actor.GetComponent<FighterPresentation>().VisualAnimator;
            Vector3 Boot(HumanBodyBones foot, HumanBodyBones toes)
            {
                Vector3 ankle = rig.GetBoneTransform(foot).position;
                var toe = rig.GetBoneTransform(toes);
                return toe == null ? ankle : Vector3.Lerp(ankle, toe.position, .55f);
            }
            Vector3 left = Boot(HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes);
            Vector3 right = Boot(HumanBodyBones.RightFoot, HumanBodyBones.RightToes);
            Vector3 lead = left.y > right.y ? left : right;
            float nearest = float.PositiveInfinity;
            if (brushRenderer.enabled)
            {
                brush.sharedMesh.GetVertices(traceVertices);
                var matrix = brush.transform.localToWorldMatrix;
                foreach (var v in traceVertices)
                    nearest = Mathf.Min(nearest, (matrix.MultiplyPoint3x4(v) - lead).sqrMagnitude);
            }
            float gap = Mathf.Sqrt(nearest);
            // Only test the attached part of each swing. The last frames deliberately
            // leave the foam suspended in space while the boot recovers.
            if ((step - lastSwing) * Time.fixedDeltaTime <= .24f)
            {
                sweepChecks++;
                maxSweepGap = Mathf.Max(maxSweepGap, gap);
                if (!(gap < .05f))
                    throw new InvalidOperationException($"Sweep missed boot at {take}-{step} by {gap:F3} m.");
            }
            left = actor.transform.InverseTransformPoint(left);
            right = actor.transform.InverseTransformPoint(right);
            trace.Add(FormattableString.Invariant(
                $"{take},{step},{step-lastSwing},{left.x:F3},{left.y:F3},{left.z:F3},{right.x:F3},{right.y:F3},{right.z:F3},{gap:F4}"));
        }

        private void FixedUpdate()
        {
            if (actor == null || step >= finishAt) return;
            try { Advance(); }
            catch (Exception e) { enabled = false; Fail(e); }
        }

        private void Advance()
        {
            if (stopped > 0)
            {
                if (--stopped == 0) actor.ImpactPaused = target.ImpactPaused = false;
                return;
            }
            float dt = Time.fixedDeltaTime;
            if (Gallery)
            {
                DemoStep(dt);
                return;
            }
            Vector2 movement = Vector2.zero;
            DuelAction input = FullCombo ? NextInput(out movement) : step == 0 ? DuelAction.Quick : DuelAction.None;
            actor.Step(target, movement, input, false, dt,
                playerControlled: true, lockAttackTarget: true);
            if (FullCombo) RecordComboStep();
            target.Step(actor, Vector2.zero, DuelAction.None, Guarding, dt);
            var result = actor.AssessStrike(target);
            if (reel == "lock")
            {
                var a = actor.transform.position;
                var b = target.transform.position;
                float gap = Vector3.ProjectOnPlane(a - b, Vector3.up).magnitude;
                routeTrace.Add(FormattableString.Invariant(
                    $"{take},{step},{actor.CurrentAction?.name},{actor.ActionFrame:F1},{target.Phase},{target.CurrentAction?.name},{target.Posture:F1},{a.x:F3},{a.y:F3},{a.z:F3},{b.x:F3},{b.y:F3},{b.z:F3},{gap:F3},{actor.CarryingAirTarget},{result}"));
            }
            if (FullCombo && result == StrikeResult.Miss)
                Debug.Log($"[Reel] {take} {step} Miss {actor.Move.name} offset {actor.transform.InverseTransformPoint(target.transform.position):F2}");
            if (result != (Guarding ? StrikeResult.Guarded : StrikeResult.Hit)) return;
            var move = actor.Move;
            int index = actor.LastResolvedStrikeIndex;
            strikes++;
            Debug.Log($"[Style] take {take} {result} {step} index {index}");
            int damage = move.Damage / move.StrikeCount;
            if (FullCombo && index < move.Damage % move.StrikeCount) damage++;
            target.ReceiveStrike(result, damage, actor.transform.position - target.transform.position,
                move.TargetLiftSpeed, move.Space == ActionSpace.Ground ? move.HitstunForStrike(index) : GroundHitstun.Light);
            bool broken = FullCombo && target.AddPosturePressure(move.PressureOnHit / move.StrikeCount);
            if (result == StrikeResult.Hit) target.ReactOnGround(actor, move, index);
            actor.MarkContact(move, index, result == StrikeResult.Hit ? target : null);
            if (FullCombo && move.Space is ActionSpace.GroundLaunch or ActionSpace.Air) target.FollowAirHit(actor);
            effects.Hit(actor, target, move, broken ? ImpactCue.Break : Guarding ? ImpactCue.Guard :
                move.HeavyImpact ? ImpactCue.Heavy : ImpactCue.Light, strikeIndex: index);
            stopped = broken ? 5 : (move.HeavyImpact ? 3 : 2) - (Guarding ? 1 : 0);
            actor.ImpactPaused = target.ImpactPaused = true;
        }

        // Preset inputs only. Display a defensive effect exclusively when the combat
        // simulation returns that result. Never spawn a successful counter on a miss.
        private void DemoStep(float dt)
        {
            var demo = Example;
            bool noStyle = demo is Demo.Thrust or Demo.Delayed or Demo.Quick or Demo.Mikiri;
            DuelAction attack = step == 0 ? demo switch
            {
                Demo.Blink => DuelAction.BlinkStrike, Demo.Jump => DuelAction.Jump,
                Demo.Step or Demo.Slide => DuelAction.Dodge,
                Demo.Mikiri or Demo.Thrust => DuelAction.Thrust, Demo.Delayed => DuelAction.Delayed,
                _ => DuelAction.Quick
            } : demo == Demo.Jump && step == 24 ? DuelAction.AirDive : DuelAction.None;
            Vector2 direction = step == 0 && demo == Demo.Slide ? Vector2.up :
                step == 0 && demo == Demo.Step ? Vector2.down : Vector2.zero;
            actor.Step(target, direction, attack, false, dt, playerControlled: true,
                useStyleRoute: !noStyle, slideOnly: demo == Demo.Slide, lockAttackTarget: true);
            DuelAction answer = demo switch
            {
                Demo.Parry when step == 6 => DuelAction.Parry,
                Demo.Mikiri when step == 5 => DuelAction.Mikiri,
                Demo.Perfect when step == 8 => DuelAction.Dodge,
                _ => DuelAction.None
            };
            target.Step(actor, Vector2.zero, answer, demo is Demo.Guard or Demo.Break, dt, playerControlled: true);
            if (demo == Demo.Step && actor.Phase == FighterPhase.Dodge || demo == Demo.Slide && actor.IsSliding ||
                demo == Demo.Jump && actor.CurrentAction == actor.Loadout.Air.DiveLanding)
                eventConfirmed = true;
            var result = actor.AssessStrike(target);
            if (result == StrikeResult.None) return;
            var move = actor.Move;
            int index = actor.LastResolvedStrikeIndex;
            Debug.Log($"[Demo] {take} {demo} {step} {result} perfect={target.PerfectDodge}");
            if (result == StrikeResult.Dodged && target.PerfectDodge)
            {
                eventConfirmed = demo == Demo.Perfect;
                effects.PerfectDodge(target);
                return;
            }
            if (result is not (StrikeResult.Hit or StrikeResult.Guarded or StrikeResult.Parried or StrikeResult.Mikiri)) return;
            ImpactCue cue;
            if (result is StrikeResult.Parried or StrikeResult.Mikiri)
            {
                cue = result == StrikeResult.Parried ? ImpactCue.Parry : ImpactCue.Mikiri;
                actor.Interrupt();
                eventConfirmed = demo == Demo.Parry && cue == ImpactCue.Parry || demo == Demo.Mikiri && cue == ImpactCue.Mikiri;
            }
            else
            {
                target.ReceiveStrike(result, move.Damage / move.StrikeCount, actor.transform.position - target.transform.position,
                    move.TargetLiftSpeed, move.HitstunForStrike(index));
                bool broken = target.AddPosturePressure((result == StrikeResult.Guarded ? move.PressureOnGuard : move.PressureOnHit) / move.StrikeCount);
                cue = broken ? ImpactCue.Break : result == StrikeResult.Guarded ? ImpactCue.Guard :
                    move.HeavyImpact ? ImpactCue.Heavy : ImpactCue.Light;
                eventConfirmed |= demo switch
                {
                    Demo.Break => broken, Demo.Guard => cue == ImpactCue.Guard,
                    Demo.Quick or Demo.Blink or Demo.Delayed or Demo.Thrust => result == StrikeResult.Hit,
                    _ => false
                };
            }
            strikes++;
            actor.MarkContact(move, index, result == StrikeResult.Hit ? target : null);
            effects.Hit(actor, target, move, cue, strikeIndex: index);
            stopped = cue switch { ImpactCue.Break => 5, ImpactCue.Mikiri => 4,
                ImpactCue.Parry or ImpactCue.Heavy => 3, ImpactCue.Guard => 1, _ => 2 };
            actor.ImpactPaused = target.ImpactPaused = true;
        }

        private void LateUpdate()
        {
            try
            {
                // Read the preceding frame after URP has finished, including scene post-processing.
                if (saveFrame && !traceOnly)
                {
                    var previous = RenderTexture.active;
                    RenderTexture.active = frame;
                    readback.ReadPixels(new Rect(0, 0, frame.width, frame.height), 0, 0, false);
                    RenderTexture.active = previous;
                    string name = HighRes ? $"{take:00}-{previousStep:000}.jpg" : $"{take:00}-{previousStep:00}.jpg";
                    File.WriteAllBytes(Path.Combine(output, name), readback.EncodeToJPG(96));
                }
                if (step >= finishAt)
                {
                    var move = actor.Style.Ground;
                    Debug.Log($"[Style] take {take} {actor.name}: {swings} swings / {strikes} contacts");
                    if (reel == "lock")
                    {
                        File.WriteAllLines(Path.Combine(output, "routes.csv"), routeTrace);
                        if (swings != strikes)
                            throw new InvalidOperationException($"Locked route {take} missed {swings - strikes} strikes.");
                    }
                    if (FullCombo && (played != route.Count || (!BranchTake && !diving) || finishAt == 750 || !sawStroke))
                        throw new InvalidOperationException($"Incomplete route {take}, started {played}/{route.Count} moves.");
                    if (Gallery && (!sawStroke || !eventConfirmed))
                    {
                        missingEvents++;
                        Debug.LogWarning($"[Demo] Unconfirmed {Example} mesh={sawStroke} event={eventConfirmed}");
                    }
                    if (!HighRes && (!sawStroke || swings != move.StrikeCount || strikes != (OutOfReach ? 0 : move.StrikeCount)))
                        throw new InvalidOperationException("Swing or hit count disagrees with the authored windows.");
                    saveFrame = false;
                    take++;
                    while (selection != null && take < selection.Length && selection[take] == "-") take++;
                    if (take == TakeCount)
                    {
                        if (missingEvents > 0) throw new InvalidOperationException($"{missingEvents} unconfirmed demonstrations.");
                        if (!HighRes)
                        {
                            File.WriteAllLines(Path.Combine(output, "sweep.csv"), trace);
                            Debug.Log($"[Style] {sweepChecks} sweep samples, peak boot to mesh vertex gap {maxSweepGap:F4} m");
                        }
                        Debug.Log($"[Style] PASS, peak {maxVertices} vertices");
                        view.targetTexture = null;
                        frame.Release();
                        Destroy(frame);
                        Destroy(readback);
                        enabled = false;
                        EditorApplication.Exit(0);
                    }
                    else StartTake();
                    return;
                }
                if (!HighRes) TraceSweep();
                else if (FullCombo && reel != "lock" || Gallery && Example == Demo.Jump) FrameCombo();
                if (brushRenderer.enabled)
                {
                    sawStroke = true;
                    maxVertices = Mathf.Max(maxVertices, brush.sharedMesh.vertexCount);
                }
                else if (stopped > 0 && !HighRes)
                    throw new InvalidOperationException("No style stroke during contact.");
                previousStep = step;
                saveFrame = step >= 0;
                step++;
            }
            catch (Exception e) { Fail(e); }
        }
    }
}
#endif
