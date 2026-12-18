#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private DuelMoveHistory profileCheck;

        private static void VerifyGuardAfterLoss()
        {
            const float dt = .02f;
            static DuelMoveReport Trial(out DuelMoveReport.Row old, out DuelMoveReport.Row current)
            {
                var report = new DuelMoveReport();
                old = new DuelMoveReport.Row {
                    id = 1, player = true, attack = true, asset = "kick", segment = 2, step = 10,
                    actorVersion = 31, impacts = 2, firstImpact = 30, secondImpact = 46,
                    firstResult = "Dodged", secondResult = "Hit", secondDamage = 6
                };
                report.Add(old, default);
                old.openingNumber = 1;
                current = new DuelMoveReport.Row {
                    id = 2, player = true, attack = true, asset = "kick", segment = 2, step = 1010,
                    actorVersion = 92, defenseVersion = 92, defenseSeen = 1021, postureAtDefense = .4f,
                    usedAt = 1021, used = LlmTacticsPlanner.CoverString
                };
                report.Add(current, default);
                current.openingNumber = 5;
                return report;
            }

            var report = Trial(out var prior, out var now);
            Check(!report.ContinueGuard(92,1029,dt,out _), "Loss caused an early guard");
            report.Contact(1030,true,92,StrikeResult.Guarded,1,92);
            Check(!report.ContinueGuard(92,1030,dt,out _) && !report.ContinueGuard(93,1031,dt,out _),
                "Contact or action version was not checked");
            for (int step = 1031; step <= 1046; ++step)
                Check(report.ContinueGuard(92,step,dt,out var evidence) && evidence == 46, "Guard duration");
            Check(now.repeatGuardSource == 1 && now.repeatGuardFrom == 1031 && now.repeatGuardLast == 1046 &&
                now.expectedGap == 0 && now.guardReadFrom == 0 && !report.ContinueGuard(92,1047,dt,out _),
                "Single example leaked into prediction or outlasted its evidence");

            report = Trial(out prior, out now);
            prior.firstResult = "Guarded";
            report.Contact(1030,true,92,StrikeResult.Guarded,1,92);
            Check(report.ContinueGuard(92,1031,dt,out _) && !report.ContinueGuard(92,1033,dt,out _),
                "A released guard must not restart");
            report.Contact(1034,true,92,StrikeResult.Guarded,1,92);
            Check(!report.ContinueGuard(92,1035,dt,out _), "Guard after contact");
            for (int i = 0; i < 14; ++i)
            {
                report = Trial(out prior, out now);
                report.Contact(1030,true,92,i == 0 ? StrikeResult.Dodged : StrikeResult.Guarded,0,92);
                switch (i)
                {
                    case 1: prior.segment = 1; break;
                    case 2: prior.asset = "punch"; break;
                    case 3: prior.impacts = 1; break;
                    case 4: prior.secondDamage = 0; break;
                    case 5: prior.secondResult = "Guarded"; break;
                    case 6: prior.firstResult = "Hit"; break;
                    case 7: prior.openingNumber = now.openingNumber; break;
                    case 8: now.postureAtDefense = .72f; break;
                    case 9: now.usedAt = 0; break;
                    case 10: now.used = LlmTacticsPlanner.LeaveString; break;
                    case 11: prior.firstImpact += 4; break;
                    case 12: now.step += 201; now.firstImpact += 201; now.usedAt = now.defenseSeen += 201; break;
                    case 13: prior.secondImpact += 3; break;
                }
                Check(!report.ContinueGuard(92,now.firstImpact + 1,dt,out _) && now.repeatGuardSource == 0,
                    "Unsupported follow-up guard " + i);
            }
            Debug.Log("Duel QA: learned guard after a real second-hit loss, duration and exclusions passed");
        }

        private static void VerifyImpulseHistory()
        {
            VerifyGuardAfterLoss();
            var report = new DuelMoveReport();
            const float dt = .02f;
            DuelMoveReport.Row Open(int at)
            {
                var row = new DuelMoveReport.Row { id = report.moves.Count + 1, player = true,
                    attack = true, step = at, actorVersion = at, asset = "rotation", segment = 2 };
                DuelMoveReport.AttachHistory(row, report.SeenImpacts("rotation", 2, at, 0, dt));
                report.Add(row,default);
                row.openingNumber = row.id;
                return row;
            }
            void Strike(int at, StrikeResult outcome)
            {
                int v = report.moves[^1].actorVersion;
                report.Contact(at,true,v,outcome,outcome == StrikeResult.Hit ? 6 : 0,v);
            }

            var first = Open(10);
            Strike(30, StrikeResult.Dodged);
            Strike(46, StrikeResult.Hit);
            Check(!report.SeenImpacts("rotation",2,80,0,dt).Learned &&
                first.firstResult == "Dodged" && first.secondResult == "Hit", "One move counted twice");
            var second = Open(110);
            Strike(130,StrikeResult.Guarded);
            Strike(146,StrikeResult.Guarded);
            Check(!report.SeenImpacts("rotation",2,146,0,dt).Learned, "Contemporary impact");
            Check(!report.SeenImpacts("rotation",1,150,0,dt).Learned &&
                !report.SeenImpacts("other",2,150,0,dt).Learned &&
                !report.SeenImpacts("rotation",2,150,11,dt).Learned &&
                !report.SeenImpacts("rotation",2,1300,0,dt).Learned, "Stale impact");
            second.openingNumber = 1;
            Check(!report.SeenImpacts("rotation",2,150,0,dt).Learned, "One opener counted twice");
            second.openingNumber = 2;
            second.secondImpact = 142;
            Check(!report.SeenImpacts("rotation",2,150,0,dt).Learned, "Different rhythm");
            second.secondImpact = 146;
            var third = Open(210);
            Check(third.priorImpact == 1 && third.latestImpact == 2 && third.expectedGap == 16, "Missing rhythm");
            Check(!report.ContinueGuard(210,229,dt,out _), "Pre-contact extension");
            Strike(230,StrikeResult.Guarded);
            Check(!report.ContinueGuard(210,230,dt,out _) && !report.ContinueGuard(211,231,dt,out _),
                "Early or stale guard");
            Check(report.ContinueGuard(210,231,dt,out var proof) && proof==146 &&
                report.ContinueGuard(210,246,dt,out _) && !report.ContinueGuard(210,249,dt,out _),
                "Learned guard horizon");
            Strike(246,StrikeResult.Guarded);
            Check(!report.ContinueGuard(210,247,dt,out _), "Guard after second impact");
            var fourth = Open(310);
            Strike(330,StrikeResult.Dodged);
            Check(!report.ContinueGuard(310,331,dt,out _), "Guard created from dodge");
            Check(!report.SeenImpacts("rotation",2,420,0,dt).Learned, "A single contact should break the pattern");
            var probe = new DuelMoveReport.Row { id=5, usedAt=310, used="bait_step", baitMetres=1.04f };
            report.moves.Add(probe);
            report.BaitReply(5, 315, 2, 123);
            report.BaitReply(5, 316, 1, 999);
            report.Contact(322,true,123,StrikeResult.Guarded,2,123);
            report.Update(5,322,"bait_outcome","Guarded","bait_step","with_defense");
            report.Contact(337,true,123,StrikeResult.Hit,6,124);
            report.Contact(346,true,124,StrikeResult.Hit,50,124);
            Check(probe.baitReplyContacts==2 && probe.baitReplySegment==2 && probe.baitReplyLoss==8 &&
                probe.baitReplyLast=="Hit" && probe.Note.Contains("续到第 2 招") && probe.Note.Contains("承伤 8 点"),
                "Backstep response lost later hit or counted a different swing");
            Debug.Log("Duel QA: contact timing, independent examples, wrong segment and interrupted guard passed");
        }

        private static void VerifyStringDepth()
        {
            var depth = new DuelMirror.StringDepth();
            Check(depth.Limit == 1, "Unexpected initial depth");
            depth.Begin();
            depth.Continue(2);
            depth.End(false);
            Check(depth.Limit == 2, "Missing actual continuation");
            for (int i = 0; i < 4; ++i)
            {
                depth.Begin();
                Check(depth.Limit == 2, "Unfinished opener counted as stop");
                depth.End(true);
                Check(depth.Limit == 2, "Interrupted opener counted as stop");
            }
            depth.Begin();
            depth.End(false);
            Check(depth.Limit == 1, "A completed single must revise the estimate");
            depth = default;
            depth.Begin();
            depth.Continue(2);
            depth.Continue(3);
            depth.End(true);
            Check(depth.Limit == 3, "Actual third start ignored");
            depth.Begin();
            depth.Continue(2);
            depth.End(false);
            Check(depth.Limit == 2, "A string should have only one weight");
            Debug.Log("Duel QA: pending, interrupted and completed string depths passed");
        }

        private static void VerifySwitchEvidence()
        {
            for (int period = 1; period <= 5; ++period)
            {
                var h = new DuelMoveHistory();
                for (int i = 0; i < period * 3; ++i)
                {
                    h.NoteForm(i / period % 4, 50 * (i + 1));
                    Check(h.SwitchExamples == 0 && h.SwitchFact == null && h.SwitchComparison == null, "Premature change claim");
                }
                h.NoteForm(3, 900);
                var p = DuelPlayerPortrait.Describe(h);
                Check(p.switchExamples == 3 && p.switchPeriod == period && p.lastStreak == 1 &&
                    p.observation.Contains(h.SwitchFact) && Array.IndexOf(p.statements, h.SwitchRead) >= 0,
                    "Last opener lost the earlier pattern");
                for (int j = 1; j < period; ++j)
                {
                    Check(h.SwitchComparison == $"这轮比之前少{period-j}次。", "Wrong streak difference");
                    h.NoteForm(3, 900 + j);
                }
                Check(h.SwitchExamples == 3 && h.FormStreak == period &&
                    h.SwitchComparison == "这轮与之前一样长。", "Used future switch");
                h.NoteForm(3, 980);
                Check(h.SwitchExamples == 0 && h.SwitchRead == null && h.SwitchComparison == null, "Changed pattern retained");
                h.NoteForm(0, 1000);
                Check(h.SwitchExamples == 0, "Old change count used through a different run");
            }
            Debug.Log("Duel QA: five change intervals, unfinished last runs and broken patterns passed");
        }

        private static void VerifyCopyMemory()
        {
            VerifySwitchEvidence();
            VerifyStringDepth();
            VerifyImpulseHistory();
            VerifyInterruptedPair();
            VerifyPairBeat();
            var d = new DuelMoveReport();
            d.moves.Add(new DuelMoveReport.Row { id = 1, step = 5, player = true,
                usedAt = 15, used = LlmTacticsPlanner.PairEcho });
            d.moves.Add(new DuelMoveReport.Row { id = 2, step = 15, attack = true, originPlan = 1,
                resolvedAt = 25, damage = 12 });
            d.moves.Add(new DuelMoveReport.Row { id = 3, step = 32, attack = true, parentPlan = 1,
                resolvedAt = 45 });
            Check(d.RecentCopies(45, 0, 500) == null, "Same-tick result leaked");
            Check(d.RecentCopies(46, 0, 500) == "我刚模仿一次，最近一次打中了。", "Each strike counted as a copy");
            Check(d.RecentCopies(46, 26, 500) == null, "Old follow-up leaked across style switch");
            Check(d.RecentCopies(46, 10, 500) == null, "Old decision attributed to new style");
            Check(d.RecentCopies(46, 5, 500) == "我刚模仿一次，最近一次打中了。", "Current decision lost on style switch");
            d.moves.Add(new DuelMoveReport.Row { id = 4, step = 60, player = true, usedAt = 70,
                used = "mirror_opener" });
            Check(d.RecentCopies(74, 0, 500) == "我刚模仿一次，最近一次打中了。", "Unstarted order counted");
            d.moves.Add(new DuelMoveReport.Row { id = 5, step = 80, attack = true, originPlan = 4,
                resolvedAt = 87, strike = "Guarded" });
            Check(d.RecentCopies(89, 0, 500) == "我已连续模仿至少两次，最近一次没打中。", "Blocked copy treated as damage");
            Check(d.RecentCopies(89, 50, 500) == "我刚模仿一次，最近一次没打中。", "New style inherited old streak");
            Check(d.RecentCopies(590, 0, 500) == null, "Expired memory");
            var ranges = new DuelMoveHistory();
            for (int j = 1; j <= 6; ++j) ranges.RecordRange(j, j <= 3 ? 1.2f : 2.7f);
            Check(ranges.RangeChange == 0, "Overlapping observations");
            ranges.RecordRange(7, 2.4f);
            Check(ranges.RangeChange == 3, "Exact range boundary counted as far");
            ranges.RecordRange(8, 2.3f);
            Check(ranges.RangeChange == 0, "Two of four is not a new habit");
            var close = new DuelMoveHistory();
            for (int j = 1; j <= 7; ++j) close.RecordRange(j, j <= 3 ? 2.6f : 1.1f);
            Check(close.RangeChange == -4, "Moving to close range missed");
        }

        private static void VerifyPairBeat()
        {
            var still = DuelOpponent.KeepBeatMotion(false, UnityEngine.Vector2.left, DuelGait.Run);
            var continuing = DuelOpponent.KeepBeatMotion(true, UnityEngine.Vector2.right * 2, DuelGait.Walk);
            Check(still.Movement == UnityEngine.Vector2.zero && !still.Guard && !still.IsAttack &&
                continuing.Movement == UnityEngine.Vector2.right && continuing.Gait == DuelGait.Walk &&
                !continuing.Guard && continuing.PlanId == 0, "Waiting triggered a new stride or consumed the plan");
            var d = new DuelMoveReport();
            var opener = new DuelMoveReport.Row {
                id = 1, step = 200, appliedAt = 215, player = true, attack = true, segment = 1, strike = "Hit",
                resolvedAt = 220, selection = new DuelMoveReport.Option { tactic = LlmTacticsPlanner.PairEcho }
            };
            d.moves.Add(opener);
            bool Wait(int t) => d.WaitForPairBeat(1, 200, 60, 100, 145, t, .02f);
            Check(!Wait(239) && Wait(240) && Wait(256) && !Wait(261), "Predicted beat escaped its short window");
            Check(opener.pairExampleEnd == 145 && opener.pairWaitFrom == 240 && opener.pairWaitLast == 256,
                "Wait trace was not tied to a historical example");
            Check(!d.WaitForPairBeat(1, 200, 60, 200, 245, 256, .02f), "Read the current second strike");
            Check(!d.WaitForPairBeat(1, 200, 0, 100, 145, 256, .02f), "One pair triggered a wait");
            opener.strike = "Miss";
            Check(!Wait(256), "Predicted a follow-up after the first strike missed");
            opener.strike = "Hit";
            opener.resolvedAt = 251;
            Check(!Wait(251) && Wait(252), "Used a contact before the next tick");
            opener.usedAt = 253;
            Check(!Wait(254), "Waited after the model action had already begun");
        }

        private static void VerifyInterruptedPair()
        {
            // The player shows a two-part sequence. An attempted imitation is
            // interrupted by the second contact, not by a queued command.
            var d = new DuelMoveReport();
            d.History.Openers = 1;
            d.History.RecordRange(10, 2.7f);
            d.Add(new DuelMoveReport.Row { id = 1, step = 10, player = true, attack = true, segment = 1,
                asset = "first", usedAt = 50, used = LlmTacticsPlanner.PairEcho }, default);
            d.Add(new DuelMoveReport.Row { id = 2, step = 45, player = true, attack = true,
                segment = 2, asset = "second", actorVersion = 23 }, default);
            d.Add(new DuelMoveReport.Row { id = 3, step = 50, attack = true,
                segment = 1, asset = "first", actorVersion = 33 },
                new DuelBehaviorExecution { step = 50, planId = 1 });
            int Read(int tick, int since = 0) => d.InterruptedPair(tick, since, 700, "first", "second", out _, out _);
            Check(Read(60) == 0, "Unresolved copy was treated as interrupted");
            d.Contact(60, true, 23, StrikeResult.Hit, 9, 23);
            d.Contact(60, false, 33, StrikeResult.None, 0, 34);
            Check(Read(60) == 0 && Read(61) == 3, "Interruption crossed the frame boundary");
            d.moves[2].resolvedAt = 50;
            Check(Read(50) == 0 && Read(51) == 3, "Same-step cancel lost after the tick ended");
            d.moves[2].resolvedAt = 60;
            Check(Read(61, 15) == 0 && d.InterruptedPair(61, 0, 700, "first", "other", out _, out _) == 0,
                "Interruption transferred to another sequence");
            d.moves[2].interruptedBy = 0;
            Check(Read(61) == 0, "An unexplained cancel counted as an incoming hit");
            d.moves[2].interruptedBy = 2;
            d.moves.Add(new DuelMoveReport.Row { id = 4, step = 96, attack = true, segment = 1,
                asset = "other", damage = 7, resolvedAt = 99 });
            d.History.RecordRange(150, 2.55f);
            Check(Read(151) == 3 && Read(751) == 0, "Other probe erased evidence or expired data survived");
            d.History.RecordRange(220, 1.2f);
            Check(Read(221) == 0, "Far interruption leaked into close range");
            d.History.OpeningCentimetres[2] = 271;
            Check(Read(221) == 3, "Two related examples should still refer to the failed copy");
            d.History.RecordRange(282, 2.70f);
            Check(Read(283) == 0, "Third new opportunity must allow a fresh test");
            d.moves.Add(new DuelMoveReport.Row { id = 5, step = 286, player = true, usedAt = 302,
                used = LlmTacticsPlanner.PairEcho });
            d.moves.Add(new DuelMoveReport.Row { id = 6, step = 302, attack = true, segment = 1, asset = "first",
                strike = "Hit", damage = 6, resolvedAt = 312, originPlan = 5, openingNumber = 4 });
            Check(Read(313) == 0, "New success was ignored");
            d.moves.RemoveRange(4, 2);
            d.moves.Add(new DuelMoveReport.Row { id = 5, step = 286, player = true, usedAt = 302,
                used = LlmTacticsPlanner.PairEcho });
            d.moves.Add(new DuelMoveReport.Row { id = 6, step = 295, player = true, attack = true, segment = 2,
                asset = "second", openingNumber = 4 });
            d.moves.Add(new DuelMoveReport.Row { id = 7, step = 302, attack = true, segment = 1, asset = "first",
                strike = "Interrupted", interruptedBy = 6, resolvedAt = 312, originPlan = 5, openingNumber = 4 });
            for (int j = 0; j < 4; ++j) d.History.RecordRange(350 + j * 50, 2.5f);
            Check(d.InterruptedPair(510, 0, 700, "first", "second", out int prior, out _) == 7 && prior == 3,
                "Two independent interruptions should retain both sources");
            d.moves.Add(new DuelMoveReport.Row { id = 8, step = 510, player = true, usedAt = 530,
                used = "punish_recovery", pairBreak = 7, priorBreak = 3 });
            var win = new DuelMoveReport.Row { id = 9, step = 530, attack = true, segment = 1, asset = "counter",
                strike = "Hit", damage = 17, resolvedAt = 540, originPlan = 8, openingNumber = 8 };
            d.moves.Add(win);
            Check(d.InterruptedPair(540, 0, 700, "first", "second", out _, out int proof) == 7 && proof == 0,
                "Counter reward arrived before contact was public");
            d.History.RecordRange(580, 2.7f);
            d.History.RecordRange(630, 2.7f);
            Check(d.InterruptedPair(631, 0, 700, "first", "second", out prior, out proof) == 7 && prior == 3 && proof == 9,
                "Successful change did not preserve the two independent observations");
            win.damage = 0;
            Check(Read(631) == 0, "Counter without damage refreshed a stale pattern");
            win.damage = 17;
            d.moves[7].priorBreak = 2;
            Check(Read(631) == 0, "Unrelated counter was used to retain a pattern");
            d.moves[7].priorBreak = 3;
            Check(Read(1241) == 0, "A counter remained effective indefinitely");
            d.History.GroundStops++;
            Check(Read(632) == 0, "Deliberately ending the string should release its old advice");
            d.History.GroundStops--;
            d.moves[6].openingNumber = d.moves[5].openingNumber = 1;
            Check(Read(512) == 0, "Two attempts in the same exchange extended memory");
            d.moves[6].openingNumber = d.moves[5].openingNumber = 4;
            d.History.RecordRange(550, 2.67f);
            d.History.RecordRange(630, 2.55f);
            Check(Read(640) == 0, "Repeated interruptions lasted beyond five new exchanges");
        }

        internal void VerifyOpportunityProfile(string folder)
        {
            VerifyCopyMemory();
            using var output = new StreamWriter(Path.Combine(folder, "profile-opportunities.csv"));
            output.WriteLine("form,scenario,openers,chains,lifts,opportunities,airStarts,dives,canLink,stops,links,interrupts,examples,strideLength,prefixes,pass");
            int good = 0, total = 0;
            try
            {
                for (int form = 0; form < 4; ++form)
                foreach (string name in new[] { "stop", "pair", "branch", "three", "guard", "miss", "hit_first",
                    "hit_pair", "air", "slam", "air_guard", "air_miss", "swap_side", "changed_end" })
                {
                    PlaceDefense(1.18f, form);
                    var h = profileCheck = new DuelMoveHistory();
                    bool blocked = name is "guard" or "air_guard";
                    bool struck = name is "hit_first" or "hit_pair";
                    float gap = name is "miss" or "air_miss" ? 5.5f : 1.18f;
                    for (int n = 0; n < 3; ++n)
                    {
                        string end = name switch {
                            "air" or "air_guard" or "air_miss" => "land",
                            "slam" => "dive",
                            "pair" or "hit_pair" or "swap_side" => "pair",
                            "branch" or "three" => name,
                            "changed_end" when n == 1 => "pair",
                            _ => "stop"
                        };
                        int sign = name == "swap_side" && n == 1 ? 1 : -1;
                        TeachSequence(form, end, sign, true, 13, 20 + n, gap, blocked, struck);
                    }
                    var p = DuelPlayerPortrait.Describe(h);
                    var examples = opponent.Mirror.Sequences.Examples();
                    int prefixes = Array.FindAll(examples, e => e.end == "interrupted").Length;
                    bool ok = p.openers == 3 && p.statements.Length >= 2 &&
                        p.groundChances == p.groundFollows + p.groundStops &&
                        p.liftChances == recording.Launches.Opportunities &&
                        p.pursuits == recording.Launches.FirstStarted &&
                        p.pursuits <= p.liftChances && p.dives <= p.pursuits;
                    ok &= name switch {
                        "stop" => p.groundStops == 3 && p.strideExamples == 3 && p.strideLength == 1,
                        "pair" or "branch" => p.groundFollows == 3 && p.strideLength == 2,
                        "three" => p.groundFollows == 3 && p.strideLength == 3 && p.threeOrMore == 3,
                        "guard" or "miss" => p.groundChances == 0 && p.twoOrMore == 0,
                        "hit_first" => p.groundInterrupted == 3 && p.groundStops == 0 && examples.Length == 0,
                        "hit_pair" => p.groundFollows == 3 && p.strideLength == 2 && prefixes == 3,
                        "air" or "slam" => p.liftChances == 3 && p.pursuits == 3 && p.dives == (name == "slam" ? 3 : 0),
                        "air_guard" or "air_miss" => p.launches == 3 && p.liftChances == 0 && p.groundStops == 0,
                        "swap_side" or "changed_end" => p.strideExamples == 0 && opponent.Mirror.Sequences.Learned == null,
                        _ => false
                    };
                    output.WriteLine($"{form},{name},{p.openers},{p.twoOrMore},{p.launches},{p.liftChances},{p.pursuits},{p.dives},{p.groundChances},{p.groundStops},{p.groundFollows},{p.groundInterrupted},{p.strideExamples},{p.strideLength},{prefixes},{ok}");
                    if (ok) good++;
                    total++;
                }
            }
            finally
            {
                profileCheck = null;
                opponent.ExperimentIntent = null;
                walkHeld = false;
                StartReplay(1214);
            }
            Debug.Log($"Duel QA: profile opportunities {good}/{total}");
            Check(good == total, "Inspect profile-opportunities.csv");
        }
    }
}
#endif
