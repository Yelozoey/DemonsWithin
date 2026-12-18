#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifyClosing(string folder)
        {
            using var output = new StreamWriter(Path.Combine(folder, "closing.csv"));
            output.WriteLine("side,style,method,gap,contact,settled,airborne,held,releaseClip,sourcePhase,targetPhase,sourceHeight,targetHeight,won,turn,angle,pass");
            int total = 0, ok = 0;
            float dt = Time.fixedDeltaTime;
            foreach (bool bot in new[] { false, true })
            for (int style = 0; style < 4; style++)
            foreach (var method in new[] { "ground", "lift", "follow" })
            foreach (float gap in new[] { 1.2f, 1.61f })
            {
                PlaceDefense(gap, style);
                styleSaved = true;
                var attacker = bot ? demon : player;
                var victim = bot ? player : demon;
                attacker.SelectStyle(style);
                var view = attacker.GetComponent<FighterPresentation>();
                var clip = attacker.Loadout.Styles[style].Launch;
                int hp = method == "follow" ? roundRules.ScaleDamage(clip.Damage, !bot) + 1 : 1;
                victim.ReceiveStrike(StrikeResult.Hit, victim.Health - hp);
                opponent.ExperimentIntent = new OpponentIntent();
                for (int tick = 0; tick < 70; tick++) RunCommand(default);
                DuelExperiment.Check(victim.CanAct && !attacker.WonRound && leftString.Hits == 0 && rightString.Hits == 0,
                    "Round reset leaked into the next match");
                float h = attacker.transform.position.y, v = victim.transform.position.y;
                int ko = -1, settled = -1, held = 0, pushed = 0;
                bool flew = false, wentDown = false;
                string turn = "";
                for (int tick = 0; tick < 335; tick++)
                {
                    var action = tick == 0 ? method == "ground" ? DuelAction.Quick : DuelAction.AirOpener :
                        method == "follow" && !Finished && attacker.AirWindow > 0f && attacker.CanAct && pushed == 1
                        ? DuelAction.Quick : DuelAction.None;
                    if (action != DuelAction.None) pushed++;
                    if (bot) opponent.ExperimentIntent = action != DuelAction.None
                        ? new OpponentIntent(method == "ground" ? DuelTacticMove.GroundChain : DuelTacticMove.AirChain,
                            action: action, styleIndex: style)
                        : new OpponentIntent();
                    RunCommand(new Command { press = bot ? DuelAction.None : action });
                    view.SampleFlow(dt);
                    if (attacker.TurnMotion != null && attacker.WonRound) turn = attacker.TurnMotion.name;
                    flew |= victim.IsAirborne;
                    if (Finished && ko < 0) ko = tick;
                    if (ko < 0) continue;
                    if (hitStopRemaining > .0001f) held++;
                    wentDown |= victim.Phase == FighterPhase.Down;
                    if (settled < 0 && !attacker.IsAirborne && !victim.IsAirborne &&
                        attacker.Phase == FighterPhase.Ready && victim.Phase == FighterPhase.Down)
                        settled = tick - ko;
                    if (tick - ko > 145) break;
                }
                float dh = attacker.transform.position.y - h, dv = victim.transform.position.y - v;
                float angle = Vector3.Angle(attacker.transform.forward,
                    Vector3.ProjectOnPlane(victim.transform.position - attacker.transform.position, Vector3.up));
                bool pass = angle < 38.1f && attacker.TurnMotion == null &&
                    ko >= 0 && wentDown && held == 7 && settled is > 0 and < 100 &&
                    attacker.WonRound && attacker.CanAct && attacker.CurrentAction == null && !victim.WonRound &&
                    attacker.Phase == FighterPhase.Ready && victim.Phase == FighterPhase.Down &&
                    !attacker.WantsMovement && attacker.ActualVelocity.sqrMagnitude < .001f &&
                    !victim.IsAirborne && !attacker.IsAirborne && Mathf.Abs(dh) < .18f && Mathf.Abs(dv) < .18f &&
                    (method != "follow" || flew);
                total++;
                if (pass) ok++;
                output.WriteLine(FormattableString.Invariant($"{(bot ? "demon" : "player")},{style},{method},{gap},{ko},{settled},{flew},{held},{view.PlayingClip?.name},{attacker.Phase},{victim.Phase},{dh:F3},{dv:F3},{attacker.WonRound},{turn},{angle:F2},{pass}"));
            }
            opponent.ExperimentIntent = null;
            Debug.Log($"Duel QA: closing {ok}/{total}");
            CheckStrings(folder);
            CheckAirEchoes(folder);
            DuelExperiment.Check(ok == total, $"Closing {ok}/{total}");
        }

        // The first launch in each half is scripted to isolate follow-up selection.
        // Demonstration, contacts, action clocks, landing and all copied links run live.
        private void CheckAirEchoes(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder, "air-echo.csv"));
            log.WriteLine("style,route,gap,delay,demonstrations,known,dive,starts,links,hits,dives,sameTempo,playerDamage,pass");
            int passed = 0, rows = 0;
            for (int style = 0; style < 4; style++)
            foreach (string route in new[] { "stop", "short", "full", "dive", "blocked" })
            foreach (float gap in new[] { 1.2f, 1.68f })
            foreach (int delay in new[] { 0, 8 })
            {
                PlaceDefense(gap, style);
                var startP = player.transform.position;
                var startD = demon.transform.position;
                var faceP = player.transform.rotation;
                var faceD = demon.transform.rotation;
                var memory = opponent.Mirror.Air;
                var launch = player.Loadout.Styles[style].Launch;
                int number = route == "stop" ? 1 : route == "short" ? 2 : style == 0 ? 4 : 3;
                bool dive = route is "dive" or "blocked";
                int waits = 0, example = 0;
                bool rose = false, diving = false;
                opponent.ExperimentIntent = new OpponentIntent();
                for (int tick = 0; tick < 360; tick++)
                {
                    var action = tick == 0 ? DuelAction.AirOpener : DuelAction.None;
                    if (!diving && player.AirWindow > 0 && player.CanAct && leftString.Hits < number && ++waits > delay)
                    {
                        action = DuelAction.Quick;
                        waits = 0;
                    }
                    if (dive && !diving && leftString.Hits >= number && player.Move?.Space == ActionSpace.Air &&
                        player.ActionFrame > player.Move.LastHitEnd + 4 && hitStopRemaining <= 0)
                    {
                        action = DuelAction.AirDive;
                        diving = true;
                    }
                    RunCommand(new Command { press = action });
                    if (tick == 0) example = combatStep;
                    rose |= player.IsAirborne;
                    if (rose && !player.IsAirborne && player.CanAct && hitStopRemaining <= 0) break;
                }
                int known = memory.Known(launch, out bool finisher);
                player.ResetFighter(startP, faceP);
                demon.ResetFighter(startD, faceD);
                demon.SelectStyle(style);
                Physics.SyncTransforms();
                opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.AirChain,
                    action: DuelAction.AirOpener, styleIndex: style);
                RunCommand(new Command { block = route == "blocked" });
                int opener = combatStep;
                memory.Arm(demon.Move, opener);
                opponent.ExperimentIntent = null;
                int starts = demon.Move == launch ? 1 : 0;
                for (int tick = 0; tick < 360; tick++)
                {
                    int was = demon.ActionVersion;
                    RunCommand(new Command { block = route == "blocked" });
                    if (demon.ActionVersion != was && demon.Move != null) starts++;
                    if (demon.Phase == FighterPhase.Landing || tick > 10 && !demon.IsAirborne && demon.CanAct) break;
                }
                bool tempo = true;
                foreach (var entry in memory.Events())
                    tempo &= Mathf.Abs((entry.start - opener) - (entry.example - example)) <= 1 &&
                        (entry.exampleDive == 0 || entry.diveStart - opener == entry.exampleDive - example);
                int expected = route == "blocked" ? 1 : number + (dive ? 1 : 0);
                bool pass = memory.Demonstrations == 1 && known == number + (dive ? 1 : 0) &&
                    finisher == dive && starts == expected && memory.Links == starts - 1 &&
                    memory.Hits == memory.Links && memory.Dives == (route == "dive" ? 1 : 0) && tempo;
                log.WriteLine(FormattableString.Invariant($"{style},{route},{gap},{delay},{memory.Demonstrations},{known},{finisher},{starts},{memory.Links},{memory.Hits},{memory.Dives},{tempo},{player.MaxHealth-player.Health},{pass}"));
                rows++;
                if (pass) passed++;
            }
            Debug.Log($"Duel QA: authentic air echoes {passed}/{rows}");
            DuelExperiment.Check(passed == rows, $"Air echoes {passed}/{rows}");
        }

        private void CheckStrings(string folder)
        {
            using var output = new StreamWriter(Path.Combine(folder, "strings.csv"));
            output.WriteLine("style,gap,expected,hits,damage,full,best,openers,scale,landing,pass");
            int total = 0, ok = 0;
            for (int style = 0; style < 4; ++style)
            foreach (float gap in new[] { 1.15f, 1.48f, 1.72f })
            {
                PlaceDefense(gap, style);
                opponent.ExperimentIntent = new OpponentIntent();
                int count = style == 0 ? 4 : 3;
                bool diving = false;
                int full = 0, last = -1;
                for (int tick = 0; tick < 300; ++tick)
                {
                    DuelAction action = tick == 0 ? DuelAction.AirOpener :
                        !diving && player.AirWindow > 0f && player.CanAct && leftString.Hits < count
                        ? DuelAction.Quick : DuelAction.None;
                    if (!diving && leftString.Hits >= count && player.Move?.Space == ActionSpace.Air &&
                        player.ActionFrame > player.Move.LastHitEnd + 4 && hitStopRemaining <= 0)
                    {
                        diving = true;
                        action = DuelAction.AirDive;
                    }
                    RunCommand(new Command { press = action });
                    if (player.Move != null && player.ActionVersion != last)
                    {
                        last = player.ActionVersion;
                        if (player.Move.Damage > 0)
                            full += roundRules.ScaleDamage(player.Move.Damage, true);
                    }
                    if (diving && !player.IsAirborne && player.CanAct) break;
                }
                var hits = leftString;
                int lost = demon.MaxHealth - demon.Health;
                float landing = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).magnitude;
                bool pass = landing > .92f && hits.Hits == count + 1 && hits.Best == hits.Hits && hits.Damage == lost &&
                    lost < full && hits.Scale == .58f && opponent.Imitation.Count == 1 &&
                    opponent.Mirror.Snapshot().playerOpeners == 1 && recap.Openers == 1;
                output.WriteLine(FormattableString.Invariant($"{style},{gap},{count + 1},{hits.Hits},{lost},{full},{hits.Best},{opponent.Imitation.Count},{hits.Scale:F2},{landing:F2},{pass}"));
                total++;
                if (pass) ok++;
            }
            opponent.ExperimentIntent = null;
            Debug.Log($"Duel QA: strings {ok}/{total}");
            DuelExperiment.Check(ok == total, $"Strings {ok}/{total}");
        }
    }
}
#endif
