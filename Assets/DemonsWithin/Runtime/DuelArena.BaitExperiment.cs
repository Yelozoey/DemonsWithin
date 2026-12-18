#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        // Deterministic selection for the editor only. No request and no simulated strike result.
        internal void SetBaitFixture(DuelImitation memory)
        {
            active = true;
            BindStyle(memory);
            plan = new Strategy { Goal = "read_style", Id = 1, Window = 1, Lesson = memory.Candidate,
                Branches = new[] { DuelTacticMove.Retreat, DuelTacticMove.FastStrike },
                Names = new[] { "bait_step", "punish_recovery" }, Expires = 3f };
        }

        // Exercise the same strategy owner as live per-move inference. No
        // worker, asynchronous ticket, player preference or report is created.
        internal void SingleProbeOnly()
        {
            plan.Names = new[] { "bait_step" };
            plan.Branches = new[] { DuelTacticMove.Retreat };
        }

        internal DuelMoveReport.Row SetProbeFixture(bool keepCounter = false, bool afterStep = false)
        {
            Check(moveReport == null && plan?.Id == 1 && !PerMove, "Unexpected active model");
            moveReport = new DuelMoveReport();
            for (int n = 0; n < 8; ++n) moveReport.History.NoteForm(n / 2, n+1);
            var row = new DuelMoveReport.Row
            {
                id = 1, appliedAt = 1, openingNumber = moveReport.History.Openers,
                selection = new DuelMoveReport.Option { label = afterStep ? ChangeReturn : ChangeProbe,
                    tactic = "bait_step", follow = afterStep ? RecoveryBranch : null }
            };
            moveReport.moves.Add(row);
            plan.LiveMove = true;
            if (!keepCounter && !afterStep) SingleProbeOnly();
            return row;
        }

        internal void RemoveProbeFixture() => moveReport = null;
        internal string ProbeTrial;
        internal Vector2 TrialHeading(int step, float delta, Vector2 side)
        {
            float elapsed = (step - baitStep) * delta;
            if (ProbeTrial == "arc" && elapsed >= .18f) return side * .80f + Vector2.down * .60f;
            if (ProbeTrial == "shallow") return side * .50f + Vector2.down * .8660254f;
            return Vector2.down;
        }

        internal static void VerifyProbeEligibility(DuelFighter player)
        {
            var t = new LlmTacticsPlanner();
            var profile = new DuelImitation();
            profile.Add(player.Style.Ground, 1, 0);
            profile.Add(player.Style.Ground, 2, 0);
            t.SetBaitFixture(profile);
            const float clear = float.PositiveInfinity;
            Check(!t.TryBait(player, .91f, clear), "Ordinary bait range changed");
            var row = t.SetProbeFixture();
            Check(!t.TryBait(player, .70f, clear) && !t.TryBait(player, 2.57f, clear) &&
                !t.TryBait(player, 1.1f, .15f) && t.TryBait(player, .91f, clear), "Incorrect timing or range");
            t.moveReport.History.NoteForm(0, 100);
            Check(!t.FreshProbe(t.plan) && !t.TryBait(player, 1.3f, clear),
                "Unexecuted retreat survived a newer opener");
            t.RemoveProbeFixture();
            t.SetBaitFixture(profile);
            row = t.SetProbeFixture();
            Check(t.TryBait(player,.91f,clear), "Probe unavailable");
            t.RecordStyleAction(1, 19, "bait_step", "");
            t.TravelledBack(1,19,.02f);
            t.Commit(1, 19, 0, "bait_step");
            t.TravelledBack(1,19,.02f);
            Check(t.OngoingProbe(20,.02f,1.8f) == 1 && t.OngoingProbe(20,.02f,3.61f) == 0,
                "A measured retreat did not carry or stop at range");
            t.plan = null;
            Check(t.OngoingProbe(20,.02f,1.8f) == 1 && t.OngoingProbe(21,.02f,1.8f) == 0,
                "Replacing a plan erased or restarted an ongoing step");
            t.TravelledBack(1,20,-.03f);
            t.TravelledBack(1,21,.04f);
            Check(row.baitSteps == 2 && Mathf.Abs(row.baitMetres-.06f) < .0001f, "False backstep travel");
            row.baitLastStep = 48;
            Check(t.OngoingProbe(49,.02f,1.8f) == 0, "Backstep extended past its time limit");
            t.EndBait(49, "no_response");
            t.SetBaitFixture(profile);
            t.plan.LiveMove = true;
            Check(!t.TryBait(player,1.35f,clear), "Repeated decision caused a second retreat");
            t.RemoveProbeFixture();
            Debug.Log("Duel QA: no duplicate retreat, time, range, measured motion and stale checks passed");
        }

        // The parent is an existing measured retreat, not a spare attack.
        // Test the model handoff separately from motion, reach and damage.
        internal static void VerifyCoveredProbe(DuelFighter player)
        {
            double now = Time.realtimeSinceStartupAsDouble;
            var memory = new DuelImitation();
            memory.Add(player.Style.Ground, 1, 0);
            memory.Add(player.Style.Ground, 2, 0);
            int checks = 0;
            foreach (string code in new[] { CoverString, LeaveString })
            foreach (string mode in new[] { "ok", "same", "old", "future", "different", "late",
                "guard_lost", "unseen", "earlier", "other", "raw", "second", "expired", "realtime",
                "no_step", "suffered", "post_hit", "wrong_move" })
            {
                var test = new LlmTacticsPlanner();
                test.SetBaitFixture(memory);
                var previous = test.plan;
                previous.Requested = mode == "old" ? now - 3.1 : now;
                previous.StartedActions.Add("bait_step");
                var retreat = test.SetProbeFixture(false, true);
                retreat.used = "bait_step";
                retreat.usedAt = mode == "same" ? 20 : 5;
                retreat.baitSteps = mode == "no_step" ? 0 : 14;
                retreat.baitMetres = .51f;
                retreat.baitReplyStep = retreat.baitWatchStep = 20;
                retreat.baitWatchVersion = 21;
                retreat.baitWatchSegment = 2;
                if (mode == "suffered") retreat.baitReplyLast = "Hit";
                var guard = new DuelMoveReport.Row {
                    id = 2, step = 20, receivedAt = mode == "future" ? 36 : 27,
                    player = mode != "other", attack = true, actorVersion = mode == "different" ? 20 : 21,
                    segment = mode == "wrong_move" ? 3 : 2, impacts = mode == "late" ? 1 : 0,
                    selection = new DuelMoveReport.Option { tactic = code }
                };
                test.moveReport.moves.Add(guard);
                var next = new Strategy {
                    Id = guard.id, Names = new[] { code }, Goal = "contain_pressure", Requested = now,
                    LiveMove = true, Origin = 20, Expires = 4
                };
                bool reserved = test.ReserveForDefense(next, guard, 35);
                ++checks;
                if (mode is "same" or "old" or "future" or "different" or "late" or "other" or "no_step"
                    or "suffered" or "wrong_move")
                {
                    Check(!reserved && next.BeforeCover == null && test.plan == previous, "Invalid cover: " + mode);
                    continue;
                }
                Check(reserved && next.BeforeCover == previous && test.plan == null, "No defense handoff");
                test.Activate(next, 35);
                if (mode == "guard_lost")
                {
                    test.EndPlan(35, "Replaced");
                    Check(retreat.baitCounterReason == "cover_not_started" && next.BeforeCover == null,
                        "Unstarted action retained a reply");
                    continue;
                }
                test.MarkVisibleDefense(2, mode == "unseen" ? 0 : 35, mode == "second" ? 22 : 21, 17,
                    mode == "raw" ? .12f : mode == "earlier" ? .31f : .22f, "string", false, .30f);
                if (mode == "post_hit") guard.impacts = 1;
                if (mode == "expired") test.fightTime = previous.Expires;
                test.Commit(2, 35, mode == "realtime" ? now + 3.1 : now + .25, code);
                Check(guard.used == code && guard.usedAt == 35 && next.BeforeCover == null, "Lost defensive order");
                if (mode != "ok")
                {
                    Check(guard.protectedProbe == 0 && test.plan == next && retreat.baitCounterReason != null &&
                        retreat.baitDefenses == 0, "Unproven continuation: " + mode);
                    continue;
                }
                Check(test.plan == previous && previous.Expires == 3f && previous.Requested == now &&
                    test.AppliedCount == 1 && guard.protectedProbe == 1 && retreat.baitDefenses == 1 &&
                    test.OwnsReturn && retreat.baitCounterAt == 0 && retreat.usedAt == 5 &&
                    retreat.used == "bait_step" && test.queuedPlan == null, "Duplicated or late return");
                test.fightTime = previous.Expires;
                test.ExpireStrategy(155);
                Check(test.plan == null && !test.OwnsReturn && retreat.baitCounterAt == 0,
                    "Cover extended a reply");
            }
            Debug.Log($"Duel QA: protected return {checks} handoff checks");
        }

        internal static void VerifyBaitRest(DuelFighter player)
        {
            var t = new LlmTacticsPlanner();
            var profile = new DuelImitation();
            profile.Add(player.Style.Ground, 1, 0);
            profile.Add(player.Style.Ground, 2, 0);
            t.SetBaitFixture(profile);
            void Result(string outcome)
            {
                t.baitId = ++t.requestId;
                t.EndBait(t.requestId, outcome);
            }
            Result("Guarded");
            Result("superseded");
            Check(t.BaitRest == 0, "Replacement counted as failure");
            Result("Miss");
            t.defendedDuringBait = true;
            Result("Miss");
            Check(t.lastBait == "MissWithDefense" && t.dryBaits == 1, "Mixed defense counted as spacing");
            t.defendedDuringBait = false;
            Result("Miss");
            Result("no_response");
            Check(t.BaitRest == 0, "Whiff did not break the streak");
            Result("Dodged");
            Check(t.BaitRest == 4.5f && !t.TryBait(player, 2f, float.PositiveInfinity), "Cooldown bypassed");
            var window = new Window();
            t.CaptureStyle(window, player);
            var offers = t.BuildGoals(window);
            Check(window.style.baitLast == "Dodged" && window.style.baitRestMs == 4500 &&
                offers[0].goal == "read_style" && System.Array.IndexOf(offers[0].branches, "bait_step") < 0,
                "Unusable bait offered");
            t.fightTime = 4.6f;
            t.SetBaitFixture(profile);
            Check(t.TryBait(player, 2f, float.PositiveInfinity), "Cooldown stuck");
            t.ClearWindowClock();
            Check(t.lastBait == null && t.baitId == 0 && t.BaitRest == 0, "Rematch retained outcomes");
        }
    }

    public sealed partial class DuelArena
    {
        // Separate an interrupted ordinary move from an already spent retry,
        // and an actual late hit from time since the opener. The fixed frame
        // schedule never looks at a model answer or a future contact.
        internal void VerifyLongPressure(string folder)
        {
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position-playerSpawn.position,Vector3.up).normalized;
            using var log = new StreamWriter(Path.Combine(folder,"long-pressure.csv"));
            log.WriteLine("form,gap,forced,mode,open,segments,firstHit,lastContact,firstLost,lastLost,opportunities,attempts,offered,used,source,lastWhenUsed,result,damage,after,dealt,received,late");
            int total=0, repeated=0, answered=0;
            try
            {
                foreach (int style in new[] { 1, 2, 3 })
                foreach (float gap in new[] { .89f, 1.14f, 1.50f })
                foreach (int forced in new[] { -1, 0, 98, 109, 116 })
                foreach (int mode in new[] { 0, 1, 2, 3 })
                {
                    StartReplay(121780);
                    roundCounted = true;
                    opponent.LegacyInitiative = false;
                    opponent.ImitationEnabled = true;
                    opponent.ToggleAdaptation();
                    opponent.TrialChainMode = mode;
                    Check(opponent.Mirror != null && opponent.Imitating && !opponent.IsLlmMode, "Wrong long pressure mode");
                    player.SelectStyle(style);
                    player.ResetFighter(center - axis*(gap*.5f), Quaternion.LookRotation(axis));
                    demon.ResetFighter(center + axis*(gap*.5f), Quaternion.LookRotation(-axis));
                    Physics.SyncTransforms();
                    int left=player.Health, right=demon.Health, first=0, maximum=0, firstHit=0, last=0;
                    int lost=0, firstLost=0, attempts=0, queued=-1, after=0, late=0, opportunities=0;
                    int begin=0, used=0, source=0, at=0, version=-1, damage=0;
                    bool second=false;
                    var verdict=StrikeResult.None;
                    for (int frame=0; frame<540 && combatStep<390 && !Finished; frame++)
                    {
                        var input=combatStep==0 ? DuelAction.Quick : DuelAction.None;
                        if (player.Move!=null && player.ComboLength<5 && queued!=player.ActionVersion &&
                            player.ActionFrame>=7)
                        {
                            input=DuelAction.Quick;
                            queued=player.ActionVersion;
                        }
                        bool scripted=forced>=0 && attempts==0 && combatStep is >= 4 and < 8 ||
                            forced>0 && !second && combatStep>=forced && combatStep<forced+4;
                        opponent.ExperimentIntent=scripted ?
                            new OpponentIntent(DuelTacticMove.DelayedStrike,action:DuelAction.Delayed) : null;
                        int old=combatStep, hp=player.Health, l=player.ActionVersion, r=demon.ActionVersion;
                        bool wasFree=demon.CanAct && !demon.IsAirborne && !player.IsAirborne;
                        filmLeftHit=filmRightHit=StrikeResult.None;
                        RunCommand(new Command { press=input });
                        if (combatStep==old) continue;
                        if (player.ActionVersion!=l && player.Move!=null)
                        {
                            if (first==0) first=combatStep;
                            maximum=Mathf.Max(maximum,player.ComboLength);
                        }
                        if (filmLeftHit is StrikeResult.Hit or StrikeResult.Guarded)
                        {
                            if (firstHit==0 && filmLeftHit==StrikeResult.Hit) firstHit=combatStep;
                            last=combatStep;
                            after=0;
                        }
                        bool started=demon.ActionVersion!=r && demon.Move!=null;
                        if (started)
                        {
                            attempts++;
                            if (forced>0 && old>=forced) second=true;
                            if (last>0 && combatStep>last && after==0) after=combatStep;
                            if (!opponent.Mirror.Engaged && demon.ComboLength==1) ++late;
                        }
                        if (opponent.TrialLost==combatStep)
                        {
                            Check(filmLeftHit==StrikeResult.Hit, "No physical interruption");
                            if (firstLost==0) firstLost=combatStep;
                            lost=combatStep;
                            ++opportunities;
                        }
                        if (opponent.TrialOffer==combatStep && begin==0) begin=combatStep;
                        if (opponent.TrialUsed==combatStep)
                        {
                            Check(used==0 && started && wasFree && !opponent.LiveTree.Threat &&
                                maximum>=2 && opponent.TrialLost==lost && lost>0 && last>=lost && combatStep>last &&
                                opponent.LiveTree.Distance<=1.95f && opponent.TrialOffer==combatStep,
                                "Illegal or duplicate retry on long string");
                            source=lost;
                            at=last;
                            used=combatStep;
                            version=demon.ActionVersion;
                            ++answered;
                        }
                        if (version>=0 && filmRightVersion==version && filmRightHit!=StrikeResult.None)
                        {
                            if (verdict!=StrikeResult.Hit) verdict=filmRightHit;
                            damage+=Mathf.Max(0,hp-player.Health);
                        }
                    }
                    if (opportunities>=2) ++repeated;
                    Check(late==0 && first>0,"Late opener after pressure ended");
                    log.WriteLine(System.FormattableString.Invariant(
                        $"{style},{gap:F2},{forced},{mode},{first},{maximum},{firstHit},{last},{firstLost},{lost},{opportunities},{attempts},{begin},{used},{source},{at},{verdict},{damage},{after},{left-player.Health},{right-demon.Health},{late}"));
                    ++total;
                }
                Debug.Log($"Duel QA: long pressure {total} cases, {repeated} multiple interruptions, {answered} replies");
                Check(total==180 && repeated>0 && answered>0, "Missing long pressure coverage");
            }
            finally
            {
                opponent.TrialChainMode=1;
                opponent.ExperimentIntent=null;
                StartReplay(121780);
            }
        }

        // Two exchanges in the same arena. Re-centre between them to give
        // both versions equal distance. Only the memory of a missed second
        // attempt is removed in the control; no contact is manufactured.
        internal void VerifyRepeatRetreat(string folder, bool otherTiming)
        {
            const int seed = 121780;
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position-playerSpawn.position,Vector3.up).normalized;
            using var log = new StreamWriter(Path.Combine(folder,"retreat-retry.csv"));
            using var trace = new StreamWriter(Path.Combine(folder,"retreat-motion.csv"));
            trace.WriteLine("gap,lead,plan,memory,episode,step,backing,pose,speed,distance,wait,candidate,inRange,closing,intent,offered,held,taken");
            log.WriteLine("gap,lead,plan,memory,episode,start,open,broken,contact,departed,offer,taken,withheld,result,damage,learned,dealt,received");
            int count=0, reads=0, held=0;
            try
            {
                foreach (float gap in otherTiming ? new[] { .91f, 1.18f, 1.42f, 1.60f } :
                    new[] { .82f, .97f, 1.28f, 1.51f })
                foreach (int lead in otherTiming ? new[] { 6, 10 } : new[] { 7, 9 })
                foreach (string plan in new[] { "pull", "pause", "stay", "change", "side", "expired" })
                foreach (bool remember in new[] { false, true })
                {
                    StartReplay(seed);
                    roundCounted = true;
                    opponent.LegacyInitiative = false;
                    opponent.ImitationEnabled = true;
                    opponent.ToggleAdaptation();
                    Check(opponent.Mirror != null && opponent.Imitating && !opponent.IsLlmMode &&
                        opponent.TrialMiss == 0, "Wrong opponent or stale retreat");
                    int prior = 0;
                    for (int episode = 1; episode <= 2; episode++)
                    {
                        bool next = episode == 2;
                        int pauseFrames = otherTiming ? (lead == 6 ? 3 : 8) : 5;
                        if (next && !remember) opponent.ForgetRetryMiss();
                        player.SelectStyle(next && plan == "change" ? 1 : 2);
                        player.ResetFighter(center - axis*(gap*.5f), Quaternion.LookRotation(axis));
                        demon.ResetFighter(center + axis*(gap*.5f), Quaternion.LookRotation(-axis));
                        Physics.SyncTransforms();
                        int leftHp=player.Health, rightHp=demon.Health, start=combatStep;
                        int first=0, broken=0, contact=0, departed=0, offer=0, taken=0, withheld=0;
                        int version=-1, damage=0;
                        bool leaving=false, sent=false, answered=false;
                        var result=StrikeResult.None;
                        int duration=!next && plan=="expired" ? 780 : 254;
                        for (int frame=0; combatStep-start<duration && frame<duration+150; frame++)
                        {
                            int age=combatStep-start;
                            var key=age==0 ? DuelAction.Quick : DuelAction.None;
                            if (!sent && player.Move!=null && player.ComboLength==1 && player.ActionFrame>=7)
                            {
                                key=DuelAction.Quick;
                                sent=true;
                            }
                            leaving |= player.Move!=null && player.ComboLength>=2 && player.Phase==FighterPhase.Recovery;
                            bool moving=leaving && (!next || plan!="stay" && (plan!="pause" || departed==0 ||
                                combatStep-departed<pauseFrames)) && age<145;
                            opponent.ExperimentIntent = !answered && age>=lead && age<lead+4
                                ? new OpponentIntent(DuelTacticMove.DelayedStrike, action:DuelAction.Delayed) : null;
                            int old=combatStep, hp=player.Health, left=player.ActionVersion, right=demon.ActionVersion;
                            bool backing = player.Phase == FighterPhase.Ready && Vector3.Dot(player.ActualVelocity,
                                Vector3.ProjectOnPlane(player.transform.position-demon.transform.position,Vector3.up).normalized)>=1.1f;
                            filmLeftHit = filmRightHit = StrikeResult.None;
                            RunCommand(new Command { press=key, movement=moving ?
                                next && plan=="side" ? Vector2.right : Vector2.down : Vector2.zero });
                            if (old == combatStep) continue;
                            if (first==0 && player.ActionVersion!=left && player.Move!=null) first=combatStep;
                            if (moving && departed==0 && player.Phase==FighterPhase.Ready &&
                                player.ActualVelocity.sqrMagnitude>.04f) departed=combatStep;
                            if (filmLeftHit is StrikeResult.Hit or StrikeResult.Guarded) contact=combatStep;
                            bool attack=demon.ActionVersion!=right && demon.Move!=null;
                            answered |= attack;
                            if (opponent.TrialLost==combatStep) broken=combatStep;
                            if (opponent.TrialOffer==combatStep && offer==0) offer=combatStep;
                            if (opponent.TrialWithheld==combatStep)
                            {
                                Check(next && remember && prior>0 && first>prior && backing && broken>0 &&
                                    plan is not ("expired" or "change" or "stay") && !opponent.LiveTree.Threat &&
                                    !attack && (combatStep-prior)*Time.fixedDeltaTime<=12.0001f, "Unfounded retreat read");
                                if (withheld==0) { withheld=combatStep; ++held; }
                            }
                            if (opponent.TrialUsed==combatStep)
                            {
                                Check(taken==0 && attack && offer>0 && broken>0 && contact>=broken, "Unfounded second attempt");
                                taken=combatStep;
                                version=demon.ActionVersion;
                            }
                            if (version>0 && filmRightVersion==version && filmRightHit!=StrikeResult.None)
                            {
                                result=filmRightHit;
                                damage+=Mathf.Max(0,hp-player.Health);
                            }
                            if (opponent.TrialMiss==combatStep)
                            {
                                Check(result==StrikeResult.Miss && taken>departed && departed>0 && damage==0, "False retreat memory");
                                ++reads;
                            }
                            if (next && age is >= 95 and <= 125 && (otherTiming || lead == 7) && plan is "pause" or "pull")
                            {
                                var tree=opponent.LiveTree;
                                trace.WriteLine(System.FormattableString.Invariant(
                                    $"{gap:F2},{lead},{plan},{(remember?1:0)},{episode},{combatStep},{backing},{player.Phase},{player.ActualVelocity.magnitude:F3},{tree.Distance:F3},{tree.Wait:F2},{tree.Candidate},{tree.InRange},{opponent.ClosingForStyle},{tree.Intent},{opponent.TrialOffer==combatStep},{opponent.TrialWithheld==combatStep},{opponent.TrialUsed==combatStep}"));
                            }
                            Check(!Finished,"Unexpected defeat in repeat trial");
                        }
                        Check(first==start+1 && combatStep-start==duration, "Incomplete second exchange");
                        log.WriteLine(System.FormattableString.Invariant(
                            $"{gap:F2},{lead},{plan},{(remember?1:0)},{episode},{start},{first},{broken},{contact},{departed},{offer},{taken},{withheld},{result},{damage},{opponent.TrialMiss},{leftHp-player.Health},{rightHp-demon.Health}"));
                        if (!next) prior=opponent.TrialMiss;
                        ++count;
                    }
                }
                Debug.Log($"Duel QA: repeated retreat {count} exchanges, {reads} learned, {held} withheld");
                Check(count==192 && reads>0 && held>0, "No repeat retreat evidence");
            }
            finally
            {
                opponent.ExperimentIntent=null;
                StartReplay(seed);
            }
        }

        // Both arms run the live mirror. Only the first, deliberately late
        // answer can be injected. Every subsequent intent is chosen normally.
        internal void VerifyStoppedAnswers(string folder, bool exits = false)
        {
            const int seed = 12179;
            int trials = 0, offers = 0, executions = 0;
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position - playerSpawn.position, Vector3.up).normalized;
            using var writer = new StreamWriter(Path.Combine(folder, "stopped-answers.csv"));
            writer.WriteLine("form,gap,plan,lead,arm,first,loss,opener,segments,launched,interrupted,offer,pose,contact,offerGap,restore,version,outcome,damage,dealt,received,after,late,requested,departed,exitKind");
            try
            {
                foreach (int style in new[] { 0, 1, 2, 3 })
                foreach (float gap in exits ? new[] { .82f, 1.08f, 1.39f } : new[] { .88f, 1.14f, 1.46f })
                foreach (string plan in exits ?
                    new[] { "pull", "slide", "side", "block", "break", "extend" } :
                    new[] { "one", "short", "long", "hold", "back", "late", "none" })
                foreach (int lead in exits ? new[] { -1, 8 } :
                    plan == "none" ? new[] { -1 } : new[] { -1, 6, 10 })
                foreach (string arm in new[] { "spent", "retry" })
                {
                    StartReplay(seed);
                    roundCounted = true;
                    opponent.LegacyInitiative = false;
                    opponent.ImitationEnabled = true;
                    opponent.ToggleAdaptation();
                    opponent.LegacyStoppedAnswer = arm == "spent";
                    Check(opponent.Mirror != null && opponent.Imitating && !opponent.IsLlmMode, "Wrong mirror");
                    player.SelectStyle(style);
                    player.ResetFighter(center - axis * (gap * .5f), Quaternion.LookRotation(axis));
                    demon.ResetFighter(center + axis * (gap * .5f), Quaternion.LookRotation(-axis));
                    Physics.SyncTransforms();

                    int length = plan == "one" ? 1 : plan is "long" or "late" ? 5 : 2;
                    int to = player.Health, from = demon.Health, queued = -1, begin = 0, launched = 0;
                    int first = 0, firstLoss = 0, maximum = 0, brokenAt = 0, eligible = 0, evidence = 0;
                    int restored = 0, version = -1, targetLoss = 0, after = 0, late = 0, last = 0;
                    float distance = 0;
                    bool finishedInput = false;
                    int requested = 0, departed = 0;
                    string exitKind = "";
                    var result = StrikeResult.None;
                    string pose = "";
                    for (int n = 0; n < 440; n++)
                    {
                        var input = n == 0 && plan != "none" ? DuelAction.Quick : DuelAction.None;
                        if (player.Move != null && player.ComboLength < length && queued != player.ActionVersion &&
                            player.ActionFrame >= (plan == "late" ? 16 : 7))
                        {
                            queued = player.ActionVersion;
                            input = DuelAction.Quick;
                        }
                        finishedInput |= begin > 0 && player.Move == null && player.CanAct;
                        if (lead >= 0 && launched == 0 && combatStep >= lead && combatStep < lead + 4)
                            opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.DelayedStrike, action: DuelAction.Delayed);
                        else opponent.ExperimentIntent = null;
                        // Begin steering or hold guard while the target is still
                        // committed. Press a dodge/attack when its own animation
                        // allows it. No use of the opponent's plans or buttons.
                        bool leaving = exits && (requested > 0 || player.Move != null &&
                            player.ComboLength >= 2 && player.Phase == FighterPhase.Recovery);
                        if (leaving && requested == 0) requested = combatStep + 1;
                        if (leaving && departed == 0 && input == DuelAction.None &&
                            (player.CanAct || player.Move?.CanCancelRecovery(player.ActionFrame) == true))
                        {
                            if (plan == "slide" || plan == "side") input = DuelAction.Dodge;
                            if (plan == "break") input = DuelAction.Delayed;
                            if (plan == "extend") input = DuelAction.Quick;
                        }
                        var prior = player.Phase;
                        bool free = demon.CanAct && !demon.IsAirborne && !player.IsAirborne;
                        bool hadTurn = opponent.Mirror.AnswerPending;
                        int old = combatStep, left = player.ActionVersion, right = demon.ActionVersion, health = player.Health;
                        filmLeftHit = filmRightHit = StrikeResult.None;
                        RunCommand(new Command { press = input,
                            block = leaving && plan == "block" || finishedInput && plan == "hold",
                            movement = leaving && plan == "side" ? Vector2.left :
                                leaving && plan is "pull" or "slide" || finishedInput && plan == "back"
                                    ? Vector2.down : Vector2.zero });
                        if (old == combatStep) continue;
                        if (leaving && departed == 0)
                        {
                            if (player.ActionVersion != left && player.Move != null) exitKind = "continued";
                            else if (player.Phase == FighterPhase.Dodge) exitKind = "dodge";
                            else if (player.Phase == FighterPhase.Guard) exitKind = "guard";
                            else if (player.Phase == FighterPhase.Ready && player.ActualVelocity.sqrMagnitude > .04f)
                                exitKind = "move";
                            if (exitKind.Length != 0) departed = combatStep;
                        }
                        if (player.ActionVersion != left && player.Move != null)
                        {
                            if (begin == 0) begin = combatStep;
                            maximum = Mathf.Max(maximum, player.ComboLength);
                        }
                        if (filmLeftHit is StrikeResult.Hit or StrikeResult.Guarded)
                        {
                            if (first == 0) { first = combatStep; firstLoss = from - demon.Health; }
                            last = combatStep;
                            after = 0;
                        }
                        bool strike = demon.ActionVersion != right && demon.Move != null;
                        if (strike)
                        {
                            if (launched == 0) launched = combatStep;
                            if (last > 0 && after == 0 && combatStep > last) after = combatStep;
                            if (!opponent.Mirror.Engaged && demon.ComboLength == 1) ++late;
                        }
                        if (opponent.TrialLost > 0 && brokenAt == 0) brokenAt = opponent.TrialLost;
                        if (opponent.TrialOffer == combatStep)
                        {
                            Check(!hadTurn && prior is FighterPhase.Ready or FighterPhase.Recovery &&
                                free && !opponent.LiveTree.Threat && opponent.LiveTree.Distance <= 1.95f &&
                                maximum >= 2 && last >= brokenAt && brokenAt > 0 &&
                                last < combatStep && arm == "retry" && restored == 0 &&
                                (prior == FighterPhase.Ready || opponent.Perception.Recognized),
                                "No visible opening for stopped answer");
                            if (eligible == 0)
                            {
                                eligible = combatStep;
                                distance = opponent.LiveTree.Distance;
                                evidence = last;
                                pose = prior.ToString();
                                ++offers;
                            }
                        }
                        if (opponent.TrialUsed == combatStep)
                        {
                            Check(strike && restored == 0 && eligible > 0 && opponent.TrialOffer == combatStep,
                                "Invalid answer after interruption");
                            restored = combatStep;
                            version = demon.ActionVersion;
                            ++executions;
                        }
                        if (filmRightHit != StrikeResult.None && version > 0 && filmRightVersion == version)
                        {
                            if (result != StrikeResult.Hit) result = filmRightHit;
                            targetLoss += Mathf.Max(0, health - player.Health);
                        }
                        if (Finished || n > 210 && player.Move == null && demon.Move == null &&
                            !opponent.Mirror.Engaged) break;
                    }
                    Check((plan != "none" || launched == 0) && (maximum >= 2 || eligible == 0) && late == 0,
                        "Unexpected attack after disengagement");
                    writer.WriteLine(System.FormattableString.Invariant(
                        $"{style},{gap:F2},{plan},{lead},{arm},{first},{firstLoss},{begin},{maximum},{launched},{brokenAt},{eligible},{pose},{evidence},{distance:F4},{restored},{version},{result},{targetLoss},{to-player.Health},{from-demon.Health},{after},{late},{requested},{departed},{exitKind}"));
                    ++trials;
                }
                Debug.Log($"Duel QA: stopped answer {trials} trials, {offers} reconsidered, {executions} started");
                Check(trials == (exits ? 288 : 456) && executions > 0, "Incomplete restored turn trials");
            }
            finally
            {
                opponent.LegacyStoppedAnswer = false;
                opponent.ExperimentIntent = null;
                StartReplay(seed);
            }
        }

        // Sample a short string on each side of the switch. Follow-ups are
        // issued from the attacking animation, once per visible segment.
        internal void VerifyProbeStrings(string folder, bool compareReplies = false, bool conditional = false)
        {
            const int seed = 1217;
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position-playerSpawn.position,Vector3.up).normalized;
            using var trace = new StreamWriter(Path.Combine(folder, "switch-strings.csv"));
            trace.WriteLine("form,gap,lead,arm,start,attackCount,segments,first,firstLoss,received,dealt,travel,frames,retreatAt,guard,dodge,lastGap,returnAt,firstVerdict" +
                (conditional ? ",replyAt,replySegment,response,returnStart,returnReason,returnVerdict,returnDamage,watchAt,watchSegment,watchResult" : ""));
            int count = 0, verified = 0, interrupted = 0;
            try
            {
                foreach (int style in new[] { 0, 1, 2, 3 })
                foreach (float gap in new[] { .84f, 1.05f, 1.42f })
                foreach (int lead in conditional ? new[] { 0, 4, 8, 12, 16, 21, 28, 36, 48 } :
                    new[] { 4, 8, 12, 16, 21, 28, 36 })
                foreach (string arm in conditional ? new[] { "straight", "ready", "read" } : compareReplies ?
                    new[] { "standard", "single", "straight", "ready" } :
                    new[] { "standard", "straight", "brief", "arc", "shallow" })
                {
                    StartReplay(seed);
                    roundCounted = true;
                    player.SelectStyle(style);
                    var origin = center + axis * (gap * .5f);
                    player.ResetFighter(center - axis * (gap * .5f), Quaternion.LookRotation(axis));
                    demon.ResetFighter(origin, Quaternion.LookRotation(-axis));
                    Physics.SyncTransforms();
                    var prior = player.Loadout.Styles[3].Ground;
                    opponent.Imitation.Add(prior, 1, .2f);
                    opponent.Imitation.Add(prior, 2, .2f);
                    opponent.UseBaitFixture();
                    if (arm == "single") opponent.Tactics.SingleProbeOnly();
                    var row = arm is "standard" or "single" ? null : opponent.Tactics.SetProbeFixture(arm == "ready", arm == "read");
                    opponent.Tactics.ProbeTrial = arm;
                    int from = demon.Health, to = player.Health, queued = -1;
                    int first = 0, firstLoss = 0, answer = 0, begin = 0, moves = 0, maximum = 0;
                    bool guarded = false, dodged = false;
                    var verdict = StrikeResult.None;
                    int counter = 0, counterVersion = 0, counterDamage = 0;
                    var resolved = StrikeResult.None;
                    for (int t = 0; t < lead + 160; t++)
                    {
                        var input = t==lead ? DuelAction.Quick : DuelAction.None;
                        if (player.Move != null && player.ComboLength < 3 && player.ActionFrame >= 8 &&
                            queued != player.ActionVersion)
                        {
                            queued = player.ActionVersion;
                            input = DuelAction.Quick;
                        }
                        int current = player.ActionVersion;
                        var priorPose = player.Phase;
                        int other = demon.ActionVersion, beforeHealth = player.Health;
                        filmLeftHit = filmRightHit = StrikeResult.None;
                        RunCommand(new Command { press = input });
                        if (player.ActionVersion != current && player.Move != null)
                        {
                            if (begin == 0) begin = combatStep;
                            ++moves;
                            maximum = Mathf.Max(maximum, player.ComboLength);
                        }
                        guarded |= demon.Phase == FighterPhase.Guard;
                        dodged |= demon.Phase == FighterPhase.Dodge;
                        if (first == 0 && filmLeftHit != StrikeResult.None)
                        {
                            first = combatStep;
                            verdict = filmLeftHit;
                            firstLoss = from - demon.Health;
                        }
                        if (answer == 0 && filmRightHit == StrikeResult.Hit) answer = combatStep;
                        if (conditional && row.baitCounterAt != 0 && row.baitCounterAt == combatStep)
                        {
                            Check(counter == 0 && arm == "read" && row.baitSteps > 0 && row.baitMetres > 0 &&
                                row.baitReplyStep > row.usedAt && row.baitReplyStep < combatStep &&
                                row.baitOutcome is "Miss" or "Dodged" or "Guarded" && row.baitReplyLast != "Hit" &&
                                priorPose == FighterPhase.Recovery && current == row.baitCounterVersion &&
                                row.baitWatchResult is "Miss" or "Dodged" or "Guarded" &&
                                opponent.Perception.Recognized && opponent.Perception.Start == row.baitWatchStep &&
                                demon.Move != null && other != demon.ActionVersion, "Unsupported return");
                            counter = combatStep;
                            counterVersion = demon.ActionVersion;
                            ++verified;
                        }
                        if (counter != 0 && (demon.ActionVersion == counterVersion || other == counterVersion &&
                            demon.Move == null) && filmRightHit != StrikeResult.None)
                        {
                            counterDamage += Mathf.Max(0, beforeHealth-player.Health);
                            if (resolved != StrikeResult.Hit) resolved = filmRightHit;
                        }
                        if (Finished) break;
                    }
                    var events = opponent.Tactics.Audit();
                    var retreats = System.Array.FindAll(events, e => e.kind == "style_executed" && e.tactic == "bait_step");
                    Check(retreats.Length <= 1, "Duplicated probe during string");
                    int retreat = retreats.Length == 0 ? 0 : retreats[0].step;
                    float end = Vector3.ProjectOnPlane(demon.transform.position-player.transform.position, Vector3.up).magnitude;
                    string detail = "";
                    if (conditional)
                    {
                        Check(System.Array.FindAll(events,e => e.kind == "style_return").Length == (counter == 0 ? 0 : 1),
                            "Return event mismatch");
                        if (arm == "read" && retreat > 0 && counter == 0)
                        {
                            Check(!string.IsNullOrEmpty(row.baitCounterReason), "Missing return cancellation");
                            ++interrupted;
                        }
                        if (lead is 0 or 48) Check(counter == 0, "Same-frame or late swing triggered a counter");
                        detail = $",{row.baitReplyStep},{row.baitReplySegment},{row.baitOutcome},{counter},{row.baitCounterReason},{resolved},{counterDamage},{row.baitWatchStep},{row.baitWatchSegment},{row.baitWatchResult}";
                    }
                    trace.WriteLine(System.FormattableString.Invariant(
                        $"{style},{gap:F2},{lead},{arm},{begin},{moves},{maximum},{first},{firstLoss},{from-demon.Health},{to-player.Health},{row?.baitMetres ?? 0f:F4},{row?.baitSteps ?? 0},{retreat},{guarded},{dodged},{end:F3},{answer},{verdict}{detail}"));
                    ++count;
                    if (row != null) opponent.Tactics.RemoveProbeFixture();
                }
                Check(count == (conditional ? 324 : compareReplies ? 336 : 420), "Incomplete action trial");
                if (conditional)
                {
                    Debug.Log($"Duel QA: actual returns {verified}, interrupted or declined {interrupted}");
                    Check(verified > 0 && interrupted > 0, "No evidence for both sides of conditional return");
                }
                Debug.Log($"Duel QA: short string follow-through passed, {count} trials");
            }
            finally
            {
                opponent.Tactics.ProbeTrial = null;
                opponent.Tactics.RemoveProbeFixture();
                StartReplay(seed);
            }
        }

        // An executable action probe only. It cannot establish selection quality.
        internal void VerifyProbeMotion(string folder)
        {
            const int seed = 1217;
            StartReplay(seed);
            roundCounted = true;
            player.SelectStyle(0);
            LlmTacticsPlanner.VerifyProbeEligibility(player);
            var center = (playerSpawn.position+demonSpawn.position)*.5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position-playerSpawn.position, Vector3.up).normalized;
            using var trace = new StreamWriter(Path.Combine(folder, "switch-retreat.csv"));
            trace.WriteLine("gap,form,lead,arm,executed,first,step,travel,projected,frames,verdict,defense,loss");
            int total = 0, starts = 0;
            try
            {
                foreach (int style in new[] { 0, 1, 2, 3 })
                foreach (float gap in new[] { .76f, .90f, 1.1f, 1.23f, 1.55f })
                foreach (int lead in new[] { 3, 6, 10, 16, 21, 28 })
                foreach (bool forecast in new[] { false, true })
                {
                    StartReplay(seed);
                    roundCounted = true;
                    player.SelectStyle(style);
                    var origin = center+axis*(gap*.5f);
                    player.ResetFighter(center-axis*(gap*.5f), Quaternion.LookRotation(axis));
                    demon.ResetFighter(origin, Quaternion.LookRotation(-axis));
                    Physics.SyncTransforms();
                    // The opponent has seen a prior style, not the player's next input.
                    var asset = player.Loadout.Styles[3].Ground;
                    opponent.Imitation.Add(asset, 1, .2f);
                    opponent.Imitation.Add(asset, 2, .2f);
                    opponent.UseBaitFixture();
                    var row = forecast ? opponent.Tactics.SetProbeFixture() : null;
                    int hp = demon.Health;
                    int opener = -1;
                    bool defended = false;
                    for (int t = 0; t < 92; t++)
                    {
                        RunCommand(new Command { press = t == lead ? DuelAction.Quick : DuelAction.None });
                        defended |= demon.Phase is FighterPhase.Guard or FighterPhase.Dodge;
                        if (opener < 0 && player.IsGroundOpener) opener = combatStep;
                        if (player.CurrentStrikeResult != StrikeResult.None) break;
                    }
                    var events = opponent.Tactics.Audit();
                    var action = System.Array.FindAll(events,e => e.kind == "style_executed" && e.tactic == "bait_step");
                    Check(action.Length < 2, "Repeated probe action");
                    int first = action.Length == 1 ? action[0].step : -1;
                    if (forecast)
                    {
                        Check((row.baitSteps > 0) == (first > 0) && row.usedAt == (first > 0 ? first : 0),
                            "Movement and execution conflict");
                        if (first > 0) ++starts;
                    }
                    ++total;
                    var result = player.CurrentStrikeResult;
                    var difference = Vector3.Dot(demon.transform.position-origin,axis);
                    string arm = forecast ? "forecast" : "normal";
                    trace.WriteLine(System.FormattableString.Invariant(
                        $"{gap:F2},{style},{lead},{arm},{action.Length},{first},{opener},{difference:F4},{row?.baitMetres ?? 0f:F4},{row?.baitSteps ?? 0},{result},{defended},{hp-demon.Health}"));
                    if (forecast) opponent.Tactics.RemoveProbeFixture();
                }
                Check(total == 240 && starts > 0, "No forecast moved");
                Debug.Log($"Duel QA: controlled backstep motion passed, {starts} of 120 forecasts executed");
            }
            finally
            {
                opponent.Tactics.RemoveProbeFixture();
                StartReplay(seed);
            }
        }

        // Keep the input and scene fixed. Stop on the first verdict, without dodge, guard or counterattacks.
        internal void VerifyBait(string folder)
        {
            StartReplay(1214);
            roundCounted = true;
            player.SelectStyle(0);
            LlmTacticsPlanner.VerifyBaitRest(player);
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position - playerSpawn.position, Vector3.up).normalized;
            var rows = new List<string> { "move,gap,lead,arm,verdict,step,advance,retreat,finalGap" };
            float dt = Time.fixedDeltaTime;
            try
            {
                foreach (var move in new[] { DuelAction.Quick, DuelAction.Delayed, DuelAction.Thrust })
                foreach (float gap in new[] { 1.25f, 1.65f, 1.95f, 2.15f, 2.35f, 2.5f })
                foreach (int lead in new[] { 3, 6, 10, 16, 21, 28 })
                foreach (var arm in new[] { "wait", "short", "extend", "sprint" })
                    Sample(move, gap, lead, arm);
                var live = new List<string> { "move,gap,lead,result,defense,step,executions" };
                int whiffs = 0, defended = 0;
                foreach (var move in new[] { DuelAction.Quick, DuelAction.Delayed, DuelAction.Thrust })
                foreach (float gap in new[] { 1.25f, 2.15f })
                foreach (int lead in new[] { 3, 6, 16, 21 })
                {
                    StartReplay(1214);
                    roundCounted = true;
                    player.SelectStyle(0);
                    player.ResetFighter(center - axis * (.5f * gap), Quaternion.LookRotation(axis));
                    demon.ResetFighter(center + axis * (.5f * gap), Quaternion.LookRotation(-axis));
                    Physics.SyncTransforms();
                    var asset = move == DuelAction.Quick ? player.Style.Ground : player.GetMove(move);
                    opponent.Imitation.Add(asset, 1, .2f);
                    opponent.Imitation.Add(asset, 2, .2f);
                    opponent.UseBaitFixture();
                    bool defense = false;
                    for (int t = 0; t < 80; t++)
                    {
                        RunCommand(new Command { press = t == lead ? move : DuelAction.None });
                        defense |= demon.Phase is FighterPhase.Dodge or FighterPhase.Guard;
                        if (player.CurrentStrikeResult != StrikeResult.None) break;
                    }
                    var events = opponent.Tactics.Audit();
                    var result = System.Array.Find(events, e => e.kind == "bait_outcome");
                    int executions = System.Array.FindAll(events, e => e.kind == "style_executed" && e.tactic == "bait_step").Length;
                    Check(executions == 1 && result.basis == (defense ? "with_defense" : "no_defense"),
                        "Duplicated or misattributed bait");
                    live.Add(System.FormattableString.Invariant($"{move},{gap:F2},{lead},{result.reason},{defense},{combatStep},{executions}"));
                    if (result.reason == "Miss" && !defense) whiffs++;
                    if (defense) defended++;
                }
                File.WriteAllLines(Path.Combine(folder, "bait-live.csv"), live);
                Check(whiffs > 0 && defended > 0, "Bait never spaced a strike or lost emergency defense");
            }
            finally
            {
                StartReplay(1214);
                File.WriteAllLines(Path.Combine(folder, "bait.csv"), rows);
            }

            void Sample(DuelAction move, float gap, int lead, string arm)
            {
                var p = center - axis * (.5f * gap);
                var d = center + axis * (.5f * gap);
                player.ResetFighter(p, Quaternion.LookRotation(axis));
                demon.ResetFighter(d, Quaternion.LookRotation(-axis));
                Physics.SyncTransforms();
                for (int t = 0; t < 100; t++)
                {
                    float distance = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up).magnitude;
                    bool old = t * dt < .32f && distance < 2.55f && player.CanAct;
                    bool extend = t * dt < .60f && distance < 3.6f && player.SecondsUntilStrike > .15f;
                    bool back = arm != "wait" && (arm == "short" ? old : extend);
                    var intent = back ? new OpponentIntent(DuelTacticMove.Retreat, Vector2.down * (arm == "short" ? .82f : 1f),
                        gait: arm == "sprint" ? DuelGait.Sprint : DuelGait.Run) : default;
                    player.Step(demon, Vector2.zero, t == lead ? move : DuelAction.None, false, dt, true,
                        gait: DuelGait.Run, playerControlled: true, manualAttackSteering: true, slideOnly: true);
                    if (t == lead) Check(player.Move != null && player.ComboLength == 1, "No attack");
                    StepBot(demon, player, intent, dt);
                    var verdict = player.AssessStrike(demon);
                    if (verdict == StrikeResult.None) continue;
                    float advance = Vector3.Dot(player.transform.position - p, axis);
                    float retreat = Vector3.Dot(demon.transform.position - d, axis);
                    float end = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up).magnitude;
                    rows.Add(System.FormattableString.Invariant($"{move},{gap:F2},{lead},{arm},{verdict},{t},{advance:F3},{retreat:F3},{end:F3}"));
                    return;
                }
                Check(false, $"Unresolved {arm} {move} {gap} {lead}");
            }
        }
    }
}
#endif
