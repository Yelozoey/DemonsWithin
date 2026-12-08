using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;

namespace DemonsWithin
{
    internal static class DuelInterface
    {
        internal static Color Ink => DuelUi.Color("ink", new Color(.071f, .086f, .141f, .96f));
        internal static Color Border => DuelUi.Color("border", new Color(.16f, .18f, .24f, 1f));
        internal static Color Ivory => DuelUi.Color("ivory", new Color(.984f, .945f, .878f));
        internal static Color Muted => DuelUi.Color("muted", new Color(.73f, .74f, .78f));
        internal static Color Cyan => DuelUi.Color("cyan", new Color(.392f, .82f, .871f));
        internal static Color Coral => DuelUi.Color("coral", new Color(.957f, .322f, .42f));
        private static Font font;

        internal static GUIStyle Text(int size, Color color, TextAnchor alignment, bool bold = false)
        {
            if (font == null)
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                font = Resources.Load<Font>("DuelWebFont");
#else
                foreach (string installed in Font.GetOSInstalledFontNames())
                {
                    if (installed != "Noto Sans SC" && installed != "Microsoft YaHei UI" && installed != "PingFang SC")
                        continue;
                    font = Font.CreateDynamicFontFromOSFont(installed, 18);
                    break;
                }
#endif
            }
            var style = new GUIStyle(GUI.skin.label)
            {
                font = font ?? GUI.skin.label.font, fontSize = Mathf.RoundToInt(size * DuelHotUpdate.Ui.FontScale), alignment = alignment,
                fontStyle = bold ? FontStyle.Bold : FontStyle.Normal, padding = new RectOffset()
            };
            style.normal.textColor = color;
            return style;
        }

        internal static void Rect(Rect rect, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        internal static void Panel(Rect rect, Color accent, bool accentRight = false)
        {
            Rect(rect, Border);
            Rect(new Rect(rect.x + 1, rect.y + 1, rect.width - 2, rect.height - 2), Ink);
            Rect(new Rect(accentRight ? rect.xMax - 15 : rect.x + 1, rect.y, 14, 2), accent);
        }
    }

    public sealed class DuelNavigation : MonoBehaviour
    {
        private const string BloodMoon = "OlympianSkyArenaDuskPolished";
        private static bool trainingEntryPending, startupCompleted;
        private static DuelSpectatorSetup? spectatorEntry;
        [SerializeField] private bool trainingEntry;
        [SerializeField] private Texture2D backdrop;
        [SerializeField] private Texture2D artwork;
        [SerializeField] private MainMenuView menuView;
        private GUIStyle normal, footer, loadingLine;
        private DuelUiProfile menuProfile;
        private bool loading, settingsOpen, spectateOpen, checkingStartup, modelFinished;
        private DuelSpectatorSetup spectateSetup;
        private string runtimeStatus, modelStatus, startupNotice;

#if UNITY_WEBGL && !UNITY_EDITOR
        // The Unity startup script mounts IDBFS before the first scene, so retain its JS library symbol.
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void DuelWebLinkIndexedDb();
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetEntry()
        {
            trainingEntryPending = startupCompleted = false;
            spectatorEntry = null;
        }

        internal static bool ConsumeTrainingEntry(Scene scene)
        {
            if (!trainingEntryPending || scene.name != BloodMoon)
                return false;
            trainingEntryPending = false;
            return true;
        }

        internal static void OpenMenu()
        {
            trainingEntryPending = false;
            spectatorEntry = null;
            SceneManager.LoadScene("MainMenu");
        }

        internal static DuelSpectatorSetup? ConsumeSpectatorEntry(Scene scene)
        {
            if (scene.name != BloodMoon)
                return null;
            var entry = spectatorEntry;
            spectatorEntry = null;
            return entry;
        }

        private void Start()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            DuelWebLinkIndexedDb();
#endif
            if (trainingEntry)
            {
                // The baked renderer bindings belong to the Blood Moon scene GUID.
                trainingEntryPending = true;
                SceneManager.LoadSceneAsync(BloodMoon);
                return;
            }
            if (menuView != null)
                menuView.Bind(this);
            else if (artwork == null)
                artwork = Resources.Load<Texture2D>("MainMenuInterface");
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            AudioListener.volume = PlayerPrefs.GetFloat("MasterVolume", 1f);
            checkingStartup = !startupCompleted;
            DuelTelemetry.EnsureUploader();
            DuelHotUpdate.Begin();
            UpdateMenuState();
            if (checkingStartup)
                StartCoroutine(LoadStartup());
        }

