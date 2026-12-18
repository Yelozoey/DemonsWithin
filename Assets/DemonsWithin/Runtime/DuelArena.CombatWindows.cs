#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifyCombatWindows(string folder, bool measureBreak = false)
        {
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position - playerSpawn.position, Vector3.up).normalized;
            var rows = new List<string> { "attack,gap,defense,delay,clip,result,step,hpLost,posture,enemyPosture,playerDamage,enemyDamage,advance,perfect" };
            var follow = new List<string> { "style,gap,first,firstStep,next,nextStep,result,guardStep,damage" };
            var punish = new List<string> { "style,delay,missStep,gapAtMiss,gapAtPress,guardStep,reply,replyStep,result,damage,taken" };
            var chain = new List<string> { "delay,missStep,secondStep,pressStep,verdictStep,result,damage,taken" };
            try
            {
                StartReplay(1214);
                File.WriteAllText(Path.Combine(folder,"rules.txt"), System.FormattableString.Invariant(
                    $"version={roundRules.Version},dt={Time.fixedDeltaTime},hp={player.MaxHealth}/{demon.MaxHealth},posture={roundRules.MaxPosture},break={roundRules.PostureBreakDuration},delay={roundRules.PostureRecoveryDelay},recovery={roundRules.PostureRecovery}"));
                foreach (var gap in new[] { 1.6f, 2.4f, 3.2f, 4f })
                {
                    foreach (string attack in new[] { "Quick", "Delayed", "Thrust", "Fist", "Snap", "Spin", "Sweep" })
                    {
                        Test(attack, gap, "wait", -1);
                        Test(attack, gap, "guard", 0);
                        if (gap > 2.4f) continue;
                        foreach (string defense in new[] { "parry", "mikiri", "dodge" })
                            for (int delay = 0; delay <= 32; delay++) Test(attack, gap, defense, delay);
                    }
                    for (int i = 0; i < 4; i++) Follow(i, gap);
                    foreach (string attack in new[] { "Fist", "Snap", "Spin", "Sweep", "Thrust", "Delayed" })
                    foreach (string response in new[] { "back", "side" })
                    foreach (int delay in new[] { 0, 5, 10 })
                        Test(attack, gap, response, delay);
                }
                for (int i = 0; i < 4; i++)
                    for (int delay = 1; delay <= 75; delay++) Punish(i, delay);
                for (int delay = 1; delay <= 75; delay++) Punish(0, delay, true);
                if (measureBreak)
                {
                    opponent.ExperimentIntent = null;
                    VerifyPractice(folder);
                    VerifyBreakControls(folder, Place);
                    legacyBreakInput = true;
                    try
                    {
                        MeasureBreaks(folder, Place, null);
                        MeasureBreaks(folder, Place, roundRules.WithTestBreakDuration(.82f));
                    }
                    finally { legacyBreakInput = false; }
                    MeasureBreaks(folder, Place, null);
                    using var sweep = new StreamWriter(Path.Combine(folder, "chase.csv"));
                    sweep.WriteLine("gap,retreat,queue,delay,first,missStep,distance,second,pressed,result,dealt,taken");
                    foreach (float gap in new[] { 3.2f, 3.6f, 4f, 4.4f, 4.8f })
                    foreach (int retreat in new[] { 0, 5 })
                    foreach (bool queue in new[] { false, true })
                        for (int delay = 1; delay <= 75; delay++)
                            Punish(0, delay, queue, sweep, gap, retreat);
                }
            }
            finally
            {
                opponent.ExperimentIntent = null;
                File.WriteAllLines(Path.Combine(folder, "windows.csv"), rows);
                File.WriteAllLines(Path.Combine(folder, "follow.csv"), follow);
                File.WriteAllLines(Path.Combine(folder, "punish.csv"), punish);
                File.WriteAllLines(Path.Combine(folder, "chain.csv"), chain);
            }

            void Place(float gap)
            {
                StartReplay(1214);
                roundCounted = true;
                guard = false;
                movement = Vector2.zero;
                player.ResetFighter(center - axis * (.5f * gap), Quaternion.LookRotation(axis));
                demon.ResetFighter(center + axis * (.5f * gap), Quaternion.LookRotation(-axis));
                Physics.SyncTransforms();
            }

            void Test(string attack, float gap, string defense, int delay)
            {
                Place(gap);
                Vector3 spawn = demon.transform.position;
                int index = System.Array.IndexOf(new[] { "Fist", "Snap", "Spin", "Sweep" }, attack);
                var action = attack switch { "Delayed" => DuelAction.Delayed, "Thrust" => DuelAction.Thrust, _ => DuelAction.Quick };
                var mode = index >= 0 ? DuelTacticMove.GroundChain : action == DuelAction.Quick ? DuelTacticMove.FastStrike :
                    action == DuelAction.Delayed ? DuelTacticMove.DelayedStrike : DuelTacticMove.Thrust;
                var command = defense switch { "parry" => DuelAction.Parry, "mikiri" => DuelAction.Mikiri,
                    "dodge" => DuelAction.Dodge, _ => DuelAction.None };
                for (int t = 0; t < 90; t++)
                {
                    opponent.ExperimentIntent = t == 0 ? new OpponentIntent(mode, action: action, styleIndex: index) : default(OpponentIntent);
                    Vector2 travel = Vector2.zero;
                    if (t >= delay && defense is "back" or "side")
                    {
                        var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                        var direction = defense == "back" ? -axis : Vector3.Cross(Vector3.up, axis);
                        travel = new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, front), direction),
                            Vector3.Dot(front, direction));
                    }
                    RunCommand(new Command { movement = travel, block = defense == "guard",
                        press = t == delay ? command : DuelAction.None });
                    var result = observation.LastOpportunity;
                    if (result == null) continue;
                    var move = result.Move;
                    float advance = Vector3.Dot(spawn - demon.transform.position, axis);
                    rows.Add(System.FormattableString.Invariant($"{attack},{gap:F1},{defense},{delay},{move.name},{result.Result},{result.EndStep-result.StartStep},{player.MaxHealth-player.Health},{player.Posture:F2},{demon.Posture:F2},{roundRules.ScaleDamage(move.Damage, true)},{roundRules.ScaleDamage(move.Damage, false)},{advance:F3},{player.PerfectDodge}"));
                    Check(result.Result != StrikeResult.None, "Incomplete first strike");
                    return;
                }
                Check(false, $"No verdict {attack} {gap} {defense}");
            }

            // Retreat from 4m until the first miss. Stop, then reply with the same Fist opener.
            // Hold guard after starting the move. In the paired Fist trial also buffer a second punch.
            void Punish(int index, int delay, bool queue = false, StreamWriter sweep = null,
                float gap = 4f, int retreat = 0)
            {
                Place(gap);
                player.SelectStyle(0);
                int missStep = -1, guardStep = -1;
                float distance = 0, atPress = 0;
                string reply = null;
                int second = -1, pressed = -1;
                DuelActionAsset firstMove = null;
                for (int t = 0; t < 160; t++)
                {
                    opponent.ExperimentIntent = t == 0 || (queue && t == 4)
                        ? new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: index)
                        : new OpponentIntent(DuelTacticMove.Guard);
                    var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                    bool press = missStep >= 0 && combatStep + 1 == missStep + delay;
                    if (press)
                        atPress = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up).magnitude;
                    filmLeftHit = filmRightHit = StrikeResult.None;
                    RunCommand(new Command {
                        movement = missStep < 0 && t >= retreat ? new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, front), -axis),
                            Vector3.Dot(front, -axis)) : Vector2.zero,
                        press = press ? DuelAction.Quick : DuelAction.None });
                    if (guardStep < 0 && demon.Phase == FighterPhase.Guard) guardStep = combatStep;
                    if (missStep < 0 && observation.LastOpportunity != null)
                    {
                        if (sweep != null && observation.LastOpportunity.Result == StrikeResult.Hit)
                        {
                            sweep.WriteLine(System.FormattableString.Invariant($"{gap:F1},{retreat},{queue},{delay},Hit,-1,0,-1,-1,Caught,0,{player.MaxHealth-player.Health}"));
                            return;
                        }
                        Check(observation.LastOpportunity.Result == StrikeResult.Miss, "Retreat failed");
                        missStep = combatStep;
                        distance = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up).magnitude;
                    }
                    if (t == 0) firstMove = demon.Move;
                    if (second < 0 && demon.Move != null && demon.Move != firstMove &&
                        demon.Phase == FighterPhase.Windup) second = combatStep;
                    if (press)
                    {
                        pressed = combatStep;
                        reply = player.Move?.name;
                    }
                    if (queue || sweep != null)
                    {
                        if (filmLeftHit == StrikeResult.None && filmRightHit != StrikeResult.Hit) continue;
                        string outcome = filmRightHit == StrikeResult.Hit
                            ? (filmLeftHit == StrikeResult.Hit ? "Trade" : "Interrupted") : filmLeftHit.ToString();
                        if (sweep != null)
                            sweep.WriteLine(System.FormattableString.Invariant($"{gap:F1},{retreat},{queue},{delay},Miss,{missStep},{distance:F3},{second},{pressed},{outcome},{demon.MaxHealth-demon.Health},{player.MaxHealth-player.Health}"));
                        else
                            chain.Add($"{delay},{missStep},{second},{pressed},{combatStep},{outcome},{demon.MaxHealth-demon.Health},{player.MaxHealth-player.Health}");
                        return;
                    }
                    if (filmLeftHit == StrikeResult.None) continue;
                    Check(reply != null, "Reply did not start");
                    punish.Add(System.FormattableString.Invariant($"{index},{delay},{missStep},{distance:F3},{atPress:F3},{guardStep},{reply},{combatStep},{filmLeftHit},{demon.MaxHealth-demon.Health},{player.MaxHealth-player.Health}"));
                    return;
                }
                Check(false, $"Missing reply {index}/{delay}");
            }

            void Follow(int index, float gap)
            {
                Place(gap);
                int guardStep = -1;
                DuelOpportunity first = null;
                for (int t = 0; t < 145; t++)
                {
                    opponent.ExperimentIntent = t is 0 or 4 ? new OpponentIntent(DuelTacticMove.GroundChain,
                        action: DuelAction.Quick, styleIndex: index) : default(OpponentIntent);
                    RunCommand(new Command { block = first != null });
                    if (guardStep < 0 && player.Phase == FighterPhase.Guard) guardStep = combatStep;
                    var result = observation.LastOpportunity;
                    if (result == null) continue;
                    first ??= result;
                    if (first == result) continue;
                    follow.Add(System.FormattableString.Invariant($"{index},{gap:F1},{first.Result},{first.EndStep},{result.Move.name},{result.EndStep},{result.Result},{guardStep},{player.MaxHealth-player.Health}"));
                    return;
                }
                Check(false, $"Missing second action {index}/{gap}");
            }
        }
    }
}
#endif
