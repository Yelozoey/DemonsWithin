#if UNITY_EDITOR_WIN
using System;
using System.IO;
using System.Threading;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelOpponent
    {
        internal float VisibleRetreat => retreatPressure;
    }

    public sealed partial class DuelArena
    {
        // Real model and real combat clock. No wait for an individual answer,
        // scripted bot intents, renderer, build or normal player report folder.
        internal void VerifyLiveMovement(string folder, bool animate = false, bool replay = false,
            bool guardStudy = false, bool defenseStudy = false, bool compare = false)
        {
            float recordedGap = 0f;
            var sample = replay ? ReadMovementSample(Environment.GetEnvironmentVariable("DEMONS_DWM_SAMPLE"), folder,
                out recordedGap) : null;
            var left = animate ? player.GetComponent<FighterPresentation>() : null;
            var right = animate ? demon.GetComponent<FighterPresentation>() : null;
            Check(!animate || left != null && right != null, "Missing presentation");
            var local = DuelEditorInference.Load();
            const string r10 = "215903520198e9187673e913037f0f16893181a7941a928fd3a3ff9eaddfe9bf";
            Check(local?.Available == true && local.choice == "DuelEcho-1217-R10" &&
                local.adapterSha256 == r10 && local.Adapter != null, "Select the verified R10 in the editor");
            string prior = DuelEditorInference.Live;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var config = new LlmTacticsSettings { endpoint = "http://127.0.0.1:11439/v1/chat/completions" };
            try
            {
                DuelEditorInference.Trial = local;
                config.ApplyEditorWeights();
                Check(config.MoveBackend == DuelDesktopBackend.Instance && config.MoveBackend.Prepare(config),
                    "Native prewarm not available");
                Check(SpinWait.SpinUntil(() => !config.MoveBackend.Warming, 240000) && config.MoveBackend.Ready,
                    "R10 worker unavailable " + DuelEditorInference.Live);
                Debug.Log($"[P0] Prewarm {watch.ElapsedMilliseconds} ms, {prior} -> {DuelEditorInference.Live}");
                if (compare)
                {
                    // Use the same verified worker. Reset the arena, memory and
                    // report directory for every duel. Reverse order on set two.
                    PlaySet(Path.Combine(folder, "previous85"), true, false);
                    PlaySet(Path.Combine(folder, "current85"), false, false);
                    PlaySet(Path.Combine(folder, "current90"), false, true);
                    PlaySet(Path.Combine(folder, "previous90"), true, true);
                }
                else PlaySet(folder, Environment.GetEnvironmentVariable("DEMONS_PREVIOUS_DEFENSE") == "1", defenseStudy);
            }
            finally
            {
                inspectStarts = null;
                opponent.PreviousDefense = false;
                StartReplay(1214);
                DuelEditorInference.TrialReports = null;
                DuelEditorInference.Trial = null;
                DuelNativeInference.Close();
            }

            void PlaySet(string output, bool legacy, bool practice)
            {
                Directory.CreateDirectory(output);
                using var file = new StreamWriter(Path.Combine(output, "live.csv"));
                file.WriteLine("script,ticks,steps,ms,starts,enemy,attacks,answers,valid,inTime,applied,executed,damage,taken");
                using var log = new StreamWriter(Path.Combine(output, "live-steps.csv"));
                log.WriteLine("script,tick,step,ms,gap,phase,target,intent,plan,actor,x,y,gait,vx,vy,starts,hp,enemy,presenting,clip,phaseAnim,stride,wants,px,py,pgait,press,guard,pvx,pvy,requested,wait,threat,candidate,canReach,closeForStyle,retreatFor,dodgeVersion,pStrike,perfect,defenseSource,seenFrom,recognized,localAttack");
                using var cues = new StreamWriter(Path.Combine(output, "live-cues.csv"));
                cues.WriteLine("script,trigger,first,second,third,pose,expected,committed,applied,actual,contact,choice,plan,reserved,outcome,result,answer,answerPlan,answerContact,answerResult,scheduled");
                opponent.PreviousDefense = legacy;
                Debug.Log($"[Pro] R10 previous={legacy}, defense={practice}");
                var scripts = sample != null ? new[] { ("sample", recordedGap, sample.Length - 1) } : practice ? new[] {
                    ("still", 5.6f, 615), ("away", 2.28f, 421), ("patient", 2.45f, 415),
                    ("three", 1.42f, 611), ("weave", 2.13f, 609), ("mix", 1.66f, 601),
                    ("break", 1.38f, 598), ("thrust", 1.46f, 580), ("heavy", 1.84f, 634),
                    ("offset", 1.75f, 586), ("punish", 2.10f, 616), ("stop", 1.46f, 566)
                } : guardStudy ? new[] {
                    ("holdBeat", 1.65f, 590), ("holdThrust", 1.65f, 590), ("holdWait", 1.65f, 590),
                    ("holdEarly", 1.65f, 590), ("holdShift", 1.65f, 590), ("holdWide", 2.85f, 590)
                } : new[] {
                    ("quiet", 3.60f, 260), ("withdraw", 2.16f, 680), ("orbit", 3.02f, 680),
                    ("straight", 5.18f, 540), ("switch", 2.55f, 720), ("guard", 2.65f, 600),
                    ("pressure", 1.4f, 540), ("wide", 5.82f, 580), ("walkBack", 5.45f, 560),
                    ("brace", 5.18f, 610), ("bait", 5.45f, 620), ("reverse", 6.20f, 620)
                };
                if (guardStudy && Environment.GetEnvironmentVariable("DEMONS_GUARD_VARIATION") == "1")
                    scripts = new[] {
                        ("hold140", 1.95f, 570), ("hold160", 1.95f, 570), ("hold200", 1.95f, 570),
                        ("holdFeint", 2.30f, 570), ("holdSwitch", 2.30f, 570), ("holdMixed", 2.30f, 570)
                    };
                if (practice && !compare && Environment.GetEnvironmentVariable("DEMONS_DEFENSE_CASE") is { Length: > 0 } single)
                {
                    scripts = Array.FindAll(scripts, spec => spec.Item1 == single);
                    Check(scripts.Length == 1, "Unknown defense case " + single);
                }
                foreach (var spec in scripts)
                {
                    var (script, gap, limit) = spec;
                    int style = script switch { "offset" => 3, "weave" => 2, "punish" => 1, _ => 0 };
                    PlaceDefense(gap, style);
                    DuelEditorInference.TrialReports = Path.Combine(output, script);
                    opponent.UseStickFixture(config);
                    var tactics = opponent.Tactics;
                    int starts = 0, ticks = 0, previous = -1, actualRoot = 0;
                    // Preserve identity even if this same step's impact changes
                    // the action to Stagger. No callback supplies any input.
                    int dodgeVersion = 0;
                    string localAttack = null;
                    inspectStarts = (_, old) =>
                    {
                        dodgeVersion = demon.Phase == FighterPhase.Dodge && !demon.IsSliding
                            ? demon.ActionVersion : 0;
                        localAttack = old != demon.ActionVersion && demon.Move != null &&
                            opponent.LastChoice.PlanId == 0 ? opponent.LastChoice.PlanTactic : null;
                    };
                    if (animate)
                    {
                        left.StepAnimation(Time.fixedDeltaTime);
                        right.StepAnimation(Time.fixedDeltaTime);
                    }
                    bool moved = false;
                    float dt = Time.fixedDeltaTime;
                    watch.Restart();
                    while ((sample == null ? ticks : combatStep) < limit && !Finished)
                    {
                        double free = ticks * 1000d * dt - watch.Elapsed.TotalMilliseconds;
                        if (free > 1d) Thread.Sleep((int)free);
                        tactics.Tick(Time.realtimeSinceStartupAsDouble, combatStep, player, demon);
                        int before = combatStep;
                        Check(ticks <= limit * 2 + 100, "Combat clock stalled");
                        var command = sample != null ? FromSample(sample[before + 1], before != previous) :
                            practice && (script is "still" or "away") && ticks < 22 ? new Command { block = true } :
                            practice ? InitiativeScript(script, ticks, Vector3.ProjectOnPlane(
                                player.transform.position - demon.transform.position, Vector3.up).magnitude) :
                            EntryScript(script, ticks);
                        ticks++;
                        previous = before;
                        filmLeftHit = filmRightHit = StrikeResult.None;
                        RunCommand(command);
                        if (combatStep == before) continue;
                        if (animate)
                        {
                            left.StepAnimation(dt);
                            right.StepAnimation(dt);
                            if (demon.UsedStride) actualRoot++;
                        }
                        if (demon.WantsMovement && !moved) starts++;
                        moved = demon.WantsMovement;
                        Vector3 aim = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up);
                        var v = demon.ActualVelocity;
                        float x = Vector3.Dot(v, Vector3.Cross(Vector3.up, aim.normalized));
                        float y = Vector3.Dot(v, aim.normalized);
                        var stick = opponent.Thumb.Current;
                        float px = Vector3.Dot(player.ActualVelocity, Vector3.Cross(Vector3.up, -aim.normalized));
                        float py = Vector3.Dot(player.ActualVelocity, -aim.normalized);
                        log.WriteLine(FormattableString.Invariant($"{script},{ticks},{combatStep},{watch.ElapsedMilliseconds},{aim.magnitude:F3},{demon.Phase},{player.Phase},{opponent.LiveTree.Intent},{tactics.ActivePlanId},{opponent.CurrentBehavior.planId},{stick.Axis.x:F4},{stick.Axis.y:F4},{demon.Gait},{x:F3},{y:F3},{starts},{player.Health},{demon.Health},{animate},{right?.PlayingClip?.name},{right?.ObservedLocomotion},{demon.UsedStride},{demon.WantsMovement},{command.movement.x:F3},{command.movement.y:F3},{player.Gait},{command.press},{command.block},{px:F3},{py:F3},{demon.RequestedSpeed:F3},{opponent.LiveTree.Wait:F3},{opponent.LiveTree.Threat},{opponent.LiveTree.Candidate},{opponent.LiveTree.InRange},{opponent.ClosingForStyle},{opponent.VisibleRetreat:F3},{dodgeVersion},{filmLeftHit},{demon.PerfectDodge},{opponent.DefenseSource},{opponent.Perception.Start},{opponent.Perception.Recognized},{localAttack}"));
                    }
                    inspectStarts = null;
                    watch.Stop();
                    tactics.Stop("Duel finished", combatStep);
                    Check(SpinWait.SpinUntil(() => !DuelMoveReport.Saving, 45000), "Report drain timeout");
                    var report = tactics.CompletedMoves;
                    Check(report != null && report.Tallied && report.moves.Count > 0, "Missing report " + script);
                    int players = report.moves.FindAll(row => row.attack && row.player).Count;
                    int bots = report.moves.FindAll(row => row.attack && !row.player).Count;
                    string summary = $"{script},{ticks},{combatStep},{watch.ElapsedMilliseconds},{starts},{bots},{players},{report.complete},{report.valid},{report.inTime},{report.adopted},{report.executed},{player.MaxHealth-player.Health},{demon.MaxHealth-demon.Health}";
                    file.WriteLine(summary);
                    foreach (var w in opponent.Mirror.Cadence.Events())
                        cues.WriteLine($"{script},{w.trigger},{w.first},{w.second},{w.third},{w.pose},{w.expected},{w.committed},{w.applied},{w.actual},{w.contact},{w.choice},{w.plan},{w.reserved},{w.outcome},{w.result},{w.answer},{w.answerPlan},{w.answerContact},{w.answerResult},{w.scheduled}");
                    cues.Flush();
                    log.Flush();
                    file.Flush();
                    Debug.Log("[P0] " + summary);
                    Check(!animate || starts == 0 || actualRoot > 0, "Missing animated steps in " + script);
                    Check(players == report.playerAttacks && bots == report.demonAttacks &&
                        report.moves.TrueForAll(r => r.answer?.weights == r10 &&
                            r.answer.backend.StartsWith("llama.cpp/") && r.answer.complete && r.selection != null),
                        script + " missing, mixed or incomplete answer");
                    Check(script != "quiet" || bots == 0 && players == 0 && report.moves.TrueForAll(r =>
                        Array.TrueForAll(r.options, o => o.tactic is "observe_only" or "keep_space")), "Unprovoked attack");
                    if (practice && (script is "still" or "patient" or "away"))
                        Check(players == 0 && bots == (!legacy && script == "still" ? 1 : 0), "Probe " + script);
                }
            }
        }

        private Command EntryScript(string script, int t)
        {
            var line = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up);
            float gap = line.magnitude;
            bool left = t / 150 % 2 == 0;
            int cycle = t % 94;
            walkHeld = true;
            switch (script)
            {
                case "hold140" or "hold160" or "hold200" or "holdFeint" or "holdSwitch" or "holdMixed":
                    // A separate, less regular rhythm. Change the starting gap,
                    // time spent in guard, release delay and the later opener.
                    int turn = t < 113 ? 0 : t < 204 ? 1 : t < 319 ? 2 : t < 414 ? 3 : t < 508 ? 4 : 5;
                    int local = t - (turn switch { 0 => 0, 1 => 113, 2 => 204, 3 => 319, 4 => 414, _ => 508 });
                    int guard = turn % 2 == 0 ? 28 : 37;
                    int delay = script switch { "hold140" => 7, "hold200" => 10, "holdMixed" => turn % 2 == 0 ? 4 : 10, _ => 8 };
                    var hit = turn != 3 ? DuelAction.Delayed : script switch {
                        "holdFeint" => DuelAction.None, "holdSwitch" => DuelAction.Thrust, _ => DuelAction.Delayed
                    };
                    return new Command { block = local < guard, press = local == guard + delay + 1 ? hit : DuelAction.None,
                        movement = local < guard - 4 || local >= 78 ?
                            RelativeStep(0f, Mathf.Clamp((gap - 1.88f) * 1.5f, -.65f, .8f)) : default };
                case "holdBeat" or "holdThrust" or "holdWait" or "holdEarly" or "holdShift" or "holdWide":
                    // Same first two demonstrations, then vary one aspect. All
                    // changes are commands to the player. No injected memories
                    // or teleports, and no access to the opponent's response.
                    int round = t < 92 ? 0 : t < 212 ? 1 : t < 306 ? 2 : t < 416 ? 3 : t < 532 ? 4 : 5;
                    int age = t - (round switch { 0 => 0, 1 => 92, 2 => 212, 3 => 306, 4 => 416, _ => 532 });
                    bool change = round == 2;
                    float radius = script == "holdWide" ? 2.85f : 1.65f;
                    int strike = change && script == "holdEarly" ? 38 : 43;
                    var opener = change && script == "holdThrust" ? DuelAction.Thrust :
                        change && script == "holdWait" ? DuelAction.None : DuelAction.Delayed;
                    var steer = age < 26 || age >= 75 ? RelativeStep(0f, Mathf.Clamp((gap - radius) * 1.6f, -.75f, 1f)) :
                        change && script == "holdShift" && age >= 33 && age < 43 ? RelativeStep(1f, 0f) : default;
                    return new Command { block = age < 33, press = age == strike ? opener : DuelAction.None,
                        movement = steer };
                case "wide":
                case "reverse":
                    walkHeld = false;
                    float x = (script == "reverse" && cycle > 60 ? -1f : 1f) * (left ? -.74f : .74f);
                    return new Command { press = cycle == 18 ? DuelAction.Quick : DuelAction.None,
                        movement = cycle > 25 ? RelativeStep(x, Mathf.Clamp((gap - 3.4f) * .5f, -.40f, .40f)) : default };
                case "walkBack":
                    return new Command { press = cycle == 24 ? DuelAction.Quick : DuelAction.None,
                        movement = cycle >= 33 && gap <= 3.8f ? RelativeStep(0f, -.62f) : default };
                case "brace":
                    return new Command { block = cycle < 32 || cycle >= 53,
                        press = cycle == 42 ? DuelAction.Quick : DuelAction.None,
                        movement = cycle >= 53 ? RelativeStep(0f, -.30f) : default };
                case "bait":
                    return new Command { press = cycle is 20 or 65 ? DuelAction.Quick : DuelAction.None,
                        movement = cycle is >= 30 and < 58 ? RelativeStep(0f, -.81f) : default,
                        block = cycle is >= 58 and < 65 };
                case "quiet":
                    return new Command { block = t is >= 120 and < 160,
                        movement = t < 100 || t > 195 ? RelativeStep(left ? 1f : -1f) : default };
                case "withdraw":
                    return new Command { movement = gap < 3.2f && cycle < 42 ? RelativeStep(0f, -.86f) :
                        gap > 3.6f ? RelativeStep(0f, .72f) : default,
                        press = cycle == 25 ? DuelAction.Quick : DuelAction.None };
                case "orbit":
                    return new Command { movement = RelativeStep(left ? .82f : -.82f,
                        Mathf.Clamp((gap - 2.65f) * .5f, -.55f, .55f)),
                        press = cycle == 41 ? DuelAction.Quick : DuelAction.None };
                case "straight":
                    walkHeld = false;
                    return new Command { movement = t > 36 && gap < 4.8f ? RelativeStep(0f, -.65f) : default,
                        press = cycle == 30 ? DuelAction.Quick : DuelAction.None };
                case "guard":
                    return new Command { block = cycle < 32,
                        press = cycle == 42 ? DuelAction.Delayed : DuelAction.None,
                        movement = cycle >= 70 && gap < 2.6f ? RelativeStep(0f, -.76f) : default };
                case "switch":
                    if (cycle == 0) player.SelectStyle(t / 188 % 4);
                    return new Command { movement = RelativeStep(cycle < 27 ? (left ? .7f : -.7f) : 0f,
                        Mathf.Clamp(gap - (t < 376 ? 1.7f : 2.8f), -.8f, .8f)),
                        press = cycle is 34 or 50 ? DuelAction.Quick : DuelAction.None };
                default:
                    walkHeld = false;
                    return new Command { movement = gap > 1.36f ? RelativeStep(0f, .7f) : default,
                        press = cycle is 8 or 23 or 38 ? DuelAction.Quick : DuelAction.None };
            }
        }
    }
}
#endif
