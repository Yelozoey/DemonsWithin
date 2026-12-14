using System;
using System.Collections.Generic;
using UnityEngine;

namespace DemonsWithin
{
    [Serializable]
    internal struct DuelResponsePrediction
    {
        public string state, opener, clip, range, response, lastResponse;
        public int samples;
        public float probability;
    }

    // Parallel diagnostic only. The planner still reads the original response model.
    internal sealed class DuelAlternationModel
    {
        private readonly Queue<(int step, int end, int ticks, DuelResponse response, int phase)> history = new(6);

        internal void Reset() => history.Clear();

        internal void Observe(DuelOpportunity item)
        {
            if (item.Status != OpportunityStatus.Eligible || item.StartPlayerPhase != FighterPhase.Ready)
                return;
            if (item.Response is DuelResponse.Guard or DuelResponse.Retreat && item.ResponseStep > item.StartStep)
            {
                // Either response can start the pattern. Infer the retreat phase from completed tells.
                int phase = (item.TellIndex + (item.Response == DuelResponse.Guard ? 1 : 0)) % 2;
                if (history.Count > 0 && history.Peek().phase != phase)
                    Reset();
                if (history.Count == 6)
                    history.Dequeue();
                history.Enqueue((item.StartStep, item.EndStep, item.ResponseStep - item.StartStep, item.Response, phase));
            }
            else if (item.Response != DuelResponse.Wait || item.WindupSeconds >= .2399f)
                Reset();
        }

        internal void Forecast(DuelOpportunity item, float delta)
        {
            while (history.Count > 0 && (item.StartStep - history.Peek().end) * delta > 24.0001f)
                history.Dequeue();
            if (history.Count < 3 || item.StartPlayerPhase != FighterPhase.Ready || item.WindupSeconds < .1599f)
                return;
            var expected = item.TellIndex % 2 == history.Peek().phase ? DuelResponse.Retreat : DuelResponse.Guard;
            if (expected == DuelResponse.Retreat && item.WindupSeconds < .2399f)
                return;
            bool observedOther = false;
            int fastest = int.MaxValue;
            foreach (var evidence in history)
            {
                if (evidence.response == expected)
                    fastest = Math.Min(fastest, evidence.ticks);
                else
                    observedOther = true;
            }
            if (!observedOther || fastest * delta > item.WindupSeconds + delta + .0001f)
                return;
            item.SequenceForecast = expected.ToString();
            item.SequenceEvidence = new int[history.Count];
            int index = 0;
            foreach (var evidence in history)
                item.SequenceEvidence[index++] = evidence.step;
        }
    }

    internal sealed class DuelResponseModel
    {
        private const int Limit = 8;
        private const float MemorySeconds = 7.5f, Retention = .60f, Prior = .08f;
        private static readonly int ResponseCount = Enum.GetValues(typeof(DuelResponse)).Length;
        private readonly Dictionary<(DuelAction opener, string clip, DuelDistance range), Queue<Reading>> history = new();
        private readonly Dictionary<DuelDistance, (DuelAction opener, string clip, DuelDistance range)> latest = new();
        // Separate from the exact-clip prior. Retain at most two completed, visible retreats per band.
        private const float RetreatMemorySeconds = 24f, MovementWindow = .16f;
        private readonly Dictionary<DuelDistance, Queue<(int start, int end, int ticks)>> retreats = new();
        private readonly HashSet<DuelDistance> shortWait = new();

        private readonly struct Reading
        {
            internal readonly int Step;
            internal readonly DuelResponse Response;

            internal Reading(int step, DuelResponse response)
            {
                Step = step;
                Response = response;
            }
        }

        internal void Reset()
        {
            history.Clear();
            latest.Clear();
            retreats.Clear();
            shortWait.Clear();
        }

