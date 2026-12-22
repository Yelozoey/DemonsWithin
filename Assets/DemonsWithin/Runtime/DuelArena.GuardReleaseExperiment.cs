#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        // Supply past poses and contacts only. The last guard/release, motor,
        // any intervention, and the next attack run on the normal arena clock.
        internal void VerifyGuardRelease(string folder)
        {
            using var log = new StreamWriter(Path.Combine(folder, "guard-release.csv"));
            log.WriteLine("style,gap,test,release,expected,committed,applied,attempt,contact,outcome,choice,result,damage,retained");
            int count = 0, errors = 0, held = 0;
            try
            {
                for (int style = 0; style < 4; style++)
                foreach (float gap in new[] { 1.35f, 2.05f })
                foreach (string test in new[] { "match", "early", "change", "wait", "reguard", "brief", "single",
                    "late", "unstable", "inconsistent", "wide", "stale", "miss", "reset", "abandon" })
                {
                    PlaceDefense(gap, style);
                    var memory = opponent.Mirror.Cadence;
                    var move = player.GetMove(DuelAction.Delayed);
                    Check(move != null, "Missing delayed attack");
                    float dt = Time.fixedDeltaTime;
                    int at = test == "stale" ? 840 : 348;
                    const int delay = 9;
                    Show(40, delay, move, gap);
                    if (test != "single")
                        Show(188, test == "unstable" ? 3 : delay,
                            test == "inconsistent" ? player.GetMove(DuelAction.Thrust) : move,
                            test == "wide" ? .78f : gap);
                    if (test == "reset") memory.Clear();

                    combatStep = at;
                    int hold = test == "brief" ? 6 : 19;
                    for (int i = 0; i < hold; i++) RunCommand(new Command { block = true });
                    Check(memory.Events().Length == 0, "Entering guard alone caused a prediction");
                    // Pose at the next step observes this completed release.
                    RunCommand(default);
                    int cue = combatStep + 1;
                    int due = cue + delay;
                    int attack = test switch
                    {
                        "wait" or "reguard" or "abandon" => 0,
                        "early" => cue + 4,
                        "late" => due + 18,
                        _ => due
                    };
                    for (int i = 0; i < 82 && combatStep < due + 45; i++)
                    {
                        bool reblock = test == "reguard" && combatStep >= cue + 1 && combatStep < cue + 6;
                        RunCommand(new Command { block = reblock || test == "abandon" && combatStep >= cue + 9,
                            press = combatStep + 1 != attack || hitStopRemaining > 0 ? DuelAction.None :
                                test == "change" ? DuelAction.Thrust : DuelAction.Delayed });
                    }
                    var events = memory.Events();
                    var w = events.Length == 0 ? null : events[0];
                    int damage = demon.MaxHealth - demon.Health;
                    bool should = test is "match" or "change" or "wait" or "late" or "abandon";
                    bool ok = should ? events.Length == 1 && w.trigger == "Guard" && w.pose == cue &&
                        w.examples == 2 && w.second < w.third && w.third < cue && w.expected == due &&
                        w.committed >= cue + 6 && w.committed < due && w.committed == w.applied &&
                        (attack == 0 || w.committed < attack) :
                        events.Length == 0;
                    if (test == "match")
                    {
                        ok &= w?.outcome == "covered" && filmLeftHit == StrikeResult.Guarded;
                        if (ok) held++;
                    }
                    else if (should)
                        ok &= (w?.outcome is "changed" or "no_contact") && !memory.Returns.Known;
                    if (test == "early") ok &= !memory.Returns.Known;
                    if (!ok) errors++;
                    log.WriteLine(FormattableString.Invariant($"{style},{gap:F2},{test},{cue},{w?.expected},{w?.committed},{w?.applied},{attack},{w?.contact},{w?.outcome},{w?.choice},{filmLeftHit},{damage},{memory.Returns.Known}"));
                    count++;

                    void Show(int release, int offset, DuelActionAsset asset, float distance)
                    {
                        void Pose(int step, FighterPhase phase)
                        {
                            memory.BeginStep(step, dt);
                            memory.Returns.Pose(step, dt, phase, true, distance);
                        }
                        for (int j = release - 16; j < release; j++) Pose(j, FighterPhase.Guard);
                        for (int j = release; j <= release + offset; j++) Pose(j, FighterPhase.Ready);
                        int origin = release + offset;
                        memory.Observe(origin, asset, origin, distance);
                        memory.BeginStep(origin + 14, dt);
                        var result = test == "miss" && release > 40 ? StrikeResult.Miss : StrikeResult.Hit;
                        memory.Contact(origin, result);
                        memory.Contact(origin, result);
                    }
                }
                Debug.Log($"[P0] Guard release {count} trials, {held} covered, {errors} errors");
                Check(errors == 0, "See guard-release.csv");
                VerifyGuardStepClock();
            }
            finally { StartReplay(1214); }
        }

        private void VerifyGuardStepClock()
        {
            int checks = 0;
            foreach (int rate in new[] { 30, 50, 60 })
            foreach (int side in new[] { -1, 1 })
            foreach (float observed in new[] { .20f, .28f })
            foreach (string test in new[] { "repeat", "change", "wait", "expired" })
            {
                PlaceDefense(1.65f, 0);
                var read = new DuelCadence();
                var clip = player.GetMove(DuelAction.Delayed);
                float dt = 1f / rate;
                const int owner = 33;
                int delay = Mathf.RoundToInt(.18f / dt), impact = Mathf.RoundToInt(observed / dt);
                int cue = 6 * rate, expected = cue + delay, scheduled = expected + impact - Mathf.RoundToInt(.14f / dt);
                void Pose(int at, FighterPhase pose)
                {
                    read.BeginStep(at, dt);
                    read.Returns.Pose(at, dt, pose, true, 1.65f);
                }
                void Hold(int at)
                {
                    for (int step = at - rate / 2; step < at; step++) Pose(step, FighterPhase.Guard);
                }
                foreach (int release in new[] { rate, 3 * rate })
                {
                    Hold(release);
                    int attack = release + delay;
                    for (int step = release; step <= attack; step++) Pose(step, FighterPhase.Ready);
                    read.Observe(attack, clip, attack, 1.65f);
                    read.BeginStep(attack + impact, dt);
                    read.Contact(attack, StrikeResult.Hit);
                }
                Hold(cue);
                // The plan, side and exact time must be chosen before the new
                // opener. Test a different input or no opener after that point.
                for (int at = cue; at <= scheduled; at++)
                {
                    Pose(at, at <= expected || test == "wait" ? FighterPhase.Ready : FighterPhase.Windup);
                    OpponentIntent chosen;
                    if (read.Recent == null)
                        read.TryCommit(1.65f, true, true, Vector2.right * side, owner, out chosen);
                    else read.ReleaseStep(test == "expired" && at >= expected ? 0 : owner, out chosen);
                    if (at == expected && test != "wait")
                        read.Observe(at, test == "change" ? player.GetMove(DuelAction.Thrust) : clip, at, 1.65f);
                    bool launch = test != "expired" && at == scheduled;
                    Check(launch ? chosen.Action == DuelAction.Dodge && chosen.PlanId == owner &&
                        Mathf.Sign(chosen.Movement.x) == side : chosen.Action == DuelAction.None, "Schedule drift");
                    bool started = StepBot(demon, player, chosen, dt);
                    read.RecordExecution(at, demon, started, chosen.PlanId);
                }
                var prediction = read.Recent;
                Check(prediction != null && prediction.committed >= cue + Mathf.RoundToInt(.12f / dt) &&
                      prediction.committed < expected && prediction.scheduled == scheduled &&
                      (test == "expired" ? prediction.applied == 0 && prediction.outcome == "unavailable" :
                        prediction.applied == scheduled && read.ModelSteps == 1), "Missing or stale side-step");
                checks++;
            }
            Debug.Log($"[P0] Guard step clock, both sides, changed opener, waiting and expired orders {checks}/48");
        }
    }
}
#endif
