#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private void VerifyPractice(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder, "practice.csv"));
            using var replies = new StreamWriter(Path.Combine(folder, "replies.csv"));
            replies.WriteLine("prior,double,delay,damage,taken,after");
            log.WriteLine("mode,double,wait,answer,opening,damage,taken,result");
            try
            {
                comboTraining = true;
                CyclePractice();
                Trial(false, 1, true);
                Trial(false, 1, false);
                CyclePractice();
                Trial(false, 1, true);
                Trial(true, 1, true);
                Trial(true, 10, true);
                Trial(false, 10, false);
                CyclePractice();
                Check(practice == Practice.ReadReply && practiceReplies.Samples == 0, "Training history leaked");
                Trial(false, 1, true);
                Trial(false, 8, true);
                Trial(true, 1, true);
                Trial(true, 9, true);
                Trial(false, 10, true);
                Trial(false, 12, true);
                Trial(false, 1, true);
                Trial(false, 2, true);
                Trial(true, 2, true);
                CyclePractice();
                Check(practiceReplies.Samples == 0 && opponent.MissReplies.Samples == 0, "Practice history leaked");
                Check(!PracticeActive && practiceResult == null && combatStep == 0, "Dummy did not reset");
            }
            finally
            {
                practice = Practice.Dummy;
                comboTraining = false;
                ResetDuel();
            }

            void Trial(bool chain, int wait, bool answer)
            {
                ResetDuel();
                bool adaptive = practice == Practice.ReadReply;
                if (adaptive) Check(practiceDouble == chain, "Wrong choice before the player acted");
                else practiceDouble = chain;
                player.SelectStyle(0);
                bool counter = practice == Practice.Counter;
                int first = -1;
                var axis = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up).normalized;
                bool replied = false;
                for (int tick = 0; tick < 260 && practiceResult == null; tick++)
                {
                    var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                    bool press = !replied && answer && first >= 0 && combatStep + 1 >= first + wait;
                    replied |= press;
                    RunCommand(new Command {
                        movement = answer && !counter && first < 0 ? new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, front), -axis), Vector3.Dot(front, -axis)) : Vector2.zero,
                        press = press ? DuelAction.Quick : answer && counter && combatStep == practiceStart + 3 ? DuelAction.Mikiri : DuelAction.None });
                    if (first < 0 && practiceOpening) first = combatStep;
                }
                int damage = demon.MaxHealth - demon.Health, taken = player.MaxHealth - player.Health;
                if (adaptive)
                    replies.WriteLine($"{expectedReply},{practiceDouble},{wait},{damage},{taken},{practiceReplies.Read}");
                else
                    log.WriteLine($"{practice},{chain},{wait},{answer},{first},{damage},{taken},{practiceResult}");
                bool success = answer && (!chain || wait >= 9);
                Check(practiceResult != null && (success ? damage > 0 && taken == 0 : damage == 0 && taken > 0),
                    $"Practice {practice}/{chain}/{wait}/{answer} failed: {practiceResult}");
            }
        }

        private void VerifyBreakControls(string folder, Action<float> place)
        {
            using var log = new StreamWriter(Path.Combine(folder, "controls.csv"));
            log.WriteLine("style,command,warningSteps,queued,reply,first,last");
            for (int style = 0; style < 4; style++)
            foreach (string command in new[] { "attack", "idle", "guard", "override", "reset", "early", "interrupt" })
            {
                place(1.6f);
                player.SelectStyle(style);
                demon.AddPosturePressure(demon.CurrentMaxPosture - 1);
                filmLeftHit = filmRightHit = StrikeResult.None;
                int warnings = 0;
                for (int i = 0; i < 15 && filmRightHit == StrikeResult.None; i++)
                {
                    opponent.ExperimentIntent = i == 0
                        ? new OpponentIntent(DuelTacticMove.Thrust, action: DuelAction.Thrust) : default(OpponentIntent);
                    RunCommand(new Command { press = i == 4 ? DuelAction.Mikiri :
                        i == 9 && command == "early" ? DuelAction.Quick : DuelAction.None });
                    if (CurrentFightCue() == FightCue.Thrust) warnings++;
                }
                Check(warnings > 0 && filmRightHit == StrikeResult.Mikiri && demon.IsPostureBroken, "Missing tell or break");
                if (command != "early") Check(CurrentFightCue() == FightCue.Opening, "Missing opening");
                opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.Guard);
                bool requested = command is not ("idle" or "early");
                RunCommand(new Command { press = requested ? DuelAction.Quick : DuelAction.None });
                Check(heldBreakReply == requested && (CurrentFightCue() == FightCue.Buffered) == requested,
                    "Unexpected break input");
                if (command == "reset") place(1.6f);
                if (command == "interrupt") player.ReceiveStrike(StrikeResult.Hit, 1);
                DuelActionAsset reply = null;
                var first = StrikeResult.None;
                for (int tick = 0; tick < 72; tick++)
                {
                    RunCommand(new Command { block = command == "guard",
                        press = command == "override" && tick == 14 ? DuelAction.Thrust : DuelAction.None });
                    if (player.Move?.Attack == true) reply ??= player.Move;
                    if (first == StrikeResult.None) first = filmLeftHit;
                }
                Check(command == "attack" ? reply != null && !reply.IsThrust :
                    command == "override" ? reply?.IsThrust == true : reply == null, $"Unexpected reply {style}/{command}");
                Check(!heldBreakReply && CurrentFightCue() == FightCue.None, "Stale break cue");
                log.WriteLine($"{style},{command},{warnings},{requested},{reply?.name},{first},{filmLeftHit}");
            }

            place(1.6f);
            player.AddPosturePressure(player.CurrentMaxPosture);
            Check(CurrentFightCue() == FightCue.Vulnerable, "Missing player break cue");
            try
            {
                paused = true;
                Check(CurrentFightCue() == FightCue.None, "Cue during pause");
                paused = false;
                comboTraining = true;
                Check(CurrentFightCue() == FightCue.None, "Cue during training");
                comboTraining = false;
                spectatorSetup = new DuelSpectatorSetup();
                Check(CurrentFightCue() == FightCue.None, "Cue during spectator mode");
                spectatorSetup = null;
                demon.ReceiveStrike(StrikeResult.Hit, demon.Health);
                Check(CurrentFightCue() == FightCue.None, "Cue after round");
            }
            finally
            {
                paused = comboTraining = false;
                spectatorSetup = null;
                place(1.6f);
            }
        }

        private void MeasureBreaks(string folder, Action<float> place, DuelMatchRules alternate)
        {
            string suffix = !legacyBreakInput ? "-live.csv" : alternate == null ? ".csv" : "-082.csv";
            using var counters = new StreamWriter(Path.Combine(folder, "counters" + suffix));
            counters.WriteLine("attack,gap,loaded,reply,delay,defense,distance,broken,start,contact,result,damage,guard,recovered");
            using var chains = new StreamWriter(Path.Combine(folder, "pressure" + suffix));
            chains.WriteLine("style,gap,loaded,first,broken,second,delay,result,damage,recovered,secondDamage");
            foreach (float gap in new[] { 1.6f, 2.4f, 3.2f, 4f })
            foreach (bool loaded in new[] { false, true })
            {
                for (int style = 0; style < 4; style++)
                    Pressure(style, gap, loaded);
                if (gap > 3.2f) continue;
                foreach (var attack in new[] { DuelAction.Quick, DuelAction.Delayed, DuelAction.Thrust })
                {
                    if (attack == DuelAction.Quick && gap > 1.6f) continue;
                    foreach (var reply in new[] { DuelAction.Quick, DuelAction.Thrust })
                        for (int delay = 1; delay <= 50; delay++)
                            Counter(attack, gap, loaded, reply, delay);
                }
            }

            void Reset(float gap, bool loaded, int style)
            {
                place(gap);
                if (alternate != null)
                {
                    player.SetRoundRules(alternate);
                    demon.SetRoundRules(alternate);
                }
                player.SelectStyle(style);
                filmLeftHit = filmRightHit = StrikeResult.None;
                if (loaded) demon.AddPosturePressure(demon.CurrentMaxPosture - 1);
            }

            void Counter(DuelAction attack, float gap, bool loaded, DuelAction reply, int delay)
            {
                Reset(gap, loaded, 0);
                bool thrust = attack == DuelAction.Thrust;
                var mode = thrust ? DuelTacticMove.Thrust :
                    attack == DuelAction.Quick ? DuelTacticMove.FastStrike : DuelTacticMove.DelayedStrike;
                var defense = thrust ? DuelAction.Mikiri : DuelAction.Parry;
                int input = thrust ? 4 : attack == DuelAction.Quick ? 2 : 9;
                int origin = -1, start = -1, contact = -1, block = -1, recovered = -1;
                float distance = 0;
                bool broke = false, sent = false;
                for (int tick = 0; tick < 135; tick++)
                {
                    opponent.ExperimentIntent = tick == 0 ? new OpponentIntent(mode, action: attack)
                        : origin < 0 ? default(OpponentIntent) : new OpponentIntent(DuelTacticMove.Guard);
                    bool press = !sent && origin >= 0 && hitStopRemaining <= 0 && combatStep + 1 == origin + delay;
                    sent |= press;
                    RunCommand(new Command { press = tick == input ? defense : press ? reply : DuelAction.None });
                    if (origin < 0)
                    {
                        if (filmRightHit == StrikeResult.None) continue;
                        Check(filmRightHit == (thrust ? StrikeResult.Mikiri : StrikeResult.Parried), $"Defense failed {attack}/{gap}");
                        origin = combatStep;
                        broke = demon.IsPostureBroken;
                        distance = Vector3.Distance(player.transform.position, demon.transform.position);
                        continue;
                    }
                    int elapsed = combatStep - origin;
                    if (start < 0 && player.Move?.Attack == true) start = elapsed;
                    if (contact < 0 && filmLeftHit != StrikeResult.None) contact = elapsed;
                    if (block < 0 && demon.Phase == FighterPhase.Guard) block = elapsed;
                    if (broke && recovered < 0 && !demon.IsPostureBroken) recovered = elapsed;
                    if (elapsed >= 85) break;
                }
                Check(sent && broke == loaded && (start < 0) == (contact < 0), "Incomplete counter");
                counters.WriteLine(FormattableString.Invariant($"{attack},{gap:F1},{loaded},{reply},{delay},{filmRightHit},{distance:F3},{broke},{start},{contact},{filmLeftHit},{demon.MaxHealth-demon.Health},{block},{recovered}"));
            }

            void Pressure(int style, float gap, bool loaded)
            {
                Reset(gap, loaded, style);
                opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.Guard);
                int first = -1, second = -1, hp = 0, damage = 0, recovered = -1, secondDamage = 0;
                var result = StrikeResult.None;
                bool broke = false;
                DuelActionAsset opener = null;
                for (int tick = 0; tick < 165; tick++)
                {
                    filmLeftHit = StrikeResult.None;
                    int before = demon.Health;
                    RunCommand(new Command { press = tick is 0 or 4 ? DuelAction.Quick : DuelAction.None });
                    if (tick == 0) opener = player.Move;
                    if (broke && recovered < 0 && !demon.IsPostureBroken)
                    {
                        recovered = combatStep - first;
                        Check(demon.Posture == 0, "Posture did not clear");
                    }
                    if (filmLeftHit == StrikeResult.None) continue;
                    if (first < 0)
                    {
                        Check(filmLeftHit == StrikeResult.Guarded, $"Unexpected opener {style}/{gap}/{filmLeftHit}");
                        first = combatStep;
                        hp = demon.Health;
                        broke = demon.IsPostureBroken;
                    }
                    else if (player.Move != opener && second < 0)
                    {
                        second = combatStep;
                        result = filmLeftHit;
                        damage = hp - demon.Health;
                        secondDamage = before - demon.Health;
                    }
                }
                Check(second > first && broke == loaded, $"Missing follow-up {style}/{gap}");
                chains.WriteLine(FormattableString.Invariant($"{style},{gap:F1},{loaded},{first},{broke},{second},{second-first},{result},{damage},{recovered},{secondDamage}"));
            }
        }
    }
}
#endif
