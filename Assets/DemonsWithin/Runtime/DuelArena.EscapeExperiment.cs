#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        // A controlled geometry comparison, separate from the opponent AI.
        // Same real player strike and collision checks. The response is fixed
        // before the first step; it never reads active windows or hit timing.
        internal void VerifyEscapeGeometry(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "escape-geometry.csv"));
            file.WriteLine("form,gap,delay,side,intent,started,actual,asset,events,t1,result1,t2,result2,loss,posture,travel,endGap,ready");
            int total = 0, attempted = 0, observed = 0;
            try
            {
                foreach (int style in new[] { 2, 3 })
                foreach (float gap in new[] { .95f, 1.15f, 1.4f, 1.75f, 2.1f })
                foreach (int delay in new[] { 8, 10, 12, 14, 16 })
                foreach (int side in new[] { -1, 1 })
                foreach (string label in new[] { "stand", "hold", "step", "fight", "long", "angled", "back" })
                {
                    PlaceDefense(gap, style);
                    var origin = demon.transform.position;
                    var dir = new Vector2(side, 0f);
                    var motion = label switch
                    {
                        "hold" => new OpponentIntent(DuelTacticMove.Guard),
                        "step" => new OpponentIntent(DuelTacticMove.Avoid, dir, DuelAction.Dodge),
                        "fight" => new OpponentIntent(DuelTacticMove.FightAvoid, dir, DuelAction.Dodge),
                        "long" => new OpponentIntent(DuelTacticMove.Dodge, dir, DuelAction.Dodge),
                        "angled" => new OpponentIntent(DuelTacticMove.Dodge,
                            (dir + Vector2.down * .7f).normalized, DuelAction.Dodge),
                        "back" => new OpponentIntent(DuelTacticMove.Dodge, Vector2.down, DuelAction.Dodge),
                        _ => default
                    };
                    string actual = "", asset = "";
                    int start = -1, started = -1, first = -1, second = -1, count = 0, ready = -1;
                    var one = StrikeResult.None;
                    var two = StrikeResult.None;
                    float travel = 0f;
                    for (int i = 0; i < 155; ++i)
                    {
                        bool active = start >= 0 && combatStep - start + 1 >= delay &&
                            (label == "hold" || started < 0);
                        opponent.ExperimentIntent = active ? motion : default(OpponentIntent);
                        filmLeftHit = StrikeResult.None;
                        RunCommand(new Command { press = i == 0 ? DuelAction.Quick : DuelAction.None });
                        if (start < 0 && player.Move != null) start = combatStep;
                        if (start < 0) continue;
                        if (started < 0 && demon.Phase is FighterPhase.Dodge or FighterPhase.Guard)
                        {
                            started = combatStep - start;
                            actual = demon.Phase == FighterPhase.Guard ? "Guard" : demon.DirectionalDodgeMove.ToString();
                            asset = demon.CurrentAction?.name ?? "";
                            DuelExperiment.Check(started >= delay && motion.Move.ToString() == actual,
                                $"Unplanned evasion {style}/{gap}/{delay}/{side}/{label}: {started} {actual}");
                        }
                        if (demon.Phase == FighterPhase.Dodge)
                            travel = Mathf.Max(travel, Vector3.ProjectOnPlane(demon.transform.position-origin, Vector3.up).magnitude);
                        if (filmLeftHit != StrikeResult.None)
                        {
                            if (count++ == 0) { first = combatStep-start; one = filmLeftHit; }
                            else if (count == 2) { second = combatStep-start; two = filmLeftHit; }
                        }
                        if (started >= 0 && ready < 0 && demon.Phase != FighterPhase.Guard && demon.CanAct)
                            ready = combatStep - start;
                        if (player.Move == null && (label is "hold" or "stand" || ready >= 0)) break;
                    }
                    DuelExperiment.Check(start > 0 && count > 0, $"Missing swing {style}/{gap}/{delay}/{side}/{label}");
                    float range = Vector3.ProjectOnPlane(player.transform.position-demon.transform.position, Vector3.up).magnitude;
                    file.WriteLine(FormattableString.Invariant($"{style},{gap:F2},{delay},{side},{label},{started},{actual},{asset},{count},{first},{one},{second},{two},{demon.MaxHealth-demon.Health},{demon.Posture:F2},{travel:F3},{range:F3},{ready}"));
                    total++;
                    if (label is not ("hold" or "stand"))
                    {
                        attempted++;
                        if (started == delay) observed++;
                    }
                }
            }
            finally { opponent.ExperimentIntent = null; }
            DuelExperiment.Check(total == 700 && observed > 0, "Incomplete escape comparison");
            Debug.Log($"Duel QA: escape geometry {total}, motions at requested step {observed}/{attempted}");
        }
    }
}
#endif
