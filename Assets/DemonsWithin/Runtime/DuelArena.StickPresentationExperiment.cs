#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifySteeringPresentation(string folder)
        {
            try
            {
                PlaceDefense(3f, 0);
                var issues = new System.Collections.Generic.List<string>();
                try { VerifyDeviceInput(); }
                catch (InvalidOperationException e) { issues.Add(e.Message); }
                try { VerifyGaits(folder); }
                catch (InvalidOperationException e) { issues.Add(e.Message); }
                try { VerifyMovingTargets(folder, false); VerifyMovingTargets(folder, true); }
                catch (InvalidOperationException e) { issues.Add(e.Message); }
                Check(issues.Count == 0, string.Join(" | ", issues));
            }
            finally
            {
                ClearStick();
                StartReplay(1214);
            }
        }

        // Each eligible trial really starts the same blink. Compare the two
        // pre-strike estimates against that one outcome, without hiding a miss.
        private void VerifyMovingTargets(string folder, bool alternate)
        {
            var left = player.GetComponent<FighterPresentation>();
            var right = demon.GetComponent<FighterPresentation>();
            int trials = 0, oldHits = 0, oldMisses = 0, hits = 0, misses = 0;
            var name = alternate ? "blink-validation" : "blink-motion";
            using var file = new StreamWriter(Path.Combine(folder, name + ".csv"));
            file.WriteLine("initial,gait,power,side,age,changed,gap,current,smoothed,expected,estimate,rawAllowed,allowed,result,damage");
            float dt = Time.fixedDeltaTime;
            foreach (float start in alternate ? new[] { 1.42f, 1.90f, 2.11f, 2.78f } : new[] { 1.20f, 1.77f, 2.38f, 2.85f })
            foreach (var (gait, power, side) in alternate ? new[]
            {
                (DuelGait.Walk, .35f, .55f), (DuelGait.Walk, .66f, 0f), (DuelGait.Walk, .94f, -.25f),
                (DuelGait.Run, .40f, 0f), (DuelGait.Run, .55f, -.35f), (DuelGait.Run, .88f, .08f),
                (DuelGait.Run, .27f, -.68f), (DuelGait.Sprint, .93f, -.33f)
            } : new[]
            {
                (DuelGait.Walk, .45f, 0f), (DuelGait.Walk, .78f, .24f), (DuelGait.Walk, 1f, 0f),
                (DuelGait.Run, .48f, .42f), (DuelGait.Run, .68f, 0f), (DuelGait.Run, 1f, 0f),
                (DuelGait.Run, .31f, .88f), (DuelGait.Sprint, 1f, 0f)
            })
            foreach (int steps in alternate ? new[] { 8, 11, 14, 17, 20, 24 } : new[] { 7, 10, 13, 16, 19, 22 })
            foreach (bool changed in new[] { false, true })
            {
                PlaceDefense(start, 0);
                walkHeld = gait == DuelGait.Walk;
                sprintHeld = gait == DuelGait.Sprint;
                opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.None);
                for (int i = -16; i < steps; i++)
                    AdvanceBoth(i < 0 ? Vector2.zero : RelativeStep(side, -power));
                if (!demon.CanBlinkAt(player)) continue;
                float gap = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).magnitude;
                float current = player.ActualVelocity.magnitude;
                float smoothed = player.ObservedWalk.magnitude;
                float raw = demon.BlinkSeparation(player, player.ActualVelocity);
                float estimated = demon.BlinkSeparation(player);
                bool allow = demon.CanIntercept(player);
                bool rawAllow = raw <= demon.GetMove(DuelAction.BlinkStrike).Reach;
                opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.BlinkStrike, action: DuelAction.BlinkStrike);
                bool started = false;
                for (int i = 0; i < 26; i++)
                {
                    AdvanceBoth(!changed || i < 3 ? RelativeStep(side, -power) : RelativeStep(.87f, power * .25f));
                    started |= demon.Move?.Action == DuelAction.BlinkStrike;
                    opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.None);
                    if (!started || filmRightHit != StrikeResult.None) break;
                }
                if (!started) continue;
                file.WriteLine(FormattableString.Invariant($"{start:F2},{gait},{power:F2},{side:F2},{steps},{changed},{gap:F3},{current:F3},{smoothed:F3},{raw:F3},{estimated:F3},{rawAllow},{allow},{filmRightHit},{player.MaxHealth-player.Health}"));
                if (changed) continue;
                bool hit = filmRightHit == StrikeResult.Hit;
                if (rawAllow) { if (hit) oldHits++; else oldMisses++; }
                if (allow) { if (hit) hits++; else misses++; }
                trials++;
            }
            opponent.ExperimentIntent = null;
            Debug.Log($"[P0] {name} x{trials}, raw {oldHits} hits + {oldMisses} misses, sampled {hits} hits + {misses} misses");
            Check(trials >= 60 && hits > 0, "Not enough animated interception cases");
            void AdvanceBoth(Vector2 inputAxis)
            {
                RunCommand(new Command { movement = inputAxis });
                left.StepAnimation(dt);
                right.StepAnimation(dt);
            }
        }

        // Temporary Input System devices exist only in the batch editor.
        // Exercise ownership and the path all the way to the player motor.
        private void VerifyDeviceInput()
        {
            var pad = InputSystem.AddDevice<Gamepad>();
            var screen = InputSystem.AddDevice<Touchscreen>();
            try
            {
                OnApplicationFocus(true);
                OnApplicationPause(false);
                Vector3 start = player.transform.position;
                Pad(new Vector2(.06f, 0f));
                Check(!usingAnalog && movement == Vector2.zero, "Drifting gamepad");
                Pad(new Vector2(.27f, .08f));
                Check(usingAnalog && walkHeld && !sprintHeld && movement.x > 0f,
                    $"Pad read {pad.leftStick.ReadUnprocessedValue()} enabled={pad.enabled} current={Gamepad.current==pad} menu={cameraSettingsOpen} done={Finished} focus={lostFocus} active={usingAnalog} axis={movement} walk={walkHeld}");
                for (int i = 0; i < 16; i++) FixedUpdate();
                Check(player.Gait == DuelGait.Walk && Vector3.Distance(start, player.transform.position) > .1f,
                    "Analog movement didn't reach motor");
                Pad(new Vector2(-.72f, 0f));
                Check(!walkHeld && !sprintHeld && movement.x < 0f, "Missing analog run");
                Pad(Vector2.up);
                Check(sprintHeld && !walkHeld, "Missing analog sprint");
                Pad(Vector2.zero);
                Check(!sprintHeld && !usingAnalog && movement == Vector2.zero, "Stuck gamepad");
                Rect safe = Screen.safeArea;
                Check(safe.width > 0 && safe.height > 0, "Headless display has no safe area");
                Vector2 home = safe.min + safe.size * .22f;
                Vector2 far = safe.center + safe.size * .32f;
                Touch(2, TouchPhase.Began, far);
                Check(!touchStick.Held, "Camera touch acquired stick");
                Touch(1, TouchPhase.Began, home);
                Check(touchStick.Held && usingAnalog && movement == Vector2.zero, "Touchscreen acquisition");
                Touch(1, TouchPhase.Moved, home + Vector2.up * (.4f * touchStick.Radius));
                Check(movement.y > .1f && walkHeld, "Touch walk");
                Pad(Vector2.left);
                Check(movement.y > .1f && walkHeld, "Pad stole touch");
                Touch(2, TouchPhase.Ended, far);
                Check(touchStick.Held && movement.y > .1f, "Camera release stopped stick");
                Touch(1, TouchPhase.Moved, home + Vector2.right * touchStick.Radius);
                Check(sprintHeld && movement.x > .95f, "Touch sprint");
                Touch(1, TouchPhase.Ended, home);
                Check(!touchStick.Held && !walkHeld && movement.x < -.95f, "No gamepad handback");
                Pad(Vector2.zero);
                Touch(3, TouchPhase.Began, home);
                Touch(3, TouchPhase.Moved, far);
                OnApplicationPause(true);
                Check(!usingAnalog && movement == Vector2.zero && !sprintHeld && !walkHeld, "Suspended thumb");
                OnApplicationPause(false);
                Touch(3, TouchPhase.Moved, home + Vector2.right);
                Check(!usingAnalog && !touchStick.Held, "Reclaimed stale finger on resume");
                Touch(3, TouchPhase.Ended, home);
                Touch(4, TouchPhase.Began, home);
                Touch(4, TouchPhase.Canceled, far);
                Check(!touchStick.Held && movement == Vector2.zero, "Lost touch cancellation");
                Debug.Log($"[P0] Input System pad, multi-touch, handback and interruption at {safe.width} x {safe.height}");
            }
            finally
            {
                InputSystem.RemoveDevice(screen);
                InputSystem.RemoveDevice(pad);
                OnApplicationPause(false);
                ClearStick();
            }

            void Pad(Vector2 axis)
            {
                // Batch mode runs before the first platform event pump.
                // Inject device state, keeping the normal gameplay polling.
                InputState.Change(pad, new GamepadState { leftStick = axis });
                ReadHeldInputs();
            }

            void Touch(int id, TouchPhase phase, Vector2 position)
            {
                InputState.Change(screen.touches[id - 1],
                    new TouchState { touchId = id, phase = phase, position = position });
                ReadHeldInputs();
            }
        }

        // Let go at different points in the foot cycle, not just at exactly
        // three seconds. Record world-space ankles after the Animancer/IK pass.
        internal void VerifyFootRelease(string folder)
        {
            using var output = new StreamWriter(Path.Combine(folder, "release.csv"));
            using var strip = new ReleaseStrip(folder);
            output.WriteLine("id,hz,sign,gait,power,time,phase,clip,weight,cycle,root,rootTravel,leftY,rightY,leftSlide,rightSlide,leftX,rightX,capsuleY,modelY");
            var view = demon.GetComponent<FighterPresentation>();
            var left = view.VisualAnimator.GetBoneTransform(HumanBodyBones.LeftFoot);
            var right = view.VisualAnimator.GetBoneTransform(HumanBodyBones.RightFoot);
            Check(left != null && right != null, "Foot bones missing");
            int id = 0, broken = 0;
            foreach (int hz in new[] { 50, 30, 60 })
            foreach (int sign in new[] { -1, 1 })
            foreach (var gait in new[] { DuelGait.Walk, DuelGait.Run })
            for (int j = 0; j < (hz == 50 ? 12 : 6); j++)
            {
                PlaceDefense(2.26f, 0);
                float dt = 1f / hz;
                float power = hz == 50 ? gait == DuelGait.Walk ? .58f : .8f :
                    hz == 30 ? .72f : gait == DuelGait.Walk ? .84f : .68f;
                int length = Mathf.RoundToInt((1.22f + j * (hz == 50 ? .095f : .173f)) * hz);
                var intent = new OpponentIntent(DuelTacticMove.Circle, Vector2.right * (sign * power), gait: gait);
                int stopped = 0;
                string last = "";
                for (int i = -hz; i < length + hz * 2; i++)
                {
                    bool moving = i >= 0 && i < length;
                    var start = demon.transform.position;
                    var a = left.position;
                    var b = right.position;
                    StepBot(demon, player, moving ? intent : default, dt);
                    view.StepAnimation(dt);
                    if (i < length - 4) continue;
                    strip.Sample(id, i - length, sign, demon.transform);
                    string phase = view.ObservedLocomotion;
                    if (phase == "Stop" && phase != last) stopped++;
                    if (i >= length && phase == "Start") broken++;
                    last = phase;
                    var pos = demon.transform.position;
                    var lateral = demon.transform.right;
                    output.WriteLine(FormattableString.Invariant($"{id},{hz},{sign},{gait},{power:F2},{(i-length)*dt:F5},{phase},{view.PlayingClip?.name},{view.BlendWeight:F3},{view.Cycle:F3},{Vector3.Dot(pos-start,lateral):F5},{Flat(pos-start):F5},{left.position.y-pos.y:F4},{right.position.y-pos.y:F4},{Flat(left.position-a):F5},{Flat(right.position-b):F5},{Vector3.Dot(left.position-pos,lateral):F4},{Vector3.Dot(right.position-pos,lateral):F4},{demon.transform.position.y:F4},{view.VisualAnimator.transform.position.y:F4}"));
                }
                if (stopped != 1 || last != "Idle") broken++;
                ++id;
            }
            Debug.Log($"[P0] {id} release samples, {broken} errors");
            Check(broken == 0, "Unexpected stop transitions");
            VerifyReleaseInputs(folder, view, left, right);
            static float Flat(Vector3 v) => Vector3.ProjectOnPlane(v, Vector3.up).magnitude;
        }

        // Optional in graphics batch mode. Freeze the camera before release so
        // the floor in every tile is an independent reference for foot motion.
        private sealed class ReleaseStrip : IDisposable
        {
            private const int Width = 280, Height = 286;
            private readonly Camera eye;
            private readonly Texture2D tiles;
            private readonly RenderTexture frame;
            private readonly string output;
            private readonly System.Collections.Generic.List<(SkinnedMeshRenderer skin, Mesh mesh, MeshRenderer draw)> poses = new();
            internal ReleaseStrip(string folder)
            {
                output = folder;
                if (Environment.GetEnvironmentVariable("DEMONS_FOOT_STRIP") != "1") return;
                Check(SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null,
                    "Foot review requires a graphics device");
                eye = new GameObject("Release review").AddComponent<Camera>();
                if (Camera.main != null) eye.CopyFrom(Camera.main);
                eye.enabled = false;
                frame = RenderTexture.GetTemporary(Width, Height, 24);
                eye.targetTexture = frame;
                eye.nearClipPlane = 1.52f;
                eye.cullingMask = ~0;
                eye.fieldOfView = 46f;
                eye.aspect = Width / (float)Height;
                tiles = new Texture2D(6 * Width, 2 * Height, TextureFormat.RGB24, false);
            }

            internal void Sample(int id, int tick, int sign, Transform actor)
            {
                if (eye == null || id is not (3 or 8 or 13 or 28 or 41) ||
                    tick < -3 || tick > 30 || tick % 3 != 0) return;
                int tile = 1 + tick / 3;
                if (tile == 0)
                {
                    // Camera.Render can reuse the same skinned buffer for every
                    // manual evaluation in a Unity frame. Bake the live bone
                    // transforms just for this camera and restore the renderers.
                    if (poses.Count == 0)
                    {
                        foreach (var skin in actor.GetComponentsInChildren<SkinnedMeshRenderer>())
                        {
                            if (!skin.enabled || skin.forceRenderingOff || skin.sharedMesh == null) continue;
                            var item = new GameObject("Review mesh") { layer = skin.gameObject.layer };
                            item.transform.SetParent(skin.transform, false);
                            var mesh = new Mesh();
                            item.AddComponent<MeshFilter>().sharedMesh = mesh;
                            var draw = item.AddComponent<MeshRenderer>();
                            draw.sharedMaterials = skin.sharedMaterials;
                            draw.enabled = false;
                            poses.Add((skin, mesh, draw));
                        }
                    }
                    Vector3 center = actor.position + Vector3.up * .94f + actor.right * (.27f * sign);
                    eye.transform.position = center + actor.forward * 2.78f + actor.right * 1.18f + Vector3.up * .64f;
                    eye.transform.LookAt(center);
                }
                var prior = RenderTexture.active;
                try
                {
                    foreach (var (skin, mesh, draw) in poses)
                    {
                        skin.BakeMesh(mesh);
                        skin.forceRenderingOff = true;
                        draw.enabled = true;
                    }
                    if (tile == 0) eye.Render();
                    eye.Render();
                    RenderTexture.active = frame;
                    tiles.ReadPixels(new Rect(0, 0, Width, Height), tile % 6 * Width, (1 - tile / 6) * Height, false);
                    if (tile == 11)
                    {
                        tiles.Apply(false);
                        File.WriteAllBytes(Path.Combine(output, $"release-{id}.png"), tiles.EncodeToPNG());
                    }
                }
                finally
                {
                    RenderTexture.active = prior;
                    foreach (var (skin, mesh, draw) in poses)
                    {
                        draw.enabled = false;
                        skin.forceRenderingOff = false;
                    }
                }
            }

            public void Dispose()
            {
                if (eye == null) return;
                foreach (var (skin, mesh, draw) in poses)
                {
                    DestroyImmediate(draw.gameObject);
                    DestroyImmediate(mesh);
                }
                eye.targetTexture = null;
                RenderTexture.ReleaseTemporary(frame);
                DestroyImmediate(tiles);
                DestroyImmediate(eye.gameObject);
            }
        }

        private void VerifyReleaseInputs(string folder, FighterPresentation view, Transform left, Transform right)
        {
            using var file = new StreamWriter(Path.Combine(folder, "release-input.csv"));
            file.WriteLine("hz,sign,gait,delay,action,accepted,phase,initial,first,leftSlide,rightSlide,peak");
            using var trace = new StreamWriter(Path.Combine(folder, "release-steps.csv"));
            trace.WriteLine("id,hz,sign,gait,delay,order,step,clip,phase,age,weight,root,visual,rotation,leftY,rightY,leftSlide,rightSlide,hidden");
            int count = 0, fail = 0;
            foreach (int hz in new[] { 50, 30, 60 })
            foreach (int sign in new[] { -1, 1 })
            foreach (var gait in new[] { DuelGait.Walk, DuelGait.Run })
            foreach (var ms in new[] { 20, 80, 160, 260 })
            foreach (string order in new[] { "reverse", "quick", "guard", "dodge" })
            {
                PlaceDefense(2.26f, 0);
                float dt = 1f / hz;
                var prior = new OpponentIntent(DuelTacticMove.Circle, Vector2.right * (sign * .73f), gait: gait);
                var next = order switch
                {
                    "reverse" => new OpponentIntent(DuelTacticMove.Circle, -prior.Movement, gait: gait),
                    "guard" => new OpponentIntent(DuelTacticMove.Guard),
                    "dodge" => new OpponentIntent(DuelTacticMove.Dodge, -Vector2.right * sign, DuelAction.Dodge),
                    _ => new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: 0)
                };
                int walk = Mathf.RoundToInt(hz * 1.37f);
                int wait = Mathf.Max(1, Mathf.RoundToInt(ms / 1000f * hz));
                for (int i = -hz; i < walk + wait; i++)
                {
                    StepBot(demon, player, i >= 0 && i < walk ? prior : default, dt);
                    view.StepAnimation(dt);
                }
                string initial = view.ObservedLocomotion;
                var a = left.position;
                var b = right.position;
                Vector3 saved = demon.transform.position;
                Vector3 model = view.VisualAnimator.transform.position;
                Quaternion facing = demon.transform.rotation;
                bool consumed = StepBot(demon, player, next, dt);
                bool accepted = order switch
                {
                    "reverse" => demon.WantsMovement && Vector3.Dot(demon.transform.right, demon.ActualVelocity) * sign < 0f,
                    "guard" => demon.Phase == FighterPhase.Guard,
                    _ => consumed && demon.CurrentAction != null
                };
                var phase = demon.Phase;
                view.StepAnimation(dt);
                string first = view.ObservedLocomotion;
                float dx = Flat(left.position-a), dy = Flat(right.position-b);
                float peak = Mathf.Max(dx, dy);
                Trace(0);
                for (int i = 0; i < hz / 8; i++)
                {
                    a = left.position;
                    b = right.position;
                    StepBot(demon, player, order == "reverse" || order == "guard" ? next : default, dt);
                    view.StepAnimation(dt);
                    peak = Mathf.Max(peak, Mathf.Max(Flat(left.position-a), Flat(right.position-b)));
                    Trace(i+1);
                }
                file.WriteLine(FormattableString.Invariant($"{hz},{sign},{gait},{wait},{order},{accepted},{phase},{initial},{first},{dx:F5},{dy:F5},{peak:F5}"));
                count++;
                if (!accepted || initial != "Stop") fail++;

                void Trace(int index)
                {
                    Transform tr = demon.transform;
                    Vector3 rendered = view.VisualAnimator.transform.position;
                    trace.WriteLine(FormattableString.Invariant($"{count},{hz},{sign},{gait},{wait},{order},{index},{view.PlayingClip?.name},{demon.Phase},{demon.ActionFrame:F2},{view.BlendWeight:F2},{Flat(tr.position-saved):F5},{Flat(rendered-model):F5},{Quaternion.Angle(facing,tr.rotation):F2},{left.position.y-tr.position.y:F4},{right.position.y-tr.position.y:F4},{Flat(left.position-a):F5},{Flat(right.position-b):F5},{demon.BlinkHidden}"));
                    saved = tr.position;
                    model = rendered;
                    facing = tr.rotation;
                }
            }
            Debug.Log($"[P0] {count} actions out of stop, {fail} rejected");
            Check(fail == 0, "Delayed response in release-input.csv");
            static float Flat(Vector3 v) => Vector3.ProjectOnPlane(v, Vector3.up).magnitude;
        }

        private void VerifyGaits(string folder)
        {
            using var trace = new StreamWriter(Path.Combine(folder, "gait.csv"));
            using var summary = new StreamWriter(Path.Combine(folder, "gait-summary.csv"));
            trace.WriteLine("scenario,hz,tick,phase,clip,loopSpeed,gait,x,y,axis,desired,measured,root,range,leftY,rightY,leftSlide,rightSlide");
            summary.WriteLine("scenario,hz,starts,loops,stops,breaks,root,ticks,metres,begin,end,switches,peak,transitions");
            var view = demon.GetComponent<FighterPresentation>();
            Animator body = view.VisualAnimator;
            Transform left = body.GetBoneTransform(HumanBodyBones.LeftFoot);
            Transform right = body.GetBoneTransform(HumanBodyBones.RightFoot);
            Check(left != null && right != null, "Avatar has no foot bones");
            int total = 0, failed = 0;
            foreach (int hz in new[] { 30, 50, 60 })
            foreach (string target in new[] { "fixed", "cautious", "pressure", "reverse", "transition" })
            {
                PlaceDefense(2.26f, 0);
                var thumb = opponent.Thumb;
                thumb.Reset();
                var tuning = new DuelSteeringSettings();
                var style = new DuelStrideProfile();
                bool quick = target is "transition" or "pressure";
                int sign = target is "cautious" or "reverse" ? -1 : 1;
                float dt = 1f / hz;
                for (int i = 0; i < 2 * hz; i++)
                    style.Measure(sign * (quick ? .8f : 1f), quick ? .6f : 0f, quick ? .95f : .48f, quick, dt);
                for (int i = 0; i < hz; i++)
                {
                    StepBot(demon, player, default, dt);
                    view.StepAnimation(dt);
                }
                string before = "";
                string phases = "";
                int starts = 0, stops = 0, loops = 0, breaks = 0, root = 0, changes = 0, tick = 0;
                float length = 0f, begin = Gap(), end = 0f, peak = 0f;
                AnimationClip previous = null;
                for (int i = 0; i < 5 * hz; i++)
                {
                    bool walk = i < 3 * hz;
                    bool echo = target == "reverse";
                    DuelGait gait = quick && (target != "transition" || i < hz * 2 && i > hz / 2)
                        ? DuelGait.Run : DuelGait.Walk;
                    var direction = echo && i >= 3 * hz / 2 ? Vector2.right : Vector2.right * sign;
                    var order = new OpponentIntent(DuelTacticMove.Circle, direction * .85f, gait: gait);
                    var stick = !walk ? default : target == "fixed" ? new DuelStick(order.Movement, gait) :
                        thumb.Drive(demon, player, order, echo, style, tuning, dt);
                    var wasLeft = left.position;
                    var wasRight = right.position;
                    StepBot(demon, player, walk ? order.WithStick(stick) : default, dt);
                    view.StepAnimation(dt);
                    string state = view.ObservedLocomotion;
                    if (before != state)
                    {
                        if (state == "Start") starts++;
                        if (state == "Loop") loops++;
                        if (state == "Stop") stops++;
                        phases += i + "-" + state + " ";
                    }
                    if (walk)
                    {
                        if (i >= hz / 5 && state is not ("Start" or "Loop")) breaks++;
                        if (previous != null && previous != view.PlayingClip) changes++;
                        if (demon.UsedStride) root++;
                        length += demon.ActualVelocity.magnitude * dt;
                        peak = Mathf.Max(peak, demon.ActualVelocity.magnitude);
                        end = Gap();
                        tick++;
                    }
                    float y = demon.transform.position.y;
                    trace.WriteLine(FormattableString.Invariant($"{target},{hz},{i},{state},{view.PlayingClip?.name},{view.ObservedSpeed:F3},{demon.Gait},{stick.Axis.x:F4},{stick.Axis.y:F4},{stick.Axis.magnitude:F4},{demon.RequestedSpeed:F3},{demon.ActualVelocity.magnitude:F3},{demon.UsedStride},{Gap():F3},{left.position.y-y:F3},{right.position.y-y:F3},{Planar(left.position-wasLeft):F4},{Planar(right.position-wasRight):F4}"));
                    previous = view.PlayingClip;
                    before = state;
                }
                summary.WriteLine(FormattableString.Invariant($"{target},{hz},{starts},{loops},{stops},{breaks},{root},{tick},{length:F3},{begin:F2},{end:F2},{changes},{peak:F3},{phases}"));
                if (starts > 1 || loops != 1 || stops > 1 || breaks > 0 || length < 2f ||
                    before != "Idle" || root < tick / 2)
                    ++failed;
                ++total;
            }
            Debug.Log($"[P0] Animancer {total} real gait evaluations, {failed} exceptions");
            Check(failed == 0, "Stuttering gait or root sampling, see gait-summary.csv");
            float Gap() => Planar(player.transform.position - demon.transform.position);
            static float Planar(Vector3 v) => Vector3.ProjectOnPlane(v, Vector3.up).magnitude;
        }
    }
}
#endif
