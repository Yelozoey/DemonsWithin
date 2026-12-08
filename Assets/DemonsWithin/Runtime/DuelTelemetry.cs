using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace DemonsWithin
{
    [Serializable]
    internal struct DuelRoundTotals
    {
        public int Wins, Losses, Draws;
        public int Played => Wins + Losses + Draws;
    }

    public sealed class DuelTelemetry : MonoBehaviour
    {
        [Serializable]
        private sealed class Settings
        {
            public bool enabled;
            public string endpoint, token;
        }

        private const string SettingsName = "demons-telemetry.json";
        private const string TotalsKey = "DuelRoundTotals.v1";
        private const string ClientKey = "DuelTelemetryClient.v1";
#if !UNITY_WEBGL || UNITY_EDITOR
        // UnityWebRequest blocks LAN HTTP in release builds. This client is limited to private endpoints.
        private static readonly HttpClient LanHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        private static readonly HttpClient Https = new(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
#endif
        private static DuelTelemetry instance;
        private readonly CancellationTokenSource shutdown = new();
        private Settings settings;
        private Uri endpoint;
        private string directory;
        private string quitItem;
        internal static bool UploadEnabled => instance != null || Application.platform == RuntimePlatform.WebGLPlayer;
        internal static DuelRoundTotals Totals =>
            JsonUtility.FromJson<DuelRoundTotals>(PlayerPrefs.GetString(TotalsKey, "{}"));

        internal static void EnsureUploader()
        {
            if (instance != null || Application.platform == RuntimePlatform.WebGLPlayer)
                return;
            try
            {
                string path = Environment.GetEnvironmentVariable("DEMONS_TELEMETRY_CONFIG");
                if (string.IsNullOrEmpty(path))
                {
                    path = Path.Combine(Application.persistentDataPath, SettingsName);
                    if (!File.Exists(path) && !Application.isEditor)
                        path = Path.Combine(Path.GetDirectoryName(Application.dataPath), SettingsName);
                }
                if (!File.Exists(path))
                    return;
                var config = JsonUtility.FromJson<Settings>(File.ReadAllText(path));
                if (config == null || !config.enabled)
                    return;
                if (!Uri.TryCreate(config.endpoint, UriKind.Absolute, out var target) ||
                    (target.Scheme != Uri.UriSchemeHttps && (target.Scheme != Uri.UriSchemeHttp || !IsLocalEndpoint(target))) ||
                    target.AbsolutePath != "/v1/matches" ||
                    target.UserInfo.Length != 0 || target.Query.Length != 0 || target.Fragment.Length != 0 ||
                    string.IsNullOrWhiteSpace(config.token))
                    throw new ArgumentException("Invalid telemetry endpoint or missing playtest token.");
                var host = new GameObject("Duel playtest uploader");
                DontDestroyOnLoad(host);
                instance = host.AddComponent<DuelTelemetry>();
                instance.settings = config;
                instance.endpoint = target;
                string queue = target.Host.Replace(':', '_') + "_" + target.Port;
                instance.directory = Path.Combine(Application.persistentDataPath, "TelemetryOutbox", queue);
                instance.StartCoroutine(instance.Upload());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Debug.LogWarning("Duel playtest configuration could not be opened.");
            }
        }

        private static bool IsLocalEndpoint(Uri target)
        {
            if (target.IsLoopback)
                return true;
            if (!IPAddress.TryParse(target.Host, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
                return false;
            byte[] octets = address.GetAddressBytes();
            return octets[0] == 10 ||
                (octets[0] == 172 && octets[1] is >= 16 and <= 31) ||
                (octets[0] == 192 && octets[1] == 168);
        }

        private void OnDestroy()
        {
            shutdown.Cancel();
            shutdown.Dispose();
            if (instance == this)
                instance = null;
        }

        internal static void Complete(DuelArena arena, DuelRecording recording, DuelOpponent opponent, string result, int step)
        {
            var totals = Totals;
            switch (result)
            {
                case "win": totals.Wins++; break;
                case "loss": totals.Losses++; break;
                case "draw": totals.Draws++; break;
            }
            PlayerPrefs.SetString(TotalsKey, JsonUtility.ToJson(totals));
            PlayerPrefs.Save();
            QueueRound(arena, recording, opponent, result, step);
        }

        internal static string QueueRound(DuelArena arena, DuelRecording recording, DuelOpponent opponent,
            string result, int step, string exitReason = null)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            RecordWeb(arena, recording, opponent, result, step, exitReason, true);
            return "web";
#else
            if (instance == null)
                return null;

            try
            {
                string body = recording.CaptureRound(arena, step, opponent, result, ClientId(), exitReason);
                Directory.CreateDirectory(instance.directory);
                string item = Path.Combine(instance.directory, $"{DateTime.UtcNow.Ticks}-{Guid.NewGuid():N}");
                using (var file = File.Create(item + ".tmp"))
                using (var zip = new GZipStream(file, System.IO.Compression.CompressionLevel.Fastest))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(body);
                    zip.Write(bytes, 0, bytes.Length);
                }
                File.Move(item + ".tmp", item + ".gz");
                return item + ".gz";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning("Could not queue the duel playtest recording.");
                return null;
            }
#endif
        }

        private static string ClientId()
        {
            string client = PlayerPrefs.GetString(ClientKey);
            if (client.Length != 0)
                return client;
            client = Guid.NewGuid().ToString("N");
            PlayerPrefs.SetString(ClientKey, client);
            PlayerPrefs.Save();
            return client;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void DuelWebRecord(string snapshot, int final);

        internal static void CheckpointWeb(DuelArena arena, DuelRecording recording, DuelOpponent opponent, int step) =>
            RecordWeb(arena, recording, opponent, "abandoned", step, "page_closed", false);

        private static void RecordWeb(DuelArena arena, DuelRecording recording, DuelOpponent opponent,
            string result, int step, string reason, bool final)
        {
            string snapshot = recording.CaptureRound(arena, step, opponent, result, ClientId(), reason);
            DuelWebRecord(snapshot, final ? 1 : 0);
        }
#endif

        internal static IEnumerator TryUploadBeforeQuit(string path)
        {
            var uploader = instance;
            if (uploader == null)
                yield break;

            // The file remains in the regular queue if the server cannot acknowledge it before shutdown.
            uploader.quitItem = path;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(uploader.shutdown.Token);
            deadline.CancelAfter(1500);
            Task<int> pending = uploader.Send(path, deadline.Token);
            while (!pending.IsCompleted && !deadline.IsCancellationRequested)
                yield return null;
            if (pending.IsCompleted)
                ResolveUpload(path, pending.GetAwaiter().GetResult());
            uploader.quitItem = null;
        }

        private IEnumerator Upload()
        {
            int delay = 2;
            while (true)
            {
                string path = NextItem();
                if (path == null)
                {
                    delay = 2;
                    yield return new WaitForSecondsRealtime(delay);
                    continue;
                }
                Task<int> pending = Send(path, shutdown.Token);
                while (!pending.IsCompleted)
                    yield return null;
                int status = pending.GetAwaiter().GetResult();
                if (ResolveUpload(path, status))
                {
                    delay = 2;
                    yield return new WaitForSecondsRealtime(delay);
                    continue;
                }
                if (delay == 2)
                    Debug.LogWarning(status == 0
                        ? "Duel playtest upload could not connect. The recording remains queued."
                        : $"Duel playtest upload returned HTTP {status}. The recording remains queued.");
                yield return new WaitForSecondsRealtime(delay);
                delay = Math.Min(delay * 2, 60);
            }
        }

        private static bool ResolveUpload(string path, int status)
        {
            bool stored = status is 200 or 201;
            if (!stored && status is not (400 or 409 or 413 or 422))
                return false;
            try
            {
                if (stored)
                    File.Delete(path);
                else
                {
                    File.Move(path, Path.ChangeExtension(path, ".rejected"));
                    Debug.LogWarning($"Duel playtest upload rejected (HTTP {status}).");
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning("Could not update the duel telemetry queue.");
            }
            return true;
        }

        private string NextItem()
        {
            try
            {
                if (!Directory.Exists(directory))
                    return null;
                string[] paths = Directory.GetFiles(directory, "*.gz");
                Array.Sort(paths, StringComparer.Ordinal);
                return Array.Find(paths, path => path != quitItem);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private Task<int> Send(string path, CancellationToken cancellation) => Task.FromResult(0);
#else
        private async Task<int> Send(string path, CancellationToken cancellation)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new ByteArrayContent(File.ReadAllBytes(path))
                };
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                request.Content.Headers.ContentEncoding.Add("gzip");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.token.Trim());
                HttpClient client = endpoint.Scheme == Uri.UriSchemeHttps ? Https : LanHttp;
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation)
                    .ConfigureAwait(false);
                return (int)response.StatusCode;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                FormatException or HttpRequestException or OperationCanceledException or InvalidOperationException)
            {
                return 0;
            }
        }
#endif
    }
}
