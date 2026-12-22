using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace DemonsWithin
{
    [Serializable]
    public sealed class LlmTacticsSettings
    {
        private const string DefaultModel = "qwen2.5:1.5b";
        internal const string ThinkingModel = "qwen3:0.6b";
        internal const string WebThinkingPath = "/api/duel/debug/thinking";
        private const string BundledPortVariable = "DEMONS_BUNDLED_OLLAMA_PORT";

        public string endpoint = "http://127.0.0.1:11434/v1/chat/completions";
        public string model = DefaultModel;
        public string apiKeyEnvironment = "";
        public bool jsonMode = true;
        public bool prewarmOllama = true;
        public float timeoutSeconds = 3f;
        // Only the Windows launcher or an opted-in local Editor session. Custom servers, WebGL
        // and spectator matches keep their own transport and schema.
        internal int LocalMovePort { get; private set; }
        private IDuelMoveBackend device;
        internal bool OnDevice { get; private set; }
        internal IDuelMoveBackend MoveBackend => device ?? (LocalMovePort > 0 ? DuelDesktopBackend.Instance : null);
#if UNITY_ANDROID || UNITY_IOS || UNITY_EDITOR
        internal void UseDevice(DuelDeviceBackend value)
        {
            OnDevice = true;
            LocalMovePort = 0;
            prewarmOllama = false;
            device = value;
        }
#endif
#if UNITY_EDITOR_WIN
        internal DuelEditorInference LocalTrial { get; private set; }

        internal void ApplyEditorWeights()
        {
            LocalTrial = DuelEditorInference.ForMatch(this);
            LocalMovePort = LocalTrial != null ? new Uri(endpoint.Trim()).Port : 0;
        }
#endif

        public static string FilePath => Path.Combine(Application.persistentDataPath, "llm-tactics.json");
        public float Timeout => Seconds(timeoutSeconds, 3f, 0.5f, 20f);

        internal void UseSharedSpectatorModel()
        {
            model = DefaultModel;
            jsonMode = true;
            timeoutSeconds = 3f;
        }

        internal bool UsesTacticsSchema => jsonMode &&
            (Thinking || string.Equals(model?.Trim(), DefaultModel, StringComparison.OrdinalIgnoreCase)) &&
            (UsesWebGateway || TryGetLocalChatEndpoint(out _));

        internal bool UsesWebGateway => Application.platform == RuntimePlatform.WebGLPlayer;
        internal bool Thinking { get; private set; }
        internal static bool ThinkingDebugAvailable =>
            Application.platform is not (RuntimePlatform.Android or RuntimePlatform.IPhonePlayer) &&
            (Application.platform != RuntimePlatform.WebGLPlayer ||
                Uri.TryCreate(Application.absoluteURL, UriKind.Absolute, out var page) && page.IsLoopback);

        internal void UseSpectatorThinkingModel()
        {
            Thinking = true;
            model = ThinkingModel;
            jsonMode = true;
            timeoutSeconds = 3f;
            if (!UsesWebGateway)
            {
                endpoint = "http://127.0.0.1:11702/v1/chat/completions";
                apiKeyEnvironment = "";
                prewarmOllama = true;
            }
        }

        internal bool TryGetLocalChatEndpoint(out Uri address) =>
            Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out address) &&
            address.IsLoopback && address.AbsolutePath.TrimEnd('/') == "/v1/chat/completions";

        public static LlmTacticsSettings Load(out string error)
        {
            error = null;
            if (Application.platform == RuntimePlatform.WebGLPlayer)
            {
                return new LlmTacticsSettings
                {
                    endpoint = new Uri(new Uri(Application.absoluteURL), "/api/duel/chat/completions").AbsoluteUri,
                    prewarmOllama = false
                };
            }
            if (Application.platform == RuntimePlatform.WindowsPlayer &&
                int.TryParse(Environment.GetEnvironmentVariable(BundledPortVariable), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int port) && port is >= 1024 and <= 65535)
            {
                UnityEngine.Debug.Log($"Using bundled Ollama ({DefaultModel}) on loopback port {port}.");
                return new LlmTacticsSettings {
                    endpoint = $"http://127.0.0.1:{port}/v1/chat/completions",
                    LocalMovePort = port
                };
            }
            var local = new LlmTacticsSettings();
            try
            {
                if (File.Exists(FilePath))
                {
                    JsonUtility.FromJsonOverwrite(File.ReadAllText(FilePath), local);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                error = "Invalid settings file";
                return new LlmTacticsSettings();
            }
#if UNITY_EDITOR_WIN
            local.ApplyEditorWeights();
#elif (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            // Desktop defaults are often persisted by the settings menu.
            // A saved loopback URL is not a service on a phone.
            if (Uri.TryCreate(local.endpoint?.Trim(), UriKind.Absolute, out var uri) && uri.IsLoopback)
            {
                local.UseDevice(DuelDeviceBackend.Installed);
                error = local.Validate();
            }
#endif
            return local;
        }

        public void Save()
        {
            Directory.CreateDirectory(Application.persistentDataPath);
            File.WriteAllText(FilePath, JsonUtility.ToJson(this, true));
        }

        public string Validate()
        {
            if (string.IsNullOrWhiteSpace(model))
                return "Model not configured";
            if (OnDevice) return device != null ? null : "On-device model unavailable";
            if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out Uri address) ||
                (address.Scheme != "https" && (address.Scheme != "http" || !address.IsLoopback && !UsesWebGateway)) ||
                address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0 ||
                !address.AbsolutePath.TrimEnd('/').EndsWith("/chat/completions", StringComparison.Ordinal))
                return "Use an HTTPS or loopback HTTP chat/completions URL";
            return null;
        }

        private static float Seconds(float value, float fallback, float minimum, float maximum) =>
            float.IsNaN(value) || float.IsInfinity(value) ? fallback : Mathf.Clamp(value, minimum, maximum);
    }

    public sealed partial class LlmTacticsRequest : IDisposable
    {
        private const int ResponseLimit = 32768;
        private static UnityWebRequest sharedWarmup;
        private static string warmupKey;
        private static double warmedAt = double.NegativeInfinity;
#if !UNITY_WEBGL || UNITY_EDITOR
        private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan
        };
