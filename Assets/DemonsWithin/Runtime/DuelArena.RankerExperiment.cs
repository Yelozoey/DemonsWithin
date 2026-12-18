#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        // This experiment can only replace one legal opener per script in batch play mode.
        private OpenerRanker ranker;
        private bool counterThrust;

        [Serializable]
        private sealed class OpenerRanker
        {
            public string scope;
            public int version, horizon;
            public double margin;
            public string[] features;
            public double[] thrust, delayed;

            internal bool Valid()
            {
                const string order = "bias,retreat,kick2,kick3,delayed,thrust,distance,healthMargin,evidenceCount,historySpan,sinceLast,retreatDistance";
                return version == 1 && scope == "editor_opener_ranker" && horizon == 120 && margin == 1 &&
                    features != null && string.Join(",", features) == order &&
                    thrust is { Length: 12 } && delayed is { Length: 12 } &&
                    Array.TrueForAll(thrust, double.IsFinite) && Array.TrueForAll(delayed, double.IsFinite);
            }

            internal string Pick(Trial t)
            {
                if (t.thrust != "Thrust" || t.delayed != "Delayed" || t.forecast is not ("Retreat" or "Guard") ||
                    t.evidence == null || t.evidence.Length < 3) return "original";
                var p = t.before.player;
                var d = t.before.demon;
                var e = t.evidence;
                double retreat = t.forecast == "Retreat" ? 1 : 0;
                double x = (double)p.position.x - d.position.x, z = (double)p.position.z - d.position.z;
                double distance = Math.Sqrt(x*x + z*z) - 1.5;
                double[] input = { 1, retreat, t.original == "Lucy_Kick_Combo02_1_Root" ? 1 : 0,
                    t.original == "Lucy_Kick_Combo03_1_Root" ? 1 : 0, t.original == "Delayed" ? 1 : 0,
                    t.original == "Thrust" ? 1 : 0, distance, (d.health - p.health) / 100d,
                    (e.Length - 3) / 3d, (e[e.Length - 1] - e[0]) / 600d,
                    (t.step - e[e.Length - 1]) / 200d, retreat * distance };
                double Score(double[] weights)
                {
                    double sum = 0;
                    for (int i = 0; i < input.Length; i++) sum += weights[i] * input[i];
                    return sum;
                }
                t.thrustGain = t.original == t.thrust ? 0 : Score(thrust);
                t.delayedGain = t.original == t.delayed ? 0 : Score(delayed);
                if (!double.IsFinite(t.thrustGain) || !double.IsFinite(t.delayedGain) ||
                    Math.Max(t.thrustGain, t.delayedGain) < margin) return "original";
                return t.thrustGain >= t.delayedGain ? "thrust" : "delayed";
            }
        }

        internal void VerifyRanker(string folder, bool stress)
        {
            string source = File.ReadAllText(Environment.GetEnvironmentVariable("DEMONS_RANKER_PATH"));
            var model = JsonUtility.FromJson<OpenerRanker>(source);
            DuelExperiment.Check(model != null && model.Valid(), "Invalid frozen ranker");
            File.WriteAllText(Path.Combine(folder, "ranker.json"), source);
            ranker = model;
            counterThrust = stress;
            try
            {
                int first = stress ? 304 : 240;
                VerifyCohort(folder, false, first, 12);
                VerifyCohort(folder, true, first, 12);
            }
            finally { ranker = null; counterThrust = false; }
        }
    }
}
#endif
