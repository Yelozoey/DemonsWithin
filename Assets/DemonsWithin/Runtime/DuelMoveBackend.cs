using System;
using UnityEngine;

namespace DemonsWithin
{
    // The planner knows the move vocabulary, not how the model is hosted.
    // Prepare must return promptly. Select is serial, off the Unity thread.
    internal interface IDuelMoveBackend
    {
        string Name { get; }
        bool Warming { get; }
        bool Ready { get; }
        bool Prepare(LlmTacticsSettings settings);
        DuelLocalInference.Answer Select(string instruction, string facts, string[] options);
    }

    internal sealed class DuelDesktopBackend : IDuelMoveBackend
    {
        internal static readonly DuelDesktopBackend Instance = new();
        public string Name => DuelNativeInference.Device == null ? "ollama" : "llama.cpp/" + DuelNativeInference.Device;
        public bool Warming => DuelNativeInference.Warming;
        public bool Ready => DuelNativeInference.Ready;
        public bool Prepare(LlmTacticsSettings settings) => DuelNativeInference.Prepare(settings);
        public DuelLocalInference.Answer Select(string instruction, string facts, string[] options) =>
            DuelNativeInference.TryRead(instruction, facts, options);
    }

#if UNITY_ANDROID || UNITY_IOS || UNITY_EDITOR
    internal readonly struct DuelDeviceDecision
    {
        internal readonly int Index, InputTokens, OutputTokens, CachedTokens;

        internal DuelDeviceDecision(int index, int inputTokens, int outputTokens, int cachedTokens = 0)
        {
            Index = index;
            InputTokens = inputTokens;
            OutputTokens = outputTokens;
            CachedTokens = cachedTokens;
        }
    }

    // A future in-process Android/iOS plugin implements these three calls.
    // Code registration only. Never load an executable, library or path from
    // a replay, model answer or user-supplied chat endpoint.
    internal interface IDuelDeviceModel
    {
        // Metadata must be safe to read from the UI. All three native
        // operations below are serialized on one background thread.
        string Backend { get; }
        string Weights { get; }
        bool Open(string model);
        DuelDeviceDecision Choose(string instruction, string facts,
            System.Collections.Generic.IReadOnlyList<string> options, int budgetMs);
        void Shutdown();
    }

    internal sealed class DuelDeviceBackend : IDuelMoveBackend
    {
        private readonly IDuelDeviceModel model;
        private volatile bool warming, ready, stopped;
        private bool attempted;
        private string issue;
        public string Name => model.Backend;
        public bool Warming => warming;
        public bool Ready => ready && !stopped;

        internal DuelDeviceBackend(IDuelDeviceModel native) =>
            model = native ?? throw new ArgumentNullException(nameof(native));

#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
        internal static DuelDeviceBackend Installed { get; private set; }
        internal static void Install(IDuelDeviceModel native)
        {
            if (Installed != null) throw new InvalidOperationException("Device model already registered");
            Installed = new DuelDeviceBackend(native);
            Application.quitting += Installed.Close;
        }
#endif

        public bool Prepare(LlmTacticsSettings settings)
        {
            if (stopped || DuelLocalInference.Closing) return false;
            if (attempted) return Warming || Ready;
            DuelLocalInference.RetainDeviceWorker();
            attempted = warming = true;
            string name = settings.model;
            DuelLocalInference.Enqueue(() =>
            {
                try
                {
                    if (!stopped) ready = model.Open(name);
                    if (!ready) issue = "Device model unavailable";
                }
                catch (Exception e) { issue = e.GetType().Name; }
                finally { warming = false; }
            });
            return true;
        }

        public DuelLocalInference.Answer Select(string instruction, string facts, string[] options)
        {
            // Returning an index prevents a device library from inventing
            // actions or leaking arbitrary text into the execution layer.
            var answer = new DuelLocalInference.Answer { backend = Name, weights = model.Weights };
            if (!Ready)
            {
                answer.error = issue ?? "Device model unavailable";
                return answer;
            }
            answer.attempts = 1;
            var result = model.Choose(instruction, facts, Array.AsReadOnly(options), DuelLocalInference.TargetMs);
            int index = result.Index;
            answer.inputTokens = result.InputTokens;
            answer.outputTokens = result.OutputTokens;
            answer.cachedTokens = result.CachedTokens;
            if (index < 0 || index >= options.Length || stopped)
            {
                answer.error = stopped ? "Device model closed" : "Invalid decision index";
                return answer;
            }
            answer.text = "\"" + options[index] + "\"";
            answer.complete = true;
            answer.reason = "stop";
            return answer;
        }

        internal void Close()
        {
            if (stopped) return;
            stopped = true;
            if (!attempted) return;
            // Never unload native state underneath a running decode.
            DuelLocalInference.Enqueue(() =>
            {
                try { model.Shutdown(); }
                catch (Exception e) { issue = e.GetType().Name; }
                finally
                {
                    ready = false;
                    DuelLocalInference.ReleaseDeviceWorker();
                }
            });
        }
    }
#endif
}