#endif

        [Serializable]
        private struct Message
        {
            public string role, content;
        }

        [Serializable]
        private struct OllamaMessage
        {
            public string content, thinking;
        }

        [Serializable]
        private sealed class CompletionRequest
        {
            public string model;
            public Message[] messages;
            public int max_tokens = 48;
            public float temperature = 0f;
            public bool stream;
        }

        [Serializable]
        private sealed class WarmupRequest
        {
            public string model;
            // Loading weights alone leaves first-token GPU work on the critical path of a duel.
            public string prompt = "Local warm-up only. Read this short duel observation: both fighters are ready, " +
                "there is no pending attack, the player has not moved, and no prior tactics are active. Reply OK.";
            public WarmupOptions options = new();
            public bool stream;
        }

        [Serializable]
        private sealed class WarmupOptions
        {
            public int num_predict = 2;
            public int temperature = 0;
        }

        [Serializable]
        private sealed class CompletionResponse
        {
            public Choice[] choices;
            public Usage usage;
            public OllamaMessage message;
            public long total_duration, load_duration, eval_duration;
            public int prompt_eval_count, eval_count;
            public string created_at;
            public bool done;
            public string done_reason, error;
        }

        [Serializable]
        private struct Usage
        {
            public int prompt_tokens, completion_tokens;
        }

        [Serializable]
        private struct Choice
        {
            public Message message;
        }

        private readonly struct Reply
        {
            public readonly string Body, Error;
            public readonly int Milliseconds;

            public Reply(string body, string error, int milliseconds)
            {
                Body = body;
                Error = error;
                Milliseconds = milliseconds;
            }
        }

        private readonly CancellationTokenSource cancellation;
        private readonly Task<Reply> completion;
        private readonly UnityWebRequest localRequest;
        private readonly DateTimeOffset startedUtc;
        private readonly Receipt receipt = new();
        public double Started { get; }
        internal int RequestBytes { get; }
        internal int PromptTokens { get; private set; }
        internal int CompletionTokens { get; private set; }
        internal int ServerMs { get; private set; } = -1;
        internal int ModelLoadMs { get; private set; } = -1;
        internal int InferenceMs { get; private set; } = -1;
        internal int ServerCreatedMs { get; private set; } = -1;
        internal string Transport { get; }
        internal string TimeoutPhase { get; private set; }
        internal int HeadersMs => Volatile.Read(ref receipt.Headers);
        internal int FirstByteMs => Volatile.Read(ref receipt.FirstByte);
        internal int BodyMs => Volatile.Read(ref receipt.Body);
        private string TransferPhase => BodyMs >= 0 ? "awaiting_completion" :
            FirstByteMs >= 0 ? "receiving_body" : HeadersMs >= 0 ? "awaiting_body" : "awaiting_headers";
        internal int PollMs { get; private set; }
        internal int DecodedMs { get; private set; } = -1;
        private readonly double deadline;
        private readonly int timeoutMs;

        private LlmTacticsRequest(string endpoint, string payload, string key, double started, float timeout,
            bool ollama, bool webGateway, bool thinking)
        {
            Started = started;
            RequestBytes = Encoding.UTF8.GetByteCount(payload);
            deadline = started + timeout;
            timeoutMs = (int)(timeout * 1000);
            startedUtc = DateTimeOffset.UtcNow;
            Transport = thinking ? "ollama_thinking" : webGateway ? "web_ollama" : ollama ? "ollama_chat" : "openai_http";
            if (thinking)
            {
                thinkingStream = new ThinkingResponse(receipt);
#if UNITY_WEBGL && !UNITY_EDITOR
                webThinkingChunk = new byte[4096];
                webThinkingHandle = DuelWebStartThinking(endpoint, payload, timeoutMs);
                webThinkingBuffer = System.Runtime.InteropServices.GCHandle.Alloc(webThinkingChunk,
                    System.Runtime.InteropServices.GCHandleType.Pinned);
                return;
#endif
            }
            if (ollama)
            {
                localRequest = UnityWebRequest.Post(endpoint, payload, "application/json");
                try
                {
                    localRequest.redirectLimit = 0;
                    localRequest.timeout = Mathf.CeilToInt(timeout);
                    if (thinking || !webGateway)
                    {
                        localRequest.downloadHandler.Dispose();
                        localRequest.downloadHandler = thinking ? new ThinkingDownload(thinkingStream) : new BoundedDownload(receipt);
                    }
                    if (key != null)
                        localRequest.SetRequestHeader("Authorization", "Bearer " + key.Trim());
                    localRequest.SendWebRequest();
                }
                catch
                {
                    localRequest.Dispose();
                    throw;
                }
            }
#if !UNITY_WEBGL || UNITY_EDITOR
            else
            {
                cancellation = new CancellationTokenSource(timeoutMs);
                completion = SendAsync(endpoint, payload, key, cancellation.Token, receipt);
            }
#endif
        }

        private sealed class Receipt
        {
            private readonly Stopwatch watch = Stopwatch.StartNew();
            public int Headers = -1, FirstByte = -1, Body = -1;
            public int Elapsed => (int)watch.ElapsedMilliseconds;
            public void Stamp(ref int point) => Interlocked.CompareExchange(ref point, Elapsed, -1);
        }

        private sealed class BoundedDownload : DownloadHandlerScript
        {
            private readonly Receipt receipt;
            private readonly byte[] body = new byte[ResponseLimit];
            private int length;
            public BoundedDownload(Receipt receipt) : base(new byte[4096]) => this.receipt = receipt;
            protected override void ReceiveContentLengthHeader(ulong contentLength) => receipt.Stamp(ref receipt.Headers);
            protected override void CompleteContent() => receipt.Stamp(ref receipt.Body);
            protected override bool ReceiveData(byte[] buffer, int count)
            {
                if (count > body.Length - length)
                    return false;
                if (count > 0)
                {
                    receipt.Stamp(ref receipt.FirstByte);
                    Buffer.BlockCopy(buffer, 0, body, length, count);
                    length += count;
                }
                return true;
            }
            protected override string GetText() => Encoding.UTF8.GetString(body, 0, length);
        }

        internal static UnityWebRequest StartOllamaWarmup(LlmTacticsSettings settings)
        {
            if (!settings.prewarmOllama || settings.Validate() != null ||
                !settings.TryGetLocalChatEndpoint(out Uri endpoint))
                return null;

            var address = new UriBuilder(endpoint) { Path = "/api/generate" }.Uri;
            string key = address.AbsoluteUri + "|" + settings.model.Trim();
            if (key == warmupKey)
            {
                if (sharedWarmup != null && !sharedWarmup.isDone)
                    return sharedWarmup;
                if (sharedWarmup != null)
                    FinishOllamaWarmup(sharedWarmup);
                if (Time.realtimeSinceStartupAsDouble - warmedAt < 60d)
                    return null;
            }
            else
            {
                ResetWarmup();
                warmupKey = key;
            }
            string payload = JsonUtility.ToJson(new WarmupRequest { model = settings.model.Trim() });
            UnityWebRequest web = null;
            try
            {
                web = UnityWebRequest.Post(address, payload, "application/json");
                web.redirectLimit = 0;
                web.timeout = 75;
                web.SendWebRequest();
                return sharedWarmup = web;
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException
                or UnityException or System.Security.SecurityException)
            {
                web?.Dispose();
                return null;
            }
        }

        internal static void FinishOllamaWarmup(UnityWebRequest web)
        {
            if (sharedWarmup != web)
                return;
            if (web.result == UnityWebRequest.Result.Success)
                warmedAt = Time.realtimeSinceStartupAsDouble;
            web.Dispose();
            sharedWarmup = null;
        }

        internal static bool IsSharedWarmup(UnityWebRequest web) => web == sharedWarmup;

        internal static bool WarmedRecently(LlmTacticsSettings settings)
        {
            if (!settings.TryGetLocalChatEndpoint(out Uri endpoint)) return false;
            string address = new UriBuilder(endpoint) { Path = "/api/generate" }.Uri.AbsoluteUri;
            return warmupKey == address + "|" + settings.model.Trim() &&
                Time.realtimeSinceStartupAsDouble - warmedAt < 60d;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetWarmup()
        {
            sharedWarmup?.Dispose();
            sharedWarmup = null;
            warmupKey = null;
            warmedAt = double.NegativeInfinity;
        }

        public static LlmTacticsRequest Start(LlmTacticsSettings settings, string system, string evidence,
            double now, out string error, string responseSchema = null, int maxTokens = 48)
        {
            error = settings.Validate();
            if (error != null)
                return null;

            try
            {
                string keyName = settings.apiKeyEnvironment?.Trim();
                string key = string.IsNullOrEmpty(keyName) ? null : Environment.GetEnvironmentVariable(keyName);
                if (!string.IsNullOrEmpty(keyName) && string.IsNullOrWhiteSpace(key))
                {
                    error = "API key environment variable is missing";
                    return null;
                }

                bool local = settings.TryGetLocalChatEndpoint(out Uri address);
                string endpoint = local ? new UriBuilder(address) { Path = "/api/chat" }.Uri.AbsoluteUri : settings.endpoint.Trim();
                if (settings.Thinking && settings.UsesWebGateway)
                    endpoint = new Uri(new Uri(Application.absoluteURL), LlmTacticsSettings.WebThinkingPath).AbsoluteUri;
                string payload = JsonUtility.ToJson(new CompletionRequest
                {
                    model = settings.model.Trim(),
                    max_tokens = maxTokens,
                    stream = settings.Thinking,
                    messages = new[]
                    {
                        new Message { role = "system", content = system },
                        new Message { role = "user", content = evidence }
                    }
                });
                bool ollama = local || settings.UsesWebGateway;
                if (ollama)
                {
                    string format = !settings.jsonMode ? "" :
                        ",\"format\":" + (responseSchema ?? "\"json\"");
                    payload = payload.Insert(payload.Length - 1, format +
                        (settings.Thinking ? ",\"think\":true" : "") +
                        ",\"options\":{\"temperature\":0,\"num_predict\":" + maxTokens + "}");
                }
                else if (settings.jsonMode)
                {
                    string format = responseSchema == null
                        ? "{\"type\":\"json_object\"}"
                        : "{\"type\":\"json_schema\",\"json_schema\":{\"name\":\"duel_tactics\",\"strict\":true,\"schema\":" +
                            responseSchema + "}}";
                    payload = payload.Insert(payload.Length - 1, ",\"response_format\":" + format);
                }
                return new LlmTacticsRequest(endpoint, payload, key, now, settings.Timeout, ollama, settings.UsesWebGateway, settings.Thinking);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException
                or UnityException or System.Security.SecurityException)
            {
                error = "Request could not start";
                return null;
            }
        }

        public bool Poll(double now, out string content, out string error) =>
            Poll(now, out content, out error, out _, out _);

        public bool Poll(double now, out string content, out string error, out int latencyMs, out int dispatchMs)
        {
            if (thinkingStream != null)
                return PollThinking(now, out content, out error, out latencyMs, out dispatchMs);
            content = null;
            error = null;
            latencyMs = dispatchMs = 0;
            PollMs = receipt.Elapsed;
            if (localRequest != null)
            {
                int polledMs = Mathf.Max(0, (int)((now - Started) * 1000));
                if (localRequest.responseCode > 0)
                    receipt.Stamp(ref receipt.Headers);
                if (!localRequest.isDone)
                {
                    if (now < deadline)
                        return false;
                    TimeoutPhase = TransferPhase;
                    error = "Timeout";
                    latencyMs = timeoutMs;
                    dispatchMs = Mathf.Max(0, polledMs - timeoutMs);
                    return true;
                }

                latencyMs = polledMs;
                if (localRequest.result == UnityWebRequest.Result.Success)
                {
                    if (Transport == "web_ollama")
                    {
                        receipt.Stamp(ref receipt.FirstByte);
                        receipt.Stamp(ref receipt.Body);
                    }
                    content = Decode(localRequest.downloadHandler.text);
                    DecodedMs = receipt.Elapsed;
                }
                if (now >= deadline)
                {
                    // Curl may finish with a timeout on the very poll in
                    // which our deadline expires, even before headers exist.
                    TimeoutPhase = content == null ? TransferPhase :
                        ServerCreatedMs >= timeoutMs ? "server_completed_late" : "body_polled_late";
                    content = null;
                    error = "Timeout";
                }
                else if (localRequest.result != UnityWebRequest.Result.Success)
                    error = localRequest.responseCode > 0 ? $"HTTP {localRequest.responseCode}" : "Connection failed";
                else if (string.IsNullOrWhiteSpace(content))
                    error = "Missing completion";
                return true;
            }
            if (!completion.IsCompleted)
            {
                if (now < deadline)
                    return false;
                latencyMs = timeoutMs;
                dispatchMs = Math.Max(0, (int)((now - Started) * 1000) - timeoutMs);
                TimeoutPhase = TransferPhase;
                error = "Timeout";
                return true;
            }

            Reply reply = completion.GetAwaiter().GetResult();
            latencyMs = reply.Milliseconds;
            dispatchMs = Math.Max(0, (int)((now - Started) * 1000) - latencyMs);
            error = reply.Error;
            if (error != null)
                return true;
            if (latencyMs > timeoutMs)
            {
                TimeoutPhase = "body_completed_late";
                error = "Timeout";
                return true;
            }

            content = Decode(reply.Body);
            DecodedMs = receipt.Elapsed;
            if (string.IsNullOrWhiteSpace(content))
                error = "Missing completion";
            return true;
        }

#if UNITY_STANDALONE_WIN && ENABLE_MONO && !UNITY_EDITOR
        internal static void PrepareDecoder()
        {
            // Prime the serializer and the invariant timestamp parser without
            // touching a request or writing a timing sample to the round.
            JsonUtility.FromJson<CompletionResponse>("{}");
            _ = Task.Run(() =>
            {
                var stamp = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _);
            });
        }
