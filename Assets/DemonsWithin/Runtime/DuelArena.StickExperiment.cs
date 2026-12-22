#if UNITY_EDITOR
using System;
using System.IO;
using System.Threading;
using UnityEngine;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        // Deliberately a test double, never counted in the live model runs.
        private sealed class DeviceProbe : IDuelDeviceModel
        {
            public string Backend => "fixture";
            public string Weights => "fixture";
            internal int opened, closed, caller, choosing, releasing;
            internal ManualResetEventSlim entered, finish;
            internal bool invalid, fail;
            internal string preferred;
            public bool Open(string model)
            {
                caller = Thread.CurrentThread.ManagedThreadId;
                ++opened;
                return !fail;
            }
            public DuelDeviceDecision Choose(string system, string input,
                System.Collections.Generic.IReadOnlyList<string> options, int budgetMs)
            {
                choosing = Thread.CurrentThread.ManagedThreadId;
                entered?.Set();
                if (finish != null && !finish.Wait(3000)) throw new TimeoutException();
                int Find(string value)
                {
                    for (int i = 0; i < options.Count; ++i)
                        if (options[i] == value) return i;
                    return -1;
                }
                int preference = Find(preferred);
                if (preference < 0 && preferred == LlmTacticsPlanner.MoveReply("进退试探"))
                    preference = Find(LlmTacticsPlanner.MoveReply("试探架防"));
                if (preference < 0 && preferred == LlmTacticsPlanner.MoveReply("侧移观察"))
                    preference = Find(LlmTacticsPlanner.MoveReply("观察架防"));
                return new DuelDeviceDecision(invalid ? options.Count : Math.Max(0, preference), 31, 7, 10);
            }
            public void Shutdown()
            {
                releasing = Thread.CurrentThread.ManagedThreadId;
                Interlocked.Increment(ref closed);
            }
        }

        internal void VerifyStick(string folder)
        {
            try
            {
                VerifyDevice();
                VerifyMidTurnRematch();
                PlaceDefense(2.2f, 0);
                CheckInput();
                CheckApproaches();
                CheckMirrorBoundary();
                MeasureStick(folder);
                VerifyFootwork(folder);
                CheckBlinks(folder);
                SweepOrders(folder);
                SweepGuard(folder);
                CheckOrders(folder);
                VerifyTravelLifecycle(folder);
            }
            finally
            {
                StartReplay(1214);
            }
            Debug.Log("[P0] Stick, touch ownership, device adapter, legal approaches and movement receipts passed");
        }

        private static void VerifyDevice()
        {
            var offline = new LlmTacticsSettings();
            offline.UseDevice(null);
            Check(offline.OnDevice && !offline.prewarmOllama && offline.LocalMovePort == 0 &&
                offline.MoveBackend == null && offline.Validate() != null, "No device library must not route to desktop");
            foreach (bool broken in new[] { false, true })
            {
                var probe = new DeviceProbe { fail = broken };
                var engine = new DuelDeviceBackend(probe);
                var settings = new LlmTacticsSettings();
                settings.UseDevice(engine);
                try
                {
                    Check(settings.OnDevice && settings.Validate() == null && !settings.prewarmOllama &&
                        settings.LocalMovePort == 0 && settings.MoveBackend == engine &&
                        engine.Prepare(settings), "Device transport selected a port");
                    Check(SpinWait.SpinUntil(() => !engine.Warming, 3000) && engine.Ready != broken &&
                        probe.caller != Thread.CurrentThread.ManagedThreadId, "Device startup or thread");
                    var options = new[] { "近身交锋，试探", "观察距离，绕步" };
                    foreach (bool invalid in new[] { false, true })
                    {
                        probe.preferred = options[1];
                        probe.invalid = invalid;
                        var ticket = DuelLocalInference.Send(settings, "test", "input", options);
                        Check(ticket.Completion.Wait(3000), "Device timeout");
                        var answer = ticket.Completion.Result;
                        Check(answer.backend == probe.Backend && answer.weights == probe.Weights &&
                            (broken || invalid ? !answer.complete && answer.error != null && answer.text == null :
                                answer.inputTokens == 31 && answer.outputTokens == 7 && answer.cachedTokens == 10 &&
                                answer.complete && answer.text == "\"" + options[1] + "\""), "Unsafe device reply");
                    }
                }
                finally { engine.Close(); }
                Check(SpinWait.SpinUntil(() => probe.closed == 1, 3000) && probe.opened == 1 &&
                    probe.caller == probe.releasing && (broken ? probe.choosing == 0 : probe.choosing == probe.caller),
                    "Device changed worker or was not released");
            }

            using var entered = new ManualResetEventSlim();
            using var finish = new ManualResetEventSlim();
            var busy = new DeviceProbe { entered = entered, finish = finish };
            var active = new DuelDeviceBackend(busy);
            var local = new LlmTacticsSettings();
            local.UseDevice(active);
            try
            {
                Check(active.Prepare(local) && SpinWait.SpinUntil(() => active.Ready, 3000), "Device not started");
                var running = DuelLocalInference.Send(local, "test", "input", new[] { "A", "B" });
                Check(entered.Wait(3000), "No native call");
                active.Close();
                active.Close();
                Check(!active.Ready && !active.Prepare(local) && busy.closed == 0, "Closed a busy device");
                finish.Set();
                Check(running.Completion.Wait(3000) && !running.Completion.Result.complete &&
                    running.Completion.Result.text == null && SpinWait.SpinUntil(() => busy.closed == 1, 3000) &&
                    busy.choosing == busy.caller && busy.caller == busy.releasing, "Stale answer or double release");
            }
            finally
            {
                finish.Set();
                active.Close();
            }
            Debug.Log("[P0] Device thread, shutdown during decode, missing library and invalid index passed");
        }

        private void VerifyMidTurnRematch()
        {
            using var entered = new ManualResetEventSlim();
            using var finish = new ManualResetEventSlim();
            var probe = new DeviceProbe { entered = entered, finish = finish };
            var backend = new DuelDeviceBackend(probe);
            var settings = new LlmTacticsSettings();
            settings.UseDevice(backend);
            PlaceDefense(5.2f, 0);
            opponent.UseStickFixture(settings);
            var tactics = opponent.Tactics;
            try
            {
                for (int i = 0; i < 42; ++i) RunCommand(default);
                RunCommand(new Command { press = DuelAction.Quick });
                Check(entered.Wait(3000) && tactics.PendingMoves == 1, "No pending decision on rematch");
                var old = tactics.StickReport.moves[0];
                PlaceDefense(3.4f, 0);
                opponent.UseStickFixture(settings);
                finish.Set();
                Check(old.Ticket.Completion.Wait(3000) && old.Ticket.Completion.Result.complete, "Lost old answer");
                for (int i = 0; i < 80; ++i)
                {
                    tactics.ReadFixture(combatStep, player, demon);
                    RunCommand(default);
                    Check(tactics.ActivePlanId == 0 && tactics.PendingMoves == 0 &&
                        tactics.StickReport.History.DemonAttacks == 0 && old.appliedAt == 0 && old.usedAt == 0,
                        "Previous duel influenced a rematch");
                }
                Check(probe.opened == 1, "Reopened a warm device on rematch");
            }
            finally
            {
                finish.Set();
                tactics.Stop("Rematch", combatStep);
                backend.Close();
            }
            Debug.Log("[P0] Answer completed after rematch, no cross-round movement or attack");
        }

        private void CheckInput()
        {
            foreach (var area in new[] { new Rect(64, 32, 2240, 1020), new Rect(0, 80, 1080, 1970) })
            {
                var pad = new DuelTouchStick();
                var origin = area.min + area.size * .22f;
                Check(!pad.Sample(1, TouchPhase.Began, area.max - Vector2.one, area) &&
                    !pad.Sample(2, TouchPhase.Moved, origin, area), "Non-movement finger took stick");
                Check(pad.Sample(4, TouchPhase.Began, origin, area) && pad.Raw == Vector2.zero, "Touch drift");
                Check(!pad.Sample(3, TouchPhase.Began, origin + Vector2.one, area), "Second finger stole stick");
                pad.Sample(4, TouchPhase.Moved, origin + Vector2.right * pad.Radius * .4f, area);
                Check(Mathf.Abs(pad.Raw.x - .4f) < .001f, "Device-relative radius");
                pad.Sample(4, TouchPhase.Moved, area.max, area);
                Check(Mathf.Abs(pad.Raw.magnitude - 1f) < .001f, "Touch overshoot");
                pad.Sample(3, TouchPhase.Ended, origin, area);
                Check(pad.Held, "A different release cleared movement");
                pad.Sample(4, TouchPhase.Canceled, origin, area);
                Check(!pad.Held && pad.Raw == Vector2.zero, "Lost cancel");
                pad.Sample(8, TouchPhase.Began, origin, area);
                pad.Sample(8, TouchPhase.Stationary, origin, new Rect(0, 0, area.height, area.width));
                Check(!pad.Held, "Rotated screen retained old finger");
                pad.Sample(9, TouchPhase.Began, origin, area);
                pad.Sample(9, TouchPhase.Ended, origin, area);
                Check(!pad.Held, "Lost release");
            }

            DuelStick v = default;
            float speed = 0f;
            int swaps = 0;
            for (int i = 0; i <= 120; i++)
            {
                var next = DuelStick.Analog(Vector2.up * (.01f * i), v, player);
                float current = next.Axis.magnitude * player.GaitSpeed(next.Gait);
                Check(current >= speed - .001f && next.Axis.magnitude <= 1.0001f, "Non-monotone analog curve");
                if (v.Moving && next.Gait != v.Gait) swaps++;
                v = next;
                speed = current;
            }
            Check(swaps == 2 && v.Gait == DuelGait.Sprint, "Missing gait transition");
            for (int i = 100; i >= 0; i--)
            {
                var next = DuelStick.Analog(new Vector2(.6f, .8f) * (.01f * i), v, player);
                float current = next.Axis.magnitude * player.GaitSpeed(next.Gait);
                Check(current <= speed + .001f, "Releasing the stick accelerated the player");
                if (v.Moving && next.Moving && next.Gait != v.Gait) --swaps;
                v = next;
                speed = current;
            }
            Check(swaps == 0 && !v.Moving, "Release skipped a gait");
            v = DuelStick.Analog(Vector2.left, default, player);
            for (int i = 0; i < 120; i++)
            {
                v = DuelStick.Analog(Vector2.left * (i % 2 == 0 ? .91f : .93f), v, player);
                Check(v.Gait == DuelGait.Sprint, "Sprint chatter");
            }
            for (int i = 0; i < 120; i++)
            {
                v = DuelStick.Analog(Vector2.left * (i % 2 == 0 ? .53f : .57f), v, player);
                Check(v.Gait == DuelGait.Run, "Run chatter");
            }
            Check(!DuelStick.Analog(Vector2.down * .09f, v, player).Moving &&
                !DuelStick.Analog(Vector2.right * .13f, default, player).Moving, "Dead zone drift");
            var safe = new Rect(0, 0, 1920, 1080);
            touchStick.Sample(8, TouchPhase.Began, new Vector2(100, 150), safe);
            movement = Vector2.right;
            usingAnalog = sprintHeld = true;
            OnApplicationFocus(false);
            Check(!touchStick.Held && !sprintHeld && !usingAnalog && movement == Vector2.zero, "Background movement");
            OnApplicationFocus(true);
        }

        private void CheckApproaches()
        {
            int cases = 0;
            foreach (float gap in new[] { 1.20f, 1.50f, 1.7f, 2.12f, 2.35f, 2.90f, 3.29f, 3.45f, 5.2f, 6.4f })
            {
                PlaceDefense(gap, 0);
                bool blink = demon.CanBlinkAt(player);
                foreach (bool guard in new[] { false, true })
                foreach (bool threat in new[] { false, true })
                foreach (bool ground in new[] { false, true })
                foreach (bool cooling in new[] { false, true })
                {
                    var offer = DuelApproach.Options(gap, ground, threat, 0f, 0f, guard, blink && !cooling);
                    bool open = ground && !threat;
                    Check(((offer & DuelApproaches.Blink) != 0) ==
                        (open && !guard && !cooling && gap is >= 1.55f and <= 3.35f), "Blink range or cooldown");
                    Check(((offer & DuelApproaches.Close) != 0) == (open && gap > 2.55f), "Run-up window");
                    Check(((offer & DuelApproaches.Orbit) != 0) == (open && gap is >= 1.32f and <= 2.95f),
                        "Orbit window");
                    ++cases;
                }
            }
            PlaceDefense(2.5f, 0);
            Check(StepBot(demon, player, new OpponentIntent(DuelTacticMove.BlinkStrike, action: DuelAction.BlinkStrike),
                Time.fixedDeltaTime) && !demon.CanBlinkAt(player) && demon.BlinkCooldownRemaining > 0f, "Blink did not consume cooldown");
            Debug.Log($"[P0] {cases} range, threat, ground and cooldown combinations");
        }

        private void CheckMirrorBoundary()
        {
            foreach (int style in new[] { 0, 1, 2, 3 })
            foreach (bool slow in new[] { true, false })
            {
                PlaceDefense(4.70f, style);
                var sample = new DuelMirror();
                opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.None);
                walkHeld = slow;
                void Show(Command cmd)
                {
                    int before = player.ActionVersion, other = demon.ActionVersion;
                    RunCommand(cmd);
                    sample.Observe(player, demon, before, other, combatStep, Time.fixedDeltaTime, false);
                }
                DuelTacticMove Read(float gap)
                {
                    Check(sample.Hold(demon, gap, false, out var intent), "Unexpected opener");
                    return intent.Move;
                }
                for (int j = 0; j < 16; j++) Show(new Command { movement = RelativeStep(0f, 1f) });
                // Sweep the measured distance with exactly the same settled
                // approach. Don't inject a plan or a guard into the opponent.
                Check(Read(1.94f) == DuelTacticMove.None && Read(2.001f) == DuelTacticMove.None &&
                    Read(2.40f) == (slow ? DuelTacticMove.Circle : DuelTacticMove.None) &&
                    Read(3.60f) == DuelTacticMove.Circle && Read(1.97f) == DuelTacticMove.Circle &&
                    Read(1.87f) == DuelTacticMove.None, "Mirror restarted on range noise");
                for (int j = 1; j <= 9; j++)
                {
                    Show(new Command { block = true });
                    Check(Read(2.20f) == (j < 9 ? DuelTacticMove.None : DuelTacticMove.Guard),
                        "New stride on stale approach or premature guard");
                    Check(sample.CheckingGuard == (j >= 3 && j < 9), "Guard observation window");
                }
                for (int j = 0; j < 16; j++) Show(new Command { movement = RelativeStep(0f, -1f) });
                Check(Read(3.70f) == (slow ? DuelTacticMove.Retreat : DuelTacticMove.None) &&
                    Read(3.06f) == DuelTacticMove.Retreat && Read(4.08f) == DuelTacticMove.Retreat &&
                    Read(4.30f) == DuelTacticMove.None, "Retreat starts too late or stops too early");
            }
            walkHeld = false;
            opponent.ExperimentIntent = null;
        }

        private void MeasureStick(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "steering.csv"));
            file.WriteLine("style,wall,rate,step,x,y,strength,gait,gap,speed,side,forward,turn,detours");
            foreach (int hz in new[] { 30, 50, 60 })
            foreach (int preference in new[] { -1, 1 })
            foreach (bool wall in new[] { false, true })
            {
                PlaceDefense(2.1f, 0);
                var style = new DuelStrideProfile();
                var thumb = new DuelStickDriver();
                var tuning = new DuelSteeringSettings();
                var origin = demon.transform.position;
                var right = Vector3.Cross(Vector3.up, (player.transform.position - origin).normalized);
                var obstacle = wall ? new GameObject("Steering test boundary") : null;
                float dt = 1f / hz;
                try
                {
                    if (wall)
                    {
                        obstacle.transform.SetPositionAndRotation(origin + right * preference *
                            (demon.SteeringRadius + .48f) + Vector3.up, Quaternion.LookRotation(right));
                        obstacle.AddComponent<BoxCollider>().size = new Vector3(5f, 2f, .14f);
                        Physics.SyncTransforms();
                    }
                    for (int i = 0; i < 2 * hz; i++)
                        style.Measure(preference, 0f, preference > 0 ? .94f : .53f, preference > 0, dt);
                    var move = new OpponentIntent(DuelTacticMove.Circle, Vector2.right);
                    float max = 0f, turn = 0f, speed = 0f, jump = 0f;
                    Vector2 old = default;
                    int starts = 0, change = 0;
                    bool moving = false;
                    for (int i = 0; i < 3 * hz; i++)
                    {
                        Vector3 aim = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up);
                        var stick = thumb.Drive(demon, player, move, false, style, tuning, dt);
                        if (!wall || i == 0)
                            Check(thumb.Side == (wall ? -preference : preference), "Ignoring preference or wall");
                        StepBot(demon, player, move.WithStick(stick), dt);
                        float x = Vector3.Dot(Vector3.Cross(Vector3.up, aim.normalized), demon.ActualVelocity);
                        float y = Vector3.Dot(aim.normalized, demon.ActualVelocity);
                        turn += Mathf.Abs(x) * dt / aim.magnitude;
                        float power = stick.Axis.magnitude;
                        if (!moving && demon.WantsMovement) starts++;
                        moving = demon.WantsMovement;
                        if (i > 0 && Mathf.Sign(old.x) != Mathf.Sign(stick.Axis.x)) change++;
                        jump = Mathf.Max(jump, (old - stick.Axis).magnitude);
                        old = stick.Axis;
                        max = Mathf.Max(power, max);
                        speed += demon.ActualVelocity.magnitude * dt;
                        file.WriteLine(FormattableString.Invariant($"{preference},{wall},{hz},{i},{old.x:F4},{old.y:F4},{power:F4},{stick.Gait},{aim.magnitude:F3},{demon.ActualVelocity.magnitude:F3},{x:F3},{y:F3},{turn * Mathf.Rad2Deg:F2},{thumb.Detours}"));
                    }
                    Check(starts == 1 && max <= 1.001f && speed > 2.5f && turn > 1.25f, "Three-second drift or restarts");
                    Check(wall || change == 0 && jump <= .21f, "Abrupt open floor turn");
                    thumb.Release();
                    Check(!thumb.Current.Moving && thumb.Side == 0, "Stick survived action release");
                }
                finally
                {
                    if (obstacle != null) UnityEngine.Object.DestroyImmediate(obstacle);
                }
            }
            Debug.Log("[P0] Continuous 3 s turns, left/right, wall and open, 30/50/60 Hz");
        }

        // Override the controller only here. Hold the rival's actual direction
        // through the impact to measure the reach of the existing action asset.
        private void CheckBlinks(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "blink-speed.csv"));
            file.WriteLine("start,back,side,gap,radial,lateral,expected,started,result,damage");
            int samples = 0;
            foreach (float initial in new[] { 1.1f, 1.45f, 1.7f, 1.95f, 2.2f, 2.48f, 2.75f, 3f, 3.25f })
            foreach (float back in new[] { 0f, .18f, .25f, .32f, .4f, .48f, .54f, .58f, .65f, .78f, 1f })
            foreach (float side in new[] { 0f, -.4f, .75f })
            {
                PlaceDefense(initial, 0);
                walkHeld = false;
                opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.None);
                for (int i = 0; i < 14; i++) RunCommand(new Command { movement = RelativeStep(side, -back) });
                Vector3 line = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up);
                if (!demon.CanBlinkAt(player)) continue;
                float along = Vector3.Dot(player.ActualVelocity, line.normalized);
                float across = Vector3.Dot(player.ActualVelocity, Vector3.Cross(Vector3.up, line.normalized));
                float projected = demon.BlinkSeparation(player);
                if (along > 3.8f) Check(!demon.CanIntercept(player), "Fast retreat ignored");
                if (along is > .5f and < 1.9f && side == 0f && line.magnitude <= 3f)
                    Check(demon.CanIntercept(player), "Slow retreat lost a legal blink");
                opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.BlinkStrike, action: DuelAction.BlinkStrike);
                bool started = false;
                for (int i = 0; i < 26; i++)
                {
                    RunCommand(new Command { movement = RelativeStep(side, -back) });
                    started |= demon.Move?.Action == DuelAction.BlinkStrike;
                    opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.None);
                    if (filmRightHit != StrikeResult.None || !started) break;
                }
                file.WriteLine(FormattableString.Invariant($"{initial:F2},{back:F2},{side:F2},{line.magnitude:F3},{along:F3},{across:F3},{projected:F3},{started},{filmRightHit},{player.MaxHealth-player.Health}"));
                if (started) ++samples;
            }
            opponent.ExperimentIntent = null;
            Check(samples > 80, "Blink speed sample missing");
        }

        private void SweepOrders(string folder)
        {
            using var table = new StreamWriter(Path.Combine(folder, "entry-sweep.csv"));
            table.WriteLine("wish,style,press,gap,attackGap,reviewGap,phase,cooldown,answer,applied,used,motion,stopped,first,second,loss");
            foreach (string label in new[] { "闪身突袭", "进退试探", "斜向切入", "侧移观察", "远距靠近" })
            foreach (int style in new[] { 0, 1, 2, 3 })
            foreach (DuelAction action in new[] { DuelAction.Quick, DuelAction.Delayed })
            foreach (float gap in new[] { 2.20f, 2.74f, 2.94f, 3.24f, 3.40f, 4.8f, 5.6f })
            {
                PlaceDefense(gap, style);
                var probe = new DeviceProbe { preferred = LlmTacticsPlanner.MoveReply(label) };
                var backend = new DuelDeviceBackend(probe);
                var config = new LlmTacticsSettings();
                config.UseDevice(backend);
                opponent.UseStickFixture(config);
                var t = opponent.Tactics;
                try
                {
                    for (int i = 0; i < 50; i++) RunCommand(new Command { block = label == "进退试探" && i < 19 });
                    float review = 0f, cd = 0f;
                    string phase = null;
                    DuelMoveReport.Row first = null;
                    for (int i = 0; i < 94; i++)
                    {
                        t.ReadFixture(combatStep, player, demon);
                        if (phase == null && first != null && (first.appliedAt > 0 || first.verdict != null))
                        {
                            review = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).magnitude;
                            phase = player.Phase + "/" + demon.Phase;
                            cd = demon.BlinkCooldownRemaining;
                        }
                        RunCommand(new Command { press = i == 0 ? action : DuelAction.None });
                        first ??= t.StickReport.moves.Find(r => r.player && r.attack);
                    }
                    var travel = first?.travel;
                    table.WriteLine(FormattableString.Invariant($"{label},{style},{action},{gap:F2},{first?.distanceCm},{review:F2},{phase},{cd:F2},{first?.selection?.label},{first?.appliedAt},{first?.usedAt},{travel?.path:F2},{travel?.result ?? first?.verdict},{travel?.forward:F2},{travel?.backward:F2},{demon.MaxHealth - demon.Health}"));
                }
                finally
                {
                    t.Stop("Rematch", combatStep);
                    backend.Close();
                }
            }
        }

        // The same guard can start at different ranges: guard alone leaves
        // recovery intact, moving guard uses the existing movement cancel.
        private void SweepGuard(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder, "guard-entries.csv"));
            log.WriteLine("prior,walk,range,source,at,gap,review,pick,used,duration,in,out,reason");
            int used = 0;
            foreach (bool prior in new[] { true, false })
            foreach (float motion in new[] { 0f, -.30f, -.88f })
            foreach (float gap in new[] { 2.8f, 3.4f, 4.45f, 4.8f, 5.18f, 5.7f, 6.1f })
            {
                PlaceDefense(gap, 0);
                var probe = new DeviceProbe { preferred = LlmTacticsPlanner.MoveReply("进退试探") };
                var backend = new DuelDeviceBackend(probe);
                var config = new LlmTacticsSettings();
                config.UseDevice(backend);
                opponent.UseStickFixture(config);
                var tactics = opponent.Tactics;
                try
                {
                    for (int i = 0; i < 42; i++)
                    {
                        tactics.ReadFixture(combatStep, player, demon);
                        RunCommand(new Command { block = prior && i < 32 });
                    }
                    for (int i = 0; i < 120; i++)
                    {
                        tactics.ReadFixture(combatStep, player, demon);
                        RunCommand(new Command { press = i == 0 ? DuelAction.Quick : DuelAction.None,
                            block = i >= 6, movement = i >= 6 ? RelativeStep(0f, motion) : default });
                    }
                    var report = tactics.StickReport;
                    Check(report.History.PlayerAttacks == 1 && report.moves.FindAll(r => r.spacingOf > 0).Count <= 1,
                        "Guard duplicated observation");
                    Check(report.moves.FindAll(r => r.used == DuelApproach.Draw).Count <= 1,
                        "Repeated a feint against the same opening");
                    foreach (var row in report.moves)
                    {
                        if (!row.player || row.step <= 42) continue;
                        var v = row.travel;
                        log.WriteLine(FormattableString.Invariant($"{prior},{motion:F2},{gap:F2},{row.action},{row.step},{row.distanceCm},{row.reviewCm},{row.selection?.tactic},{row.usedAt},{v?.moved:F2},{v?.forward:F2},{v?.backward:F2},{row.verdict}"));
                        if (row.used == DuelApproach.Draw && v is { forward: > .05f, backward: > .12f })
                            used++;
                        Check(row.motion != DuelFootwork.Motion.Guard ||
                            !Array.Exists(row.options, x => x.tactic == DuelApproach.Blink),
                            "Offered blink against held guard");
                    }
                }
                finally
                {
                    tactics.Stop("Rematch", combatStep);
                    backend.Close();
                }
            }
            Check(used > 0, "Never achieved an in-and-out feint");
            Debug.Log($"[P0] 42 guard timing samples, {used} completed both steps");
        }

        private void CheckOrders(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder, "orders.csv"));
            log.WriteLine("test,action,selected,applied,used,own,steps,metres,forward,back,side,stop,attacks,details");
            // The fake provider chooses a named option only if the real
            // move generator offered it. Time, hit boxes and the tree are real.
            var failures = new System.Collections.Generic.List<string>();
            foreach (var test in new[] {
                ("quiet", 2.62f, "等待试探", "observe_only"),
                ("tooClose", 2.76f, "闪身突袭", DuelApproach.Blink),
                ("blink", 5.18f, "闪身截步", DuelApproach.Blink),
                ("close", 5.30f, "远距靠近", DuelApproach.Close),
                ("cut", 5.60f, "斜向切入", DuelApproach.Cut),
                ("draw", 5.18f, "进退试探", DuelApproach.Draw),
                ("circle", 2.65f, "侧移观察", DuelApproach.Orbit)
            })
            {
                var (label, gap, option, name) = test;
                PlaceDefense(gap, 0);
                var scripted = new DeviceProbe { preferred = LlmTacticsPlanner.MoveReply(option) };
                var backend = new DuelDeviceBackend(scripted);
                var s = new LlmTacticsSettings();
                s.UseDevice(backend);
                opponent.UseStickFixture(s);
                var tactics = opponent.Tactics;
                try
                {
                    bool shield = label == "circle";
                    for (int i = 0; i < 42; i++)
                        RunCommand(new Command { block = (shield || label is "quiet" or "draw") && i < 32 });
                    for (int i = 0; i < 112; i++)
                    {
                        tactics.ReadFixture(combatStep, player, demon);
                        if (label == "blink") walkHeld = false;
                        RunCommand(new Command {
                            movement = label == "blink" && i > 6 ? RelativeStep(0f, -.34f) :
                                label == "draw" && i >= 6 ? RelativeStep(0f, -.3f) : default,
                            block = label == "draw" && i >= 6,
                            press = i == 0 && label != "quiet" ?
                                shield ? DuelAction.Delayed : DuelAction.Quick : DuelAction.None });
                    }
                    var report = tactics.StickReport;
                    Check(report.History.PlayerAttacks == (label == "quiet" ? 0 : 1) &&
                        report.moves.FindAll(r => r.spacingOf != 0).Count <= 1, "Double counted " + label);
                    var read = report.moves.Find(r => r.player && (label switch {
                        "blink" => r.spacingOf > 0,
                        "draw" => r.selection?.tactic == DuelApproach.Draw,
                        "quiet" => true, _ => r.attack }));
                    foreach (var r in report.moves)
                        if (r.player && r != read)
                            log.WriteLine($"{label}-cue,{r.action},{r.selection?.tactic},{r.appliedAt},{r.usedAt},{r.used},,,,,,{r.verdict},{r.reviewCm},{r.step}");
                    Check(read?.selection != null, "No response " + label);
                    var travel = read.travel;
                    string fields = string.Join("/", Array.ConvertAll(read.options, o => o.tactic));
                    log.WriteLine(FormattableString.Invariant($"{label},{read.action},{read.selection.tactic},{read.appliedAt},{read.usedAt},{read.used},{travel?.movedSteps},{travel?.path:F3},{travel?.forward:F3},{travel?.backward:F3},{travel?.sideways:F3},{travel?.result ?? read.verdict},{report.History.DemonAttacks},{fields}"));
                    log.Flush();
                    Check(read.selection.tactic == name, "Unreachable option " + label + " " + fields);
                    if (label == "quiet")
                        Check(report.History.DemonAttacks == 0 && read.usedAt == 0 &&
                            Array.TrueForAll(read.options, x => x.tactic is "observe_only" or "keep_space"),
                            "Unprovoked entry");
                    else if (label == "tooClose")
                        Check(read.usedAt == 0 && read.appliedAt == 0 && read.reviewCm < 155 &&
                            !report.moves.Exists(r => !r.player && r.originPlan == read.id && r.attack),
                            "Stale blink fired or replaced a plan");
                    else
                    {
                        Check(read.usedAt > read.step && read.usedAt >= read.appliedAt && read.appliedAt >= read.step &&
                            read.used == name && (read.spacingOf > 0 ? read.observedMs >= 120 :
                            !read.attack || read.appliedAt > read.step),
                            "Selected but did not move " + label + " " + read.Note);
                        if (label == "blink")
                            Check(report.moves.Exists(r => !r.player && r.originPlan == read.id && r.attack &&
                                r.asset.Contains("Blink")), "Blink did not really start");
                        else
                            Check(travel != null && travel.firstStep == read.usedAt && travel.movedSteps > 2 &&
                                travel.moved <= travel.commanded && travel.path > .1f &&
                                (label != "cut" || travel.sideways > .25f && travel.forward > .6f) &&
                                (label != "draw" || travel.forward > .05f && travel.backward > .12f),
                                "Travel intent without displacement " + label);
                    }
                }
                catch (InvalidOperationException e)
                {
                    failures.Add(label + " " + e.Message);
                }
                finally
                {
                    tactics.Stop("Rematch", combatStep);
                    backend.Close();
                }
            }
            Check(failures.Count == 0, string.Join(" | ", failures));
        }
    }

    public sealed partial class DuelOpponent
    {
        internal void UseStickFixture(LlmTacticsSettings config)
        {
            llmMode = adaptToPlayer = ImitationEnabled = true;
            Tactics.BeginStickFixture(config);
        }
    }

    public sealed partial class LlmTacticsPlanner
    {
        internal DuelMoveReport StickReport => moveReport;
        internal void BeginStickFixture(LlmTacticsSettings config)
        {
            ClearWindowClock();
            active = true;
            settings = config;
            settingsError = settings.Validate();
            Check(settingsError == null && settings.MoveBackend != null, "Missing test backend");
            StartWarmup(0);
        }

        internal void ReadFixture(int step, DuelFighter player, DuelFighter demon)
        {
            if (turns.Count > 0)
                Check(turns.Peek().Row.Ticket.Completion.Wait(3000), "Fixture queue timeout");
            Tick(Time.realtimeSinceStartupAsDouble, step, player, demon);
        }
    }
}
#endif
