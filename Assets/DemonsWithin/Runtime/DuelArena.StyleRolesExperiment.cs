#if UNITY_EDITOR
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifyStyleRoles(string folder)
        {
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position - playerSpawn.position, Vector3.up).normalized;
            using var rows = new StreamWriter(Path.Combine(folder, "roles.csv"));
            rows.WriteLine("style,gap,move,delay,clip,first,last,hits,guarded,damage,pressure,ready");
            try
            {
                VerifyPractice(folder);
                VerifyRoleChoices(folder, center, axis);
                TestReplyWindows();
                VerifyContinuousChoices(folder);
                VerifyContinuousChoices(folder, "pursuit");
                VerifyContinuousChoices(folder, "noRush");
                VerifyContinuousChoices(folder, "wide");
                foreach (float gap in new[] {1.6f, 2.4f, 3.2f, 3.6f, 4f, 4.4f, 4.8f})
                foreach (string response in new[] {"idle", "guard", "back", "left", "right"})
                for (int delay = 0; delay <= (response is "idle" or "guard" ? 0 : 10); delay += 2)
                for (int style = 0; style < 4; style++)
                    Measure(style, gap, response, delay);
            }
            finally
            {
                opponent.ExperimentIntent = null;
                opponent.LegacyGroundRotation = opponent.PursuitOnly = opponent.DisableRush = opponent.WideRush = false;
            }

            void Measure(int style, float gap, string response, int delay)
            {
                StartReplay(1215);
                roundCounted = true;
                player.ResetFighter(center - axis * (.5f * gap), Quaternion.LookRotation(axis));
                demon.ResetFighter(center + axis * (.5f * gap), Quaternion.LookRotation(-axis));
                Physics.SyncTransforms();
                int hits = 0, blocked = 0, first = -1, last = -1;
                float peak = 0;
                string clip = null;
                for (int t = 0; t < 210; t++)
                {
                    opponent.ExperimentIntent = t == 0
                        ? new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: style)
                        : new OpponentIntent(DuelTacticMove.Guard);
                    var direction = response switch {
                        "back" => -axis, "right" => Vector3.Cross(Vector3.up, axis),
                        "left" => Vector3.Cross(axis, Vector3.up), _ => Vector3.zero };
                    var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                    filmRightHit = StrikeResult.None;
                    RunCommand(new Command { block = response == "guard",
                        movement = combatStep < delay ? Vector2.zero :
                            new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, front), direction), Vector3.Dot(front, direction)) });
                    if (t == 0) clip = demon.Move?.name;
                    if (filmRightHit == StrikeResult.Hit) hits++;
                    if (filmRightHit == StrikeResult.Guarded) blocked++;
                    if (filmRightHit != StrikeResult.None)
                    {
                        if (first < 0) first = combatStep;
                        last = combatStep;
                    }
                    peak = Mathf.Max(peak, player.Posture);
                    if (demon.Phase != FighterPhase.Guard) continue;
                    Check(clip != null && first > 0, $"Invalid style {style}/{gap}");
                    rows.WriteLine(System.FormattableString.Invariant($"{style},{gap:F1},{response},{delay},{clip},{first},{last},{hits},{blocked},{player.MaxHealth-player.Health},{peak:F1},{combatStep}"));
                    return;
                }
                Check(false, $"No recovery {style}/{gap}");
            }
        }

        private static void TestReplyWindows()
        {
            var replies = new DuelMissReplies();
            replies.Begin(1, 1);
            replies.Tick(1, 2, true, false, .02f);
            Check(replies.Samples == 0, "Same-step attack counted");
            replies.Tick(2, 1, false, true, .02f);
            Check(!replies.Pending && replies.Samples == 0, "Interrupted answer counted");
            for (int i = 0; i < 2; i++)
            {
                replies.Begin(10, 1);
                for (int tick = 1; tick <= 8; tick++)
                    replies.Tick(10 + tick, 1, true, false, .02f);
            }
            Check(replies.Read == DuelMissReplies.Pattern.Wait, "Already active attack counted as new");
            replies.Tick(19, 3, false, false, 16.1f);
            Check(replies.Samples == 0, "Expired read survived");
            for (int i = 0; i < 2; i++)
            {
                replies.Begin(20, 2);
                replies.Tick(21, 3, true, false, .02f);
            }
            Check(replies.Read == DuelMissReplies.Pattern.Rush, "Early replies not recognized");
            replies.SpendRead();
            Check(replies.Read == DuelMissReplies.Pattern.Unknown, "Read used twice");
        }

        internal void VerifyContinuousChoices(string folder, string variant = "live")
        {
            using var trace = new StreamWriter(Path.Combine(folder, variant + "-reads.csv"));
            trace.WriteLine("script,seed,read,step,gap,source,candidate,inRange,fistRange,nextAction");
            using var log = new StreamWriter(Path.Combine(folder, variant + ".csv"));
            opponent.PursuitOnly = variant == "pursuit";
            opponent.DisableRush = variant == "noRush";
            opponent.WideRush = variant == "wide";
            bool held = variant.StartsWith("held");
            bool compare = variant is "ae" or "af";
            opponent.MissReplies.IgnoreContradiction = variant == "ae";
            opponent.PriorRush = variant is "prior" or "held-prior";
            log.WriteLine("script,seed,legacy,step,attacks,adjusted,guard,side,back,recovery,rush,misses,windows,dealt,taken,closest,reads,confirmed");
            opponent.ExperimentIntent = null;
            foreach (string script in compare ? new[] { "stepOut", "stepBait", "cycle", "switchBack", "lateCycle", "parryFist", "parryOnce" } :
                held ? new[] { "slowRush", "lateBait" } :
                new[] { "guard", "strafe", "retreat", "rush", "wait", "switch", "circleReply", "stepOut", "stepBait" })
            for (int seed = 0; seed < 8; seed++)
            foreach (bool legacy in variant == "live" ? new[] { true, false } : new[] { false })
            {
                StartReplay((held ? 1531 : 1315) + seed);
                opponent.LegacyGroundRotation = legacy;
                opponent.ToggleAdaptation();
                roundCounted = true;
                player.SelectStyle(0);
                int seen = -1, tell = -100, due = -1, misses = 0, answers = 0, attacks = 0;
                int guardCount = 0, side = 0, back = 0, recovery = 0, rush = 0;
                float closest = float.PositiveInfinity;
                int reads = 0, confirmed = 0;
                string first = null;
                int formed = -1;
                opponent.ReplyTrace = line => first ??= line;
                void CloseRead(string action)
                {
                    if (formed >= 0)
                        trace.WriteLine($"{script},{seed},{reads},{formed},{first ?? ",,,,"},{action}");
                    first = null;
                    formed = -1;
                }
                bool expectSecond = false;
                int parryAt = -1, parries = 0;
                for (int tick = 0; tick < (compare ? 2400 : 1400) && !Finished; tick++)
                {
                    var away = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).normalized;
                    var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                    int age = combatStep - tell;
                    bool evade = age >= seed % 4 && age < 17 + seed % 3;
                    bool answer = due >= 0 && combatStep >= due;
                    float gap = Vector3.Distance(player.transform.position, demon.transform.position);
                    closest = Mathf.Min(gap, closest);
                    var dir = script switch {
                        "guard" => Vector3.zero,
                        "strafe" or "circleReply" => Vector3.Cross(Vector3.up, away) * (seed % 2 == 0 ? 1 : -1),
                        "slowRush" or "lateBait" => due >= 0 ? Vector3.zero : age < 21 + seed ? away :
                            gap < 2.15f ? away * .75f : gap > 2.65f ? -away : Vector3.zero,
                        "stepOut" or "stepBait" or "parryFist" or "parryOnce" => due >= 0 ? Vector3.zero : age < 25 ? away :
                            gap < 2.05f ? away * .75f : gap > 2.5f ? -away : Vector3.zero,
                        "cycle" or "switchBack" or "lateCycle" => due >= 0 ? Vector3.zero : age < 22 + seed ? away :
                            gap < 1.95f + .05f * seed ? away * .75f : gap > 2.5f + .05f * seed ? -away : Vector3.zero,
                        "retreat" => (combatStep + 4 * seed) % 40 < 14 ? away : Vector3.zero,
                        _ => due < 0 && evade ? away : gap > 2.1f && due < 0 ? -away : Vector3.zero
                    };
                    if (answer) due = -1;
                    filmRightHit = StrikeResult.None;
                    var previous = opponent.MissReplies.Read;
                    RunCommand(new Command { block = script == "guard",
                        movement = new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, front), dir), Vector3.Dot(front, dir)),
                        press = combatStep == parryAt ? DuelAction.Parry : answer ? DuelAction.Quick : DuelAction.None });
                    if (previous != DuelMissReplies.Pattern.Rush && opponent.MissReplies.Read == DuelMissReplies.Pattern.Rush)
                    {
                        reads++;
                        formed = combatStep;
                    }
                    if (demon.ActionVersion != seen && demon.Move != null)
                    {
                        seen = demon.ActionVersion;
                        tell = combatStep;
                        // React to the visible clip only, including ordinary fists.
                        if (demon.Move.name == "Lucy_Fist05_1_Root" &&
                            (script == "parryFist" || script == "parryOnce" && parries == 0))
                            parryAt = combatStep + 4 + seed % 4;
                        attacks++;
                        if (first != null) CloseRead(opponent.LastChoice.Tactic.ToString());
                        if (expectSecond && demon.Move.name == "Lucy_Fist05_2_Root" && demon.ComboLength == 2)
                            confirmed++;
                        expectSecond = opponent.LastChoice.Tactic == OpponentTactic.ExpectRush;
                        switch (opponent.LastChoice.Tactic)
                        {
                            case OpponentTactic.PressureGuard: guardCount++; break;
                            case OpponentTactic.CoverSide: side++; break;
                            case OpponentTactic.CatchRetreat: back++; break;
                            case OpponentTactic.FastOpening: recovery++; break;
                            case OpponentTactic.ExpectRush: rush++; break;
                        }
                    }
                    if (opponent.MissReplies.Read != DuelMissReplies.Pattern.Rush) CloseRead("changed");
                    if (filmRightHit == StrikeResult.Parried)
                    {
                        parries++;
                        due = combatStep + 9;
                    }
                    if (filmRightHit != StrikeResult.Miss) continue;
                    misses++;
                    if (opponent.MissReplies.Pending) answers++;
                    if (player.CanAct && script is ("cycle" or "switchBack" or "lateCycle"))
                    {
                        bool bait = script == "cycle" ? answers % 3 == 0 :
                            script == "lateCycle" ? answers % 4 == 0 : answers == 3;
                        due = combatStep + (bait ? 10 + seed : seed % 7);
                    }
                    else if (player.CanAct && held)
                        due = combatStep + (script == "lateBait" && answers > 3 ? 11 : 3 + seed % 5);
                    else if (player.CanAct && script is ("rush" or "wait" or "switch" or "circleReply" or "stepOut" or "stepBait" or "parryFist" or "parryOnce"))
                        due = combatStep + (script == "wait" || script == "switch" && tick >= 700 ||
                            script == "stepBait" && misses > 2 ? 10 : seed % 6);
                }
                CloseRead("end");
                if (compare)
                    File.WriteAllText(Path.Combine(folder, $"{variant}-{script}-{seed}.json"),
                        recording.CaptureExperiment(combatStep, true, opponent.Model.EligibleCount));
                opponent.ReplyTrace = null;
                int adjusted = guardCount + side + back + recovery + rush;
                Check(!legacy || adjusted == 0, "New role in baseline");
                log.WriteLine(System.FormattableString.Invariant($"{script},{seed},{legacy},{combatStep},{attacks},{adjusted},{guardCount},{side},{back},{recovery},{rush},{misses},{answers},{player.MaxHealth-player.Health},{demon.MaxHealth-demon.Health},{closest:F3},{reads},{confirmed}"));
            }
            opponent.LegacyGroundRotation = opponent.PursuitOnly = opponent.DisableRush = opponent.WideRush = false;
            opponent.PriorRush = false;
            opponent.MissReplies.IgnoreContradiction = false;
        }

        private void VerifyRoleChoices(string folder, Vector3 center, Vector3 axis)
        {
            using var log = new StreamWriter(Path.Combine(folder, "choices.csv"));
            log.WriteLine("scenario,adaptive,style,reason,first,second,reply,baseRange");
            foreach (bool adaptive in new[] { false, true })
            foreach (string scenario in new[] { "idle", "guard", "guardLow", "left", "right", "back", "broken", "rush" })
            {
                StartReplay(1215);
                roundCounted = true;
                if (adaptive) opponent.ToggleAdaptation();
                if (scenario == "rush")
                {
                    for (int n = 0; n < 2; n++)
                    {
                        Place(2.8f);
                        opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.FastStrike, action: DuelAction.Quick);
                        RunCommand(default);
                        opponent.ExperimentIntent = default(OpponentIntent);
                        for (int t = 0; t < 50 && !opponent.MissReplies.Pending; t++) RunCommand(default);
                        RunCommand(new Command { press = DuelAction.Quick });
                    }
                    Check((opponent.MissReplies.Read == DuelMissReplies.Pattern.Rush) == adaptive, "Miss evidence");
                }
                Place(1.1f);
                opponent.ExperimentIntent = default(OpponentIntent);
                var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                var dir = scenario switch { "back" => -axis, "left" => Vector3.Cross(axis, Vector3.up),
                    "right" => Vector3.Cross(Vector3.up, axis), _ => Vector3.zero };
                var input = new Command { block = scenario is "guard" or "guardLow",
                    movement = new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, front), dir), Vector3.Dot(front, dir)) };
                for (int i = 0; i < 3; i++) RunCommand(input);
                if (scenario == "broken") player.AddPosturePressure(player.CurrentMaxPosture);
                if (scenario == "guard") player.AddPosturePressure(player.CurrentMaxPosture - 22f);
                opponent.ExperimentIntent = null;
                opponent.PrepareGroundTrial();
                RunCommand(input);
                string first = demon.Move?.name;
                var reason = opponent.LastChoice.Tactic;
                string second = null;
                for (int t = 0; t < 40; t++)
                {
                    RunCommand(default);
                    if (demon.Move != null && demon.Move.name != first) { second = demon.Move.name; break; }
                }
                log.WriteLine($"{scenario},{adaptive},{demon.Style?.Name},{reason},{first},{second},{opponent.MissReplies.Read},{demon.Loadout.Styles[0].Ground.Reach}");
            }

            void Place(float gap)
            {
                player.ResetFighter(center - axis * (gap * .5f), Quaternion.LookRotation(axis));
                demon.ResetFighter(center + axis * (gap * .5f), Quaternion.LookRotation(-axis));
                Physics.SyncTransforms();
                bufferedAction = DuelAction.None;
                hitStopRemaining = 0;
                SetImpactPause(false);
            }
        }
    }
}
#endif
