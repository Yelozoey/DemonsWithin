using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace DemonsWithin.Editor
{
    public sealed class LlmTacticsWindow : EditorWindow
    {
        private LlmTacticsSettings settings;
        private LlmTacticsRequest test;
        private double testStarted;
        private string status;
        private MessageType statusType;
        private Vector2 scroll;
#if UNITY_EDITOR_WIN
        private DuelEditorInference trial;
        private string[] choices, labels;
        private int selected;

        private void RefreshChoices()
        {
            trial = DuelEditorInference.Load();
            choices = DuelEditorInference.Choices();
            labels = (string[])choices.Clone();
            labels[0] = "原连接";
            labels[1] = "本机 · 原始权重";
            selected = Math.Max(0, Array.IndexOf(choices, trial?.choice));
        }

        private void DrawWeights()
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("编辑器对战 · 逐招推理", EditorStyles.boldLabel);
            bool supported = DuelEditorInference.Supported(settings);
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    selected = EditorGUILayout.Popup("下次播放", selected, labels);
                    if (GUILayout.Button("刷新", GUILayout.Width(60))) RefreshChoices();
                }
                using (new EditorGUI.DisabledScope(trial == null ||
                    selected != 0 && (!trial.Available || !supported)))
                {
                    if (GUILayout.Button("只保存编辑器权重选择"))
                    {
                        try
                        {
                            trial.Select(choices[selected]);
                            SetStatus("已保存权重选择，下一次播放生效。", MessageType.Info);
                        }
                        catch (Exception e)
                        {
                            RefreshChoices();
                            SetStatus("权重选择未保存。 " + e.Message, MessageType.Error);
                        }
                    }
                }
            }
            if (trial?.Available != true)
                EditorGUILayout.HelpBox("未配置本机推理。可用 Tools/Set-DuelEditorInference.ps1 指定本机模型目录和推理程序。", MessageType.Info);
            else if (!supported)
                EditorGUILayout.HelpBox("逐招模式仅用于本机 127.0.0.1 上的 qwen2.5:1.5b，需启用 JSON 并留空密钥。", MessageType.Warning);
            else if (!string.IsNullOrEmpty(trial.choice) && Array.IndexOf(choices, trial.choice) < 0)
                EditorGUILayout.HelpBox("所选训练记录已丢失，本机推理将回退到原权重。", MessageType.Warning);
            else
                EditorGUILayout.HelpBox("仅用于本项目播放模式中的玩家对战。下方连接测试只检查 HTTP 接口。", MessageType.None);
            EditorGUILayout.LabelField("已保存", string.IsNullOrEmpty(trial?.choice) ? "原连接" :
                trial.choice == DuelEditorInference.Original ? "本机 · 原始权重" : trial.choice);
            if (EditorApplication.isPlaying)
                EditorGUILayout.LabelField("实际推理", DuelEditorInference.Live);
            using (new EditorGUI.DisabledScope(!File.Exists(trial?.LatestReport)))
            {
                if (GUILayout.Button("在文件夹中查看最近一局复盘"))
                    EditorUtility.RevealInFinder(trial.LatestReport);
            }
        }
#endif

        [MenuItem("Tools/Demons Within/LLM 战术")]
        public static void Open()
        {
            var window = GetWindow<LlmTacticsWindow>("LLM 战术");
            window.minSize = new Vector2(460, 490);
        }

        private void OnEnable()
        {
            settings = LlmTacticsSettings.Load(out string error);
#if UNITY_EDITOR_WIN
            RefreshChoices();
#endif
            if (error != null)
                SetStatus(error, MessageType.Error);
        }

        private void OnDisable() => CloseTest();

        private void OnInspectorUpdate()
        {
            if (EditorApplication.isPlaying) Repaint();
        }

        private void OnGUI()
        {
            using var view = new EditorGUILayout.ScrollViewScope(scroll);
            scroll = view.scrollPosition;
            EditorGUILayout.LabelField("心魔 · LLM 战术连接", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("玩家对战默认启用模型。按 F2 可切换到行为树。保存连接后重新进入对局或切换模式以载入新配置。",
                MessageType.Info);
            settings.endpoint = EditorGUILayout.TextField("请求地址", settings.endpoint);
            settings.model = EditorGUILayout.TextField("模型名称", settings.model);
            settings.apiKeyEnvironment = EditorGUILayout.TextField("密钥环境变量名", settings.apiKeyEnvironment);
            settings.jsonMode = EditorGUILayout.Toggle("启用 JSON 模式", settings.jsonMode);
            settings.prewarmOllama = EditorGUILayout.Toggle("预热本机 Ollama", settings.prewarmOllama);
            settings.timeoutSeconds = EditorGUILayout.Slider("请求超时（秒）", settings.Timeout, 0.5f, 20f);
            EditorGUILayout.LabelField("观察与策略窗口", $"{LlmTacticsPlanner.WindowSeconds:0} 秒");
            EditorGUILayout.HelpBox("本地 HTTP 服务可使用 127.0.0.1。使用云服务时填写 HTTPS 地址，变量栏只填名称。",
                MessageType.None);

#if UNITY_EDITOR_WIN
            DrawWeights();
            EditorGUILayout.Space(8);
#endif
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("保存连接设置"))
                    Save();
                if (test == null && GUILayout.Button("测试 HTTP 连接"))
                    StartTest();
                else if (test != null && GUILayout.Button("取消测试"))
                {
                    CloseTest();
                    SetStatus("已取消", MessageType.Info);
                }
            }

            if (!string.IsNullOrEmpty(status))
                EditorGUILayout.HelpBox(status, statusType);
        }

        private void Save()
        {
            try
            {
                settings.Save();
                SetStatus("已保存到本机", MessageType.Info);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                SetStatus("无法写入本机配置", MessageType.Error);
            }
        }

        private void StartTest()
        {
            testStarted = EditorApplication.timeSinceStartup;
            test = LlmTacticsRequest.Start(settings, "Return exactly this JSON object: {\"ok\":true}.",
                "Test the connection using JSON.", testStarted, out string error);
            SetStatus(test != null ? "正在测试…" : error, test != null ? MessageType.Info : MessageType.Error);
        }

        private void Update()
        {
            double now = EditorApplication.timeSinceStartup;
            if (test == null || !test.Poll(now, out _, out string error))
                return;

            CloseTest();
            SetStatus(error ?? $"模型返回了响应 · {(now - testStarted) * 1000:0} ms",
                error == null ? MessageType.Info : MessageType.Error);
        }

        private void CloseTest()
        {
            test?.Dispose();
            test = null;
        }

        private void SetStatus(string message, MessageType type)
        {
            status = message;
            statusType = type;
            Repaint();
        }
    }
}
