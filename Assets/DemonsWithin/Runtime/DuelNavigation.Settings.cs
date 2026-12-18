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
            private Text displayMode;
            private bool fullScreen;

            private void Memory()
            {
                Header(752, 657, "设置", "心魔记忆    /    仅在血月对战中生效，保存在本机", Blue);
                // Layout overrides use the original 960x540 design grid.
                var setting = profile?.Panel("menu.settings");
                if (setting != null)
                {
                    float w = setting.width > 0 ? Clamp(setting.width / 492f, .75f, 1.54f) : 1;
                    float h = setting.height > 0 ? Clamp(setting.height / 357f, .75f, 1.05f) : 1;
                    pageRoot.localScale = new Vector3(w, h, 1f);
                    float dx = 640f - 376f * w, dy = 360f - 328.5f * h;
                    pageRoot.anchoredPosition += new Vector2(Clamp(setting.offsetX * 4f/3f, -dx, dx),
                        Clamp(-setting.offsetY * 4f/3f, -dy, dy));
                }
                for (int i = 0; i < 4; i++)
                {
                    int slot = i;
                    string key = "Memory" + i;
                    var choice = Button(key, DuelStyleMemory.Label(i), new Rect(41 + 169 * i, 135, 162, 46),
                        Blue, () => { quitting = false; n.SelectMemory(slot); Refresh(key); }, n.memorySlot == i);
                    if (n.memorySlot == i && focusAfter == null) focus = choice;
                }
                Copy(n.memorySummary, 45, 189, 659, 32, 19, Art.Gold);
                if (n.memorySlot == 0)
                    Copy("选一份记忆，让心魔在下次交手时记得你常用的招式。", 45, 228, 659, 41, 17, Quiet);
                else if (n.confirmForget)
                {
                    Copy("清空后无法恢复", 45, 228, 215, 41, 17, Red);
                    Button("Cancel", "保留", new Rect(327, 228, 149, 41), Quiet,
                        () => { n.confirmForget = false; Refresh("Forget"); });
                    Button("Erase", "确认清空" + DuelStyleMemory.Label(n.memorySlot), new Rect(482, 228, 229, 41),
                        Red, () => { n.ClearMemory(); Refresh("Forget"); }, size: 17);
                }
                else
                {
                    Copy("起手三次后保存偏好，每局重新观察步法。", 45, 228, 465, 41, 17, Quiet);
                    Button("Forget", "清空这份记忆", new Rect(519, 228, 192, 41), Red,
                        () => { quitting = false; n.confirmForget = true; Refresh("Cancel"); }, size: 17);
                }
                Rule(42, 292, 668, Quiet, .02f);
                Volume(0, "总音量", 324, AudioListener.volume);
                Volume(1, "配乐", 369, DuelAudioSettings.Music);
                Volume(2, "音效", 414, DuelAudioSettings.Effects);
                fullScreen = Screen.fullScreen;
                displayMode = Copy("", 507, 336, 203, 32, 17, Quiet, Middle);
                SetDisplayText();
                Button("Display", "切换显示模式", new Rect(507, 375, 204, 44), Blue,
                    () => { Screen.fullScreen = !Screen.fullScreen; n.menuSound?.Select(); }, size: 17);
                Rule(42, 468, 668, Quiet, .02f);
                bool equal = DuelMatchPreference.EqualDamage;
                float boost = DuelHotUpdate.Rules.PlayerMultiplier;
                Copy("血月对战", 45, 480, 130, 31, 18, Art.Ivory, bold: true);
                Copy(equal ? "同一招伤害相同，心魔反应速度不变。" :
                    $"玩家伤害 × {boost:0.##}    心魔伤害 × 1", 45, 513, 368, 26, 16, Quiet);
                Button("Standard", "标准", new Rect(422, 487, 137, 44), Blue, () => SetRule(false), !equal);
                Button("Equal", "对等", new Rect(566, 487, 145, 44), Art.Gold, () => SetRule(true), equal);
                Rule(42, 554, 668, Quiet, .02f);
                if (quitting)
                {
                    Copy("确定退出游戏？", 46, 577, 213, 49, 20, Art.Ivory);
                    Button("Stay", "取消", new Rect(270, 577, 178, 49), Quiet, () => { quitting = false; Refresh("Quit"); });
                    Button("Exit", "确认退出", new Rect(453, 577, 258, 49), Red,
                        () => { PlayerPrefs.Save(); Application.Quit(); });
                }
                else
                {
                    ReturnToTitle(41, 577, 198);
#if !UNITY_WEBGL || UNITY_EDITOR
                    Button("Quit", DuelUi.Text("menu.exit", "退出游戏"), new Rect(482, 577, 229, 49), Red,
                        () => { n.confirmForget = false; quitting = true; Refresh("Stay"); });
#endif
                }
                void SetRule(bool value)
                {
                    n.confirmForget = quitting = false;
                    DuelMatchPreference.EqualDamage = value;
                    Refresh(value ? "Equal" : "Standard");
                }
            }

            private void SetDisplayText()
            {
                fullScreen = Screen.fullScreen;
                displayMode.text = fullScreen ? "当前   /   全屏" : "当前   /   窗口";
            }

            private void Volume(int channel, string name, float y, float level)
            {
                Copy(name, 45, y, 86, 34, 18, Art.Ivory);
                var scale = Copy(Percent(level), 398, y, 63, 34, 17, Blue, Right);
                var area = Node(pageRoot, name, new Rect(138, y, 255, 34));
                var hit = area.gameObject.AddComponent<Image>();
                hit.color = Color.clear;
                var track = Node(area, "Bar", new Rect(8, 15, 239, 4));
                track.gameObject.AddComponent<Image>().color = new Color(.18f, .22f, .32f);
                var fill = Node(track, "Value", default);
                Stretch(fill);
                fill.gameObject.AddComponent<Image>().color = Blue;
                var rail = Node(area, "Rail", new Rect(8, 8, 239, 18));
                var handle = Node(rail, "Handle", default);
                Stretch(handle);
                handle.sizeDelta = new Vector2(10, 0);
                var grip = handle.gameObject.AddComponent<Image>();
                grip.color = Art.Ivory;
                var slider = area.gameObject.AddComponent<Slider>();
                slider.targetGraphic = grip;
                slider.fillRect = fill;
                slider.handleRect = handle;
                var colors = slider.colors;
                colors.selectedColor = colors.highlightedColor = Blue;
                colors.pressedColor = Art.Gold;
                slider.colors = colors;
                slider.SetValueWithoutNotify(level);
                slider.onValueChanged.AddListener(amount =>
                {
                    DuelAudioSettings.SetLevel(channel, amount);
                    scale.text = Percent(amount);
                });
                static string Percent(float v) => RoundToInt(v * 100f) + "%";
            }
        }
    }
}
