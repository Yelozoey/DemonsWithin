#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifyLaunchPath(string folder)
        {
            using var rows = new StreamWriter(Path.Combine(folder, "launch-path.csv"));
            rows.WriteLine("actor,style,gap,callbacks,contactStep,result,advance,separation");
            int count = 0, close = 0, far = 0, differences = 0;
            string failure = "";
            try
            {
                foreach (bool bot in new[] { false, true })
                for (int form = 0; form < 4; ++form)
                foreach (float gap in new[] { .92f, 1.12f, 1.4f, 1.64f, 1.75f, 1.84f, 1.96f, 2.04f,
                    2.10f, 2.2f, 2.35f, 2.5f, 2.64f, 2.8f, 3.1f, 3.5f })
                {
                    float expected = 0f;
                    int when = -1;
                    StrikeResult previous = StrikeResult.None;
                    foreach (int callbacks in new[] { 0, 1, 4 })
                    {
                        PlaceDefense(gap, form);
                        DuelFighter source = bot ? demon : player;
                        DuelFighter target = bot ? player : demon;
                        source.SelectStyle(form);
                        var move = source.Loadout.Styles[form].Launch;
                        Check(source.Loadout.Air.LaunchRoot(move) != null, $"no launch root for {move.name}");
                        Vector3 origin = source.transform.position;
                        StrikeResult first = StrikeResult.None;
                        for (int step = 0; step < 26 && first == StrikeResult.None; ++step)
                        {
                            // Deliberately inject both forward and lateral renderer deltas.
                            // The fixed trajectory must ignore all of them.
                            for (int k = 0; k < callbacks; ++k)
                                if (source.Move == move)
                                    source.QueueRootMotion(new Vector3(.021f, 0f, .04f), Quaternion.identity);
                            opponent.ExperimentIntent = bot && step == 0
                                ? new OpponentIntent(DuelTacticMove.AirChain, action: DuelAction.AirOpener, styleIndex: form)
                                : new OpponentIntent();
                            RunCommand(new Command { press = !bot && step == 0 ? DuelAction.AirOpener : DuelAction.None });
                            first = bot ? filmRightHit : filmLeftHit;
                        }
                        var travel = Vector3.ProjectOnPlane(source.transform.position - origin, Vector3.up).magnitude;
                        var distance = Vector3.ProjectOnPlane(source.transform.position - target.transform.position,
                            Vector3.up).magnitude;
                        if (callbacks == 0)
                        {
                            expected = travel;
                            previous = first;
                            when = combatStep;
                        }
                        else if (Mathf.Abs(travel - expected) > .0001f || first != previous || when != combatStep)
                            differences++;
                        ++count;
                        rows.WriteLine(FormattableString.Invariant($"{(bot ? "Demon" : "Player")},{form},{gap},{callbacks},{combatStep},{first},{travel:F5},{distance:F5}"));
                        if (first == StrikeResult.Hit && gap <= 1.96f) close++;
                        if (first == StrikeResult.Miss && gap >= 2.1f) far++;
                        if (failure.Length == 0 && (first == StrikeResult.None || distance < .68f ||
                            gap <= 1.96f && first != StrikeResult.Hit || gap >= 2.1f && first != StrikeResult.Miss))
                            failure = $"takeoff bot={bot} form={form} gap={gap} distance={distance} result={first}";
                    }
                }
            }
            finally
            {
                opponent.ExperimentIntent = null;
                StartReplay(1214);
            }
            Debug.Log($"Duel QA: takeoff {count} samples, close={close}, far={far}, different={differences}");
            Check(failure.Length == 0, failure);
            Check(differences == 0, "render deltas changed launch phase or range");
        }

        internal void VerifyMovingTakeoff(string folder)
        {
            // World X/Z drift measured relative to the resting position in
            // BA24, steps 735-744. Transform it into each attacker's basis.
            Vector2[] drift =
            {
                Vector2.zero, Vector2.zero, Vector2.zero, new(-.010f,.005f),
                new(-.013f,.007f), new(-.032f,.017f), new(-.061f,.033f),
                new(-.105f,.058f), new(-.172f,.099f), new(-.244f,.150f)
            };
            var basis = new Vector2(-.784f, -.099f).normalized;
            int count = 0, passed = 0;
            string failure = null;
            using var file = new StreamWriter(Path.Combine(folder, "moving-takeoff.csv"));
            file.WriteLine("actor,style,trial,initial,outcome,expected,step,advance,side,contactGap,pass");
            try
            {
                foreach (bool bot in new[] { false, true })
                for (int form = 0; form < 4; ++form)
                foreach (string trial in new[] { "landing", "other_side", "retreat", "left", "right", "far", "close", "near_limit" })
                {
                    float gap = trial == "far" ? 2.1f : trial == "near_limit" ? 1.96f : .79f;
                    PlaceDefense(gap, form);
                    var source = bot ? demon : player;
                    var target = bot ? player : demon;
                    source.SelectStyle(form);
                    Vector3 origin = source.transform.position, start = target.transform.position;
                    var forward = Vector3.ProjectOnPlane(start - origin, Vector3.up).normalized;
                    var side = Vector3.Cross(Vector3.up, forward);
                    var first = StrikeResult.None;
                    float lastTravel = 0f;
                    bool monotone = true;
                    for (int tick = 0; tick < 26 && first == StrikeResult.None; tick++)
                    {
                        Vector2 dv = drift[Mathf.Min(tick, drift.Length - 1)];
                        float k = Mathf.Clamp01(tick / 9f);
                        float z = trial is "landing" or "other_side" ? Vector2.Dot(dv, basis) :
                            trial == "retreat" ? .72f * k : 0;
                        float x = trial is "landing" or "other_side" ?
                            Vector2.Dot(dv, new Vector2(basis.y, -basis.x)) * (trial == "landing" ? 1 : -1) :
                            trial == "left" ? -1.08f * k : trial == "right" ? 1.08f * k : 0;
                        target.PlaceForPerformance(start + forward * z + side * x, target.transform.rotation);
                        Physics.SyncTransforms();
                        opponent.ExperimentIntent = bot && tick == 0
                            ? new OpponentIntent(DuelTacticMove.AirChain, action: DuelAction.AirOpener, styleIndex: form)
                            : new OpponentIntent();
                        RunCommand(new Command { press = !bot && tick == 0 ? DuelAction.AirOpener : DuelAction.None });
                        first = bot ? filmRightHit : filmLeftHit;
                        float travel = Vector3.Dot(source.transform.position - origin, forward);
                        if (travel < lastTravel - .001f) monotone = false;
                        lastTravel = travel;
                    }
                    float turn = Vector3.Dot(source.transform.position - origin, side);
                    float separation = Vector3.ProjectOnPlane(source.transform.position - target.transform.position, Vector3.up).magnitude;
                    var expected = trial is "close" or "near_limit" or "landing" or "other_side"
                        ? StrikeResult.Hit : StrikeResult.Miss;
                    bool ok = first == expected && monotone && Mathf.Abs(turn) < .01f &&
                        lastTravel <= (gap < 1 ? .221f : 1.07f) && separation >= .68f;
                    count++;
                    if (ok) passed++;
                    else failure ??= $"moving takeoff {trial}, form={form}, bot={bot}, result={first}, travel={lastTravel}, side={turn}";
                    file.WriteLine(FormattableString.Invariant(
                        $"{(bot ? "Demon" : "Player")},{form},{trial},{gap:F2},{first},{expected},{combatStep},{lastTravel:F5},{turn:F5},{separation:F5},{ok}"));
                }
            }
            finally
            {
                opponent.ExperimentIntent = null;
                StartReplay(1214);
            }
            Debug.Log($"Duel QA: moving takeoff {passed}/{count}");
            Check(failure == null, failure);
        }
    }
}
#endif
