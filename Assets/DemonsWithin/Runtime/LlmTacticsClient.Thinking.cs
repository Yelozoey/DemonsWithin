using System;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace DemonsWithin
{
    public sealed partial class LlmTacticsRequest
    {
        private readonly ThinkingResponse thinkingStream;
        internal string ThinkingText => thinkingStream?.Text;
        internal int FirstThinkingMs => thinkingStream?.FirstThinkingMs ?? -1;

#if UNITY_WEBGL && !UNITY_EDITOR
        private readonly int webThinkingHandle;
        private readonly byte[] webThinkingChunk;
        private GCHandle webThinkingBuffer;

        [DllImport("__Internal")]
        private static extern int DuelWebStartThinking(string url, string payload, int timeoutMs);
        [DllImport("__Internal")]
        private static extern int DuelWebReadThinking(int handle, IntPtr buffer, int capacity);
        [DllImport("__Internal")]
        private static extern void DuelWebStopThinking(int handle);
#endif

        private bool PollThinking(double now, out string content, out string error, out int latencyMs, out int dispatchMs)
        {
            latencyMs = Mathf.Max(0, (int)((now - Started) * 1000));
            dispatchMs = 0;
            content = error = null;
            bool transportDone;
#if UNITY_WEBGL && !UNITY_EDITOR
            int read;
            do
            {
                read = DuelWebReadThinking(webThinkingHandle, webThinkingBuffer.AddrOfPinnedObject(), webThinkingChunk.Length);
            }
            while (read > 0 && thinkingStream.Receive(webThinkingChunk, read));
            transportDone = read < 0;
            if (read is -3 or -1504)
                error = "Timeout";
            else if (read < -1)
                error = read <= -1100 ? $"HTTP {-read - 1000}" : "Connection failed";
#else
            if (localRequest.responseCode > 0)
                receipt.Stamp(ref receipt.Headers);
            transportDone = localRequest.isDone;
            if (transportDone && localRequest.result != UnityWebRequest.Result.Success)
                error = localRequest.responseCode >= 400 ? $"HTTP {localRequest.responseCode}" : "Connection failed";
#endif
            PollMs = receipt.Elapsed;
            if (now >= deadline)
            {
                error = "Timeout";
                TimeoutPhase = FirstThinkingMs >= 0 ? "thinking_in_progress" : "awaiting_thinking";
                dispatchMs = Mathf.Max(0, latencyMs - timeoutMs);
                latencyMs = timeoutMs;
                return true;
            }
            error = thinkingStream.Error ?? error;
            if (error != null)
            {
                if (error == "Timeout")
                    TimeoutPhase = FirstThinkingMs >= 0 ? "thinking_in_progress" : "awaiting_thinking";
                return true;
            }
            if (thinkingStream.Completion is { } completion)
            {
                RecordOllamaCompletion(completion);
                DecodedMs = receipt.Elapsed;
                content = thinkingStream.Content.ToString();
                if (completion.done_reason == "length")
                    error = "Token budget exhausted";
                else if (string.IsNullOrWhiteSpace(content))
                    error = "Missing completion";
                return true;
            }
            if (transportDone)
                error = "Incomplete thinking stream";
            return transportDone;
        }

        private sealed class ThinkingDownload : DownloadHandlerScript
        {
            private readonly ThinkingResponse stream;
            public ThinkingDownload(ThinkingResponse stream) : base(new byte[4096]) => this.stream = stream;
            protected override bool ReceiveData(byte[] data, int dataLength) => stream.Receive(data, dataLength);
        }

        private sealed class ThinkingResponse
        {
            private const int WireLimit = 98304;
            private const int LineLimit = 8192;
            private const int TextLimit = 4096;
            private readonly Receipt receipt;
            private readonly byte[] line = new byte[LineLimit];
            private readonly StringBuilder text = new();
            private int length, received;
            private string cachedText = "";

            public StringBuilder Content { get; } = new();
            public CompletionResponse Completion { get; private set; }
            public int FirstThinkingMs { get; private set; } = -1;
            public string Error { get; private set; }
            public string Text => cachedText ??= text.ToString();

            public ThinkingResponse(Receipt receipt) => this.receipt = receipt;

            public bool Receive(byte[] data, int count)
            {
                if (count <= 0)
                    return true;
                if (count > WireLimit - received)
                    return Fail("Thinking stream too large");
                receipt.Stamp(ref receipt.FirstByte);
                received += count;
                for (int i = 0; i < count; i++)
                {
                    byte value = data[i];
                    if (value == (byte)'\n')
                    {
                        if (length > 0 && !ReadLine())
                            return false;
                        length = 0;
                    }
                    else if (length == line.Length)
                        return Fail("Thinking stream line too large");
                    else
                        line[length++] = value;
                }
                return true;
            }

            private bool ReadLine()
            {
                CompletionResponse frame;
                try { frame = JsonUtility.FromJson<CompletionResponse>(Encoding.UTF8.GetString(line, 0, length)); }
                catch (ArgumentException) { return Fail("Malformed thinking stream"); }
                if (frame == null)
                    return Fail("Malformed thinking stream");
                if (!string.IsNullOrEmpty(frame.error))
                    return Fail(frame.error == "Timeout" ? "Timeout" : "Thinking stream unavailable");
                var fragment = frame.message.thinking;
                if (!string.IsNullOrEmpty(fragment))
                {
                    if (FirstThinkingMs < 0)
                        FirstThinkingMs = receipt.Elapsed;
                    text.Append(fragment, 0, Math.Min(fragment.Length, TextLimit - text.Length));
                    cachedText = null;
                }
                if (!string.IsNullOrEmpty(frame.message.content))
                {
                    if (frame.message.content.Length > TextLimit - Content.Length)
                        return Fail("Thinking completion too large");
                    Content.Append(frame.message.content);
                }
                if (frame.done)
                {
                    Completion = frame;
                    receipt.Stamp(ref receipt.Body);
                }
                return true;
            }

            private bool Fail(string error)
            {
                Error = error;
                return false;
            }
        }
    }
}
