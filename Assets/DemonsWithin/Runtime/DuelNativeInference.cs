using System;
using UnityEngine;
#if (UNITY_STANDALONE_WIN && !UNITY_EDITOR) || UNITY_EDITOR_WIN
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
#endif

namespace DemonsWithin
{
    // The bundled worker and Unity have independent lifetimes and address
    // spaces. All pipe I/O is on the serial model worker, never on Update.
    internal static class DuelNativeInference
    {
        internal static volatile bool Warming;
        internal static volatile string Device, Failure;
        internal static bool Ready => Device != null && !Warming;

#if (UNITY_STANDALONE_WIN && !UNITY_EDITOR) || UNITY_EDITOR_WIN
        private const string Abi = "8831BE8F308BFDD5971A56412814A7EEBCE2DFC4D504B7944E1A676799313C3E";
        internal const string Blob = "sha256-183715c435899236895da3869489cc30ac241476b4971a20285b1a462818a5b4";
        private static Process worker;
        private static string verifiedWorker, verifiedLibrary, verifiedModel;
        private static string adapterPath, adapterHash, requestedWeights, startupIssue, startupPhase;
        private static int startupAttempts, startupMs;
        private static bool cpuOnly;
        private static int restarts;
        private static int serial;
        private static bool attempted;
        private static volatile bool closing;
        private static readonly UTF8Encoding Utf8 = new(false, true);

#if UNITY_EDITOR_WIN
        internal static volatile bool CheckingBase;
        internal static int TestHandshakeDrops;
        private static string trustedWorker;
        internal static string EditorVersion { get; private set; }
        internal static string EditorBadge => !Ready ? "本地连接" :
            adapterHash != null ? EditorVersion ?? "候选" : Failure == null ? "原版" : "回退原版";
        internal static string EditorState => closing ? "已停止" : Warming ? "正在校验并预热" :
            Ready ? Device + " · " + (adapterHash?.Substring(0, 12) ?? "原权重") +
                (Failure == null ? "" : " · 已回退 " + Failure) :
            Failure == null ? "未启动" : "原连接 · " + Failure;

        internal static void ResetEditor()
        {
            Application.quitting -= Close;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= Close;
            UnityEditor.EditorApplication.playModeStateChanged -= StopEditor;
            Device = Failure = verifiedWorker = verifiedLibrary = verifiedModel = adapterPath = adapterHash = null;
            CheckingBase = false;
            TestHandshakeDrops = startupAttempts = startupMs = 0;
            requestedWeights = startupIssue = startupPhase = null;
            trustedWorker = null;
            EditorVersion = null;
            cpuOnly = attempted = Warming = closing = false;
            restarts = serial = 0;
        }

