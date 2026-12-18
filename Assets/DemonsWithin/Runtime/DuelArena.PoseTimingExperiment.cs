#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifyPoseTiming(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder,"pose-timing.csv"));
            file.WriteLine("direction,repeat,step,age,estimate,offer,actualRemaining,actualWindow,action");
            float dt = Time.fixedDeltaTime;
            int tests=0, windows=0, early=0, uncertain=0;
            float before=0f, learned=0f;
            int originals=0, repeats=0;
            // True remaining time is measured only here, after the choice, as a reference.
            for (int dir=0; dir<8; dir++)
            {
                PlaceDefense(2.55f,0);
                opponent.ExperimentIntent = new OpponentIntent();
                var input = new Vector2(Mathf.Sin(dir*Mathf.PI*.25f),Mathf.Cos(dir*Mathf.PI*.25f));
                Pose initial = new(player.transform.position,player.transform.rotation);
                for (int run=0;run<4;run++)
                {
                    if(run>0)
                    {
                        player.ResetFighter(initial.position,initial.rotation);
                        Physics.SyncTransforms();
                    }
                    for(int tick=0;tick<8;tick++) RunCommand(default);
                    RunCommand(new Command { movement=input, press=DuelAction.Dodge });
                    DuelExperiment.Check(player.Phase==FighterPhase.Dodge,"No actual dodge "+dir);
                    int count=0;
                    for(int i=0; i<100 && player.Phase==FighterPhase.Dodge; ++i)
                    {
                        int version=player.ActionVersion;
                        float actual=player.ActionTimeRemaining;
                        bool active=player.DodgeWindow;
                        string name=player.CurrentAction.name;
                        RunCommand(default);
                        var timing=opponent.Perception.Timing;
                        float estimate=timing.Estimate(FighterPhase.Dodge,version);
                        bool offer=timing.Opening(FighterPhase.Dodge,version,0,.2f,false);
                        file.WriteLine(FormattableString.Invariant(
                            $"{dir},{run+1},{combatStep},{timing.Age:F3},{estimate:F3},{offer},{actual:F3},{active},{name}"));
                        if (run==0) { before+=Mathf.Abs(actual-estimate); ++originals; }
                        if (run==3) { learned+=Mathf.Abs(actual-estimate); ++repeats; }
                        ++tests;
                        if (offer) ++windows;
                        if (offer && i<7) ++early;
                        if (Mathf.Abs(actual-estimate)>.05f) ++uncertain;
                        ++count;
                    }
                    DuelExperiment.Check(count>8 && player.Phase==FighterPhase.Ready,"Dodge did not finish");
                    RunCommand(default);
                    DuelExperiment.Check(opponent.Perception.Timing.Samples==run+1,"Expected a complete dodge");
                }
            }
            opponent.ExperimentIntent=null;
            var a = new DuelPoseTiming();
            var b = new DuelPoseTiming();
            for (int t=0;t<45;t++)
            {
                a.Observe(FighterPhase.Dodge,11,true,dt,true,1f);
                b.Observe(FighterPhase.Dodge,243,true,dt,true,1f);
                DuelExperiment.Check(a.Opening(FighterPhase.Dodge,11,0,.2f,true)==
                    b.Opening(FighterPhase.Dodge,243,0,.2f,true),"Dependent on action id");
            }
            a.Observe(FighterPhase.Ready,12,true,dt,true);
            b.Observe(FighterPhase.Stagger,244,true,dt,true);
            DuelExperiment.Check(a.Samples==1 && b.Samples==0,"Learning from an interrupt");
            a.Observe(FighterPhase.Dodge,13,true,dt,true);
            b.Observe(FighterPhase.Dodge,245,true,dt,true);
            DuelExperiment.Check(a.Estimate(FighterPhase.Dodge,13)==b.Estimate(FighterPhase.Dodge,245),
                "Guessed a direction before movement");
            a.Observe(FighterPhase.Dodge,13,true,dt,true,1f);
            b.Observe(FighterPhase.Dodge,245,true,dt,true,1f);
            DuelExperiment.Check(a.Estimate(FighterPhase.Dodge,13)>b.Estimate(FighterPhase.Dodge,245) &&
                a.Estimate(FighterPhase.Dodge,11)==0,"Stale pose or failure to learn");
            a.Observe(FighterPhase.Ready,14,true,dt,true);
            a.Observe(FighterPhase.Dodge,15,true,dt,true,-1f);
            DuelExperiment.Check(Mathf.Abs(a.Estimate(FighterPhase.Dodge,15)-.72f)<.001f,
                "Transferred a learned forward step to a fresh backstep");
            a.Reset();
            DuelExperiment.Check(a.Samples==0 && a.Age==0,"Pose leaked across rounds");
            Debug.Log($"Duel QA: dodge timing MAE {before/originals:F3} to {learned/repeats:F3}, first and fourth");
            DuelExperiment.Check(originals>0 && repeats>0 && learned/repeats<before/originals,"No improvement from visible steps");
            Debug.Log($"Duel QA: pose timing {tests} samples, {windows} openings, {uncertain} estimates off by >50ms, {early} early");
            DuelExperiment.Check(tests>=80 && windows>0 && uncertain>0 && early==0,"Pose timing audit failed");
        }
    }
}
#endif
