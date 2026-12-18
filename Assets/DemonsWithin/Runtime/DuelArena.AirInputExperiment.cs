#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        // The flow fixture starts before or inside the link window. Here we
        // actually press during the freeze, when the old buffer expired.
        internal void VerifyAirInputs(string folder)
        {
            using var output = new StreamWriter(Path.Combine(folder,"air-input.csv"));
            output.WriteLine("style,mode,gap,inputs,starts,hits,followups,groundFollowups,pausedTaps,result,resting,pass,nearest,clearance,available,airStarts,airHits,firstResult");
            int total=0, passed=0, taps=0;
            foreach (string mode in new[] { "contact", "lastFrozen", "early", "late", "hold", "double",
                         "block", "miss", "interrupt", "replaced" })
            for (int style=0; style<4; style++)
            foreach (float testGap in new[] { .82f, 1.26f, 1.72f })
            {
                float gap = mode=="miss" ? testGap+3.3f : testGap;
                PlaceDefense(gap,style);
                opponent.ExperimentIntent = mode=="block" ?
                    new OpponentIntent(DuelTacticMove.Guard) : new OpponentIntent();
                for (int i=0; i<6; i++) RunCommand(default);

                int inputs=0, starts=0, hits=0, follows=0, ground=0, paused=0;
                int lastInput=-1, lastHit=-1, ready=-1;
                bool cut=false;
                for (int tick=0; tick<350 && !Finished; tick++)
                {
                    bool frozen=hitStopRemaining>0;
                    DuelAction press = tick==0 ? DuelAction.AirOpener : DuelAction.None;
                    if (mode is "block" or "miss" or "early" or "double" or "replaced")
                    {
                        if (tick==3 || mode=="double" && tick==6) press=DuelAction.Quick;
                        if (mode=="replaced" && tick==6) press=DuelAction.Jump;
                    }
                    else if (mode=="late")
                    {
                        if (player.AirWindow>0 && player.CanAct)
                        {
                            if (ready<0) ready=tick;
                            if (tick-ready==10) press=DuelAction.Quick;
                        }
                        else ready=-1;
                    }
                    else if (mode!="hold" && frozen && player.Move!=null &&
                        player.ConfirmedAirLink(player.ActionVersion) && lastInput!=player.ActionVersion &&
                        (mode!="lastFrozen" || hitStopRemaining<=Time.fixedDeltaTime+.0001f))
                    {
                        press=DuelAction.Quick;
                        lastInput=player.ActionVersion;
                        paused++;
                    }
                    int was=player.ActionVersion, hp=demon.Health;
                    if (press==DuelAction.Quick) inputs++;
                    RunCommand(new Command { press=press });
                    if (was!=player.ActionVersion && player.Move!=null)
                    {
                        starts++;
                        if (player.Move.Space==ActionSpace.Air) follows++;
                        if (player.Move.Space==ActionSpace.Ground) ground++;
                    }
                    if (demon.Health<hp && player.ActionVersion!=lastHit)
                    {
                        hits++;
                        lastHit=player.ActionVersion;
                    }
                    if (mode=="interrupt" && !cut && paused>0)
                    {
                        player.Interrupt();
                        cut=true;
                    }
                    if (tick>105 && bufferedAction==DuelAction.None && player.Move==null &&
                        !player.IsAirborne && !demon.IsAirborne && player.CanAct && demon.CanAct) break;
                }
                var attempts=recording.Launches.Snapshot();
                string result=attempts.Length==1 ? attempts[0].result : "Missing";
                bool resting=bufferedAction==DuelAction.None && !player.IsAirborne && !demon.IsAirborne &&
                    !player.CarryingAirTarget && !demon.CarriedByHit;
                int length=style==0?4:3;
                bool pass=resting && ground==0 && (mode switch
                {
                    "contact" or "lastFrozen" => paused==length-1 && starts==length && hits==length && follows==length-1,
                    "late" => inputs==length-1 && starts==length && hits==length,
                    "early" or "double" => result=="Hit" && starts==2 && hits==2 && follows==1,
                    "block" => result=="Guarded" && starts==1 && follows==0 && !attempts[0].lifted,
                    "miss" => result=="Miss" && starts==1 && hits==0 && follows==0,
                    "interrupt" => cut && starts==1 && follows==0,
                    _ => result=="Hit" && starts==1 && follows==0
                });
                var a=attempts.Length==1 ? attempts[0] : new DuelLaunchLog.Attempt();
                pass &= a.airAudited && a.airStrikes==follows && a.airHits==follows &&
                    a.followable==(result=="Hit") && a.nearestStep>=a.start && a.nearestStep<=a.end &&
                    (mode=="miss" ? a.nearestAxis=="Range" && a.clearance>0f :
                        a.nearestAxis=="Contact" && a.clearance==0f) &&
                    recording.Launches.FirstStarted==(follows>0 ? 1:0) &&
                    recording.Launches.FirstConnected==recording.Launches.FirstStarted &&
                    recording.Launches.Opportunities==(a.followable ? 1:0);
                output.WriteLine(FormattableString.Invariant($"{style},{mode},{gap:F2},{inputs},{starts},{hits},{follows},{ground},{paused},{result},{resting},{pass},{a.nearestAxis},{a.clearance:F3},{a.followable},{a.airStrikes},{a.airHits},{a.firstResult}"));
                total++;
                if (pass) passed++;
                taps+=paused;
            }
            opponent.ExperimentIntent=null;
            Debug.Log($"Duel QA: link inputs {passed}/{total}, {taps} taps during freeze");
            DuelExperiment.Check(passed==total,"Air input did not belong to exactly one confirmed hit");
            VerifyLostTiming(folder);
        }

        private void VerifyLostTiming(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder,"relearning.csv"));
            log.WriteLine("style,rule,case,commit,old,one,two,reused,fresh");
            int passed = 0;
            foreach (string rule in new[] { "landing", "interval" })
            foreach (string change in new[] { "delay", "swap" })
            for (int style=0; style<4; style++)
            {
                PlaceDefense(1.2f,style);
                opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.Guard);
                for(int i=0; i<6; i++) RunCommand(default);
                var memory = new DuelCadence();
                var move = player.Loadout.Styles[style].Launch;
                float dt = Time.fixedDeltaTime;
                void Pose(int t,FighterPhase phase)
                {
                    memory.BeginStep(t,dt);
                    memory.Returns.Pose(t,dt,phase,true,1.2f);
                }
                void LandingAfterLift(int t)
                {
                    // The abbreviated fixture omits the preceding exchange.
                    // Keep its origin consistent through bait and relearning.
                    memory.BeginStep(t-8,dt);
                    memory.Returns.Pose(t-8,dt,FighterPhase.Active,false,1.2f);
                    memory.Returns.LaunchContact(StrikeResult.Hit);
                    Pose(t,FighterPhase.Landing);
                }
                void Example(int t, int drift=0)
                {
                    LandingAfterLift(t);
                    Pose(t+14,FighterPhase.Ready);
                    Pose(t+14+drift,FighterPhase.Ready);
                    memory.Observe(t+14+drift,move,t,1.2f);
                    Pose(t+23+drift,FighterPhase.Active);
                    memory.Contact(t,StrikeResult.Hit);
                }
                if (rule=="interval") Example(10);
                Example(130);
                Example(250,rule=="landing"?6:0);
                LandingAfterLift(370);
                int commit=rule=="landing"?382:378;
                Pose(commit,FighterPhase.Landing);
                DuelExperiment.Check(memory.TryCommit(1.2f,true,false,Vector2.left,0,out _),
                    "No commitment to challenge");
                memory.RecordExecution(commit,demon,false);
                DuelExperiment.Check(memory.Recent.applied==commit,"Guard unavailable in evidence fixture");
                Pose(384,FighterPhase.Ready);
                if (change=="swap")
                {
                    memory.Observe(384,player.Loadout.Styles[style].Ground,384,1.2f);
                    Pose(393,FighterPhase.Active);
                    memory.Contact(384,StrikeResult.Hit);
                }
                Pose(416,FighterPhase.Ready);
                LandingAfterLift(550);
                bool stale=memory.Forecast;
                Pose(564,FighterPhase.Ready);
                memory.Observe(564,move,564,1.2f);
                Pose(573,FighterPhase.Active);
                memory.Contact(564,StrikeResult.Hit);
                LandingAfterLift(670);
                bool one=memory.Forecast;
                Pose(684,FighterPhase.Ready);
                memory.Observe(684,move,684,1.2f);
                Pose(693,FighterPhase.Active);
                memory.Contact(684,StrikeResult.Hit);
                LandingAfterLift(790);
                bool two=memory.Forecast;
                Pose(799,FighterPhase.Landing);
                bool fresh=memory.TryCommit(1.2f,true,false,Vector2.left,0,out _);
                bool reused=memory.Recent.second<564 || memory.Recent.third!=684;
                log.WriteLine($"{style},{rule},{change},{commit},{stale},{one},{two},{reused},{fresh}");
                if (!stale && !one && two && !reused && fresh) passed++;
            }
            opponent.ExperimentIntent=null;
            Debug.Log($"Duel QA: recovery after a broken prediction {passed}/16");
            DuelExperiment.Check(passed==16,"A disproved opening was reused, or no relearning occurred");
        }
    }
}
#endif
