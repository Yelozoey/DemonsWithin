#if UNITY_EDITOR
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        // Hold the opener, retreat and reply schedule fixed across all four policies.
        // Gaps beyond the production gate deliberately stress the authored cancel window.
        internal void VerifyReplyCosts(string folder)
        {
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position - playerSpawn.position, Vector3.up).normalized;
            using var log = new StreamWriter(Path.Combine(folder, "paired.csv"));
            log.WriteLine("gap,retreat,delay,policy,first,miss,press,answer,queued,second,result,guard,dealt,taken");
            foreach (float gap in new[] { 2.6f, 3.2f, 3.6f, 4f, 4.2f })
            foreach (int retreat in new[] { -12, 0, 4, 8 })
            foreach (int delay in new[] { 1, 3, 5, 7, 8, 9, 11, 14, 18, 24, 32, 40, 48, 56, 64, 0 })
            foreach (string policy in new[] { "commit", "confirm", "guard", "wait" })
            {
                StartReplay(1512);
                roundCounted = true;
                player.SelectStyle(0);
                player.ResetFighter(center - axis * (.5f * gap), Quaternion.LookRotation(axis));
                demon.ResetFighter(center + axis * (.5f * gap), Quaternion.LookRotation(-axis));
                Physics.SyncTransforms();
                if (retreat < 0)
                {
                    opponent.ExperimentIntent = default(OpponentIntent);
                    for (int t = retreat; t < 0; t++)
                    {
                        var view = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                        RunCommand(new Command { movement = new Vector2(
                            Vector3.Dot(Vector3.Cross(Vector3.up, view), -axis), Vector3.Dot(view, -axis)) });
                    }
                    // Set the starting gap without resetting the player's retreat velocity.
                    demon.ResetFighter(player.transform.position + axis * gap, Quaternion.LookRotation(-axis));
                    Physics.SyncTransforms();
                }
                int opener = combatStep;
                int miss = 0, press = 0, answer = 0, queued = 0, second = 0, guardAt = 0;
                var first = StrikeResult.None;
                var result = StrikeResult.None;
                for (int i = 0; i < 110; i++)
                {
                    int before = demon.ActionVersion, prior = player.ActionVersion;
                    bool follow = policy == "commit" && combatStep == opener + 4 ||
                        policy == "confirm" && answer > 0 && combatStep == answer && answer - miss <= 8 &&
                        demon.ComboLength == 1 && demon.Move != null;
                    opponent.ExperimentIntent = combatStep == opener || follow
                        ? new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: 0)
                        : policy == "wait" ? default(OpponentIntent) : new OpponentIntent(DuelTacticMove.Guard);
                    var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                    bool punch = miss > 0 && delay > 0 && combatStep + 1 == miss + delay;
                    filmLeftHit = filmRightHit = StrikeResult.None;
                    int step = combatStep;
                    RunCommand(new Command {
                        movement = first == StrikeResult.None && step >= retreat
                            ? new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, front), -axis), Vector3.Dot(front, -axis))
                            : Vector2.zero,
                        press = punch ? DuelAction.Quick : DuelAction.None });
                    if (step == combatStep) continue;
                    if (punch) press = combatStep;
                    if (player.ActionVersion != prior && player.Move?.Attack == true) answer = combatStep;
                    if (queued == 0 && demon.QueuedCombo != null) queued = combatStep;
                    if (demon.ActionVersion != before && demon.ComboLength == 2 && demon.Move != null)
                        second = combatStep;
                    if (guardAt == 0 && demon.Phase == FighterPhase.Guard) guardAt = combatStep;
                    if (filmRightHit == StrikeResult.None) continue;
                    if (first == StrikeResult.None)
                    {
                        first = filmRightHit;
                        if (first != StrikeResult.Miss) break;
                        miss = combatStep;
                    }
                    else result = filmRightHit;
                }
                Check(first != StrikeResult.None, "Missing first strike");
                log.WriteLine(System.FormattableString.Invariant($"{gap:F1},{retreat},{delay},{policy},{first},{miss},{press},{answer},{queued},{second},{result},{guardAt},{player.MaxHealth-player.Health},{demon.MaxHealth-demon.Health}"));
            }
            opponent.ExperimentIntent = null;
        }

        internal void VerifyReplyTrust(string folder)
        {
            StartReplay(1512);
            LlmTacticsPlanner.VerifyReplyProtocol(folder, player, demon);
            var history = new DuelMissReplies();
            history.Countered();
            Check(!history.Rechecking, "One parry silenced the read");
            history.Countered();
            Check(history.Rechecking && history.Samples == 0, "Counter produced a sample");
            for (int n = 1; n <= 3; n++)
            {
                history.Begin(n * 10, n);
                history.Tick(n * 10 + 1, n + 1, true, false, .02f);
            }
            Check(!history.CanPredict && history.ParryLock, "Early unlock");
            history.Tick(1, 0, false, false, 16.1f);
            Check(!history.Rechecking && history.Samples == 0, "Permanent penalty");
            history.Countered();
            history.Countered();
            history.Clear();
            Check(!history.Rechecking, "New round inherited a counter");
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position - playerSpawn.position, Vector3.up).normalized;
            void Place(float gap)
            {
                player.ResetFighter(center - axis * (.5f * gap), Quaternion.LookRotation(axis));
                demon.ResetFighter(center + axis * (.5f * gap), Quaternion.LookRotation(-axis));
                Physics.SyncTransforms();
                bufferedAction = DuelAction.None;
                hitStopRemaining = 0;
                SetImpactPause(false);
            }

            foreach (string label in new[] { "pair", "bait", "restored", "counter" })
            {
                StartReplay(1512);
                opponent.ToggleAdaptation();
                roundCounted = true;
                int count = label is "pair" or "counter" ? 2 : label == "bait" ? 5 : 6;
                for (int i = 0; i < count; i++)
                {
                    Place(2.8f);
                    opponent.ExperimentIntent = new OpponentIntent(DuelTacticMove.FastStrike, action: DuelAction.Quick);
                    RunCommand(default);
                    opponent.ExperimentIntent = default(OpponentIntent);
                    for (int j = 0; j < 50 && !opponent.MissReplies.Pending; j++) RunCommand(default);
                    Check(opponent.MissReplies.Pending, "Missing sample");
                    if (i == 2) for (int j = 0; j < 9; j++) RunCommand(default);
                    else RunCommand(new Command { press = DuelAction.Quick });
                }
                Place(1.3f);
                opponent.PrepareGroundTrial();
                opponent.ExperimentIntent = null;
                RunCommand(default);
                bool predicted = opponent.LastChoice.Tactic == OpponentTactic.ExpectRush;
                for (int i = 0; i < 85; i++)
                    RunCommand(new Command { press = label == "counter" && i == 5 ? DuelAction.Parry : DuelAction.None });
                File.WriteAllText(Path.Combine(folder, label + "-trial.json"),
                    recording.CaptureExperiment(combatStep, true, opponent.Model.EligibleCount));
                var rows = recording.Replies.Snapshot();
                Check(rows.Length >= count && predicted == (label != "bait"), "Wrong prediction: " + label);
                if (label == "counter")
                    Check(rows[count-1].status == "countered" && rows[count-1].second == 0 &&
                        !opponent.MissReplies.ParryLock, "Single parry should interrupt only this attempt");
                else Check(rows[count-1].eligible == predicted && (!predicted || rows[count-1].second > 0),
                    "Prediction log mismatch: " + label);
            }
            VerifyContinuousChoices(folder, "ae");
            VerifyContinuousChoices(folder, "af");
        }
    }
}
#endif
