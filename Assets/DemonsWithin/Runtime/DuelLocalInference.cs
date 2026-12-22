using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR || UNITY_ANDROID || UNITY_IOS
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
#endif

namespace DemonsWithin
{
    // One in-flight query for the bundled local model. Dispatch the next one on
    // the worker, without waiting for the game's next render or physics tick.
    internal static class DuelLocalInference
    {
        internal const int TargetMs = 1500;
        internal const int MaxAgeMs = 3000;

        // Unity's native JSON module is torn down before background threads
        // necessarily exit. Serialize its final use with Application.quitting.
        private static readonly object RuntimeGate = new();
        internal static volatile bool Closing;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Begin()
        {
#if UNITY_EDITOR_WIN
            // Play mode may reuse this domain. Never let a previous session's
            // prewarm thread install a worker after a different weight was chosen.
            DuelNativeInference.Close();
            lock (Gate)
            {
                if (running && (!Monitor.Wait(Gate, 3000) || running))
                {
                    UnityEngine.Debug.LogWarning("上一轮推理仍在关闭。本次播放停用本机逐招推理。");
                    return;
                }
            }
            DuelMoveReport.ResetEditorReports();
            DuelNativeInference.ResetEditor();
#endif
            Closing = false;
        }

        internal static void End()
        {
            lock (RuntimeGate) Closing = true;
#if UNITY_ANDROID || UNITY_IOS || UNITY_EDITOR
            lock (Gate) Monitor.PulseAll(Gate);
#endif
#if UNITY_EDITOR_WIN
            lock (Gate)
            {
                connection?.Dispose();
                foreach (var pending in Outstanding) pending.TrySetCanceled();
                Outstanding.Clear();
            }
#endif
        }

        internal static string SerializeReport(DuelMoveReport report)
        {
            lock (RuntimeGate)
            {
                if (Closing) throw new OperationCanceledException();
                return JsonUtility.ToJson(report);
            }
        }

        [Serializable]
        internal sealed class Answer
        {
            public string text, reason, error, backend, failover, weights;
            public string requestedWeights, startupIssue;
            public int startupAttempts, startupMs;
            public int cachedTokens, bytes;
            public int attempts, waitingMs, roundTripMs, elapsedMs, serverMs, loadMs, promptMs, generateMs;
            public int inputTokens, outputTokens, connectMs, sendMs, responseMs, readMs, decodeMs;
            public bool complete;
        }

        internal sealed class Ticket
        {
            internal readonly Stopwatch Clock = Stopwatch.StartNew();
            internal Task<Answer> Completion;
            internal int Bytes;
            internal volatile bool ForReport;
            internal int Age => (int)Clock.ElapsedMilliseconds;
        }

        [Serializable]
        private sealed class Payload
        {
            public string model;
            public bool stream;
            public int keep_alive = -1;
            public Message[] messages;
            public Schema format;
            public Options options = new();
        }

        [Serializable]
        private sealed class Message
        {
            public string role, content;
        }

        [Serializable]
        private sealed class Schema
        {
            public string type = "string";
            public string[] @enum;
        }

        [Serializable]
        private sealed class Options
        {
            public int num_predict = 64;
            public int temperature = 0;
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR || UNITY_ANDROID || UNITY_IOS
#pragma warning disable CS0649
        [Serializable]
        private sealed class Envelope
        {
            public Message message;
            public bool done;
            public string done_reason;
            public int prompt_eval_count, eval_count;
            public long total_duration, load_duration, prompt_eval_duration, eval_duration;
        }
#pragma warning restore CS0649

        private static readonly object Gate = new();
        private static readonly Queue<(Action next, Ticket ticket)> Jobs = new();
        private static readonly Queue<Action> Finishing = new();
        private static readonly Queue<Action> Archive = new();
        private static bool running;
#if UNITY_ANDROID || UNITY_IOS || UNITY_EDITOR
        // A native accelerator can attach its resources to the opening thread.
        // Keep that thread asleep between decisions, until its model closes.
        private static int deviceUsers;
        internal static void RetainDeviceWorker()
        {
            lock (Gate) ++deviceUsers;
        }

        internal static void ReleaseDeviceWorker()
        {
            lock (Gate) --deviceUsers;
        }
#endif
#if UNITY_EDITOR_WIN
        private static TcpClient connection;
        private static readonly HashSet<TaskCompletionSource<Answer>> Outstanding = new();
#endif

