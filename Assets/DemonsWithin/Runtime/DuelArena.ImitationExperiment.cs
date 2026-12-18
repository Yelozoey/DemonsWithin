#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;

using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifyImitation(string folder)
        {
            StartReplay(991);
            var memory = opponent.Imitation;
            var thrust = player.GetMove(DuelAction.Thrust);
            var slow = player.GetMove(DuelAction.Delayed);
            DuelExperiment.Check(thrust != null && slow != null && thrust != slow, "Missing demonstration moves");
            memory.Add(thrust, 1, 0);
            DuelExperiment.Check(memory.Favorite.Asset == null, "One sample unlocked imitation");
            memory.Add(thrust, 2, .1f);
            DuelExperiment.Check(memory.Favorite.Asset == thrust && memory.Favorite.Number == 2, "Unlock failed");
            memory.Add(slow, 3, .1f);
            memory.Add(slow, 4, .1f);
            DuelExperiment.Check(memory.Favorite.Asset == null, "Tie must abstain");
            for (int i = 5; i <= 9; i++) memory.Add(slow, i, .9f);
            DuelExperiment.Check(memory.Favorite.Asset == slow && memory.Favorite.Matches == 6, "Old habit survived");
            var summary = new List<string> { "action,period,offset,enabled,steps,player,attacks,same,copies,slides,playerSlides,learnedSlides" };
            var actions = new List<string> { "action,period,offset,enabled,step,move,source,lesson,samples,rest,cooldown" };
            int copiedThrust = 0, copiedSlow = 0, learnedSlides = 0;
            foreach (var action in new[] { DuelAction.Thrust, DuelAction.Delayed, DuelAction.Quick, DuelAction.Dodge })
            foreach (int period in new[] { 50, 105 })
            foreach (int offset in new[] { 1, 13, 26 })
            foreach (string arm in new[] { "original", "movement", "full" })
            {
                bool enabled = arm != "original";
                StartReplay(991 + offset);
                DuelExperiment.Check(memory.Count == 0 && memory.Slides == 0 && memory.Favorite.Asset == null, "Memory leaked");
                opponent.ToggleAdaptation();
                opponent.ImitationEnabled = enabled;
                opponent.CopyOpeners = arm == "full";
                roundCounted = true;
                var expected = action == DuelAction.Quick ? player.Style?.Ground : player.GetMove(action);
                int playerStarts = 0, attacks = 0, same = 0, copies = 0, slides = 0, playerSlides = 0, learned = 0;
                string key = $"{action},{period},{offset},{arm}";
                var demos = new List<(int step, DuelActionAsset move)>();
                // Sample before strike resolution, including an opener interrupted on the same step.
                inspectStarts = (pv, dv) =>
                {
                    if (player.ActionVersion != pv)
                    {
                        if (player.Move != null && player.ComboLength == 1 && player.Move.Space != ActionSpace.Air)
                        {
                            demos.Add((combatStep, player.Move));
                            playerStarts++;
                        }
                        if (player.IsSliding && player.Phase == FighterPhase.Dodge) playerSlides++;
                    }
                    if (demon.ActionVersion == dv) return;
                    if (demon.IsSliding && demon.Phase == FighterPhase.Dodge)
                    {
                        slides++;
                        if (opponent.SlideSource == DuelSlideSource.Imitation)
                        {
                            learned++;
                            DuelExperiment.Check(opponent.SlideExample <= playerSlides &&
                                memory.UsedSlideStep < combatStep && learned <= playerSlides, "Invalid slide evidence");
                        }
                    }
                    if (demon.Move == null || demon.ComboLength != 1) return;
                    attacks++;
                    if (demon.Move == expected) same++;
                    var lesson = opponent.LastLesson;
                    if (opponent.LastChoice.Tactic == OpponentTactic.Imitation)
                    {
                        DuelExperiment.Check(arm == "full" && lesson.Matches >= 2 && lesson.Step < combatStep &&
                            lesson.Asset == demon.Move && lesson.Number > 0 && lesson.Number <= playerStarts &&
                            demos[lesson.Number - 1] == (lesson.Step, lesson.Asset),
                            $"False attribution {key} step {combatStep} from {lesson.Step} n={lesson.Number}/{playerStarts} {lesson.Asset} vs {demon.Move}");
                        copies++;
                    }
                    actions.Add(FormattableString.Invariant($"{key},{combatStep},{demon.Move.name},{opponent.LastChoice.Tactic},{lesson.Step},{lesson.Matches},{lesson.Rest:F3},{opponent.CooldownRemaining:F3}"));
                };
                try
                {
                    for (int t = 0; t < 1200 && !Finished; t++)
                        RunCommand(new Command { press = t % period == offset ? action : DuelAction.None });
                }
                finally { inspectStarts = null; }
                DuelExperiment.Check(memory.Count == (enabled ? playerStarts : 0) &&
                    memory.Slides == (enabled ? playerSlides : 0), "Non-starts or continuation counted");
                DuelExperiment.Check(!enabled || slides == learned, "Unexpected unlearned local slide");
                if (action == DuelAction.Thrust) copiedThrust += copies;
                if (action == DuelAction.Delayed) copiedSlow += copies;
                learnedSlides += learned;
                summary.Add($"{key},{combatStep},{playerStarts},{attacks},{same},{copies},{slides},{playerSlides},{learned}");
            }
            File.WriteAllLines(Path.Combine(folder, "style.csv"), summary);
            File.WriteAllLines(Path.Combine(folder, "attacks.csv"), actions);
            DuelExperiment.Check(copiedThrust > 0 && copiedSlow > 0 && learnedSlides > 0, "No real style divergence");
        }
    }
}
#endif
