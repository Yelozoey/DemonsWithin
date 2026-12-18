#if UNITY_EDITOR
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifyReturnOrigins(string folder)
        {
            using var file = new StreamWriter(Path.Combine(folder, "return-origins.csv"));
            file.WriteLine("style,test,origin,step,forecast,count,first,second,due,pass");
            int checkedRows = 0;
            for (int style = 0; style < 4; style++)
            {
                int frame = 0;
                var read = new DuelReturnRead();
                var move = player.Loadout.Styles[style].Launch;
                var hit = StrikeResult.Hit;
                var denied = StrikeResult.Guarded;
                var free = StrikeResult.None;
                const float dt = .02f;
                Run(hit, "first_hit", false);
                Run(denied, "first_block", false);
                Run(free, "first_jump", false);
                Run(hit, "second_hit", false);
                Run(StrikeResult.Miss, "second_denial", false);
                Run(hit, "known_hit", true);
                Run(free, "second_jump", false);
                Run(StrikeResult.Dodged, "known_denial", true);
                Run(free, "known_jump", true);
                Run(hit, "skip_next", true, skip: true);
                Run(hit, "lost_hit", false);
                Run(denied, "retain_denied", true);
                read.Disprove(move);
                Run(hit, "denied_bet_hit", false);
                Run(denied, "denied_bet_block", false);
                Run(free, "denied_bet_jump", false);
                read.Clear();
                Run(hit, "fresh", false);

                void Run(StrikeResult result, string test, bool want, bool skip = false)
                {
                    int at = frame + 15;
                    float gap = 1.1f; // intentionally identical across all three contexts
                    var expected = result == StrikeResult.None ? DuelReturnRead.Landing.Free :
                        result == StrikeResult.Hit ? DuelReturnRead.Landing.AfterHit : DuelReturnRead.Landing.AfterDenial;
                    read.Pose(frame, dt, FighterPhase.Active, false, gap);
                    if (result != StrikeResult.None) read.LaunchContact(result);
                    read.Pose(frame + 4, dt, FighterPhase.Recovery, false, gap);
                    read.Pose(at, dt, FighterPhase.Landing, true, gap);
                    bool ok = read.Forecast == want && (!want || read.Earlier.LeadIn == expected &&
                        read.Latest.LeadIn == expected && read.Latest.Start < at && read.Due == at + 14);
                    file.WriteLine($"{style},{test},{expected},{at},{read.Forecast},{read.Count},{read.Earlier.Start},{read.Latest.Start},{read.Due},{ok}");
                    Check(ok, $"landing read {style} {test}");
                    checkedRows++;
                    for (int t = at + 1; t <= at + 14; t++)
                        read.Pose(t, dt, t == at + 14 ? FighterPhase.Ready : FighterPhase.Landing, true, gap);
                    if (skip)
                        read.Pose(at + 26, dt, FighterPhase.Ready, true, gap);
                    else
                    {
                        read.Observe(at + 14, move, at, gap);
                        read.Contact(at, StrikeResult.Hit);
                        read.Contact(at, StrikeResult.Hit);
                    }
                    frame += 41;
                }
            }
            var original = DuelMatchRules.Default;
            var equal = original.WithEqualDamage();
            Check(original.ScaleDamage(17, true) == 34 && original.ScaleDamage(17, false) == 17 &&
                equal.ScaleDamage(17, true) == 17 && equal.ScaleDamage(17, false) == 17 &&
                equal.Version != original.Version && equal.WithEqualDamage() == equal &&
                original.MaxHealth(300) == equal.MaxHealth(300) && original.PostureRecovery == equal.PostureRecovery,
                "equal preset must only remove the player's multiplier");
            Debug.Log($"Duel QA: independent landing histories {checkedRows}/{checkedRows}, equal preset isolated");
        }
    }
}
#endif
