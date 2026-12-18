#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        internal static void VerifyStyleProtocol(DuelFighter player, DuelFighter demon)
        {
            var t = new LlmTacticsPlanner { active = true, requestId = 42 };
            var profile = new DuelImitation();
            var thrust = player.GetMove(DuelAction.Thrust);
            var delay = player.GetMove(DuelAction.Delayed);
            profile.Recall(new DuelImitation.Lesson(thrust, 0, 0, 0, .4f, 5));
            var state = new DuelTacticalWindows { Distance = 2 };
            void Advance(int step) =>
                t.ObserveFrame(step, .02f, player, demon, Vector3.forward, state, new DuelResponseModel());
            t.BindStyle(profile);
            for (int i = 1; i <= 18; i++) Advance(i);
            t.requestedWindow = t.sealedWindow;
            Check(t.requestedWindow != null && t.requestedWindow.lesson.FromRound == 5 &&
                CompactContext(t.requestedWindow).Contains("\"priorAvailable\":true"), "History omitted from early request");
            void Reply(string first, string second) => t.Accept(JsonUtility.ToJson(new Proposal
            {
                goal = "read_style", branches = new[] { first, second }
            }), 19, 50, 20, player, Time.realtimeSinceStartupAsDouble);
            Reply("mirror_opener", "mirror_opener");
            Reply("mirror_opener", "chase_far");
            Check(t.SelectedCount == 0 && t.plan == null, "Invalid branch accepted");
            profile.Add(delay, 19, .2f);
            Reply("mirror_opener", "bait_step");
            Check(t.SelectedCount == 1 && t.plan == null, "Late response reused expired history");
            profile.Add(delay, 20, .25f);
            for (int i = 19; i <= 80; i++) Advance(i);
            Check(t.sealedWindow.number == 1, "Event burst before cooldown");
            Advance(81);
            Check(t.sealedWindow.number == 2 && t.sealedWindow.lesson.Asset == delay, "Replan did not respond to reversal");
            t.requestedWindow = t.sealedWindow;
            Reply("punish_recovery", "bait_step");
            Check(t.CanUseStyle, "Valid profile plan was dropped");
            t.BindStyle(null);
            t.ReviewStrategy(player, demon, 2, false, false, 82);
            Check(t.plan == null, "Disabled learning still used model profile");
            for (int i = 82; i < 240; i++) Advance(i);
            Check(!CompactContext(t.sealedWindow).Contains("playerStyle") &&
                System.Array.TrueForAll(t.sealedWindow.goals, x => x.goal != "read_style"),
                "Disabled learning sent personal profile");
        }
    }

    public sealed partial class DuelArena
    {
        internal void VerifyStyleMemory(string folder)
        {
            Check(Application.isBatchMode, "Isolated editor preferences required");
            var lines = new List<string> { "slot,seed,command,step,move,source,round,playerStarts,rest" };
            var memory = opponent.Imitation;
            var thrust = player.GetMove(DuelAction.Thrust);
            var quick = player.Style.Ground;
            var slow = player.GetMove(DuelAction.Delayed);
            try
            {
                Begin(0, 42);
                LlmTacticsPlanner.VerifyStyleProtocol(player, demon);
                Teach(DuelAction.Thrust);
                Check(DuelStyleMemory.Load(0).rounds == 0, "Single match mode wrote history");
                Begin(1, 42);
                Teach(DuelAction.Thrust);
                Check(DuelStyleMemory.Load(1).rounds == 1 && memory.Count == 0 &&
                    memory.Remembered.Asset == thrust && memory.Slides == 0, "Rematch did not inherit thrust");

                Begin(2, 42);
                Check(memory.Remembered.Asset == null, "Slot leak");
                Teach(DuelAction.Quick);
                Check(memory.Remembered.Asset == quick && DuelStyleMemory.Recall(1, player).Asset == thrust,
                    "Ground style and thrust profiles collided");
                Begin(3, 42);
                Teach(DuelAction.Delayed);
                Check(memory.Remembered.Asset == slow, "Missing delayed memory");

                foreach (var slot in new[] { 0, 1, 2, 3 })
                foreach (int seed in new[] { 9, 42, 217 })
                {
                    Begin(slot, seed);
                    int copies = 0, starts = 0;
                    inspectStarts = (pv, dv) =>
                    {
                        if (!Log(seed, dv, "idle")) return;
                        starts++;
                        if (starts == 1 && slot is 0 or 3)
                            Check(demon.Move == slow && opponent.LastChoice.Tactic == OpponentTactic.Baseline,
                                "Baseline coincidence was credited as imitation");
                        if (opponent.LastChoice.Tactic != OpponentTactic.Remembered) return;
                        copies++;
                        Check(memory.Count == 0 && !memory.CanSlide && opponent.LastLesson.FromRound == 1 &&
                            opponent.LastChoice.ReplacesBaseline && demon.Move == DuelStyleMemory.Recall(slot, player).Asset,
                            "No proof of cross-round execution");
                    };
                    for (int t = 0; t < 750 && !Finished; t++) RunCommand(default);
                    inspectStarts = null;
                    Check(starts >= 1 && copies <= 1 && (slot == 0 ? copies == 0 : copies == 1),
                        $"Recall count slot {slot} seed {seed}: {copies} / {starts}");
                }

                // A new opener conflicts with the previous round, then repeats enough to take over.
                Begin(1, 42);
                int localCopies = 0;
                inspectStarts = (pv, dv) =>
                {
                    if (memory.Count >= 1) Check(memory.Remembered.Asset == null, "Conflict ignored");
                    if (!Log(42, dv, "switch")) return;
                    Check(opponent.LastChoice.Tactic != OpponentTactic.Remembered, "Old style replayed after conflict");
                    if (opponent.LastChoice.Tactic == OpponentTactic.Imitation && demon.Move == slow) localCopies++;
                };
                Teach(DuelAction.Delayed, 1000);
                inspectStarts = null;
                Check(localCopies > 0 && memory.Remembered.Asset == slow && memory.Remembered.FromRound == 2,
                    "New style did not replace previous habit");

                Begin(3, 44);
                memory.Add(quick, 1, 0);
                memory.Add(quick, 2, .3f);
                SaveStyle();
                Check(DuelStyleMemory.Load(3).rounds == 1, "Short sample polluted slot");
                for (int round = 0; round < 4; round++)
                {
                    Begin(3, 45 + round);
                    for (int i = 0; i < 4; i++) memory.Add(i % 2 == 0 ? quick : slow, i + 1, .4f);
                    SaveStyle();
                }
                Check(DuelStyleMemory.Load(3).recent.Length == 4 && DuelStyleMemory.Recall(3, player).Asset == null,
                    "Old memory did not expire");
                PlayerPrefs.SetString(DuelStyleMemory.Key(3), "{invalid");
                Check(DuelStyleMemory.Load(3) == null && DuelStyleMemory.Recall(3, player).Asset == null &&
                    !DuelStyleMemory.Save(3, memory, player), "Corrupt data was reused or overwritten");
                Check(DuelStyleMemory.Clear(3) && DuelStyleMemory.Load(3).rounds == 0 &&
                    DuelStyleMemory.Recall(2, player).Asset == quick, "Clear affected other slot");
                // Three consistent rounds, then a reversal. Abstain during the conflict and relearn.
                for (int i = 0; i < 5; i++)
                {
                    Begin(3, 81 + i);
                    var move = i < 3 ? thrust : slow;
                    for (int j = 0; j < 3; j++) memory.Add(move, j + 1, .8f);
                    SaveStyle();
                    var expected = i < 3 ? thrust : i == 3 ? null : slow;
                    Check(DuelStyleMemory.Recall(3, player).Asset == expected, "Inertia check " + i);
                }
                Begin(3, 90);
                opponent.ToggleAdaptation();
                for (int i = 0; i < 370 && !Finished; i++)
                {
                    RunCommand(new Command { press = i % 55 == 1 ? DuelAction.Thrust : DuelAction.None });
                    Check(opponent.LastChoice.Tactic != OpponentTactic.Remembered && memory.Count == 0,
                        "Fixed mode read or learned from a profile");
                }
                SaveStyle();
                Check(DuelStyleMemory.Load(3).rounds == 5, "Fixed mode wrote history");
                Check(!DuelStyleMemory.Select(4) && !DuelStyleMemory.Clear(0), "Slot range");
                File.WriteAllText(Path.Combine(folder, "memory-passed.txt"), "Memory checks passed");
            }
            finally
            {
                File.WriteAllLines(Path.Combine(folder, "memory.csv"), lines);
                inspectStarts = null;
                styleSlot = 0;
                for (int i = 0; i <= 3; i++) PlayerPrefs.DeleteKey(DuelStyleMemory.Key(i));
                PlayerPrefs.Save();
            }

            void Begin(int slot, int seed)
            {
                Check(DuelStyleMemory.Select(slot) && DuelStyleMemory.Selected == slot, "Selection failed");
                styleSlot = DuelStyleMemory.Selected;
                StartReplay(seed);
                opponent.ImitationEnabled = opponent.CopyOpeners = true;
                opponent.ToggleAdaptation();
                roundCounted = true;
            }

            void Teach(DuelAction action, int length = 480)
            {
                for (int i = 0; i < length && !Finished; i++)
                    RunCommand(new Command { press = i % 50 == 1 ? action : DuelAction.None });
                Check(memory.Count >= 3 && memory.Favorite.Asset != null, "Too few actual starters " + action);
                SaveStyle();
                resetPressed = true;
                FixedUpdate();
                roundCounted = true;
            }

            bool Log(int seed, int previous, string command)
            {
                if (previous == demon.ActionVersion || demon.Move == null || demon.ComboLength != 1) return false;
                var lesson = opponent.LastLesson;
                lines.Add(System.FormattableString.Invariant($"{styleSlot},{seed},{command},{combatStep},{demon.Move.name},{opponent.LastChoice.Tactic},{lesson.FromRound},{memory.Count},{lesson.Rest:F3}"));
                return true;
            }
        }
    }
}
#endif
