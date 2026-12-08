using System;
using System.Collections;
using System.IO;
#if !ENABLE_IL2CPP
using System.Reflection;
using UnityEngine.Assemblies;
#endif
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using UnityEngine.Networking;
#endif
using YooAsset;

namespace DemonsWithin
{
    internal sealed class DuelHotUpdate : MonoBehaviour
    {
        internal const string ConfigResource = "DuelHotUpdateConfig";
        internal const string BaseThinkingLabel = "正在对照最近的交手记录";
        internal static bool Checking { get; private set; }
        internal static string Status { get; private set; }
        internal static string ThinkingLabel { get; private set; }
        internal static Texture2D Artwork { get; private set; }
        internal static Texture2D HudSkin { get; private set; }
        internal static DuelTacticsPolicy Tactics { get; private set; } = DuelTacticsPolicy.Default;

        internal static DuelUiProfile Ui { get; private set; } = DuelUiProfile.Default;

        internal static DuelMatchRules Rules { get; private set; } = DuelMatchRules.Default;

        private static bool started;
        private readonly CancellationTokenSource lifetime = new();
        private AssetHandle artworkHandle, hudSkinHandle;
        private int completedFiles, totalFiles;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            started = Checking = false;
            Status = null;
            ThinkingLabel = BaseThinkingLabel;
            Artwork = HudSkin = null;
            Tactics = DuelTacticsPolicy.Default;
            Ui = DuelUiProfile.Default;
            Rules = DuelMatchRules.Default;
#if UNITY_WEBGL && !UNITY_EDITOR
            webSequence = 0;
#endif
        }

        internal static void Begin()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (Checking)
                return;
            var webHost = new GameObject("Web duel update");
            DontDestroyOnLoad(webHost);
            Checking = true;
            Status = "正在检查 Web 内容";
            var webUpdater = webHost.AddComponent<DuelHotUpdate>();
            webUpdater.StartCoroutine(webUpdater.RunWeb());
            return;
#else
            if (started)
                return;
            started = true;
            var settings = Resources.Load<TextAsset>(ConfigResource);
            if (settings == null)
                return;
            var config = JsonUtility.FromJson<DuelUpdateStore.Configuration>(settings.text);
            if (config == null)
                return;
            string root = Path.Combine(Application.persistentDataPath, "HotUpdate");
            if (Application.isEditor || Debug.isDebugBuild)
            {
                string testRoot = Environment.GetEnvironmentVariable("DEMONS_UPDATE_TEST_CACHE");
                if (!string.IsNullOrEmpty(testRoot))
                    root = Path.GetFullPath(testRoot);
            }
            DuelUpdateStore store;
            try
            {
                store = new DuelUpdateStore(root, config);
            }
            catch (Exception error) when (error is ArgumentException or FormatException)
            {
                Debug.LogWarning($"Hot update configuration invalid: {error.Message}");
                return;
            }
            Checking = true;
            Status = "正在读取本地版本";
            var host = new GameObject("Duel update");
            DontDestroyOnLoad(host);
            var updater = host.AddComponent<DuelHotUpdate>();
            updater.StartCoroutine(updater.Run(store));
#endif
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private const string WebProfileCache = "DuelWeb.Content.v1";
        private static int webSequence;

        [Serializable]
        private sealed class WebProfile
        {
            public int schema, sequence;
            public string version, profile, lua, hud;
        }

        private IEnumerator RunWeb()
        {
            var origin = new Uri(Application.absoluteURL);
            using var request = UnityWebRequest.Get(new Uri(origin, "/api/duel/content/current"));
            request.timeout = 4;
            yield return request.SendWebRequest();
            string raw = request.result == UnityWebRequest.Result.Success ? request.downloadHandler.text : null;
            if (TryWebProfile(raw, out var release, out var policy, out var rules, out var ui))
            {
                if (release.sequence != webSequence)
                {
                    Texture2D skin = null;
                    if (!string.IsNullOrEmpty(release.hud))
                    {
                        using var texture = UnityWebRequestTexture.GetTexture(new Uri(origin,
                            "/api/duel/content/hud/" + release.hud), nonReadable: true);
                        texture.timeout = 4;
                        yield return texture.SendWebRequest();
                        if (texture.result == UnityWebRequest.Result.Success)
                            skin = DownloadHandlerTexture.GetContent(texture);
                    }
                    if ((skin == null && string.IsNullOrEmpty(release.hud)) || DuelHudSkin.Valid(skin))
                    {
                        if (HudSkin != null)
                            Destroy(HudSkin);
                        HudSkin = skin;
                        ApplyWebProfile(release, policy, rules, ui);
                        PlayerPrefs.SetString(WebProfileCache, raw);
                        PlayerPrefs.Save();
                        string name = ui.Text("name.player", "玩家");
                        Debug.Log($"[DuelWeb] content version={release.version} sequence={release.sequence} hud={(skin != null)} name={name}");
                    }
                    else if (skin != null)
                        Destroy(skin);
                }
            }
            if (webSequence == 0 && TryWebProfile(PlayerPrefs.GetString(WebProfileCache, ""),
                    out release, out policy, out rules, out ui))
                ApplyWebProfile(release, policy, rules, ui);
            Status = webSequence == 0 ? "使用内置版本" : $"内容版本 {Rules.Version}";
            Checking = false;
            Destroy(gameObject);
        }

