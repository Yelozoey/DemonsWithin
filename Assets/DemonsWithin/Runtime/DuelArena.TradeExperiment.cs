#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifyLaunchTrades(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder, "trades.csv"));
            log.WriteLine("gap,style,case,tap,playerStart,botStart,contact,hpLost,botLost,upPlayer,upBot,fallPlayer,fallBot,follow,starts,pass");
            int passed=0, count=0, simultaneous=0;
            float dt=Time.fixedDeltaTime;
            int Lead(DuelActionAsset move) => Mathf.CeilToInt((move.HitStart-.0001f)/(dt*move.Rate))-1;
            foreach (float distance in new[] { .82f, 1.2f, 1.5f })
            for(int style=0;style<4;style++)
            foreach (string test in new[] { "quick", "ground", "both", "clean" })
            foreach (bool tap in new[] {false,true})
            {
                PlaceDefense(distance,style);
                bool launchLeft = test!="ground";
                bool launchRight = test is "both" or "ground";
                var pMove = launchLeft ? player.Loadout.Styles[style].Launch : player.Loadout.Styles[style].Ground;
                var dMove = launchRight ? demon.Loadout.Styles[style].Launch : demon.GetMove(DuelAction.Quick);
                int pStart = 36-Lead(pMove);
                int dStart = 36-Lead(dMove);
                float pFloor=player.transform.position.y, dFloor=demon.transform.position.y, pUp=0, dUp=0;
                int at=-1, pLand=-1, dLand=-1, started=0;
                bool linked=false, both=false;
                for (int i=0;i<220 && !Finished;i++)
                {
                    bool frozen = hitStopRemaining>0f;
                    int next = combatStep+1;
                    opponent.ExperimentIntent = test=="clean" || next!=dStart || frozen ? new OpponentIntent() :
                        launchRight ? new OpponentIntent(DuelTacticMove.AirChain, action:DuelAction.AirOpener, styleIndex:style) :
                        new OpponentIntent(DuelTacticMove.FastStrike, action:DuelAction.Quick);
                    var press = !frozen && next==pStart ? launchLeft ? DuelAction.AirOpener : DuelAction.Quick :
                        tap && launchLeft && next==pStart+3 && !frozen ? DuelAction.Quick : DuelAction.None;
                    int previous=player.ActionVersion;
                    RunCommand(new Command{press=press});
                    if (frozen) continue;
                    if (previous!=player.ActionVersion && player.Move!=null) ++started;
                    linked |= player.CarryingAirTarget || demon.CarryingAirTarget || player.AirWindow>0 || demon.AirWindow>0;
                    if (at<0 && (filmLeftHit!=StrikeResult.None || filmRightHit!=StrikeResult.None))
                    {
                        at=combatStep;
                        both = filmLeftHit==StrikeResult.Hit && filmRightHit==StrikeResult.Hit;
                    }
                    if (at<0) continue;
                    pUp=Mathf.Max(pUp,player.transform.position.y-pFloor);
                    dUp=Mathf.Max(dUp,demon.transform.position.y-dFloor);
                    if (pLand<0 && !player.IsAirborne && pUp>.05f) pLand=combatStep-at;
                    if (dLand<0 && !demon.IsAirborne && dUp>.05f) dLand=combatStep-at;
                }
                int pLost=player.MaxHealth-player.Health, dLost=demon.MaxHealth-demon.Health;
                bool ok = at==36 && dLost>0;
                if (test=="clean")
                    ok &= !both && linked && pLost==0 && pUp>1.3f && dUp>1.3f && started==(tap?2:1);
                else
                {
                    if (both) simultaneous++;
                    ok &= both && pLost>0 && !linked && started==1 && bufferedAction==DuelAction.None;
                    ok &= launchRight ? pUp is >.25f and <=.54f && pLand>0 && pLand*dt<=.68f : pUp<.08f;
                    ok &= launchLeft ? dUp is >.25f and <=.54f && dLand>0 && dLand*dt<=.68f : dUp<.08f;
                }
                log.WriteLine(FormattableString.Invariant(
                    $"{distance:F2},{style},{test},{tap},{pStart},{dStart},{at},{pLost},{dLost},{pUp:F3},{dUp:F3},{pLand},{dLand},{linked},{started},{ok}"));
                if (ok) ++passed;
                ++count;
            }
            opponent.ExperimentIntent=null;
            Debug.Log($"Duel QA: air trades {passed}/{count}, paired contacts {simultaneous}");
            DuelExperiment.Check(passed==count && simultaneous==72, $"Trade failures {count-passed}");
        }
    }
}
#endif
