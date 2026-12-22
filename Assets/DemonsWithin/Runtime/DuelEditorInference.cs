#if UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace DemonsWithin
{
    // Local, per-project opt-in. Neither the build nor a report can select a worker.
    [Serializable]
    public sealed partial class DuelEditorInference
    {
        public const string Original = "base";
        public string bundle, workerSha256, choice, adapterSha256;
        private static string Project => Directory.GetParent(Application.dataPath).FullName;
        private static string Settings => Path.Combine(Project, "UserSettings", "DuelInference.json");
        private static string Models => Path.Combine(Project, "Training", "DuelEcho");
        internal static string Worker => Path.Combine(Project, "Library", "DuelInference", "DuelInference.exe");
        internal static string TrialReports;
        internal string Reports
        {
            get
            {
                if (Trial == this && TrialReports != null) return TrialReports;
                // Do not resume a training run's unfinished turns with the
                // next model being compared. Never use a path from a report.
                string key = choice == Original ? Original : adapterSha256?.Length == 64 &&
                    Array.TrueForAll(adapterSha256.ToCharArray(), Uri.IsHexDigit) ?
                    adapterSha256.ToLowerInvariant() : "unverified";
                return Path.Combine(Project, "Library", "DuelInference", "MoveReports", key);
            }
        }
        public string LatestReport => Path.Combine(Reports, "最近一局.html");
        internal static DuelEditorInference Trial;
        public static string Live => DuelNativeInference.EditorState;

        [Serializable]
        private sealed class Manifest
        {
            public string base_sha256 = "", adapter_sha256 = "";
        }

        public static DuelEditorInference Load()
        {
            if (!File.Exists(Settings)) return null;
            try { return JsonUtility.FromJson<DuelEditorInference>(File.ReadAllText(Settings)); }
            catch (Exception e)
            {
                Debug.LogWarning("无法读取本机权重配置，本次使用原连接。 " + e.GetType().Name);
                return null;
            }
        }

        public bool Available => !string.IsNullOrWhiteSpace(bundle) && Path.IsPathRooted(bundle) &&
            workerSha256?.Length == 64 && File.Exists(Worker) &&
            File.Exists(Path.Combine(bundle, "models", "blobs", DuelNativeInference.Blob)) &&
            File.Exists(Path.Combine(bundle, "lib", "ollama", "libllama.dll"));

        public static bool Supported(LlmTacticsSettings s) => s != null && s.jsonMode &&
            s.model == "qwen2.5:1.5b" && string.IsNullOrWhiteSpace(s.apiKeyEnvironment) &&
            s.Validate() == null && s.TryGetLocalChatEndpoint(out var uri) &&
            uri.Host == "127.0.0.1" && uri.Scheme == "http" && uri.Port >= 1024;

        internal static DuelEditorInference ForMatch(LlmTacticsSettings s)
        {
            if (DuelLocalInference.Closing || (Trial == null && (!Application.isPlaying || Application.isBatchMode)) ||
                !Supported(s)) return null;
            var local = Trial ?? Load();
            if (string.IsNullOrEmpty(local?.choice)) return null;
            if (local.Available) return local;
            Debug.LogWarning("本机推理文件缺失，本次使用原连接。");
            return null;
        }

        public static string[] Choices()
        {
            var names = new List<string> { "", Original };
            if (Directory.Exists(Models))
            {
                foreach (string path in Directory.GetFiles(Models, "*.gguf"))
                {
                    var name = Path.GetFileNameWithoutExtension(path);
                    if (ManifestHash(name) != null) names.Add(name);
                }
                names.Sort(2, names.Count - 2, StringComparer.Ordinal);
            }
            return names.ToArray();
        }

        private static string ManifestHash(string name)
        {
            if (string.IsNullOrEmpty(name) || !name.StartsWith("DuelEcho-", StringComparison.Ordinal) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            string prefix = Path.Combine(Models, name);
            if (!File.Exists(prefix + ".gguf") || !File.Exists(prefix + ".fit.json")) return null;
            try
            {
                var record = JsonUtility.FromJson<Manifest>(File.ReadAllText(prefix + ".fit.json"));
                if (record?.adapter_sha256?.Length == 64 &&
                    string.Equals("sha256-" + record.base_sha256, DuelNativeInference.Blob, StringComparison.OrdinalIgnoreCase))
                    return record.adapter_sha256.ToLowerInvariant();
            }
            catch (Exception) { /* incomplete training output */ }
            return null;
        }

        internal string Adapter
        {
            get
            {
                if (choice == Original || string.IsNullOrEmpty(adapterSha256) ||
                    !string.Equals(ManifestHash(choice), adapterSha256, StringComparison.OrdinalIgnoreCase))
                    return null;
                return Path.Combine(Models, choice + ".gguf");
            }
        }

        public void Select(string name)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("停止播放后才能切换权重。");
            bool trained = !string.IsNullOrEmpty(name) && name != Original;
            string hash = trained ? ManifestHash(name) : "";
            if (trained && hash == null) throw new InvalidDataException("训练权重或基座信息不匹配。");
            choice = name;
            adapterSha256 = hash;
            Directory.CreateDirectory(Path.GetDirectoryName(Settings));
            File.WriteAllText(Settings, JsonUtility.ToJson(this, true));
        }
    }
}
#endif