        internal static void Enqueue(Action next, bool archival = false, Ticket ticket = null)
        {
            lock (Gate)
            {
                if (archival) Archive.Enqueue(next);
                else Jobs.Enqueue((next, ticket));
                if (running)
                {
#if UNITY_ANDROID || UNITY_IOS || UNITY_EDITOR
                    if (deviceUsers != 0) Monitor.PulseAll(Gate);
#endif
                    return;
                }
                running = true;
                new Thread(Process) { Name = "Duel local decisions", IsBackground = true }.Start();
            }
        }

        private static void Process()
        {
            while (true)
            {
                Action next;
                lock (Gate)
                {
#if UNITY_ANDROID || UNITY_IOS || UNITY_EDITOR
                    while (!Closing && deviceUsers != 0 && Jobs.Count == 0 && Finishing.Count == 0 && Archive.Count == 0)
                        Monitor.Wait(Gate);
#endif
                    // Never cancel a decode already in progress. Once a round
                    // closes, move its *queued* work behind all live actions.
                    // Keep each round's original order and every completion.
                    while (Jobs.Count > 0 && Jobs.Peek().ticket?.ForReport == true)
                        Finishing.Enqueue(Jobs.Dequeue().next);
                    if (Closing || Jobs.Count == 0 && Finishing.Count == 0 && Archive.Count == 0)
                    {
                        if (Closing) { Jobs.Clear(); Finishing.Clear(); Archive.Clear(); }
                        running = false;
                        Monitor.PulseAll(Gate);
                        return;
                    }
                    next = Jobs.Count > 0 ? Jobs.Dequeue().next :
                        (Finishing.Count > 0 ? Finishing : Archive).Dequeue();
                }
                next();
            }
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR
        // Local, bounded, non-streaming HTTP/1.0 only. A close-delimited response
        // keeps Mono's ThreadPool and game-loop callbacks out of the critical path.
        // No remote endpoints, redirects, credentials, proxies or compression.
        private static string Post(int port, byte[] request, Answer resultMetrics, out int status)
        {
            var timer = Stopwatch.StartNew();
            using var client = new TcpClient(AddressFamily.InterNetwork) {
                SendTimeout = 3000, ReceiveTimeout = 12000, NoDelay = true
            };
#if UNITY_EDITOR_WIN
            lock (Gate)
            {
                if (Closing) throw new OperationCanceledException();
                connection = client;
            }
#endif
            client.Connect(IPAddress.Loopback, port);
            using var stream = client.GetStream();
            resultMetrics.connectMs = (int)timer.ElapsedMilliseconds;
            stream.Write(request, 0, request.Length);
            resultMetrics.sendMs = (int)timer.ElapsedMilliseconds - resultMetrics.connectMs;
            byte[] buffer = new byte[65536];
            int n = 0;
            while (n < buffer.Length)
            {
                int count = stream.Read(buffer, n, buffer.Length - n);
                if (n == 0) resultMetrics.responseMs = (int)timer.ElapsedMilliseconds -
                    resultMetrics.connectMs - resultMetrics.sendMs;
                if (count == 0) break;
                n += count;
            }
            if (n == buffer.Length) throw new InvalidDataException("Oversized local reply");
            resultMetrics.readMs = (int)timer.ElapsedMilliseconds - resultMetrics.connectMs -
                resultMetrics.sendMs - resultMetrics.responseMs;
            string result = Encoding.UTF8.GetString(buffer, 0, n);
            int body = result.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (body < 12 || !result.StartsWith("HTTP/1.", StringComparison.Ordinal) ||
                !int.TryParse(result.Substring(9, 3), out status))
                throw new InvalidDataException("Missing local status");
            return result.Substring(body + 4);
        }
#endif
#endif

        internal static Ticket Send(LlmTacticsSettings settings, string instruction, string facts, string[] choices,
            bool archival = false, bool forReport = false)
        {
            var backend = settings.MoveBackend;
            int port = settings.LocalMovePort;
            if (backend == null || port != 0 && (port < 1024 || port > 65535) || choices == null || choices.Length < 2)
                throw new ArgumentException("A move decision needs a local backend and alternatives.");
            var ticket = new Ticket { ForReport = forReport };
#if UNITY_STANDALONE_WIN || UNITY_EDITOR
            var data = new Payload {
                model = settings.model,
                messages = new[] {
                    new Message { role = "system", content = instruction },
                    new Message { role = "user", content = facts }
                },
                format = new Schema { @enum = choices }
            };
            string payload = port == 0 ? null : JsonUtility.ToJson(data);
            ticket.Bytes = payload == null ? 0 : Encoding.UTF8.GetByteCount(payload);
#endif
#if UNITY_STANDALONE_WIN || UNITY_EDITOR || UNITY_ANDROID || UNITY_IOS
            var completion = new TaskCompletionSource<Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
            ticket.Completion = completion.Task;
#if UNITY_EDITOR_WIN
            lock (Gate)
            {
                if (Closing)
                {
                    completion.TrySetCanceled();
                    return ticket;
                }
                Outstanding.Add(completion);
            }
#endif
            Enqueue(() => {
                try
                {
                    int queued = ticket.Age;
                    var result = backend.Select(instruction, facts, choices);
                    // Closing the native pipe is not an Ollama failure. The
                    // pending checkpoint owns all still outstanding tickets.
                    if (Closing) return;
                    if (result != null)
                    {
                        result.waitingMs = queued;
                        result.elapsedMs = ticket.Age;
                        result.responseMs = result.roundTripMs = result.elapsedMs - queued;
                    }
#if UNITY_STANDALONE_WIN || UNITY_EDITOR
                    else if (port > 0)
                    {
                        result = Run(port, payload, ticket, choices);
                        result.failover = DuelNativeInference.Failure;
                        result.bytes = ticket.Bytes;
                    }
#endif
                    else result = new Answer { backend = backend.Name, elapsedMs = ticket.Age, error = "No device answer" };
                    if (!Closing) completion.SetResult(result);
                }
                catch (Exception e) { completion.TrySetResult(new Answer {
                    elapsedMs = ticket.Age, error = e.GetType().Name
                }); }
#if UNITY_EDITOR_WIN
                finally { lock (Gate) Outstanding.Remove(completion); }
#endif
            }, archival, ticket);
#else
            ticket.Completion = Task.FromResult(new Answer { error = "Local inference unavailable" });
#endif
            return ticket;
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR
        private static Answer Run(int port, string payload, Ticket ticket, string[] choices)
        {
            var result = new Answer { waitingMs = ticket.Age, backend = "ollama", weights = "base" };
            var request = Encoding.UTF8.GetBytes(
                $"POST /api/chat HTTP/1.0\r\nHost: 127.0.0.1:{port}\r\nContent-Type: application/json; charset=utf-8\r\n" +
                $"Content-Length: {ticket.Bytes}\r\nConnection: close\r\n\r\n" + payload);
            // The action deadline is enforced separately at adoption. A late reply
            // still belongs in the record. Only a transport failure triggers retry.
            for (int attempt = 1; attempt <= 2; ++attempt)
            {
                result.attempts = attempt;
                try
                {
                    string body = Post(port, request, result, out int status);
                    if (status != 200)
                    {
                        result.error = "HTTP " + status;
                        if (status < 500) break;
                        continue;
                    }
                    int arrived = ticket.Age;
                    Envelope answer;
                    lock (RuntimeGate)
                    {
                        if (Closing) break;
                        answer = JsonUtility.FromJson<Envelope>(body);
                    }
                    result.decodeMs = ticket.Age - arrived;
                    result.text = answer?.message?.content?.Trim();
                    result.reason = answer?.done_reason;
                    result.complete = answer?.done == true && answer.done_reason == "stop" &&
                        Array.Exists(choices, label => result.text == "\"" + label + "\"");
                    if (!result.complete)
                    {
                        result.error = "Incomplete answer";
                        continue;
                    }
                    result.serverMs = (int)(answer.total_duration / 1000000);
                    result.loadMs = (int)(answer.load_duration / 1000000);
                    result.promptMs = (int)(answer.prompt_eval_duration / 1000000);
                    result.generateMs = (int)(answer.eval_duration / 1000000);
                    result.inputTokens = answer.prompt_eval_count;
                    result.outputTokens = answer.eval_count;
                    result.error = null;
                    break;
                }
                catch (IOException) { result.error = "Transport interrupted"; }
                catch (Exception e) { result.error = e.GetType().Name; }
            }
            result.elapsedMs = ticket.Age;
            result.roundTripMs = result.elapsedMs - result.waitingMs;
            return result;
        }
#endif
    }
}