        private IEnumerator LoadStartup()
        {
            runtimeStatus = DuelUi.Text("loading.prepare", "准备连接");
            modelStatus = DuelUi.Text("loading.wait_service", "等待服务");
            StartCoroutine(PrepareModel());
            float earliestEnd = Time.realtimeSinceStartup + .45f;
            while (!modelFinished || DuelHotUpdate.Checking || Time.realtimeSinceStartup < earliestEnd)
                yield return null;
            startupCompleted = true;
            checkingStartup = false;
            UpdateMenuState();
        }

        private IEnumerator PrepareModel()
        {
            var settings = LlmTacticsSettings.Load(out string error);
            if (error != null || settings.Validate() != null)
            {
                runtimeStatus = DuelUi.Text("loading.config_error", "配置不可用");
                FinishModel(DuelUi.Text("loading.local_fallback", "对战将使用本地行为树"));
                yield break;
            }
            if (settings.UsesWebGateway)
            {
                runtimeStatus = DuelUi.Text("loading.connecting", "正在连接");
                using var status = UnityWebRequest.Get(new Uri(new Uri(settings.endpoint), "/api/duel/status"));
                status.timeout = 3;
                yield return status.SendWebRequest();
                bool connected = status.result == UnityWebRequest.Result.Success;
                runtimeStatus = connected ? "已连接内网服务" : "内网模型未就绪";
                FinishModel(connected ? settings.model : "对战将使用本地行为树");
                yield break;
            }
            if (!settings.TryGetLocalChatEndpoint(out var endpoint) || !settings.prewarmOllama)
            {
                runtimeStatus = DuelUi.Text("loading.remote", "使用已配置服务");
                FinishModel(DuelUi.Text("loading.on_demand", "对战时按需加载"));
                yield break;
            }

            bool ready = false;
            runtimeStatus = DuelUi.Text("loading.connecting", "正在连接");
            float end = Time.realtimeSinceStartup + 8f;
            var version = new UriBuilder(endpoint) { Path = "/api/version" }.Uri;
            do
            {
                using (var probe = UnityWebRequest.Get(version))
                {
                    probe.timeout = 1;
                    probe.redirectLimit = 0;
                    yield return probe.SendWebRequest();
                    ready = probe.result == UnityWebRequest.Result.Success;
                }
                if (!ready && Time.realtimeSinceStartup < end)
                    yield return new WaitForSecondsRealtime(.2f);
            } while (!ready && Time.realtimeSinceStartup < end);
            if (!ready)
            {
                runtimeStatus = DuelUi.Text("loading.unavailable", "未连接");
                FinishModel(DuelUi.Text("loading.local_fallback", "对战将使用本地行为树"));
                yield break;
            }

            runtimeStatus = DuelUi.Text("loading.ollama_ready", "已连接");
            modelStatus = DuelUi.Format("loading.model_start", "正在加载 {0}", settings.model);
            var request = LlmTacticsRequest.StartOllamaWarmup(settings);
            if (request == null)
            {
                FinishModel("对战时确认模型状态");
                yield break;
            }
            float menuDeadline = Time.realtimeSinceStartup + 15f;
            while (!request.isDone && Time.realtimeSinceStartup < menuDeadline)
                yield return null;
            if (!request.isDone)
            {
                FinishModel(DuelUi.Text("loading.model_in_background", "模型在后台继续加载"));
                yield break;
            }

            bool loaded = request.result == UnityWebRequest.Result.Success;
            LlmTacticsRequest.FinishOllamaWarmup(request);
            FinishModel(loaded ? settings.model + " 已就绪" : DuelUi.Text("loading.retry", "预热失败，对战将尝试重试"), loaded);
        }

        private void FinishModel(string status, bool loaded = false)
        {
            modelStatus = status;
            startupNotice = loaded ? null : status;
            modelFinished = true;
        }

        private void Update() => UpdateMenuState();

        private void UpdateMenuState()
        {
            if (menuView != null)
                menuView.SetMenuState(!checkingStartup && !loading && !settingsOpen && !spectateOpen,
                    !checkingStartup && !loading && !DuelHotUpdate.Checking, !checkingStartup && !loading);
        }

