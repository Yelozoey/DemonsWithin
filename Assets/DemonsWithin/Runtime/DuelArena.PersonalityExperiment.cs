#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class LlmTacticsPlanner
    {
        internal static bool KeepsProfileRoute(DuelFighter player, bool started, bool change)
        {
            var t = new LlmTacticsPlanner { active = true, Mirror = new DuelMirror { Personality = new DuelPersonality() } };
            var samples = new DuelImitation { TrackSwitches = true };
            t.BindStyle(samples);
            for (int i = 1; i <= 2; i++) samples.Add(player.Loadout.Styles[1].Ground, i, .2f);
            string name = StyleBranchName(1, false);
            t.routePlan = new Strategy {
                Id = 1, Window = 1, Goal = "probe", Names = new[] { name }, Lesson = samples.Favorite,
                RouteTactic = started ? name : null, RouteExpires = 4f
            };
            if (change) samples.Add(player.Loadout.Styles[3].Ground, 3, .2f);
            t.ReviewRoute(player, 1.4f, 4);
            return t.routePlan != null;
        }
    }

    public sealed partial class DuelArena
    {
        private void StartPersonality(bool previous)
        {
            StartReplay(1512);
            roundCounted = true;
            opponent.LegacyInitiative = false;
            opponent.LegacyPersonality = previous;
            opponent.ImitationEnabled = opponent.CopyOpeners = true;
            opponent.ExperimentIntent = null;
            opponent.ToggleAdaptation();
        }

        internal void VerifyChainTiming(string folder, bool validation = false)
        {
            using var log = new StreamWriter(Path.Combine(folder, validation ? "held-out.csv" : "timing-pairs.csv"));
            log.WriteLine("policy,period,offset,stop,style,openers,replies,taken,dealt,steps");
            foreach (int trial in validation ? new[] { 1, -1 } : Enumerable.Range(0, 12))
            foreach (int period in validation ? new[] { 6, 10, 12, 13 } : new[] { 7, 8, 9, 11 })
            foreach (int offset in validation ? new[] { 2, 5 } : new[] { 0, 3 })
            foreach (int stop in new[] { 0, 3 })
            {
                StartPersonality(false);
                opponent.ChainTrial = trial;
                player.SelectStyle(0);
                int starts = 0;
                for (int tick = 0; tick < 1000 && !Finished; tick++)
                {
                    var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                    Vector3 axis = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up);
                    bool chain = stop == 0 || starts < stop || starts == stop && player.Move != null;
                    bool press = tick < 805 && axis.magnitude <= 2f && (chain ? tick % period == offset : player.CanAct);
                    int old = player.ActionVersion;
                    RunCommand(new Command {
                        movement = tick < 805 && axis.magnitude > 1.8f ? new Vector2(
                            Vector3.Dot(Vector3.Cross(Vector3.up, front), axis.normalized), Vector3.Dot(front, axis.normalized)) : Vector2.zero,
                        press = press ? DuelAction.Quick : DuelAction.None
                    });
                    if (old != player.ActionVersion && player.Move != null && player.ComboLength == 1) starts++;
                }
                var s = opponent.Mirror.Snapshot();
                log.WriteLine($"{trial},{period},{offset},{stop},0,{s.playerOpeners},{s.demonOpeners},{demon.MaxHealth-demon.Health},{player.MaxHealth-player.Health},{combatStep}");
            }
            opponent.ChainTrial = -1;
        }

        internal void VerifyPersonality(string folder)
        {
            var errors = new List<string>();
            void Expect(bool ok, string cause) { if (!ok) errors.Add(cause); }
            var moves = new List<string> { "arm,script,step,actor,style,segment,source,example" };
            var scores = new List<string> { "arm,script,openers,replies,matching,copied,damageTaken,damageDealt" };
            foreach (bool previous in new[] { true, false })
            foreach (var script in new[] { "fist", "snap", "spin", "sweep", "switch", "patient", "chain", "mixed",
                "stop", "chainSlow", "chainSnap", "chainSpin", "chainSweep" })
            {
                StartPersonality(previous);
                string arm = previous ? "ag" : "ah";
                int openers = 0, replies = 0, copies = 0, same = 0, last = -999;
                int style = Array.IndexOf(new[] { "fist", "snap", "spin", "sweep" }, script);
                if (script == "chainSnap") style = 1;
                if (script == "chainSpin") style = 2;
                if (script == "chainSweep") style = 3;
                DuelActionAsset target = null;
                inspectStarts = (pv, dv) =>
                {
                    string line = $"{arm},{script},{combatStep}";
                    if (demon.ActionVersion != dv && demon.Move != null)
                    {
                        var lesson = opponent.LastLesson;
                        int actual = Array.FindIndex(demon.Loadout.Styles, x => x.Ground == demon.Move);
                        moves.Add($"{line},demon,{DuelPersonality.StyleKey(actual)},{demon.ComboLength},{opponent.LastChoice.Tactic},{lesson.Step}");
                        if (demon.ComboLength == 1)
                        {
                            replies++;
                            if (target == demon.Move) same++;
                            if (opponent.LastChoice.Tactic == OpponentTactic.Imitation)
                            {
                                copies++;
                                Expect(lesson.Asset == demon.Move && lesson.Step < combatStep, "invalid copy");
                            }
                        }
                    }
                    if (player.ActionVersion != pv && player.Move != null)
                    {
                        if (player.ComboLength == 1)
                        {
                            openers++;
                            last = combatStep;
                            target = player.Move;
                        }
                        int actual = Array.FindIndex(player.Loadout.Styles, x => x.Ground == player.Move);
                        moves.Add($"{line},player,{DuelPersonality.StyleKey(actual)},{player.ComboLength},input,0");
                    }
                };
                try
                {
                    for (int tick = 0; tick < 1000 && !Finished; tick++)
                    {
                        if (player.CanAct)
                            player.SelectStyle(style >= 0 ? style : script == "switch" ? (openers < 3 ? 1 : 3) :
                                script == "mixed" ? openers % 4 : 0);
                        var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                        Vector3 axis = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up);
                        bool active = tick < 805;
                        bool approach = active && axis.magnitude > 1.8f;
                        bool combo = script.StartsWith("chain", StringComparison.Ordinal) || script == "stop" &&
                            (openers < 3 || openers == 3 && player.Move != null);
                        bool press = active && axis.magnitude <= 2f && (combo ? tick % (script == "chainSlow" ? 11 : 8) == 0 :
                            player.CanAct && (script != "patient" || combatStep - last > 138));
                        RunCommand(new Command {
                            movement = approach ? new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, front), axis.normalized),
                                Vector3.Dot(front, axis.normalized)) : Vector2.zero,
                            press = press ? DuelAction.Quick : DuelAction.None
                        });
                    }
                }
                finally { inspectStarts = null; }
                scores.Add($"{arm},{script},{openers},{replies},{same},{copies},{player.MaxHealth-player.Health},{demon.MaxHealth-demon.Health}");
                File.WriteAllText(Path.Combine(folder, arm + "-" + script + ".json"),
                    recording.CaptureExperiment(combatStep, true, opponent.Model.EligibleCount));
                Expect(openers >= 2 && replies > 0 && replies <= openers, arm + script + " openings");
                if (!previous && script == "mixed") Expect(!opponent.Mirror.Personality.Stable, "mixed preference");
            }
            File.WriteAllLines(Path.Combine(folder, "starts.csv"), moves);
            File.WriteAllLines(Path.Combine(folder, "scores.csv"), scores);
            opponent.LegacyPersonality = false;
            VerifyPersonalityInputs(folder, errors);
            Check(errors.Count == 0, string.Join(", ", errors));
        }

        // Isolated guarantees. Supplied hit results here never enter the uninterrupted round totals.
        private void VerifyPersonalityInputs(string folder, List<string> errors)
        {
            var lines = new List<string> { "test,expected,actual" };
            void Equal(string test, object expected, object actual)
            {
                lines.Add($"{test},{expected},{actual}");
                if (!Equals(expected, actual)) errors.Add(test + "=" + actual);
            }
            var imitation = new DuelImitation { TrackSwitches = true };
            DuelActionAsset Style(int index) => player.Loadout.Styles[index].Ground;
            for (int i = 1; i <= 5; i++) imitation.Add(Style(1), i, .12f, 1.4f);
            Equal("consistent", 5, imitation.Favorite.Matches);
            imitation.Add(Style(3), 6, 1f, 1.1f);
            Equal("suspend", true, imitation.Favorite.Asset == null);
            imitation.Add(Style(3), 7, .8f, 1.3f);
            Equal("switch", true, imitation.Favorite.Asset == Style(3));
            Equal("new_range_cm", 120, Mathf.RoundToInt(imitation.Favorite.Distance * 100));
            Equal("new_rest_ms", 800, Mathf.RoundToInt(imitation.Favorite.Rest * 1000));

            StartPersonality(false);
            Equal("waiting_same", true, LlmTacticsPlanner.KeepsProfileRoute(player, false, false));
            Equal("waiting_changed", false, LlmTacticsPlanner.KeepsProfileRoute(player, false, true));
            Equal("started_changed", true, LlmTacticsPlanner.KeepsProfileRoute(player, true, true));
            var p = new DuelPersonality();
            int step = 0;
            void Feed(bool attack, bool block)
            {
                player.ResetFighter(playerSpawn.position, playerSpawn.rotation);
                int old = player.ActionVersion;
                player.Step(demon, Vector2.zero, attack ? DuelAction.Quick : DuelAction.None,
                    block, .02f, playerControlled: true);
                p.Observe(player, demon, new DuelImitation(), old, ++step, .02f);
            }
            void Hit() => p.Results(StrikeResult.None, StrikeResult.Hit, ++step);
            void Return() => Feed(true, false);
            void Stagger() => p.Results(StrikeResult.Hit, StrikeResult.None, ++step);
            Hit(); Hit(); Return(); Hit();
            Equal("multi_hit_one", 1, p.Snapshot().reactionCount);
            Equal("one_loss", false, p.Adjusting);
            Return(); Hit();
            Equal("two_losses", true, p.Adjusting);
            Stagger();
            Equal("no_stun_input", false, p.Recover(false, true, false, .02f, out _));
            Equal("defense_first", false, p.Recover(true, true, true, .02f, out _));
            Equal("correction", true, p.Recover(true, true, false, .02f, out var defense) && defense.Guard);
            int version = demon.ActionVersion;
            StepBot(demon, player, defense, .02f);
            p.RecordExecution(demon, version, ++step, false);
            Equal("actual_guard", FighterPhase.Guard, demon.Phase);
            Equal("logged", true, p.Events().Any(e => e.kind == "correct"));
            Feed(false, true);
            Equal("changed", false, p.Adjusting);
            Hit(); Feed(false, true); Stagger();
            Equal("echo_guard", true, p.Recover(true, true, false, .02f, out var copied) && copied.Guard);
            Hit(); Return(); p.Results(StrikeResult.Hit, StrikeResult.Hit, ++step);
            Equal("trade", 0, p.Snapshot().failedReturns);
            Return(); Stagger(); Hit();
            Equal("success", 0, p.Snapshot().failedReturns);
            File.WriteAllText(Path.Combine(folder, "controlled.json"), JsonUtility.ToJson(new Evidence { events = p.Events() }, true));
            StartPersonality(false);
            RunCommand(default);
            Equal("new_round", 0, opponent.Mirror.Personality.Snapshot().examples);
            opponent.ImitationEnabled = false;
            RunCommand(default);
            Equal("off", true, opponent.Mirror.Personality == null);
            opponent.ImitationEnabled = true;
            foreach (int sign in new[] { -1, 1 })
            {
                StartPersonality(false);
                for (int i = 0; i < 70; i++)
                {
                    var front = Vector3.ProjectOnPlane(rig.MovementForward, Vector3.up).normalized;
                    var away = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).normalized;
                    var side = Vector3.Cross(Vector3.up, away) * sign;
                    RunCommand(new Command { movement = new Vector2(Vector3.Dot(Vector3.Cross(Vector3.up, front), side),
                        Vector3.Dot(front, side)) });
                }
                Equal("lateral_" + sign, -sign, opponent.Mirror.Personality.Side);
                for (int i = 0; i < 115; i++) RunCommand(default);
                Equal("decay_" + sign, 0, opponent.Mirror.Personality.Side);
                Equal("peace_" + sign, 0, opponent.Mirror.Snapshot().demonStarts);
            }
            StartPersonality(false);
            var center = (playerSpawn.position + demonSpawn.position) * .5f;
            var axis = Vector3.ProjectOnPlane(demonSpawn.position - playerSpawn.position, Vector3.up).normalized;
            // Two controlled demonstrations with real hits followed by an unforced recovery decision.
            for (int i = 0; i < 3; i++)
            {
                player.ResetFighter(center - axis * .6f, Quaternion.LookRotation(axis));
                demon.ResetFighter(center + axis * .6f, Quaternion.LookRotation(-axis));
                player.SelectStyle(0);
                Physics.SyncTransforms();
                bool contact = false;
                for (int tick = 0; tick < 100; tick++)
                {
                    opponent.ExperimentIntent = i == 2 && contact ? (OpponentIntent?)null : i < 2 && tick == 0
                        ? new OpponentIntent(DuelTacticMove.GroundChain, action: DuelAction.Quick, styleIndex: 0)
                        : default(OpponentIntent);
                    filmLeftHit = filmRightHit = StrikeResult.None;
                    RunCommand(new Command { press = i == 2 && tick == 0 ? DuelAction.Quick : DuelAction.None,
                        block = i < 2 && contact });
                    contact |= (i == 2 ? filmLeftHit : filmRightHit) == StrikeResult.Hit;
                }
                Equal("contact_" + i, true, contact);
            }
            opponent.ExperimentIntent = null;
            File.WriteAllText(Path.Combine(folder, "post-hit.json"),
                recording.CaptureExperiment(combatStep, true, opponent.Model.EligibleCount));
            Equal("guard_after_real_hit", true, opponent.Mirror.Personality.Events().Any(e =>
                e.kind == "echo" && e.value == "Guard" && e.samples >= 2));
            File.WriteAllLines(Path.Combine(folder, "controlled.csv"), lines);
        }

        [Serializable] private sealed class Evidence { public DuelPersonality.Entry[] events; }
    }
}
#endif