        private static void StopEditor(UnityEditor.PlayModeStateChange change)
        {
            if (change == UnityEditor.PlayModeStateChange.EnteredEditMode) Close();
        }

#endif
        private static bool Matches(string path, string digest)
        {
            return string.Equals(DuelWindowsHash.Compute(path, () => closing), digest, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool Prepare(LlmTacticsSettings settings)
        {
            if (settings == null || settings.LocalMovePort <= 0 || settings.model != "qwen2.5:1.5b") return false;
            if (attempted)
            {
                DuelMoveReport.PrepareRecovery(settings);
                return Warming || Ready;
            }
            attempted = true;
#if UNITY_EDITOR_WIN
            var local = settings.LocalTrial;
            if (local == null) return false;
            string exe = DuelEditorInference.Worker, bundle = local.bundle, variantFile = local.Adapter;
            string expectedHash = local.adapterSha256, expectedWorker = local.workerSha256;
            bool trained = local.choice != DuelEditorInference.Original;
#else
            var game = Directory.GetParent(Application.dataPath).FullName;
            string exe = Path.Combine(game, "Inference", "DuelInference.exe");
            string bundle = Path.GetFullPath(Path.Combine(game, "..", "Ollama"));
#if DEMONS_FILM_CHECK
            if (Environment.GetEnvironmentVariable("DEMONS_FILM_QA") == "1")
            {
                exe = Environment.GetEnvironmentVariable("DW_QA_WORKER") ?? exe;
                bundle = Environment.GetEnvironmentVariable("DW_QA_BUNDLE") ?? bundle;
            }
#endif
#endif
            string lib = Path.Combine(bundle, "lib", "ollama");
            string gguf = Path.Combine(bundle, "models", "blobs", Blob);
            if (!File.Exists(exe) || !File.Exists(gguf) || !File.Exists(Path.Combine(lib, "libllama.dll")))
            {
                DuelMoveReport.PrepareRecovery(settings);
                return false;
            }
            bool cpu = Environment.GetEnvironmentVariable("DEMONS_BUNDLED_CPU") == "1";
            Warming = true;
            DuelLocalInference.Enqueue(() => {
                var boot = Stopwatch.StartNew();
                try
                {
                    // llama.cpp's C parameters are passed by value. Never use a worker
                    // compiled against different parameter layouts after an upgrade.
                    using var sha = SHA256.Create();
                    using var dll = File.OpenRead(Path.Combine(lib, "libllama.dll"));
                    if (BitConverter.ToString(sha.ComputeHash(dll)).Replace("-", "") != Abi ||
                        new FileInfo(gguf).Length != 986048512L)
                        throw new InvalidDataException("Model or runtime changed");
                    verifiedWorker = exe;
                    verifiedLibrary = lib;
                    verifiedModel = gguf;
#if UNITY_EDITOR_WIN
                    CheckingBase = true;
                    try
                    {
                        if (!Matches(exe, expectedWorker) || !Matches(gguf, Blob.Substring(7)))
                            throw new InvalidDataException("Editor worker or model was replaced");
                    }
                    finally { CheckingBase = false; }
                    trustedWorker = expectedWorker;
                    if (trained)
                    {
                        requestedWeights = expectedHash?.Length == 64 && Array.TrueForAll(expectedHash.ToCharArray(), Uri.IsHexDigit)
                            ? expectedHash.ToLowerInvariant() : "unverified";
                        try
                        {
                            if (variantFile == null || !Matches(variantFile, expectedHash))
                                throw new InvalidDataException("Editor adapter does not match selection");
                            adapterPath = variantFile;
                            adapterHash = expectedHash.ToLowerInvariant();
                            int suffix = local.choice.LastIndexOf("-R", StringComparison.Ordinal);
                            EditorVersion = suffix > 0 &&
                                int.TryParse(local.choice.Substring(suffix + 2), out int v) && v is > 0 and < 100
                                ? "R" + v : "候选";
                        }
                        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
                        {
                            Failure = "候选权重校验失败";
                        }
                    }
#endif
#if DEMONS_FILM_CHECK && !UNITY_EDITOR
                    // Opt-in tests only. A replay or a network response can
                    // never request a model swap. Pin both inputs for the run.
                    if (Environment.GetEnvironmentVariable("DEMONS_FILM_QA") == "1" &&
                        Environment.GetEnvironmentVariable("DW_QA_ADAPTER") is string variant &&
                        !string.IsNullOrWhiteSpace(variant))
                    {
                        string expected = Environment.GetEnvironmentVariable("DW_QA_ADAPTER_SHA256");
                        using var weights = File.OpenRead(variant);
                        string hash = BitConverter.ToString(sha.ComputeHash(weights)).Replace("-", "");
                        string source = DuelWindowsHash.Compute(gguf, () => closing);
                        if (!string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals("sha256-" + source, Blob, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Wrong trial weights");
                        adapterPath = Path.GetFullPath(variant);
                        adapterHash = hash.ToLowerInvariant();
                    }
#endif
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR && !DEMONS_FILM_CHECK
                    // The desktop launcher selects the bundled base. Only the shipped
                    // R10 adapter may augment it, independently of editor preferences.
                    const string r10 = "215903520198e9187673e913037f0f16893181a7941a928fd3a3ff9eaddfe9bf";
                    requestedWeights = r10;
                    if (!Matches(gguf, Blob.Substring(7)))
                        throw new InvalidDataException("Bundled base model mismatch");
                    string adapter = Path.Combine(game, "Inference", "DuelEcho-1217-R10.gguf");
                    try
                    {
                        if (!Matches(adapter, r10))
                            throw new InvalidDataException("R10 adapter mismatch");
                        adapterPath = adapter;
                        adapterHash = r10;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        Failure = "R10 校验失败，使用原版";
                    }
#endif
                    cpuOnly = cpu;
                    requestedWeights ??= adapterHash ?? "base";
                    Preheat(exe, lib, gguf, cpu);
                }
                catch (Exception e) { Fail(e); }
                finally
                {
                    startupMs = (int)Math.Min(int.MaxValue, boot.ElapsedMilliseconds);
                    Warming = false;
                }
            });
            DuelMoveReport.PrepareRecovery(settings);
            Application.quitting += Close;
#if UNITY_EDITOR_WIN
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Close;
            UnityEditor.EditorApplication.playModeStateChanged += StopEditor;
#endif
            return true;
        }

        // A slow cold start and a missing adapter are different failures.
        // Retry the same verified candidate once on a transport failure.
        // No game action deadline is extended and no real request is replayed here.
        private static void Preheat(string exe, string lib, string file, bool cpu)
        {
            string[] labels = { LlmTacticsPlanner.MoveReply("近身试探"), LlmTacticsPlanner.MoveReply("侧移观察") };
            bool retried = false;
            while (!closing)
            {
                startupAttempts++;
                try
                {
                    startupPhase = "handshake";
                    Start(exe, lib, file, cpu);
                    startupPhase = "first_prompt";
                    Query(LlmTacticsPlanner.MoveInstruction,
                        "对手拳势第1段。相距135厘米。我自由。近3秒对手出招1，我挨打0，挡住0。答案：", labels, true);
                    startupPhase = "second_prompt";
                    Query(LlmTacticsPlanner.MoveInstruction, "我架防。相距165厘米。我防守。近3秒对手出招2，我挨打0，挡住1。答案：", labels, true);
                    startupPhase = null;
                    if (retried && adapterHash != null) Failure = null;
                    return;
                }
                catch (Exception e) when (!closing)
                {
                    var issue = startupPhase + "/" + e.GetType().Name;
                    startupIssue = string.IsNullOrEmpty(startupIssue) ? issue : startupIssue + " + " + issue;
                    Fail(e);
                    if (adapterPath != null)
                    {
                        if (!retried && e is IOException or TimeoutException)
                        {
                            retried = true;
#if UNITY_EDITOR_WIN
                            if (!Matches(exe, trustedWorker) || !Matches(file, Blob.Substring(7)))
                                throw new InvalidDataException("Inference files changed during preheat");
                            if (Matches(adapterPath, adapterHash)) continue;
#else
                            if (Matches(adapterPath, adapterHash)) continue;
#endif
                        }
                        // Preserve the requested identity for the round report.
                        adapterPath = adapterHash = null;
                        continue;
                    }
                    if (!cpu)
                    {
                        cpuOnly = cpu = true;
                        continue;
                    }
                    throw;
                }
            }
            throw new OperationCanceledException();
        }

        private static void Start(string exe, string lib, string file, bool cpu)
        {
            if (closing) throw new OperationCanceledException();
            var args = $"\"{lib}\" \"{file}\" " + (cpu ? "cpu" : "gpu");
            if (!string.IsNullOrEmpty(adapterPath)) args += $" \"{adapterPath}\"";
            var start = new ProcessStartInfo(exe, args) {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(exe), RedirectStandardInput = true,
                RedirectStandardOutput = true, StandardOutputEncoding = Utf8, RedirectStandardError = true
            };
            var child = new Process { StartInfo = start };
            // Drain library diagnostics. The worker never receives external input
            // or a path to a user's replay and never writes the prompts to stderr.
            child.ErrorDataReceived += (_, _) => { };
            if (!child.Start()) throw new IOException("Model process could not start");
            worker = child;
            if (closing)
            {
                if (Interlocked.CompareExchange(ref worker, null, child) == child)
                {
                    Terminate(child);
                    child.Dispose();
                }
                throw new OperationCanceledException();
            }
            child.BeginErrorReadLine();
#if UNITY_EDITOR_WIN
            if (TestHandshakeDrops > 0 && DuelEditorInference.Trial != null)
            {
                --TestHandshakeDrops;
                Terminate(child);
                throw new EndOfStreamException();
            }
#endif
            string[] ready = Receive(child, 45000);
            if (ready.Length != 3 || ready[0] != "DW1" || ready[1] is not ("vulkan" or "cpu"))
                throw new InvalidDataException("Model worker handshake failed");
            Device = ready[1];
        }

        private static void Terminate(Process child)
        {
            try { if (!child.HasExited) child.Kill(); }
            catch (Exception) { /* the process may have just closed the pipe */ }
        }

        private static string[] Receive(Process child, int limit)
        {
            // Dispose alone cannot retract an already queued timer callback.
            // Only the winner can consume the line or close this worker.
            int state = 0;
            using var timeout = new Timer(_ =>
            {
                if (Interlocked.CompareExchange(ref state, 2, 0) == 0) Terminate(child);
            }, null, limit, Timeout.Infinite);
            string result;
            try { result = child.StandardOutput.ReadLine(); }
            catch (Exception e) when (Volatile.Read(ref state) == 2)
            {
                throw new TimeoutException("Inference worker did not answer", e);
            }
            finally { Interlocked.CompareExchange(ref state, 1, 0); }
            if (Volatile.Read(ref state) == 2) throw new TimeoutException("Inference worker did not answer");
            if (string.IsNullOrEmpty(result) || result.Length > 1024)
                throw new EndOfStreamException();
            return result.Split('\t');
        }

        private static DuelLocalInference.Answer Query(string instruction, string facts, string[] choices, bool warm)
        {
            var child = worker;
            if (closing || child == null || child.HasExited) throw new EndOfStreamException();
            var number = (++serial).ToString(CultureInfo.InvariantCulture);
            var msg = number + "\t" + instruction + "\t" + facts + "\t" + string.Join("\t", choices);
            if (msg.IndexOfAny(new[] { '\n', '\r' }) >= 0) throw new InvalidDataException("Invalid line");
            var bytes = Utf8.GetBytes(msg + "\n");
            if (bytes.Length > 16384) throw new InvalidDataException("Move too long");
            var stream = child.StandardInput.BaseStream;
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
            var p = Receive(child, warm ? 45000 : 12000);
            if (p.Length != 8 || p[0] != number || p[1] != "stop" ||
                !Array.Exists(choices, name => "\"" + name + "\"" == p[7]))
                throw new InvalidDataException("Invalid model reply");
            var result = new DuelLocalInference.Answer {
                text = p[7], reason = p[1], complete = true, attempts = 1,
                inputTokens = Parse(2), outputTokens = Parse(3), cachedTokens = Parse(4),
                promptMs = Parse(5), generateMs = Parse(6), backend = "llama.cpp/" + Device,
                bytes = bytes.Length, weights = adapterHash ?? "base", failover = Failure,
                requestedWeights = requestedWeights, startupAttempts = startupAttempts,
                startupIssue = startupIssue, startupMs = startupMs
            };
            result.serverMs = result.promptMs + result.generateMs;
            return result;

            int Parse(int index) => int.Parse(p[index], NumberStyles.None, CultureInfo.InvariantCulture);
        }

        internal static DuelLocalInference.Answer TryRead(string instruction, string facts, string[] choices)
        {
            if (!Ready) return null;
            try { return Query(instruction, facts, choices, false); }
            catch (Exception e)
            {
                Fail(e);
                // The child can exit at any time. Reopen once on the serial
                // decision thread, retry the original evidence, and keep all
                // later requests in order. A repeated fault falls back to the
                // bundled loopback endpoint rather than a restart loop.
                if (closing || verifiedWorker == null || ++restarts > 1) return null;
                Warming = true;
                try
                {
#if UNITY_EDITOR_WIN
                    if (!Matches(verifiedWorker, trustedWorker) || !Matches(verifiedModel, Blob.Substring(7)) ||
                        adapterPath != null && !Matches(adapterPath, adapterHash))
                        throw new InvalidDataException("Inference files changed during this session");
#endif
                    Start(verifiedWorker, verifiedLibrary, verifiedModel, cpuOnly);
                    var answer = Query(instruction, facts, choices, false);
                    answer.attempts = 2;
                    answer.failover = "Restarted worker after " + e.GetType().Name;
                    Failure = null;
                    return answer;
                }
                catch (Exception retry) { Fail(retry); return null; }
                finally { Warming = false; }
            }
        }

        private static void Fail(Exception e)
        {
            Failure = e.GetType().Name;
            Device = null;
            var child = Interlocked.Exchange(ref worker, null);
            if (child == null) return;
            Terminate(child);
            child.Dispose();
        }

        internal static void Close()
        {
            DuelLocalInference.End();
            closing = true;
            var child = Interlocked.Exchange(ref worker, null);
            if (child == null) return;
            try
            {
                // EOF makes the child release its own model. A stuck driver
                // must not hold the game open on shutdown.
                child.StandardInput.Close();
                if (!child.WaitForExit(700)) Terminate(child);
            }
            catch (Exception) { Terminate(child); }
            finally { child.Dispose(); }
        }
#else
        internal static bool Prepare(LlmTacticsSettings settings) => false;
        internal static DuelLocalInference.Answer TryRead(string instruction, string facts, string[] choices) => null;
#endif
    }
}
