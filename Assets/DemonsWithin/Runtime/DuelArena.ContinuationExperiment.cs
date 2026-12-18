#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        internal void VerifyContinuations(string folder)
        {
            var rows = new List<string> { "test,input,distance,step,clip,source,example" };
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position - playerSpawn.position, Vector3.up).normalized;
            var profile = opponent.Imitation;
            var links = profile.Continuations;
            try
            {
                var plain = Demonstrate(DuelAction.Quick);
                var branch = Demonstrate(DuelAction.Branch);
                Check(plain != branch, "Same action after different demonstrations");
                var opener = player.Style.Ground;
                var synthetic = ScriptableObject.CreateInstance<DuelCombo>();
                try
                {
                    var inferred = new DuelContinuationMemory();
                    synthetic.Links.Add(new ComboLink { From=opener, To=plain, Input=DuelAction.Quick, CancelUntil=opener.Length });
                    synthetic.Links.Add(new ComboLink { From=opener, To=branch, Input=DuelAction.Branch,
                        Condition=ComboCondition.Hit, CancelUntil=opener.Length });
                    inferred.Observe(synthetic,opener,branch,StrikeResult.Miss,101);
                    inferred.Observe(synthetic,opener,plain,StrikeResult.Miss,102);
                    Check(inferred.Count==0, "Impossible or compulsory followup treated as a preference");
                    inferred.Observe(synthetic,opener,branch,StrikeResult.Hit,103);
                    inferred.Observe(synthetic,opener,branch,StrikeResult.Hit,104);
                    Check(inferred.Preferred(opener).Input==DuelAction.Branch, "Did not infer a visible branch");
                    synthetic.Links.Add(new ComboLink { From=opener, To=branch, Input=DuelAction.BranchLeft,
                        CancelUntil=opener.Length });
                    inferred.Observe(synthetic,opener,branch,StrikeResult.Hit,105);
                    Check(inferred.Count==2 && inferred.Demonstration==0, "Guessed a hidden gesture for the same clip");
                }
                finally { DestroyImmediate(synthetic); }
                links.Reset();
                for (int i = 0; i < 20; i++)
                    links.Add(opener, plain, DuelAction.Quick, StrikeResult.Hit, i + 1);
                for (int i = 0; i < 3; i++)
                    links.Add(opener, branch, DuelAction.Branch, StrikeResult.Miss, i + 21);
                Check(links.Preferred(opener).To == null && links.Preferred(opener, StrikeResult.Hit).To == plain &&
                    links.Preferred(opener, StrikeResult.Miss).To == branch, "Tie or result history leaked");
                links.Add(opener, branch, DuelAction.Branch, StrikeResult.Miss, 24);
                Check(links.Preferred(opener).Step == 24, "Did not switch after reversal");
                profile.Reset();
                for (int i = 0; i < 3; i++)
                    profile.Add(player.GetMove(DuelAction.Thrust), i + 1, .2f, 2.3f);
                profile.Add(opener, 4, .2f, 1f);
                Check(Mathf.Abs(profile.Favorite.Distance - 2.3f) < .01f, "Unrelated opener changed reach");
                var near = StrikeAt(.98f);
                var far = StrikeAt(player.GetMove(DuelAction.Thrust).Reach - .2f);
                Check(far - near > .12f, $"No distance response {near:F2}/{far:F2}");
            }
            finally
            {
                opponent.ExperimentMove = null;
                File.WriteAllLines(Path.Combine(folder, "continuation.csv"), rows);
            }

            void Begin()
            {
                StartReplay(1214);
                opponent.ToggleAdaptation();
                opponent.ImitationEnabled = opponent.CopyOpeners = true;
                roundCounted = true;
                player.SelectStyle(0);
                Check(links.Count == 0 && links.Demonstration == 0, "Stale continuation");
                opponent.ExperimentMove = DuelTacticMove.None;
            }

            void Place(float distance)
            {
                player.ResetFighter(center - axis * (.5f * distance), Quaternion.LookRotation(axis));
                demon.ResetFighter(center + axis * (.5f * distance), Quaternion.LookRotation(-axis));
                Physics.SyncTransforms();
                hitStopRemaining = bufferTime = 0;
                bufferedAction = DuelAction.None;
                SetImpactPause(false);
            }

            DuelActionAsset Demonstrate(DuelAction input)
            {
                Begin();
                Place(1.25f);
                RunCommand(new Command { press = DuelAction.Branch });
                Check(links.Count == 0, "An idle branch created a sample");
                Place(1.25f);
                RunCommand(new Command { press = DuelAction.Quick });
                RunCommand(new Command { press = input });
                Check(links.Count == 0, "Buffered action counted as execution");
                for (int i = 0; i < 3; i++)
                {
                    Place(1.25f);
                    RunCommand(new Command { press = DuelAction.Quick });
                    for (int t = 0; t < 100 && links.Count <= i; t++)
                        RunCommand(new Command { press = t == 2 ? input : DuelAction.None });
                    rows.Add($"teach,{input},1.25,{combatStep},{player.Move?.name},{player.LastComboFeedback},{links.Demonstration}");
                    Check(links.Count == i + 1, $"Missed transition {input} {player.LastComboInput} {player.ComboLength}");
                    Check((links.Preferred(player.Style.Ground).To != null) == (i >= 1), "Unlock threshold");
                }
                var expected = links.Preferred(player.Style.Ground);
                Place(1.25f);
                opponent.ExperimentMove = DuelTacticMove.GroundChain;
                RunCommand(default);
                opponent.ExperimentMove = null;
                Check(demon.Move == expected.From, "Wrong controlled opener");
                for (int t = 0; t < 110 && demon.ComboLength < 2; t++) RunCommand(default);
                rows.Add($"repeat,{input},1.25,{combatStep},{demon.Move?.name},{opponent.LastChoice.Tactic},{opponent.ContinuationExample}");
                Check(demon.ComboLength == 2 && demon.Move == expected.To, $"Wrong continuation {input}: {demon.Move}");
                Check(input == DuelAction.Quick ? opponent.ContinuationExample == expected.Step &&
                    opponent.LastChoice.Tactic == OpponentTactic.Continuation : opponent.ContinuationExample == 0,
                    "Failed to separate changed choice from identical baseline");
                return demon.Move;
            }

            float StrikeAt(float distance)
            {
                Begin();
                for (int i = 0; i < 3; i++)
                {
                    Place(distance);
                    RunCommand(new Command { press = DuelAction.Thrust });
                }
                Check(Mathf.Abs(profile.Favorite.Distance - distance) < .02f, $"Start distance mismatch {profile.Favorite.Distance}");
                Place(1.15f);
                for (int i = 0; i < 80; i++) RunCommand(default);
                opponent.ExperimentMove = null;
                RunCommand(default);
                Check(demon.Move != null, "No baseline probe");
                Place(distance + 1f);
                opponent.ExperimentMove = DuelTacticMove.None;
                for (int i = 0; i < 90; i++) RunCommand(default);
                Place(player.GetMove(DuelAction.Thrust).Reach - .18f);
                opponent.ExperimentMove = null;
                int steps = 0;
                for (int i = 0; i < 60 && demon.Move == null; i++)
                {
                    RunCommand(default);
                    if (opponent.ClosingForStyle) steps++;
                }
                var actual = opponent.LiveTree.Distance;
                rows.Add(System.FormattableString.Invariant($"space,Thrust,{actual:F3},{combatStep},{demon.Move?.name},{opponent.LastChoice.Tactic},{steps}"));
                Check(opponent.LastChoice.Tactic == OpponentTactic.Imitation && demon.Move == player.GetMove(DuelAction.Thrust) &&
                    steps * Time.fixedDeltaTime <= .36f + Time.fixedDeltaTime && actual <= demon.Move.Reach,
                    "Invalid spacing override");
                return actual;
            }
        }
    }
}
#endif
