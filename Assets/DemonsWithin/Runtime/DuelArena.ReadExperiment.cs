#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using static DemonsWithin.DuelExperiment;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        [Serializable]
        private sealed class ReadHistory
        {
            public List<int> starts = new(), ends = new();
            public List<string> results = new();

            internal void Observe(DuelOpportunity exchange)
            {
                if (exchange.Move == null || !exchange.Move.IsThrust || exchange.Result == StrikeResult.None) return;
                starts.Add(exchange.StartStep);
                ends.Add(exchange.EndStep);
                results.Add(exchange.Result.ToString());
            }

            internal ReadHistory Snapshot(int step)
            {
                Check(ends.TrueForAll(s => s < step), "Read history contains future result");
                return new ReadHistory { starts = new(starts), ends = new(ends), results = new(results) };
            }
        }

        private ReadHistory readHistory;
        private ReadRanker readModel;
        private ReadRanker fallbackReadModel;
        private string readScript;
        private int probeCount;

        // The opponent's response schedule is never supplied to the ranker.
        // In paired stress runs switch only after the evaluated opener has begun. The
        // script can see the phase boundary, but never the policy's scores or next choice.
        private bool ReactToThrust(bool afterChoice) => readScript switch
        {
            "read" => true,
            "learn" => afterChoice,
            "abandon" => !afterChoice,
            _ => false
        };

        [Serializable]
        private sealed class ReadRanker
        {
            public int version, horizon;
            public double margin;
            public double[] thrust, delayed;
            public string[] features;
            public const string Order = "bias,distance,hp,retreat,guard,kick2,kick3,thrust,delayed,seen,reads,rate,lastRead,recency,age";
            internal bool Valid(bool masked = false) => version == 2 && horizon == 120 && margin == 1 &&
                features != null && string.Join(",", features) == (masked ? Order.Substring(0, Order.IndexOf(",seen", StringComparison.Ordinal)) : Order) &&
                thrust != null && delayed != null && thrust.Length == features.Length && delayed.Length == features.Length &&
                Array.TrueForAll(thrust, double.IsFinite) && Array.TrueForAll(delayed, double.IsFinite);

            internal string Pick(Trial t)
            {
                if (t.thrust != "Thrust" || t.delayed != "Delayed" || t.history == null) return "original";
                var h = t.history;
                int n = h.ends.Count, reads = 0, last = -1;
                if (n == 0) return "original";
                for (int i = 0; i < n; i++)
                    if (h.results[i] == "Mikiri") { reads++; last = h.ends[i]; }
                var p = t.before.player;
                var d = t.before.demon;
                double x = (double)p.position.x - d.position.x, z = (double)p.position.z - d.position.z;
                double[] input = { 1, Math.Sqrt(x*x+z*z)-1.5, (d.health-p.health)/100d,
                    t.forecast == "Retreat" ? 1 : 0, t.forecast == "Guard" ? 1 : 0,
                    t.original == "Lucy_Kick_Combo02_1_Root" ? 1 : 0,
                    t.original == "Lucy_Kick_Combo03_1_Root" ? 1 : 0,
                    t.original == "Thrust" ? 1 : 0, t.original == "Delayed" ? 1 : 0,
                    Math.Min(n, 5)/5d, Math.Min(reads, 5)/5d, reads/(double)n,
                    h.results[n-1] == "Mikiri" ? 1 : 0,
                    last < 0 ? 0 : Math.Max(0, 1-(t.step-last)/400d),
                    Math.Min(1, (t.step-h.ends[n-1])/400d) };
                double Score(double[] w)
                {
                    double sum = 0;
                    for (int i = 0; i < w.Length; i++) sum += w[i]*input[i];
                    return sum;
                }
                t.thrustGain = t.original == t.thrust ? 0 : Score(thrust);
                t.delayedGain = t.original == t.delayed ? 0 : Score(delayed);
                if (!double.IsFinite(t.thrustGain) || !double.IsFinite(t.delayedGain) ||
                    Math.Max(t.thrustGain, t.delayedGain) < margin) return "original";
                return t.thrustGain >= t.delayedGain ? "thrust" : "delayed";
            }
        }

        [Serializable]
        private sealed class ReadLoop
        {
            public string policy, script, arm;
            public int variant, steps, playerHp, demonHp;
            public List<Trial> decisions = new();
        }

        private ReadLoop readLoop;

        private DuelTacticMove? NextRead(Trial first, int tick, int step, DuelActionAsset original,
            DuelActionAsset thrust, DuelActionAsset delayed)
        {
            var callback = opponent.ExperimentChoice;
            var item = first.step == 0 ? first : new Trial { arm = first.arm, policy = first.policy, variant = first.variant };
            var selected = PickOnce(item, tick, step, original, thrust, delayed);
            opponent.ExperimentChoice = callback;
            if (item.step != 0) readLoop.decisions.Add(item);
            return selected;
        }

        private void CheckReadStart(int tick)
        {
            var list = readLoop.decisions;
            if (list.Count == 0) return;
            var item = list[list.Count - 1];
            if (item.tick != tick) return;
            var action = observation.Pending ?? observation.LastOpportunity;
            Check(action != null && action.StartStep == item.step && action.Move.name == item.selected,
                "Repeated opener not executed");
            item.exchange = action;
            item.actual = action.Move.name;
        }

        private ReadRanker ModelForRead(Trial trial)
        {
            if (trial.arm != "expiry") return readModel;
            int index = trial.history.results.LastIndexOf("Mikiri");
            return index >= 0 && trial.step - trial.history.ends[index] > 400 ? fallbackReadModel : readModel;
        }

        private string PickByOpportunity(Trial trial)
        {
            int index = trial.history.results.LastIndexOf("Mikiri");
            string full = readModel.Pick(trial);
            if (index < 0) return full;
            int last = trial.history.ends[index];
            bool attempted = false;
            foreach (var prior in readLoop.decisions)
            {
                if (prior.step <= last) continue;
                trial.opportunities++;
                attempted |= prior.probed;
            }
            // Only earlier legal opportunities count. Other animation, stun and pauses do not.
            double a = trial.thrustGain, b = trial.delayedGain;
            string fallback = fallbackReadModel.Pick(trial);
            double blend = Math.Min(1, trial.opportunities / 3d);
            trial.thrustGain = a + (trial.thrustGain - a) * blend;
            trial.delayedGain = b + (trial.delayedGain - b) * blend;
            string pick = Math.Max(trial.thrustGain, trial.delayedGain) < readModel.margin ? "original" :
                trial.thrustGain >= trial.delayedGain ? "thrust" : "delayed";
            if (trial.arm == "probe" && !attempted && trial.opportunities >= 2 &&
                trial.original != trial.thrust && pick != "thrust" && fallback == "thrust" &&
                trial.history.ends.Count == index + 1 && trial.before.demon.health > 60)
            {
                trial.probed = true;
                return "thrust";
            }
            return pick;
        }

        internal void VerifyReadLoop(string folder, bool expiry, bool opportunity = false)
        {
            string path = Environment.GetEnvironmentVariable("DEMONS_RANKER_PATH");
            var full = JsonUtility.FromJson<ReadRanker>(File.ReadAllText(path));
            var masked = JsonUtility.FromJson<ReadRanker>(File.ReadAllText(Path.Combine(Path.GetDirectoryName(path), "masked.json")));
            Check(full.Valid() && masked.Valid(true), "Read loop models incompatible");
            using var writer = new StreamWriter(Path.Combine(folder, "loop.jsonl"));
            int start = opportunity ? 608 : expiry ? 560 : 512;
            foreach (string script in new[] { "learn", "abandon", "read", "ignore" })
            foreach (string policy in new[] { "double", "feint", "mirrorFlip", "noisy" })
            for (int v = start; v < start + (expiry ? 16 : 12); v++)
            foreach (string arm in opportunity ? new[] { "reads", "masked", "expiry", "opportunity", "probe" } :
                expiry ? new[] { "reads", "masked", "expiry" } : new[] { "reads", "masked" })
            {
                readScript = script;
                probeCount = 1 + v % 3;
                readModel = arm == "masked" ? masked : full;
                fallbackReadModel = masked;
                readLoop = new ReadLoop { script = script, policy = policy, arm = arm, variant = v };
                readHistory = new ReadHistory();
                observation.Completed += readHistory.Observe;
                try
                {
                    var first = new Trial { policy = policy, arm = arm, variant = v };
                    RunScenario(folder, true, v, policy, first, (v & 1) == 0, 12, fullRound: true);
                    foreach (var item in readLoop.decisions) item.strike = item.exchange.Result.ToString();
                    readLoop.steps = combatStep;
                    readLoop.playerHp = player.Health;
                    readLoop.demonHp = demon.Health;
                    writer.WriteLine(JsonUtility.ToJson(readLoop));
                }
                finally
                {
                    observation.Completed -= readHistory.Observe;
                    opponent.ExperimentChoice = null;
                    readLoop = null;
                    readHistory = null;
                    readModel = null;
                    fallbackReadModel = null;
                }
            }
        }

        internal void VerifyReads(string folder, bool evaluate)
        {
            if (evaluate)
            {
                string source = File.ReadAllText(Environment.GetEnvironmentVariable("DEMONS_RANKER_PATH"));
                readModel = JsonUtility.FromJson<ReadRanker>(source);
                Check(readModel != null && readModel.Valid(), "Invalid read model");
                File.WriteAllText(Path.Combine(folder, "reads.json"), source);
            }
            string[] policies = evaluate ? new[] { "double", "feint", "mirrorFlip", "noisy" } :
                new[] { "alternating", "reverse", "random", "flip" };
            var arms = new List<string> { "original", "thrust", "delayed" };
            if (evaluate) arms.Add("reads");
            int first = evaluate ? 448 : 368;
            int count = evaluate ? 24 : 32;
            foreach (string script in evaluate ? new[] { "ignore", "read", "learn", "abandon" } :
                new[] { "ignore", "read" })
            {
                readScript = script;
                var report = new Payoff { first = first, maxDelay = 12 };
                foreach (string policy in policies)
                for (int v = first; v < first + count; v++)
                {
                    probeCount = 1 + v % 3;
                    Trial control = null;
                    foreach (string arm in arms)
                    {
                        var trial = new Trial { policy = policy, arm = arm, variant = v };
                        readHistory = new ReadHistory();
                        observation.Completed += readHistory.Observe;
                        try { RunScenario(folder, true, v, policy, trial, (v & 1) == 0, 12); }
                        finally
                        {
                            observation.Completed -= readHistory.Observe;
                            readHistory = null;
                            opponent.ExperimentChoice = null;
                        }
                        control ??= trial;
                        Check(trial.step == control.step && trial.tick == control.tick &&
                            JsonUtility.ToJson(trial.before) == JsonUtility.ToJson(control.before) &&
                            JsonUtility.ToJson(trial.history) == JsonUtility.ToJson(control.history),
                            $"Read prefix diverged {script}/{policy}/{v}/{arm}");
                        report.runs.Add(trial);
                    }
                }
                File.WriteAllText(Path.Combine(folder, script + ".json"), JsonUtility.ToJson(report));
            }
            readModel = null;
        }
    }
}
#endif
