using UnityEngine;
using UnityEngine.UI;
using static UnityEngine.Mathf;
using Figure = DemonsWithin.DuelHudArt.Figure;
using Art = DemonsWithin.DuelHudArt;

namespace DemonsWithin
{
    public sealed partial class DuelNavigation
    {
        private sealed partial class Foyer
        {
            private void Spectator()
            {
                Header(784, 560, DuelUi.Text("menu.spectator", "AI 对练"),
                    "血月场    /    观察双方怎样适应彼此的打法", Blue);
                var config = n.spectateSetup;
                Mode(0, DuelSpectatorMode.Local, "行为树互打");
                Mode(1, DuelSpectatorMode.Mixed, "模型  ×  行为树");
                Mode(2, DuelSpectatorMode.DualModel, "双模型对练");
                string style = DuelSpectatorSetup.StyleName(config.Style);
                string model = config.DebugThinking ? "Qwen3-0.6B" : n.modelName ?? "默认模型";
                DrawSide(true, Blue, 45);
                DrawSide(false, Red, 453);
                Copy("VS", 346, 202, 92, 67, 26, Art.Gold, Middle, true);
                Rule(42, 290, 700, Quiet, .02f);
                if (!config.DualModel)
                {
                    Copy("陪练打法", 46, 305, 146, 31, 17, Quiet);
                    for (int i = 0; i < 4; ++i)
                    {
                        var value = (DuelSparringStyle)i;
                        string key = "Style" + i;
                        Button(key, DuelSpectatorSetup.StyleName(value), new Rect(40 + i * 178, 344, 169, 43),
                            Art.Gold, () => { n.spectateSetup.Style = value; Refresh(key); }, value == config.Style, 18);
                    }
                }
                else
                {
                    Copy("推理顺序", 46, 305, 196, 31, 17, Quiet);
                    string order = config.SwapSides ? "右侧先开始，左侧" : "左侧先开始，右侧";
                    Copy(order + "晚 1.5 秒开始推理。", 46, 341, 667, 44, 20, Art.Gold);
                }
                Button("Swap", config.DualModel ? "交换推理顺序" : "交换双方位置", new Rect(40, 406, 206, 43),
                    Blue, () => { n.spectateSetup.SwapSides = !config.SwapSides; Refresh("Swap"); }, size: 17);
                if (config.Mode != DuelSpectatorMode.Local && LlmTacticsSettings.ThinkingDebugAvailable)
                    Button("Debug", config.DebugThinking ? "推理调试   /   开" : "推理调试   /   关", new Rect(251, 406, 219, 43),
                        Blue, () => { n.spectateSetup.DebugThinking = !config.DebugThinking; Refresh("Debug"); }, config.DebugThinking, 17);
                if (config.Mode != DuelSpectatorMode.Local)
                {
                    service = Copy("", 474, 403, 265, 43, 16, Quiet, Right);
                    contents = null;
                }
                ReturnToTitle(41, 482, 184);
                Button("Watch", "进入血月场观战", new Rect(450, 482, 293, 49), Red, () => n.StartSpectator(n.spectateSetup));

                void Mode(int index, DuelSpectatorMode mode, string label)
                {
                    string key = "Mode" + index;
                    var button = Button(key, label, new Rect(40 + index * 238, 135, 228, 45), Blue,
                        () =>
                        {
                            n.spectateSetup.Mode = mode;
                            if (mode == DuelSpectatorMode.Local) n.spectateSetup.DebugThinking = false;
                            Refresh(key);
                        }, config.Mode == mode);
                    if (config.Mode == mode && focusAfter == null) focus = button;
                }

                void DrawSide(bool left, Color ink, float x)
                {
                    bool modelSide = config.UsesModel(left);
                    string role = modelSide ? model : "行为树";
                    string shortName = left ? "左侧" : "右侧";
                    string plan = modelSide ? "局内学习" : left == config.SwapSides ? "陪练  /  " + style : "均衡打法";
                    Copy(shortName + "    /    " + role, x, 203, 286, 30, 18, ink, left ? TextAnchor.MiddleLeft : Right, true);
                    Copy(plan, x, 239, 286, 30, 19, Art.Ivory, left ? TextAnchor.MiddleLeft : Right);
                }
            }

            private void Replays()
            {
                bool demo = n.films.Count > 0 && n.films[0].demo;
                float extra = n.films.Count > 0 ? 87f * (DuelFilm.Limit - Min(n.films.Count, DuelFilm.Limit)) : 0;
                Header(824, 508 - extra, "对局回放", demo ? "示范录像    /    拖动时间轴，观察心魔的模仿与应对" :
                    "我的对局    /    本机保留最近三场，较长对局只保留末段", Art.Gold);
                if (n.films.Count == 0)
                {
                    Copy("还没有录像", 41, 181, 742, 42, 24, Art.Ivory, Middle, true);
                    Copy("血月对战和 AI 对练在结算或从暂停菜单离场后保存。", 41, 230, 742, 36, 18, Quiet, Middle);
                    Button("New", "开始 AI 对练", new Rect(294, 293, 236, 51), Blue, () =>
                    {
                        n.films = n.otherFilms = null;
                        n.OpenSpectator();
                    });
                }
                else
                {
                    for (int i = 0; i < n.films.Count && i < DuelFilm.Limit; i++)
                    {
                        var film = n.films[i];
                        float y = 130 + 87 * i;
                        Color ink = film.bots ? Blue : Red;
                        Copy("0" + (i + 1), 43, y, 51, 62, 23, ink, bold: true);
                        Copy(film.demo ? film.DemoTitle : film.bots ? "AI 对练" : "血月对战", 103, y, 145, 62, 21, Art.Ivory, bold: true);
                        Copy(film.demo ? film.bots ? "AI 对练" : "血月对战" : film.date.ToString("MM/dd   HH:mm:ss"),
                            245, y, 167, 62, 17, Quiet);
                        Copy((film.clipped ? "末段  " : "") + DuelFilm.Clock(film.duration), 427, y, 117, 62, 18, Art.Ivory);
                        if (film.EchoDemo)
                            Button("Echo", "同招对照", new Rect(526, y + 9, 120, 44), Blue, () => n.PlayFilm(film.path, true));
                        else
                            Copy(film.demo ? "片段" : film.Result, 550, y, 87, 62, 18, Art.Gold);
                        Button("Watch" + i, "播放", new Rect(658, y + 9, 123, 44), ink, () => n.PlayFilm(film.path));
                        Rule(42, y + 75, 740, ink, .04f);
                    }
                    if (n.otherFilms is { Count: > 0 })
                        Button("Switch", n.otherFilms[0].demo ? "示范录像" : "我的对局", new Rect(550, 427 - extra, 232, 49),
                            Blue, () => { (n.films, n.otherFilms) = (n.otherFilms, n.films); Refresh("Switch"); });
                }
                ReturnToTitle(41, 427 - extra, 182);
            }
        }
    }
}