#endif

        private string Decode(string body)
        {
            try
            {
                var response = JsonUtility.FromJson<CompletionResponse>(body);
                if (response == null)
                    return null;
                if (localRequest != null)
                {
                    RecordOllamaCompletion(response);
                    return response.message.content;
                }
                PromptTokens = response.usage.prompt_tokens;
                CompletionTokens = response.usage.completion_tokens;
                if (response?.choices != null && response.choices.Length > 0)
                    return response.choices[0].message.content;
            }
            catch (ArgumentException)
            {
                // The provider returned an unreadable completion envelope.
            }

            return null;
        }

        private void RecordOllamaCompletion(CompletionResponse response)
        {
            PromptTokens = response.prompt_eval_count;
            CompletionTokens = response.eval_count;
            ServerMs = (int)(response.total_duration / 1000000);
            ModelLoadMs = (int)(response.load_duration / 1000000);
            InferenceMs = (int)(response.eval_duration / 1000000);
            if (DateTimeOffset.TryParse(response.created_at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
                out var created))
                ServerCreatedMs = (int)(created - startedUtc).TotalMilliseconds;
        }

#if !UNITY_WEBGL || UNITY_EDITOR
        private static async Task<Reply> SendAsync(string endpoint, string payload, string key, CancellationToken token, Receipt receipt)
        {
            var watch = Stopwatch.StartNew();
            Reply Result(string body, string error) => new(body, error, (int)watch.ElapsedMilliseconds);
            try
            {
                using var post = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                if (key != null)
                    post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
                using var response = await Http.SendAsync(post, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);
                receipt.Stamp(ref receipt.Headers);
                if (!response.IsSuccessStatusCode)
                    return Result(null, $"HTTP {(int)response.StatusCode}");
                if (response.Content.Headers.ContentLength > ResponseLimit)
                    return Result(null, "Response too large");

                using var responseStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var data = new MemoryStream();
                var buffer = new byte[4096];
                int read;
                while ((read = await responseStream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
                {
                    receipt.Stamp(ref receipt.FirstByte);
                    if (data.Length + read > ResponseLimit)
                        return Result(null, "Response too large");
                    data.Write(buffer, 0, read);
                }
                receipt.Stamp(ref receipt.Body);
                return Result(Encoding.UTF8.GetString(data.GetBuffer(), 0, (int)data.Length), null);
            }
            catch (OperationCanceledException)
            {
                return Result(null, "Timeout");
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or ArgumentException)
            {
                return Result(null, "Connection failed");
            }
        }
#endif

        public void Dispose()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (thinkingStream != null)
            {
                DuelWebStopThinking(webThinkingHandle);
                if (webThinkingBuffer.IsAllocated)
                    webThinkingBuffer.Free();
                return;
            }
#endif
            if (localRequest != null)
            {
                if (!localRequest.isDone)
                    localRequest.Abort();
                localRequest.Dispose();
                return;
            }
            if (!completion.IsCompleted)
                cancellation.Cancel();
            // Keep the source alive until the response reader has finished observing cancellation.
            _ = completion.ContinueWith(_ => cancellation.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}
