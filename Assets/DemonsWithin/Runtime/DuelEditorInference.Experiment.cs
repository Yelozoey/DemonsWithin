#if UNITY_EDITOR_WIN
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelEditorInference
    {
        // Run explicitly from -executeMethod. No match, player save, recovery,
        // editor preference or external HTTP server is used to select the model.
        public static void VerifyWorker()
        {
            if (!Application.isBatchMode || Application.isPlaying || Trial != null)
                throw new InvalidOperationException("Expected an isolated editor batch.");
            int code = 1;
            try
            {
                string candidate = Environment.GetEnvironmentVariable("DW_TEST_DUEL_CHOICE");
                string hash = ManifestHash(candidate) ?? throw new InvalidDataException("No trained adapter.");
                var local = Load();
                Require(local?.Available == true, "Missing editor worker");
                string prior = File.ReadAllText(Settings);
                Require(Array.IndexOf(Choices(), candidate) > 1, "No selectable adapter in the tactics window");
                var original = new DuelEditorInference { choice = Original };
                var trained = new DuelEditorInference { choice = candidate, adapterSha256 = hash };
                Require(original.Reports != trained.Reports && Path.GetFileName(original.Reports) == Original &&
                    Path.GetFileName(trained.Reports) == hash, "Unfinished reports shared by two weight sets");
                Require(!Supported(new LlmTacticsSettings { endpoint = "https://example.invalid/v1/chat/completions" })
                    && !Supported(new LlmTacticsSettings { apiKeyEnvironment = "KEY" })
                    && !Supported(new LlmTacticsSettings { model = "qwen3:0.6b" }), "Custom endpoint override");
                Trial = local;
                Run(Original, "", "base");
                Run(candidate, hash, hash);
                Run(candidate, hash, hash, drops: 1);
                Run(candidate, hash, "base", true, 2);
                Run(candidate, new string('0', 64), "base", true);
                Start(candidate, hash);
                Require(System.Threading.SpinWait.SpinUntil(() => DuelNativeInference.CheckingBase, 10000),
                    "Did not reach model verification");
                DuelNativeInference.Close();
                Run(candidate, hash, hash);
                Run(Original, "", "base");
                Require(File.ReadAllText(Settings) == prior, "Editor selection changed");
                Debug.Log("[DuelEditor] PASS · original, trained, retried, exhausted, bad digest, interrupted warmup, trained, original");
                code = 0;
            }
            catch (Exception e) { Debug.LogException(e); }
            finally
            {
                Trial = null;
                DuelNativeInference.Close();
                EditorApplication.Exit(code);
            }

            static void Require(bool test, string error)
            {
                if (!test) throw new InvalidOperationException(error);
            }

            static LlmTacticsSettings Start(string name, string hash, int drops = 0)
            {
                DuelLocalInference.Begin();
                DuelNativeInference.TestHandshakeDrops = drops;
                Trial.choice = name;
                Trial.adapterSha256 = hash;
                var settings = new LlmTacticsSettings();
                settings.ApplyEditorWeights();
                Require(settings.LocalMovePort == 11434 && DuelNativeInference.Prepare(settings),
                    "Editor start failed " + Live);
                return settings;
            }

            static void Run(string name, string digest, string expected, bool fallback = false, int drops = 0)
            {
                var prewarm = System.Diagnostics.Stopwatch.StartNew();
                var settings = Start(name, digest, drops);
                Require(System.Threading.SpinWait.SpinUntil(() => !DuelNativeInference.Warming, 60000)
                    && DuelNativeInference.Ready, "Editor prewarm " + Live);
                prewarm.Stop();
                var ticket = DuelLocalInference.Send(settings, LlmTacticsPlanner.MoveInstruction,
                    "对手拳势第1段。相距148厘米。我自由。近3秒对手出招1，我挨打0，挡住0。答案：",
                    new[] { LlmTacticsPlanner.MoveReply("近身试探"), LlmTacticsPlanner.MoveReply("侧移观察") });
                Require(ticket.Completion.Wait(15000), "Editor turn timed out");
                var answer = ticket.Completion.Result;
                Debug.Log($"[DuelEditor] {name} => {answer.weights} {answer.backend} warm {prewarm.ElapsedMilliseconds} ms, turn {answer.elapsedMs} ms {answer.text} {answer.reason} {answer.failover} boots={answer.startupAttempts} {answer.startupIssue}");
                Require(answer.requestedWeights == (name == Original ? "base" : digest) && answer.startupMs > 0 &&
                    answer.startupAttempts == 1 + drops &&
                    (drops == 0 || answer.startupIssue.Contains("handshake/EndOfStreamException")),
                    "Unexpected warmup or selection trace");
                Require(answer.complete && answer.reason == "stop" && answer.weights == expected &&
                    answer.backend.StartsWith("llama.cpp/", StringComparison.Ordinal) &&
                    fallback == !string.IsNullOrEmpty(answer.failover), "Editor missed turn " + Live);
                Require(expected == "base" ? DuelNativeInference.EditorBadge == (fallback ? "回退原版" : "原版") :
                    DuelNativeInference.EditorBadge == "候选" || name.EndsWith("-" + DuelNativeInference.EditorBadge,
                        StringComparison.Ordinal), "Incorrect HUD weight label");
                DuelNativeInference.Close();
            }
        }
    }
}
#endif
