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
            private static readonly TextAnchor Middle = TextAnchor.MiddleCenter;
            private static readonly TextAnchor Right = TextAnchor.MiddleRight;

            private void Home()
            {
                pageRoot.sizeDelta = new Vector2(1280f, 115f);
                Stretch(Draw(pageRoot, Figure.MenuFoot, default, Art.Ivory).rectTransform);
                var band = Node(pageRoot, "Record and readiness", new Rect(0, 0, 1280, 115));
                band.anchorMin = band.anchorMax = new Vector2(.5f, .5f);
                band.anchoredPosition = Vector2.zero;
                DuelRoundTotals s = DuelTelemetry.Totals;
                Label(band, "血月", new Rect(36, 61, 55, 48), 18, Blue, bold: true);
                Label(band, $"{s.Played} 局    {s.Wins} 胜    {s.Losses} 负    {s.Draws} 平",
                    new Rect(96, 61, 320, 48), 17, Art.Ivory);
                bool upload = DuelTelemetry.UploadEnabled;
                string rules = DuelMatchPreference.EqualDamage ? "对等" : "标准";
                Label(band, rules + "    /    " + DuelStyleMemory.Label(DuelStyleMemory.Selected),
                    new Rect(442, upload ? 61 : 64, 396, upload ? 24 : 43), 17, Art.Gold, Middle);
                if (upload)
                    Label(band, "内测记录局内操作与战术，含未完成对局", new Rect(420, 84, 440, 24), 14, Quiet, Middle);
                service = Label(band, "", new Rect(850, 62, 392, 25), 16, Quiet, Right, true);
                contents = Label(band, "", new Rect(850, 86, 392, 21), 14, Quiet, Right);
            }

            private void Loading()
            {
                bool firstStart = current == Page.Opening;
                const float x = 640f;
                float y = firstStart ? 396f : 294f;
                orbit = Draw(pageRoot, Figure.Orbit, new Rect(x - 53, y - 53, 106, 106), Blue);
                Copy(firstStart ? "准备对战" : n.entering, x - 240, y + 57, 480, 40, 25, Art.Ivory, Middle, true);
                loadingLine = Draw(pageRoot, Figure.Divide, new Rect(x - 117, y + 111, 234, 2), Blue);
                if (firstStart)
                {
                    contents = Copy("", x - 305, y + 120, 610, 28, 16, Art.Ivory, Middle);
                    service = Copy("", x - 305, y + 148, 610, 30, 16, Quiet, Middle);
                }
                else
                {
                    string tip = replayEntry.compare ? "两段原招从起手对齐，按左右键逐帧看落点" :
                        replayEntry.path != null ? "拖动时间轴，回看攻守交换的一瞬" :
                        spectatorEntry.HasValue ? "观察双方的出招节奏和应对" : "V  挑空      命中后按左键接空中连击";
                    Copy(tip, 280, y + 137, 720, 32, 18, Art.Gold, Middle);
                }
            }

            private void UpdateStatus()
            {
                if (service == null) return;
                string model = n.modelStatus;
                string content = DuelHotUpdate.Status ?? DuelUi.Text("loading.builtin", "内置内容");
            if (contents != null && content != lastContentStatus)
                {
                    contents.text = current == Page.Home && content.StartsWith("离线内容 ") ?
                        "使用本机对战内容" : content;
                    lastContentStatus = content;
                }
                if (model == lastModelStatus) return;
                lastModelStatus = model;
                service.color = n.modelReady ? Blue : n.modelFinished ? Art.Gold : Quiet;
                if (n.modelReady)
                    service.text = n.modelName + "   /   已就绪";
                else if (n.modelFinished)
                    service.text = model;
                else
                    service.text = "心魔   /   " + (model ?? "正在连接");
            }

            private void Header(float width, float height, string title, string sub, Color accent)
            {
                pageRoot.sizeDelta = new Vector2(width, height);
                Draw(pageRoot, Figure.MenuPage, new Rect(0, 0, width, height), accent);
                Copy(title, 41, 18, width - 168, 48, 31, Art.Ivory, bold: true);
                Copy(sub, 43, 67, width - 172, 26, 17, Quiet);
                orbit = Draw(pageRoot, Figure.Orbit, new Rect(width - 115, 10, 90, 90), accent);
                orbit.Form = 1;
                Rule(42, 111, width - 84, accent);
            }

            private void ReturnToTitle(float x, float y, float w) =>
                Button("Back", DuelUi.Text("menu.back", "返回"), new Rect(x, y, w, 49), Quiet, Back);
        }
    }
}
