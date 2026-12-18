#if DEMONS_FILM_CHECK && UNITY_STANDALONE_WIN
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private Action modelInput;

        [Serializable]
        private sealed class ModelRun
        {
            public string mode, script;
            public int ticks, steps, hp, enemyHp;
            public List<string> starts = new();
            public List<string> links = new();
            public List<int> reactions = new();
            public LlmTacticsEvent[] events;
        }

        internal IEnumerator CheckModel()
        {
            string folder = DuelFilmCheck.Output;
            bool smoke = Array.IndexOf(Environment.GetCommandLineArgs(), "-modelSmoke") >= 0;
            bool chain = Array.IndexOf(Environment.GetCommandLineArgs(), "-chainCheck") >= 0;
            bool react = Array.IndexOf(Environment.GetCommandLineArgs(), "-reactCheck") >= 0;
            var styles = new DuelImitation();
            for (int i = 1; i <= 4; i++) styles.Add(player.GetMove(DuelAction.Thrust), i, .32f);
            DuelFilmCheck.Check(DuelStyleMemory.Save(1, styles, player), "Failed to seed isolated history");
            styleSlot = 1;
            int modelCalls = 0;
            foreach (string script in react ? new[] { "react" } : chain ? new[] { "chain" } : new[] { "switch", "pressure", "timing" })
            foreach (string mode in smoke || chain || react ? new[] { "LLM" } : new[] { "Fixed", "Adaptive", "LLM" })
            {
                UnityEngine.Random.InitState(1214);
                if (opponent.IsLlmMode) opponent.CycleMode(combatStep);
                if (opponent.IsAdaptive) opponent.ToggleAdaptation();
                ResetDuel();
                if (mode == "LLM") opponent.EnableLlmMode(0);
                else if (mode == "Adaptive") opponent.ToggleAdaptation();
                roundCounted = styleSaved = true;
                rig.SetLocked(true);
                var run = new ModelRun { mode = mode, script = script };
                string file = Path.Combine(folder, script + "-" + mode + ".json");
                inspectStarts = (pv, dv) =>
                {
                    if (player.ActionVersion != pv && player.Move != null && player.ComboLength > 1)
                        run.links.Add($"{combatStep},player,{player.Move.name},{opponent.Imitation.Continuations.Demonstration}");
                    if (demon.ActionVersion != dv && demon.Move != null && demon.ComboLength > 1)
                        run.links.Add($"{combatStep},demon,{demon.Move.name},{opponent.ContinuationExample}");
                    if (player.ActionVersion != pv && player.Move != null && player.ComboLength == 1)
                        run.starts.Add($"{combatStep},player,{player.Move.name}");
                    if (demon.ActionVersion != dv && demon.Move != null && demon.ComboLength == 1)
                    {
                        var c = opponent.LastChoice;
                        run.starts.Add($"{combatStep},demon,{demon.Move.name},{c.Tactic},{c.PlanId},{c.PlanTactic}");
                    }
                };
                int limit = chain || react ? 1400 : smoke ? 670 : 930;
                int due = -1, nextPress = 18;
                bool backing = false;
                modelInput = () =>
                {
                    int t = run.ticks++;
                    if (t >= limit || Finished) return;
                    if (react)
                    {
                        // Respond only to visible radial travel. Never read the opponent's plan.
                        var away = Vector3.ProjectOnPlane(demon.transform.position - player.transform.position, Vector3.up);
                        bool retreat = Vector3.Dot(demon.ActualVelocity, away.normalized) > .7f;
                        if (retreat && !backing && player.CanAct && due < 0 && away.magnitude < 3f)
                            due = combatStep + 15;
                        backing = retreat;
                        if (due >= 0 ? combatStep >= due : t >= nextPress)
                        {
                            if (due >= 0) run.reactions.Add(combatStep);
                            BufferCombatAction(DuelAction.Delayed);
                            due = -1;
                            nextPress = t + 69;
                        }
                        return;
                    }
                    if (chain)
                    {
                        if (t % 94 is 4 or 9)
                        {
                            BufferCombatAction(DuelAction.Quick);
                        }
                        return;
                    }
                    int offset = script == "switch" ? 168 : script == "timing" ? 18 : 4;
                    int period = script == "switch" ? 52 : script == "timing" ? 69 : 44;
                    if (t >= offset && (t - offset) % period == 0)
                    {
                        BufferCombatAction(script == "timing" || script == "switch" && t >= 420 ? DuelAction.Delayed : DuelAction.Thrust);
                    }
                };
                while (!Finished && run.ticks < limit) yield return null;
                inspectStarts = null;
                modelInput = null;
                run.steps = combatStep;
                run.hp = player.Health;
                run.enemyHp = demon.Health;
                run.events = opponent.Tactics.Audit();
                File.WriteAllText(file, JsonUtility.ToJson(run, true));
                foreach (var item in run.events)
                    if (item.kind == "selected") modelCalls++;
                SaveFilm();
                if (mode == "LLM")
                {
                    var saved = DuelFilm.ListFilms();
                    DuelFilmCheck.Check(saved.Count > 0, "Missing model film");
                    File.Copy(saved[0].path, Path.Combine(folder, script + "-LLM.dwm"));
                    var check = DuelFilm.Load(saved[0].path, skeleton);
                    DuelFilmCheck.Check(check.frames.Count > 1, "Model film failed to load");
                }
                if (smoke) break;
            }
            styleSlot = 0;
            DuelStyleMemory.Clear(1);
            DuelFilmCheck.Check(modelCalls > 0, "No real model decisions");
            File.WriteAllText(Path.Combine(folder, "passed.txt"), $"Model decisions: {modelCalls}");
        }
    }
}
#endif
