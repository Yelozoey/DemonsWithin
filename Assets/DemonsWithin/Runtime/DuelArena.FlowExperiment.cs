#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private void PlaceFlow(float gap)
        {
            StartReplay(1512);
            roundCounted = true;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position - playerSpawn.position, Vector3.up).normalized;
            var mid = (playerSpawn.position + demonSpawn.position) * .5f;
            player.ResetFighter(mid - axis * gap * .5f, Quaternion.LookRotation(axis));
            demon.ResetFighter(mid + axis * gap * .5f, Quaternion.LookRotation(-axis));
            Physics.SyncTransforms();
        }

        internal void VerifyFlow(string folder)
        {
            var rows = new List<string> { "style,gap,delay,mode,presses,starts,hits,dodges,airEnd,events" };
            float dt = Time.fixedDeltaTime;
            int launched = 0, complete = 0;
            for (int style = 0; style < 4; ++style)
            foreach (float gap in new[] { 1.2f, 1.75f, 2.1f })
            foreach (int delay in new[] { -12, 1, 12, 21 })
            foreach (string mode in new[] { "dummy", "react", "steer" })
            {
                PlaceFlow(gap);
                opponent.LegacyInitiative = false;
                opponent.ToggleAdaptation();
                player.SelectStyle(style);
                int starts = 0, hits = 0, presses = 0, dodges = 0, end = -1, lastHit = -1;
                int length = style == 0 ? 4 : 3;
                string events = "";
                for (int tick = 0; tick < 350 && !Finished; tick++)
                {
                    opponent.ExperimentIntent = mode == "dummy" || hits == 0 ? new OpponentIntent() : null;
                    var press = tick == 0 ? DuelAction.AirOpener : DuelAction.None;
                    if (presses < length && presses == starts && hitStopRemaining <= 0 && (delay < 0
                        ? player.Move != null && player.ActionTimeRemaining <= -delay * dt
                        : player.AirWindow > 0 && player.AirWindow <= .501f - (delay - 1) * dt))
                        press = DuelAction.Quick;
                    if (press != DuelAction.None) presses++;
                    int pv = player.ActionVersion, dv = demon.ActionVersion, hp = demon.Health;
                    RunCommand(new Command { press = press, movement = mode == "steer" && hits > 0 ? Vector2.right : Vector2.zero });
                    if (player.ActionVersion != pv && player.Move != null)
                    {
                        starts++;
                        events += $" s{combatStep}:{player.Move.name}";
                    }
                    if (demon.ActionVersion != dv && demon.Phase == FighterPhase.Dodge) dodges++;
                    if (hp > demon.Health && lastHit != player.ActionVersion)
                    {
                        hits++;
                        lastHit = player.ActionVersion;
                        events += $" h{combatStep}";
                    }
                    if (tick > 60 && !demon.IsAirborne && !player.IsAirborne) { end = combatStep; break; }
                }
                rows.Add($"{style},{gap},{delay},{mode},{presses},{starts},{hits},{dodges},{end},{events}");
                if (events.Contains(" h") && gap < 2f) launched++;
                if (gap < 2f && hits == length && starts == length && end > 0) complete++;
            }
            opponent.ExperimentIntent = null;
            File.WriteAllLines(Path.Combine(folder, "air.csv"), rows);
            CheckMotion(folder);
            DuelExperiment.Check(complete == 96 && launched == 96, $"Completed {complete} / {launched} close launches");
        }

        private void CheckLanding(System.Action<string, bool, string> check)
        {
            float dt = Time.fixedDeltaTime;
            foreach (bool wall in new[] { false, true })
            foreach (string type in new[] { "jump", "dive", "drop" })
            {
                PlaceFlow(4);
                var floor = demon.transform.position;
                var front = demon.transform.forward;
                var controller = demon.GetComponent<CharacterController>();
                controller.Move(Vector3.down * .5f);
                floor = demon.transform.position;
                GameObject obstacle = null;
                if (wall)
                {
                    obstacle = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    obstacle.transform.SetPositionAndRotation(floor - front * .55f + Vector3.up * 2,
                        Quaternion.LookRotation(front));
                    obstacle.transform.localScale = new Vector3(5, 5, .2f);
                }
                int events = 0;
                float contactY = -1f;
                void Land(Vector3 point, Vector3 direction) { events++; contactY = point.y - floor.y; }
                player.AirDiveLanded += Land;
                player.Step(demon, Vector2.zero, DuelAction.None, false, dt);
                if (type == "drop") player.ReceiveStrike(StrikeResult.Hit, 0, liftSpeed: 3f);
                else player.Step(demon, Vector2.zero, type == "jump" ? DuelAction.Jump : DuelAction.AirOpener,
                    false, dt, playerControlled: true);
                // An unopposed launch no longer grants a combo window. Dive from actual flight.
                for (int i = 0; i < 70 && !player.IsAirborne; i++)
                    player.Step(demon, Vector2.zero, DuelAction.None, false, dt);
                bool launched = player.IsAirborne;
                player.PlaceForPerformance(floor + Vector3.up * 3.7f, Quaternion.LookRotation(-front));
                Physics.SyncTransforms();
                int landed = -1;
                for (int i = 0; i < 180 && player.IsAirborne; i++)
                {
                    player.Step(demon, Vector2.zero, i == 0 && type == "dive" ? DuelAction.AirDive : DuelAction.None,
                        false, dt, playerControlled: true);
                    if (!player.IsAirborne) landed = i;
                }
                player.AirDiveLanded -= Land;
                if (obstacle != null) { obstacle.SetActive(false); Destroy(obstacle); }
                var offset = player.transform.position - floor;
                float gap = Vector3.ProjectOnPlane(offset, Vector3.up).magnitude;
                check(type + (wall ? "-wall" : ""), launched && landed > 0 && Mathf.Abs(offset.y) < .14f &&
                    gap > .52f && (type != "dive" || events == 1 && Mathf.Abs(contactY) < .14f),
                    $"step={landed} gap={gap:F2} height={offset.y:F2} impact={contactY:F2} events={events}");
            }
        }

        private void CheckLaunchContact(System.Action<string, bool, string> check)
        {
            float dt = Time.fixedDeltaTime;
            foreach (bool bot in new[] { false, true })
            for (int style = 0; style < 4; style++)
            foreach (string test in new[] { "hit", "lateHit", "block", "lateBlock", "guardBreak", "miss",
                "outside", "outsideBlock" })
            {
                bool outside = test is "outside" or "outsideBlock";
                bool late = outside || test is "lateBlock" or "lateHit";
                bool guard = test is "lateBlock" or "block" or "guardBreak" or "outsideBlock";
                PlaceFlow(late || test == "miss" ? 4f : 1.45f);
                var source = bot ? demon : player;
                var target = bot ? player : demon;
                var view = source.GetComponent<FighterPresentation>();
                source.SelectStyle(style);
                if (test == "guardBreak") target.AddPosturePressure(target.CurrentMaxPosture - .1f);
                filmLeftHit = filmRightHit = StrikeResult.None;
                int contact = -1, fall = -1, land = -1, attacks = 0;
                bool carried = false, lifted = false, window = false, moved = false;
                bool rose = false, broken = false, paired = false;
                float startY = 0, extra = 0;
                StrikeResult first = StrikeResult.None;
                for (int tick = 0; tick < 150; tick++)
                {
                    // At 1.35 m the old ground-sized box hit empty space after takeoff.
                    // Check that edge and a genuine late overlap on each side of the match.
                    if (late && !moved && source.IsAirborne)
                    {
                        var pos = source.transform.position + source.transform.forward * (outside ? 1.35f : .86f);
                        pos.y = target.transform.position.y;
                        target.PlaceForPerformance(pos, target.transform.rotation);
                        Physics.SyncTransforms();
                        moved = true;
                    }
                    opponent.ExperimentIntent = bot && tick == 0
                        ? new OpponentIntent(DuelTacticMove.AirChain, action: DuelAction.AirOpener, styleIndex: style)
                        : !bot && guard ? new OpponentIntent(DuelTacticMove.Guard) : new OpponentIntent();
                    int version = source.ActionVersion;
                    RunCommand(new Command { block = bot && guard, press = !bot && tick == 0 ? DuelAction.AirOpener :
                        !bot && guard && tick == 6 ? DuelAction.Quick : DuelAction.None });
                    view.SampleFlow(dt);
                    if (version != source.ActionVersion && source.Move != null) attacks++;
                    rose |= source.IsAirborne;
                    broken |= target.IsPostureBroken;
                    paired |= source.IsAirborne && source.CarryingAirTarget && target.CarriedByHit &&
                        target.Phase == FighterPhase.Stagger && target.ReactionClip == target.Loadout.Air.Hit;
                    lifted |= target.IsAirborne;
                    carried |= target.CarriedByHit;
                    window |= source.AirWindow > 0f;
                    if (first == StrikeResult.None)
                    {
                        first = bot ? filmRightHit : filmLeftHit;
                        if (first == StrikeResult.None) continue;
                        contact = tick;
                        startY = source.transform.position.y;
                    }
                    if (guard) extra = Mathf.Max(extra, source.transform.position.y - startY);
                    if (fall < 0 && view.PlayingClip == source.Loadout.Air.FallLoop) fall = tick - contact;
                    if (land < 0 && !source.IsAirborne && (rose || guard)) land = tick - contact;
                }
                bool ok = attacks == 1 && contact >= 0 && land >= 0 && source.CanAct && !source.IsAirborne &&
                    !target.IsAirborne && broken == (test == "guardBreak") && (!late || moved);
                if (outside)
                    ok &= first == StrikeResult.Miss && !lifted && !carried && !window;
                else if (guard)
                    ok &= first == StrikeResult.Guarded && !lifted && !carried && !window && extra < .05f &&
                        (late ? fall >= 0 && fall * dt <= .12f && land > 0 && land * dt <= .4f : !rose && land == 0);
                else if (test == "miss")
                    ok &= first == StrikeResult.Miss && !lifted && !carried && !window;
                else
                    ok &= first == StrikeResult.Hit && paired && window;
                check($"launch-{(bot ? "bot" : "player")}-{style}-{test}", ok,
                    $"result={first} attacks={attacks} lifted={lifted} paired={paired} broken={broken} window={window} rise={extra:F3} fall={fall} land={land}");
            }
            opponent.ExperimentIntent = null;
        }

        private void CheckCamera(System.Action<string, bool, string> check)
        {
            PlaceFlow(3f);
            Vector3 start = player.transform.position;
            Pose steady = rig.SampleFlow(16f / 9, .02f, true);
            float shake = 0;
            for (int tick = 0; tick < 90; tick++)
            {
                float sign = (tick & 1) == 0 ? 1 : -1;
                player.PlaceForPerformance(start + (player.transform.right * .085f + Vector3.up * .055f) * sign,
                    player.transform.rotation);
                var sampled = rig.SampleFlow(16f / 9, .02f, false);
                shake = Mathf.Max(shake, Vector3.Distance(steady.position, sampled.position));
            }
            check("camera-root-noise", shake < .02f, $"maxTravel={shake:F4}");
            foreach (float aspect in new[] { 16f / 9, 4f / 3, 21f / 9 })
            {
                PlaceFlow(3);
                var center = (player.transform.position + demon.transform.position) * .5f;
                var axis = player.transform.forward;
                float vertical = Mathf.Tan(rig.Settings.Locked * Mathf.Deg2Rad * .5f);
                float worst = 0, speed = 0;
                Vector3 prev = default;
                for (int i = 0; i <= 240; ++i)
                {
                    float u = i / 240f;
                    float lift = Mathf.Max(0, Mathf.Sin(4f * Mathf.PI * u)) * 3.6f;
                    float range = 5 * Mathf.Cos(2 * Mathf.PI * u);
                    var line = Quaternion.AngleAxis(240f * u, Vector3.up) * axis;
                    var a = center - line * range * .5f + Vector3.up * lift;
                    var b = center + line * range * .5f;
                    player.PlaceForPerformance(a, Quaternion.LookRotation(line));
                    demon.PlaceForPerformance(b, Quaternion.LookRotation(-line));
                    Pose pose = rig.SampleFlow(aspect, .02f, i == 0);
                    var heading = Vector3.ProjectOnPlane(pose.rotation * Vector3.forward, Vector3.up);
                    if (i > 0) speed = Mathf.Max(speed, Vector3.Angle(prev, heading) / .02f);
                    prev = heading;
                    foreach (var point in new[] { a, b, a + Vector3.up * 1.92f, b + Vector3.up * 1.92f })
                    {
                        var local = Quaternion.Inverse(pose.rotation) * (point - pose.position);
                        worst = Mathf.Max(worst, Mathf.Max(Mathf.Abs(local.x) / aspect, Mathf.Abs(local.y)) /
                            (vertical * Mathf.Max(.01f, local.z)));
                    }
                }
                check($"aspect={aspect:F2}", worst < 1 && speed < 150, $"extent={worst:F3} maxYaw={speed:F1}");
            }
        }

        private void CheckMotion(string folder)
        {
            var rows = new List<string>();
            int errors = 0;
            void Check(string label, bool ok, string detail)
            {
                if (!ok) errors++;
                rows.Add($"{label} {(ok ? "OK" : "FAIL")} {detail}");
            }
            float dt = Time.fixedDeltaTime;
            var view = demon.GetComponent<FighterPresentation>();
            foreach (string test in new[] { "circle", "guard", "threat" })
            {
                PlaceFlow(test == "threat" ? 1.45f : 3f);
                opponent.LegacyInitiative = false;
                opponent.ToggleAdaptation();
                int starts = 0, guards = 0, stops = 0, longest = 0, run = 0, evasions = 0;
                bool guardBefore = false;
                AnimationClip prev = null;
                for (int i = 0; i < 185; i++)
                {
                    Vector3 to = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up).normalized;
                    bool pulse = i % 14 < 11;
                    Vector2 command = test != "guard" && pulse ? Vector2.right : Vector2.zero;
                    var inputAction = test == "threat" && i == 26 ? DuelAction.Quick : DuelAction.None;
                    var intent = opponent.Decide(player, dt, i + 1);
                    int p = player.ActionVersion, d = demon.ActionVersion;
                    player.Step(demon, command, inputAction, test == "guard" && pulse, dt,
                        cameraForward: to, playerControlled: true, manualAttackSteering: true);
                    StepBot(demon, player, intent, dt);
                    opponent.Mirror.Observe(player, demon, p, d, i + 1, dt, opponent.LiveTree.Threat);
                    view.SampleFlow(dt);
                    if (view.PlayingClip != prev && view.PlayingClip != null)
                    {
                        if (view.PlayingClip.name.Contains("Start")) starts++;
                        if (view.PlayingClip.name.Contains("Stop") || view.PlayingClip.name.Contains("_End")) stops++;
                    }
                    prev = view.PlayingClip;
                    bool guarding = demon.Phase == FighterPhase.Guard;
                    if (guarding && !guardBefore) guards++;
                    guardBefore = guarding;
                    if (i > 26 && i < 55 && (guarding || demon.Phase == FighterPhase.Dodge)) evasions++;
                    run = demon.WantsMovement && demon.ActualVelocity.sqrMagnitude > .01f ? run + 1 : 0;
                    longest = Mathf.Max(longest, run);
                }
                Check(test, test == "guard" ? guards == 1 : test == "threat" ? evasions > 0 :
                    longest >= 150 && starts <= 1 && guards == 0, $"start={starts} stop={stops} guard={guards} longest={longest} defend={evasions}");
            }
            foreach (int angle in new[] { -166, -90, 90, 166 })
            {
                PlaceFlow(2);
                demon.Step(player, Vector2.zero, DuelAction.Quick, false, dt, playerControlled: true, lockAttackTarget: true);
                for (int i = 0; i < 120 && demon.Move != null; ++i) StepBot(demon, player, default, dt);
                demon.transform.Rotate(0, -angle, 0);
                var pos = demon.transform.position;
                string clip = "";
                for (int i = 0; i < 30; ++i)
                {
                    StepBot(demon, player, default, dt);
                    view.SampleFlow(dt);
                    if (demon.TurnMotion != null) clip = view.PlayingClip.name;
                }
                float error = Vector3.Angle(demon.transform.forward, Vector3.ProjectOnPlane(player.transform.position - pos, Vector3.up));
                string expected = $"Turn{(angle < 0 ? "L" : "R")}_{(Mathf.Abs(angle) > 135 ? 180 : 90)}";
                Check($"turn{angle}", clip.Contains(expected) && error < 2 && Vector3.Distance(pos, demon.transform.position) < .04f,
                    $"{clip} angleError={error:F2}");
            }
            foreach (int side in new[] { -1, 1 })
            {
                PlaceFlow(3f);
                var origin = demon.transform.position;
                var forward = demon.transform.forward;
                float passed = 0;
                bool played = false;
                for (int i = 0; i < 32; ++i)
                {
                    float yaw = side * Mathf.Lerp(112f, 68f, Mathf.Clamp01(i / 13f));
                    var line = Quaternion.AngleAxis(yaw, Vector3.up) * forward;
                    player.PlaceForPerformance(origin + line * 3, Quaternion.LookRotation(-line));
                    StepBot(demon, player, default, dt);
                    view.SampleFlow(dt);
                    played |= demon.TurnMotion != null && view.PlayingClip == demon.TurnMotion;
                    passed = Mathf.Max(passed, side * Vector3.SignedAngle(line, demon.transform.forward, Vector3.up));
                }
                Check($"moving-turn{side}", played && passed < .5f && Vector3.Angle(demon.transform.forward,
                    player.transform.position - origin) < 2, $"overshoot={passed:F2}");
            }
            CheckLanding(Check);
            CheckLaunchContact(Check);
            foreach (bool dummy in new[] { false, true })
            {
                PlaceFlow(1.45f);
                opponent.ExperimentIntent = new OpponentIntent();
                comboTraining = dummy;
                player.SelectStyle(0);
                int next = 0, startHp = demon.Health;
                bool carried = false;
                for (int i = 0; i < 240; ++i)
                {
                    DuelAction press = i == 0 ? DuelAction.AirOpener :
                        dummy && player.AirWindow > 0f ? DuelAction.Quick : DuelAction.None;
                    int version = player.ActionVersion;
                    RunCommand(new Command { press = press });
                    if (version != player.ActionVersion && player.Move != null) next++;
                    carried |= demon.CarriedByHit;
                }
                Check(dummy ? "training" : "release", carried && !player.IsAirborne && !demon.IsAirborne &&
                    !demon.CarriedByHit && (dummy ? next == 4 && startHp == demon.Health : next == 1),
                    $"steps={next} damage={startHp - demon.Health} trainingHits={trainingHits}");
                comboTraining = false;
                opponent.ExperimentIntent = null;
            }
            CheckCamera(Check);
            File.WriteAllLines(Path.Combine(folder, "motion.txt"), rows);
            DuelExperiment.Check(errors == 0, $"Flow checks failed: {errors}");
        }
    }
}
#endif