        private static bool TryWebProfile(string raw, out WebProfile release, out DuelTacticsPolicy policy,
            out DuelMatchRules rules, out DuelUiProfile ui)
        {
            release = null;
            policy = null;
            rules = null;
            ui = null;
            if (string.IsNullOrEmpty(raw))
                return false;
            try
            {
                release = JsonUtility.FromJson<WebProfile>(raw);
                if (release == null || release.schema != 1 || release.sequence < webSequence ||
                    release.sequence <= 0 || string.IsNullOrEmpty(release.version) || string.IsNullOrEmpty(release.profile))
                    return false;
                policy = DuelTacticsPolicy.Load(release.profile, release.lua);
                rules = DuelMatchRules.Load(release.profile, release.version);
                ui = DuelUiProfile.Load(release.profile);
                return true;
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or MoonSharp.Interpreter.InterpreterException)
            {
                Debug.LogWarning($"Web content rejected: {error.Message}");
                return false;
            }
        }

        private static void ApplyWebProfile(WebProfile release, DuelTacticsPolicy policy, DuelMatchRules rules, DuelUiProfile ui)
        {
            webSequence = release.sequence;
            Tactics = policy;
            Rules = rules;
            Ui = ui;
            ThinkingLabel = string.IsNullOrWhiteSpace(policy.ThinkingLabel) ? BaseThinkingLabel : policy.ThinkingLabel;
        }
#endif

        private IEnumerator Run(DuelUpdateStore store)
        {
            var cancellation = lifetime.Token;
            Task<DuelUpdateStore.Candidate> read = Task.Run(store.ReadActive, cancellation);
            while (!read.IsCompleted)
                yield return null;
            var cached = Result(read);
            Status = "正在检查更新";
            bool full = Array.Exists(Environment.GetCommandLineArgs(), arg => arg == "-demons-update-full");
            var fetch = Task.Run(() => store.Fetch(cached, full, SaveProgress, cancellation), cancellation);
            while (!fetch.IsCompleted)
            {
                int total = Volatile.Read(ref totalFiles);
                if (total > 0)
                    Status = $"正在同步更新 {Volatile.Read(ref completedFiles)}/{total}";
                yield return null;
            }
            var candidate = Result(fetch);
            Status = "正在加载热更资源";

            if (!YooAssets.IsInitialized)
                YooAssets.Initialize();
            if (candidate != null)
                yield return Load(candidate, store.UnpackRoot);
            if (Artwork == null && cached != null && candidate != cached &&
                (candidate == null || candidate.Release.sequence != cached.Release.sequence))
            {
                Status = "正在校验离线缓存";
                var verify = Task.Run(() => store.Validate(cached), cancellation);
                while (!verify.IsCompleted)
                    yield return null;
                if (Result(verify))
                {
                    yield return Load(cached, store.UnpackRoot);
                    candidate = Artwork != null ? cached : null;
                }
            }
            if (Artwork != null && candidate != null)
            {
                try
                {
                    store.Activate(candidate);
                    Status = fetch.IsCompletedSuccessfully && ReferenceEquals(fetch.Result, candidate)
                        ? $"内容版本 {candidate.Release.version}"
                        : $"离线内容 {candidate.Release.version}";
                    Debug.Log($"Hot update active {candidate.Release.version}, downloaded {candidate.Downloads} files " +
                        $"({candidate.DownloadBytes} bytes).");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Status = $"内容版本 {candidate.Release.version} · 本次生效";
                    Debug.LogWarning($"Hot update activation could not be cached: {error.Message}");
                }
            }
            else
                Status = "使用内置版本";
            Checking = false;
        }

        private void SaveProgress(int done, int total)
        {
            Volatile.Write(ref completedFiles, done);
            Volatile.Write(ref totalFiles, total);
        }