        internal void Observe(DuelOpportunity exchange)
        {
            var key = (exchange.Opener, exchange.Clip, exchange.Distance);
            if (!history.TryGetValue(key, out var readings))
                history.Add(key, readings = new Queue<Reading>(Limit));
            if (readings.Count == Limit)
                readings.Dequeue();
            readings.Enqueue(new Reading(exchange.EndStep, exchange.Response));
            latest[exchange.Distance] = key;
            bool visible = exchange.WindupSeconds >= MovementWindow - .0001f;
            // A partial outward step interrupts an inactivity streak but never counts as a retreat.
            if (exchange.RadialMetres >= .01f || exchange.Response != DuelResponse.Wait)
                shortWait.Clear();
            else if (!visible && exchange.WindupSeconds >= .08f && retreats.ContainsKey(exchange.Distance))
            {
                if (!shortWait.Add(exchange.Distance))
                {
                    exchange.InactiveReset = retreats.Remove(exchange.Distance);
                    shortWait.Remove(exchange.Distance);
                }
            }
            else
                shortWait.Remove(exchange.Distance);
            if (exchange.Response == DuelResponse.Retreat && visible)
            {
                if (!retreats.TryGetValue(exchange.Distance, out var pair))
                    retreats[exchange.Distance] = pair = new Queue<(int, int, int)>(2);
                if (pair.Count == 2)
                    pair.Dequeue();
                pair.Enqueue((exchange.StartStep, exchange.EndStep, Math.Max(0, exchange.ResponseStep - exchange.StartStep)));
            }
            else if (exchange.Response is not (DuelResponse.Retreat or DuelResponse.Wait))
                retreats.Clear();
            else if (exchange.Response == DuelResponse.Wait && visible)
                retreats.Remove(exchange.Distance);
        }

        internal DuelResponsePrediction PredictLatest(DuelDistance range, int step, float stepSeconds) =>
            latest.TryGetValue(range, out var key) ? Predict(key, step, stepSeconds) : default;

        internal DuelResponsePrediction Predict(DuelOpportunity exchange, float stepSeconds, out int[] sharedSteps)
        {
            sharedSteps = null;
            var prediction = Predict((exchange.Opener, exchange.Clip, exchange.Distance), exchange.StartStep, stepSeconds);
            // Transfer only at a real tell. PredictLatest has no known windup and stays exact
            // so a weak hint cannot manufacture a plan or change candidate ordering.
            if (prediction.state != "observe" || exchange.StartPlayerPhase != FighterPhase.Ready ||
                exchange.WindupSeconds < MovementWindow - .0001f ||
                prediction.samples > 0 && prediction.lastResponse != nameof(DuelResponse.Retreat) ||
                !retreats.TryGetValue(exchange.Distance, out var pair))
                return prediction;
            int count = 0, first = 0, second = 0;
            int fastest = int.MaxValue;
            foreach (var item in pair)
            {
                int age = exchange.StartStep - item.end;
                if (age < 0 || age * stepSeconds > RetreatMemorySeconds + .0001f)
                    continue;
                fastest = Math.Min(fastest, item.ticks);
                if (count++ == 0)
                    first = item.start;
                else
                    second = item.start;
            }
            // One fixed tick covers the rounding of the visible contact frame.
            if (count == 0 || fastest * stepSeconds > exchange.WindupSeconds + stepSeconds + .0001f)
                return prediction;
            prediction.samples = count;
            sharedSteps = count == 1 ? new[] { first } : new[] { first, second };
            prediction.state = count == 1 ? "tentative" : "ready";
            prediction.response = prediction.lastResponse = nameof(DuelResponse.Retreat);
            return prediction;
        }

        private DuelResponsePrediction Predict((DuelAction opener, string clip, DuelDistance range) key, int step, float stepSeconds)
        {
            var prediction = new DuelResponsePrediction
            {
                state = "observe", opener = key.opener.ToString(), clip = key.clip, range = key.range.ToString()
            };
            if (!history.TryGetValue(key, out var readings))
                return prediction;

            Span<float> votes = stackalloc float[ResponseCount];
            votes.Clear();
            float total = 0f;
            DuelResponse last = default, previous = default;
            foreach (var reading in readings)
            {
                int age = step - reading.Step;
                if (age < 0 || age * stepSeconds > MemorySeconds + .0001f)
                    continue;
                for (int i = 0; i < votes.Length; i++)
                    votes[i] *= Retention;
                votes[(int)reading.Response] += 1f;
                total = total * Retention + 1f;
                previous = last;
                last = reading.Response;
                prediction.samples++;
            }
            if (prediction.samples == 0)
                return prediction;

            prediction.lastResponse = last.ToString();
            if (prediction.samples < 2)
                return prediction;
            if (last != previous)
            {
                prediction.state = "recheck";
                return prediction;
            }
            float probability = (votes[(int)last] + Prior) / (total + ResponseCount * Prior);
            if (probability >= .50f)
            {
                prediction.state = "ready";
                prediction.response = prediction.lastResponse;
                prediction.probability = Mathf.Round(probability * 100f) / 100f;
            }
            return prediction;
        }
    }
}
