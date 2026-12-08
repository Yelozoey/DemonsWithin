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

    internal sealed class DuelResponseModel
    {
        private const int Limit = 8;
        private const float MemorySeconds = 7.5f, Retention = .60f, Prior = .08f;
        private static readonly int ResponseCount = Enum.GetValues(typeof(DuelResponse)).Length;
        private readonly Dictionary<(DuelAction opener, string clip, DuelDistance range), Queue<Reading>> history = new();
        private readonly Dictionary<DuelDistance, (DuelAction opener, string clip, DuelDistance range)> latest = new();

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
        }

        internal DuelResponsePrediction PredictLatest(DuelDistance range, int step, float stepSeconds) =>
            latest.TryGetValue(range, out var key) ? Predict(key, step, stepSeconds) : default;

        internal DuelResponsePrediction Predict(DuelOpportunity exchange, float stepSeconds) =>
            Predict((exchange.Opener, exchange.Clip, exchange.Distance), exchange.StartStep, stepSeconds);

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