        private IEnumerator Load(DuelUpdateStore.Candidate candidate, string unpackRoot)
        {
            var package = YooAssets.CreatePackage(DuelUpdateStore.PackageName);
            var fileSystem = FileSystemParameters.CreateDefaultBuiltinFileSystemParameters(candidate.Directory);
            fileSystem.AddParameter(EFileSystemParameter.UnpackFileSystemRoot, unpackRoot);
            var initialization = package.InitializePackageAsync(new OfflinePlayModeOptions
            {
                BuiltinFileSystemParameters = fileSystem
            });
            yield return initialization;
            if (initialization.Status == EOperationStatus.Succeeded)
            {
                var manifest = package.LoadPackageManifestAsync(new LoadPackageManifestOptions(candidate.Release.assetVersion, 10));
                yield return manifest;
                if (manifest.Status == EOperationStatus.Succeeded)
                {
                    var handle = package.LoadAssetAsync<Texture2D>(DuelUpdateStore.ArtworkAddress);
                    yield return handle;
                    if (handle.Status == EOperationStatus.Succeeded && handle.AssetObject is Texture2D artwork &&
                        TryLoadRules(candidate, out var policy, out var rules, out var ui, out string label))
                    {
                        if (package.IsLocationValid(DuelHudSkin.Address))
                        {
                            var skin = package.LoadAssetAsync<Texture2D>(DuelHudSkin.Address);
                            yield return skin;
                            if (skin.Status == EOperationStatus.Succeeded && skin.AssetObject is Texture2D texture && DuelHudSkin.Valid(texture))
                            {
                                hudSkinHandle = skin;
                                HudSkin = texture;
                            }
                            else
                            {
                                skin.Release();
                                Debug.LogWarning("Hot update HUD skin was invalid. Using the built-in skin.");
                            }
                        }
                        artworkHandle = handle;
                        Artwork = artwork;
                        ThinkingLabel = label;
                        Tactics = policy;
                        Rules = rules;
                        Ui = ui;
                        yield break;
                    }
                    handle.Release();
                }
                else
                    Debug.LogWarning($"Hot update package manifest: {manifest.Error}");
            }
            else
                Debug.LogWarning($"Hot update package initialization: {initialization.Error}");
            yield return package.DestroyPackageAsync();
            YooAssets.RemovePackage(DuelUpdateStore.PackageName);
        }

        private static bool TryLoadRules(DuelUpdateStore.Candidate candidate, out DuelTacticsPolicy policy,
            out DuelMatchRules rules, out DuelUiProfile ui, out string label)
        {
            policy = DuelTacticsPolicy.Default;
            rules = DuelMatchRules.Default;
            ui = DuelUiProfile.Default;
            label = BaseThinkingLabel;
            try
            {
                string config = candidate.ListedPath(DuelUpdateStore.TacticsConfigName);
                string script = candidate.ListedPath(DuelUpdateStore.TacticsScriptName);
                string json = config == null ? null : File.ReadAllText(config);
                if (json != null || script != null)
                    policy = DuelTacticsPolicy.Load(json, script == null ? null : File.ReadAllText(script));
                rules = DuelMatchRules.Load(json, candidate.Release.version);
                ui = DuelUiProfile.Load(json);

#if !ENABLE_IL2CPP
                string assembly = candidate.ListedPath(DuelUpdateStore.AssemblyName);
                if (assembly != null && !TryLoadCode(assembly, out label))
                    return false;
#endif
                if (!string.IsNullOrWhiteSpace(policy.ThinkingLabel))
                    label = policy.ThinkingLabel;
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or MoonSharp.Interpreter.InterpreterException)
            {
                Debug.LogWarning($"Hot update duel rules rejected: {error.Message}");
                return false;
            }
        }

#if !ENABLE_IL2CPP
        private static bool TryLoadCode(string path, out string label)
        {
            label = null;
            try
            {
                var assembly = CurrentAssemblies.LoadFromBytes(File.ReadAllBytes(path));
                if (assembly.GetName().Name != "DemonsWithin.Live")
                    return false;
                var entry = assembly.GetType("DemonsWithin.Live.PatchEntry", throwOnError: true);
                var method = entry.GetMethod("ThinkingLabel", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                label = method?.Invoke(null, null) as string;
                return !string.IsNullOrWhiteSpace(label) && label.Length <= 64;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException or
                TypeLoadException or TargetInvocationException or ArgumentException or NotSupportedException)
            {
                Debug.LogWarning($"Hot update code could not be loaded: {error.Message}");
                return false;
            }
        }
#endif

        private static T Result<T>(Task<T> task)
        {
            if (task.IsCompletedSuccessfully)
                return task.Result;
            if (task.Exception != null)
                Debug.LogWarning($"Hot update unavailable: {task.Exception.GetBaseException().Message}");
            return default;
        }

        private void OnDestroy()
        {
            lifetime.Cancel();
            lifetime.Dispose();
            artworkHandle?.Release();
            hudSkinHandle?.Release();
        }
    }
}