        private void OnGUI()
        {
            if (trainingEntry)
                return;
            if (menuView == null && backdrop != null)
                GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), backdrop, ScaleMode.ScaleAndCrop);
            if (menuProfile != DuelHotUpdate.Ui)
            {
                menuProfile = DuelHotUpdate.Ui;
                normal = footer = loadingLine = null;
            }
            normal ??= DuelInterface.Text(15, DuelInterface.Ivory, TextAnchor.MiddleCenter, true);
            footer ??= DuelInterface.Text(11, DuelInterface.Muted, TextAnchor.MiddleCenter);
            float scale = Mathf.Min(Screen.width / 960f, Screen.height / 540f);
            var saved = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(new Vector3((Screen.width - 960 * scale) / 2, (Screen.height - 540 * scale) / 2),
                Quaternion.identity, new Vector3(scale, scale, 1));
            if (checkingStartup || loading)
            {
                DrawLoadingStatus();
                GUI.matrix = saved;
                return;
            }
            var menuArtwork = menuView == null ? DuelHotUpdate.Artwork ?? artwork : null;
            if (menuArtwork != null)
                GUI.DrawTexture(new Rect(0, 0, 960, 540), menuArtwork);
            if (settingsOpen)
                DrawSettings();
            else if (spectateOpen)
                DrawSpectatorSetup();
            else if (menuView == null)
            {
                GUI.enabled = !loading && !DuelHotUpdate.Checking;
                if (Button(new Rect(380, 290, 200, 44), "开始对战", menuArtwork))
                    StartFight();
                if (Button(new Rect(388, 343, 184, 36), "训练", menuArtwork))
                    StartTraining();
                if (Button(new Rect(388, 390, 184, 36), "设置", menuArtwork))
                    OpenSettings();
                GUI.enabled = true;
            }
            if (!settingsOpen && !spectateOpen && !DuelHotUpdate.Checking &&
                SpectatorButton(new Rect(28, 427, 143, 30), DuelUi.Text("menu.spectator", "AI 对练"), DuelInterface.Cyan))
            {
                spectateOpen = true;
                UpdateMenuState();
            }
            DuelRoundTotals totals = DuelTelemetry.Totals;
            string telemetry = DuelTelemetry.UploadEnabled ? "  ·  内测记录局内操作与战术，含未完成对局" : "";
            GUI.Label(new Rect(160, 469, 640, 26), $"对战 {totals.Played} 局  ·  {totals.Wins} 胜  {totals.Losses} 负  {totals.Draws} 平{telemetry}", footer);
            string update = DuelHotUpdate.Status ?? "内置内容";
            GUI.Label(new Rect(160, 493, 640, 22), startupNotice == null ? update : $"{update}   ·   {startupNotice}", footer);
            GUI.matrix = saved;
        }

        private void DrawLoadingStatus()
        {
            loadingLine ??= DuelInterface.Text(13, DuelInterface.Ivory, TextAnchor.MiddleCenter);
            var box = new Rect(317, 410, 326, 99);
            using var layout = new DuelUi.Layout("loading", box, 960, 540);
            DuelInterface.Panel(box, DuelInterface.Coral, true);
            if (loading)
            {
                GUI.Label(new Rect(327, 446, 306, 25), DuelUi.Text("loading.enter", "正在进入血月场"), normal);
                return;
            }
            GUI.Label(new Rect(327, 421, 306, 20), DuelUi.Format("loading.ollama_row", "Ollama  ·  {0}", runtimeStatus), loadingLine);
            GUI.Label(new Rect(327, 447, 306, 20), DuelUi.Format("loading.model_row", "模型  ·  {0}", modelStatus), loadingLine);
            GUI.Label(new Rect(327, 473, 306, 20), DuelUi.Format("loading.content_row", "热更  ·  {0}", DuelHotUpdate.Status ?? DuelUi.Text("loading.builtin", "使用内置内容")), loadingLine);
        }

        private bool Button(Rect rect, string caption, Texture2D menuArtwork) =>
            GUI.Button(rect, menuArtwork == null ? caption : "", menuArtwork == null ? normal : GUIStyle.none);

        private void DrawSettings()
        {
            var box = new Rect(346, 270, 268, 168);
            using var layout = new DuelUi.Layout("menu.settings", box, 960, 540);
            DuelInterface.Panel(box, DuelInterface.Coral);
            GUI.Label(new Rect(360, 281, 240, 22), $"音量  {AudioListener.volume:P0}", normal);
            float volume = GUI.HorizontalSlider(new Rect(380, 312, 200, 18), AudioListener.volume, 0f, 1f);
            if (volume != AudioListener.volume)
            {
                AudioListener.volume = volume;
                PlayerPrefs.SetFloat("MasterVolume", volume);
            }
            if (GUI.Button(new Rect(396, 337, 168, 27), Screen.fullScreen ? DuelUi.Text("menu.windowed", "切换到窗口") : DuelUi.Text("menu.fullscreen", "切换到全屏"), normal))
                Screen.fullScreen = !Screen.fullScreen;
            if (GUI.Button(new Rect(372, 385, 97, 28), DuelUi.Text("menu.back", "返回"), normal))
            {
                PlayerPrefs.Save();
                settingsOpen = false;
                UpdateMenuState();
            }
            if (GUI.Button(new Rect(491, 385, 97, 28), DuelUi.Text("menu.exit", "退出游戏"), normal))
                Application.Quit();
        }

        internal void StartFight() => Enter(BloodMoon);

        internal void StartTraining() => Enter("TrainingArena");

        private void DrawSpectatorSetup()
        {
            var box = new Rect(280, 226, 400, 228);
            DuelInterface.Panel(box, DuelInterface.Cyan);
            GUI.Label(new Rect(300, 238, 360, 28), DuelUi.Text("menu.spectator", "AI 对练"), normal);
            DrawMode(300, "行为树互打", DuelSpectatorMode.Local);
            DrawMode(422, "LLM vs 行为树", DuelSpectatorMode.Mixed);
            DrawMode(544, "LLM vs LLM", DuelSpectatorMode.DualModel);
            string laterSide = spectateSetup.SwapSides ? "左侧" : "右侧";
            string model = spectateSetup.DebugThinking ? "Qwen3-0.6B" : "Qwen2.5-1.5B";
            GUI.Label(new Rect(300, 316, 360, 23),
                spectateSetup.DualModel ? $"{model}  ·  {laterSide}晚 1.5 秒开始推理" :
                    $"{laterSide}陪练  ·  {DuelSpectatorSetup.StyleName(spectateSetup.Style)}", normal);
            if (!spectateSetup.DualModel && SpectatorButton(new Rect(300, 346, 172, 30), "切换陪练打法", DuelInterface.Cyan))
                spectateSetup.Style = (DuelSparringStyle)(((int)spectateSetup.Style + 1) % 4);
            if (SpectatorButton(new Rect(488, 346, 172, 30), spectateSetup.DualModel ? "交换推理顺序" : "交换双方位置", DuelInterface.Coral))
                spectateSetup.SwapSides = !spectateSetup.SwapSides;
            if (spectateSetup.Mode != DuelSpectatorMode.Local && LlmTacticsSettings.ThinkingDebugAvailable &&
                SpectatorButton(new Rect(378, 379, 204, 19),
                    spectateSetup.DebugThinking ? "推理调试 · 开启" : "推理调试 · 关闭", DuelInterface.Cyan))
                spectateSetup.DebugThinking = !spectateSetup.DebugThinking;
            if (SpectatorButton(new Rect(300, 400, 112, 34), "返回", DuelInterface.Border))
            {
                spectateOpen = false;
                UpdateMenuState();
            }
            if (spectateOpen && !DuelHotUpdate.Checking &&
                SpectatorButton(new Rect(440, 400, 220, 34), "进入血月场观战", DuelInterface.Coral))
                StartSpectator(spectateSetup);

            void DrawMode(float x, string text, DuelSpectatorMode mode)
            {
                if (SpectatorButton(new Rect(x, 276, 116, 32), text,
                    spectateSetup.Mode == mode ? DuelInterface.Cyan : DuelInterface.Border))
                {
                    spectateSetup.Mode = mode;
                    if (mode == DuelSpectatorMode.Local)
                        spectateSetup.DebugThinking = false;
                }
            }
        }

        private bool SpectatorButton(Rect rect, string caption, Color accent)
        {
            DuelInterface.Panel(rect, accent);
            if (rect.Contains(Event.current.mousePosition))
                DuelInterface.Rect(new Rect(rect.x + 1, rect.y + 1, rect.width - 2, rect.height - 2),
                    new Color(accent.r, accent.g, accent.b, .13f));
            return GUI.Button(rect, caption, normal);
        }

        internal void StartSpectator(DuelSpectatorSetup setup) => Enter(BloodMoon, setup);

        internal void OpenSettings()
        {
            if (checkingStartup || loading || DuelHotUpdate.Checking)
                return;
            settingsOpen = true;
            UpdateMenuState();
        }

        private void Enter(string scene, DuelSpectatorSetup? setup = null)
        {
            if (checkingStartup || loading || settingsOpen || DuelHotUpdate.Checking)
                return;
            spectatorEntry = setup;
            loading = true;
            UpdateMenuState();
            SceneManager.LoadSceneAsync(scene);
        }
    }
}
