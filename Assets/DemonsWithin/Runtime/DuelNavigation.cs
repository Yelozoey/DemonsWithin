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

        internal static Font HudFont()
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
            return font;
        }

        internal static GUIStyle Text(int size, Color color, TextAnchor alignment, bool bold = false)
        {
            HudFont();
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

    public sealed partial class DuelNavigation : MonoBehaviour
    {
        private DuelSound menuSound;
        private const string BloodMoon = "OlympianSkyArenaDuskPolished";
        private static bool trainingEntryPending, startupCompleted;
        private static DuelSpectatorSetup? spectatorEntry;
        private static (string path, bool compare) replayEntry;
        private System.Collections.Generic.List<DuelFilm.Entry> films;
        private System.Collections.Generic.List<DuelFilm.Entry> otherFilms;
        private GUIStyle replayLabel;
        [SerializeField] private bool trainingEntry;
        [SerializeField] private Texture2D backdrop;
        [SerializeField] private Texture2D artwork;
        [SerializeField] private MainMenuView menuView;
        private GUIStyle normal, footer, loadingLine;
        private DuelUiProfile menuProfile;
        private bool loading, settingsOpen, spectateOpen, checkingStartup, modelFinished;
        private DuelSpectatorSetup spectateSetup;
        private string runtimeStatus, modelStatus, startupNotice;
        private Foyer foyer;
        private bool modelReady;
        private string modelName;
        private string entering;
        private int memorySlot;
        private bool confirmForget;
        private string memorySummary;

#if UNITY_WEBGL && !UNITY_EDITOR
        // The Unity startup script mounts IDBFS before the first scene, so retain its JS library symbol.
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void DuelWebLinkIndexedDb();
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetEntry()
        {
            trainingEntryPending = startupCompleted = false;
            replayEntry = default;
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
            replayEntry = default;
            trainingEntryPending = false;
            spectatorEntry = null;
            SceneManager.LoadScene("MainMenu");
        }

        internal static bool ReplayLastFight(string path, bool compare)
        {
            trainingEntryPending = false;
            spectatorEntry = null;
            replayEntry = (path, compare);
            try
            {
                if (SceneManager.LoadSceneAsync(BloodMoon) != null) return true;
            }
            catch (Exception e) { Debug.LogWarning("Could not enter replay: " + e.Message); }
            replayEntry = default;
            return false;
        }

        internal static (string path, bool compare) ConsumeReplayEntry(Scene scene)
        {
            if (scene.name != BloodMoon) return default;
            var entry = replayEntry;
            replayEntry = default;
            return entry;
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
            {
                menuView.Bind(this);
                foyer = new Foyer(this, menuView);
            }
            else if (artwork == null)
                artwork = Resources.Load<Texture2D>("MainMenuInterface");
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            menuSound = DuelSound.Create(gameObject);
            checkingStartup = !startupCompleted;
            DuelTelemetry.EnsureUploader();
            DuelHotUpdate.Begin();
            runtimeStatus = DuelUi.Text("loading.prepare", "准备连接");
            modelStatus = DuelUi.Text("loading.wait_service", "等待服务");
            StartCoroutine(PrepareModel());
            UpdateMenuState();
            if (checkingStartup)
                StartCoroutine(LoadStartup());
        }

        private IEnumerator LoadStartup()
        {
            // Signed content must be settled before the first match. The planner
            // can inherit the pending model warmup when the player enters early.
            float earliestEnd = Time.realtimeSinceStartup + .45f;
#if UNITY_STANDALONE_WIN && ENABLE_MONO && !UNITY_EDITOR
            StartCoroutine(DuelCombatWarmup.Prepare());
#endif
            while (DuelHotUpdate.Checking || Time.realtimeSinceStartup < earliestEnd)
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
                runtimeStatus = settings.OnDevice ? "设备模型未就绪" : DuelUi.Text("loading.config_error", "配置不可用");
                FinishModel(DuelUi.Text("loading.local_fallback", "对战将使用本地行为树"));
                yield break;
            }
            modelName = settings.model;
            if (settings.MoveBackend is { } backend)
            {
                // Keep GPU headroom for real-time Qwen when playing from the bundle.
                if (QualitySettings.vSyncCount == 0 && Application.targetFrameRate < 0)
                    Application.targetFrameRate = 60;
                if (backend.Prepare(settings))
                {
                    runtimeStatus = settings.OnDevice ? "设备端推理" : "本机直连";
                    modelStatus = "正在预热 " + settings.model;
                    while (backend.Warming) yield return null;
                    if (backend.Ready)
                    {
#if UNITY_EDITOR_WIN
                        runtimeStatus = "本机直连 · " + DuelNativeInference.EditorBadge;
#endif
                        FinishModel(settings.model + " 已就绪", true);
                        yield break;
                    }
                }
                if (settings.LocalMovePort == 0)
                {
                    runtimeStatus = "设备模型未就绪";
                    FinishModel(DuelUi.Text("loading.local_fallback", "对战将使用本地行为树"));
                    yield break;
                }
            }
            if (settings.UsesWebGateway)
            {
                runtimeStatus = DuelUi.Text("loading.connecting", "正在连接");
                using var status = UnityWebRequest.Get(new Uri(new Uri(settings.endpoint), "/api/duel/status"));
                status.timeout = 3;
                yield return status.SendWebRequest();
                bool connected = status.result == UnityWebRequest.Result.Success;
                runtimeStatus = connected ? "已连接内网服务" : "内网模型未就绪";
                FinishModel(connected ? settings.model : "对战将使用本地行为树", connected);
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
            float end = Time.realtimeSinceStartup + 4f;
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
                bool warm = LlmTacticsRequest.WarmedRecently(settings);
                FinishModel(warm ? settings.model + " 已就绪" : "对战时确认模型状态", warm);
                yield break;
            }
            // The planner continues the shared warmup when the player enters the arena.
            float menuDeadline = Time.realtimeSinceStartup + 5f;
            while (LlmTacticsRequest.IsSharedWarmup(request) && !request.isDone)
            {
                if (Time.realtimeSinceStartup >= menuDeadline)
                    modelStatus = DuelUi.Text("loading.model_in_background", "模型在后台继续加载");
                yield return null;
            }
            if (!LlmTacticsRequest.IsSharedWarmup(request))
            {
                bool warm = LlmTacticsRequest.WarmedRecently(settings);
                FinishModel(warm ? settings.model + " 已就绪" : "对战时确认模型状态", warm);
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
            modelReady = loaded;
            modelFinished = true;
        }

        private void Update()
        {
            menuSound?.Advance(checkingStartup, loading);
            if (foyer != null)
                foyer.Input();
            else if (films != null && !loading && UnityEngine.InputSystem.Keyboard.current?.escapeKey.wasPressedThisFrame == true)
                films = null;
            UpdateMenuState();
        }

        private void UpdateMenuState()
        {
            if (menuView != null)
                menuView.SetMenuState(!checkingStartup && !loading && !settingsOpen && !spectateOpen && films == null,
                    !checkingStartup && !loading && !DuelHotUpdate.Checking, !loading && !settingsOpen && !spectateOpen && films == null);
            foyer?.Update();
        }

        private void OnGUI()
        {
            if (trainingEntry || foyer != null)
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
            else if (films != null)
                DrawReplayList();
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
            if (menuView == null && !settingsOpen && !spectateOpen && films == null && !DuelHotUpdate.Checking)
            {
                if (SpectatorButton(new Rect(320, 433, 150, 30), "AI 对练", DuelInterface.Cyan)) OpenSpectator();
                if (SpectatorButton(new Rect(490, 433, 150, 30), "对局回放", DuelInterface.Cyan)) OpenReplays();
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
            var box = new Rect(234, 91, 492, 357);
            using var layout = new DuelUi.Layout("menu.settings", box, 960, 540);
            DuelInterface.Panel(box, DuelInterface.Coral);
            GUI.Label(new Rect(252, 107, 456, 28), "心 魔 记 忆", normal);
            GUI.Label(new Rect(252, 137, 456, 20), "仅血月对战  ·  独立保存在本机  ·  选择后自动生效", footer);
            for (int i = 0; i <= 3; i++)
            {
                bool current = memorySlot == i;
                var rect = new Rect(258 + i * 113, 170, 105, 34);
                if (SpectatorButton(rect, DuelStyleMemory.Label(i), current ? DuelInterface.Cyan : DuelInterface.Muted))
                    SelectMemory(i);
                if (current) DuelInterface.Rect(new Rect(rect.x, rect.yMax-3, rect.width, 3), DuelInterface.Cyan);
            }
            GUI.Label(new Rect(249, 215, 462, 26), memorySummary, normal);
            if (memorySlot == 0)
                GUI.Label(new Rect(248, 248, 464, 22), "选择一份记忆，让心魔带着你的招式偏好进入下一局。", footer);
            else if (confirmForget)
            {
                if (SpectatorButton(new Rect(301, 247, 173, 30), "确认清空" + DuelStyleMemory.Label(memorySlot), DuelInterface.Coral))
                    ClearMemory();
                if (SpectatorButton(new Rect(486, 247, 173, 30), "取消", DuelInterface.Muted)) confirmForget = false;
            }
            else if (SpectatorButton(new Rect(395, 247, 170, 30), "清空这份记忆", DuelInterface.Coral))
                confirmForget = true;
            DuelInterface.Rect(new Rect(258, 292, 444, 1), DuelInterface.Muted);
            DuelAudioSettings.Draw(new Rect(254, 298, 262, 24), normal, 26f);
            if (SpectatorButton(new Rect(544, 303, 158, 31), Screen.fullScreen ? DuelUi.Text("menu.windowed", "切换到窗口") : DuelUi.Text("menu.fullscreen", "切换到全屏"), DuelInterface.Muted))
                Screen.fullScreen = !Screen.fullScreen;
            GUI.Label(new Rect(524, 337, 194, 40), "每局起手三次后存档\n滑步每局重新观察", footer);
            if (SpectatorButton(new Rect(258, 385, 214, 36), DuelUi.Text("menu.back", "返回"), DuelInterface.Cyan))
                CloseSettings();
            if (SpectatorButton(new Rect(486, 385, 216, 36), DuelUi.Text("menu.exit", "退出游戏"), DuelInterface.Coral))
                Application.Quit();
        }

        private void CloseSettings()
        {
            menuSound?.Select();
            PlayerPrefs.Save();
            settingsOpen = false;
            UpdateMenuState();
        }

        private void SelectMemory(int slot)
        {
            if (DuelStyleMemory.Select(slot)) RefreshMemory();
            else memorySummary = "选档失败，请检查本机存储空间";
        }

        private void ClearMemory()
        {
            if (!confirmForget || memorySlot == 0) return;
            if (DuelStyleMemory.Clear(memorySlot)) RefreshMemory();
            else memorySummary = "清空失败，请检查本机存储空间";
        }

        private void RefreshMemory()
        {
            confirmForget = false;
            memorySlot = DuelStyleMemory.Selected;
            var profile = DuelStyleMemory.Load(memorySlot);
            string name = DuelStyleMemory.Label(memorySlot);
            if (memorySlot == 0) memorySummary = "仅本局学习，重开后从头观察";
            else if (profile == null) memorySummary = name + "  ·  无法读取，已暂停写入";
            else if (profile.rounds == 0) memorySummary = name + "  ·  尚未交手";
            else
            {
                var best = profile.Best(out _);
                string preference = best == null ? "还在观察" : "常用" + DuelArena.Tactic(best.kind);
                memorySummary = $"{name}  ·  已记住 {profile.rounds} 局  ·  {preference}";
            }
        }

        internal void StartFight() => Enter(BloodMoon);

        internal void StartTraining() => Enter("TrainingArena");

        internal void OpenSpectator()
        {
            menuSound?.Select();
            spectateOpen = true;
            UpdateMenuState();
        }

        internal void OpenReplays()
        {
            menuSound?.Select();
            films = DuelFilm.ListFilms();
            otherFilms = DuelFilm.ListFilms(demosOnly: true);
            if (films.Count == 0) (films, otherFilms) = (otherFilms, films);
            UpdateMenuState();
        }

        private void DrawReplayList()
        {
            replayLabel ??= DuelInterface.Text(13, DuelInterface.Ivory, TextAnchor.MiddleLeft);
            DuelInterface.Panel(new Rect(202, 114, 556, 316), DuelInterface.Cyan);
            GUI.Label(new Rect(222, 125, 516, 28), "对 局 回 放", normal);
            GUI.Label(new Rect(222, 154, 516, 20), "本机自动保留最近三场   ·   较长对局只保留末段", footer);
            if (films.Count == 0)
            {
                GUI.Label(new Rect(224, 216, 512, 26), "还没有录像", normal);
                GUI.Label(new Rect(224, 247, 512, 28), "开始血月对战或 AI 对练，结算后或从暂停菜单返回即可观看。", footer);
                if (SpectatorButton(new Rect(390, 290, 180, 34), "开始 AI 对练", DuelInterface.Cyan))
                {
                    films = null;
                    OpenSpectator();
                }
            }
            else for (int i = 0; i < films.Count && i < DuelFilm.Limit; i++)
            {
                var film = films[i];
                float y = 186 + i * 58;
                var row = new Rect(222, y, 516, 50);
                DuelInterface.Rect(row, new Color(.18f,.22f,.29f,.74f));
                DuelInterface.Rect(new Rect(row.x, y, 3, 50), film.bots ? DuelInterface.Cyan : DuelInterface.Coral);
                GUI.Label(new Rect(238,y,96,50), film.bots ? "AI 对练" : "血月对战", replayLabel);
                string demo = "示范 · " + film.DemoTitle;
                GUI.Label(new Rect(320,y,156,50), film.demo ? demo : film.date.ToString("MM/dd    HH:mm:ss"), replayLabel);
                GUI.Label(new Rect(460,y,95,50), (film.clipped ? "末段 " : "") + DuelFilm.Clock(film.duration), replayLabel);
                GUI.Label(new Rect(556,y,70,50), film.Result, replayLabel);
                if (SpectatorButton(new Rect(638,y+8,88,34), "播放", DuelInterface.Cyan))
                    PlayFilm(film.path);
            }
            bool canSwitch = otherFilms is { Count: > 0 };
            if (canSwitch && SpectatorButton(new Rect(312,375,152,34),
                otherFilms[0].demo ? "示范录像" : "我的对局", DuelInterface.Cyan))
                (films, otherFilms) = (otherFilms, films);
            if (SpectatorButton(new Rect(canSwitch ? 496 : 408,375,144,34), "返回", DuelInterface.Border))
            {
                films = null;
                otherFilms = null;
                UpdateMenuState();
            }
        }

        internal void PlayFilm(string path, bool compare = false) => Enter(BloodMoon, replay: path, compare: compare);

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
            RefreshMemory();
            settingsOpen = true;
            menuSound?.Select();
            UpdateMenuState();
        }

        private void Enter(string scene, DuelSpectatorSetup? setup = null, string replay = null, bool compare = false)
        {
            if (checkingStartup || loading || settingsOpen || DuelHotUpdate.Checking)
                return;
            spectatorEntry = setup;
            replayEntry = (replay, compare);
            entering = scene == "TrainingArena" ? "进入训练场" : replay != null ?
                "读取对局回放" : setup.HasValue ? "准备观战" : "进入血月场";
            menuSound?.Select(true);
            loading = true;
            UpdateMenuState();
            StartCoroutine(TransitionTo(scene));
        }

        private IEnumerator TransitionTo(string scene)
        {
            var next = SceneManager.LoadSceneAsync(scene);
            if (next == null) yield break;
            next.allowSceneActivation = false;
            float opened = Time.realtimeSinceStartup;
            while (foyer != null && Time.realtimeSinceStartup - opened < .26f) yield return null;
            while (scene == BloodMoon && !spectatorEntry.HasValue && replayEntry.Item1 == null &&
                DuelNativeInference.Warming && Time.realtimeSinceStartup - opened < 30f)
            {
                entering = "正在预热心魔";
                yield return null;
            }
            next.allowSceneActivation = true;
        }
    }
}
