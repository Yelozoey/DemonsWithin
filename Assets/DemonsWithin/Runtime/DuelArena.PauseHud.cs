using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private bool paused, leavingPause;
        private int pauseInputFrame = -1;
        private float timeScaleBeforePause;
        private CursorLockMode cursorBeforePause;
        private bool cursorWasVisible;
        private GUIStyle pauseTitle, pauseButton, controlKey, controlAction, roundSummary;

        private void BeginPause()
        {
            CloseCameraSettings();
            if (lucyPanel != null && lucyPanel.IsOpen)
                lucyPanel.Toggle();

            paused = true;
            effects?.Sound?.Select();
            leavingPause = false;
            pauseInputFrame = Time.frameCount;
            timeScaleBeforePause = Time.timeScale;
            cursorBeforePause = Cursor.lockState;
            cursorWasVisible = Cursor.visible;
            Time.timeScale = 0f;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            if (!comboTraining)
                opponent.Tactics.CancelPendingRequest("Game paused", combatStep);
            if (IsSpectating)
                leftOpponent.Tactics.CancelPendingRequest("Game paused", combatStep);
        }

        private void EndPause(bool restoreInput)
        {
            if (!paused)
                return;

            paused = false;
            PlayerPrefs.Save();
            pauseInputFrame = Time.frameCount;
            Time.timeScale = timeScaleBeforePause;
            if (!restoreInput)
                return;
            effects?.Sound?.Select();

            Cursor.lockState = cursorBeforePause;
            Cursor.visible = cursorWasVisible;
            if (IsSpectating)
                return;
            var previousMove = movement;
            bool previousGuard = guard, previousSprint = sprintHeld;
            bool previousWalk = walkHeld;
            ReadHeldInputs();
            if (!Finished && !lucyDemo)
            {
                if (movement != previousMove)
                    recording.RecordInput(combatStep, "Move", movement == Vector2.zero ? "Canceled" : "Performed", movement);
                RecordChange("Guard", previousGuard, guard);
                RecordChange("Sprint", previousSprint, sprintHeld);
                RecordChange("Walk", previousWalk, walkHeld);
            }

            void RecordChange(string action, bool before, bool after)
            {
                if (before != after)
                    recording.RecordInput(combatStep, action, after ? "Performed" : "Canceled");
            }
        }

        private void ReadHeldInputs()
        {
            movement = input["Move"].ReadValue<Vector2>();
            guard = !cameraSettingsOpen && !player.IsAirborne && input["Guard"].IsPressed();
            sprintHeld = (input.FindAction("Sprint") ?? input.FindAction("Run"))?.IsPressed() == true;
            walkHeld = input.FindAction("Walk")?.IsPressed() == true;
        }

        private void DrawPauseMenu()
        {
            pauseTitle ??= DuelInterface.Text(24, DuelInterface.Ivory, TextAnchor.MiddleCenter, true);
            pauseButton ??= DuelInterface.Text(15, DuelInterface.Ivory, TextAnchor.MiddleCenter, true);
            int prevDepth = GUI.depth;
            GUI.depth = -100;
            Fill(new Rect(0, 0, Screen.width, Screen.height), DuelUi.Color("pause.shade", new Color(.024f, .028f, .048f, .68f)));
            float width = Mathf.Min(300f, Screen.width - 24f);
            const float height = 288f;
            var panel = new Rect((Screen.width - width) * .5f, (Screen.height - height) * .5f, width, height);
            using var layout = new DuelUi.Layout("combat.pause", panel);
            DuelInterface.Panel(panel, DuelInterface.Coral, true);
            GUI.Label(new Rect(panel.x, panel.y + 14f, width, 36f), DuelUi.Text("pause.title", "暂停"), pauseTitle);
            DuelAudioSettings.Draw(new Rect(panel.x+24f, panel.y+62f, width-48f, 28f), pauseButton);
            var continueRect = new Rect(panel.x + 24f, panel.y + 171f, width - 48f, 38f);
            var menuRect = new Rect(continueRect.x, panel.y + 221f, continueRect.width, 38f);
            if (!quitPending && !leavingPause && PauseButton(continueRect, DuelUi.Text("pause.continue", "继续"), DuelInterface.Cyan))
                EndPause(restoreInput: true);
            if (paused && !quitPending && !leavingPause && PauseButton(menuRect, DuelUi.Text("pause.menu", "返回主菜单"), DuelInterface.Coral))
                LeavePausedRound();
            GUI.depth = prevDepth;
        }

        private void LeavePausedRound()
        {
            leavingPause = true;
            SaveStyle();
            RecordUnfinishedRound("menu");
            DuelNavigation.OpenMenu();
        }

        private bool PauseButton(Rect rect, string text, Color accent)
        {
            DuelInterface.Panel(rect, accent);
            if (rect.Contains(Event.current.mousePosition))
                Fill(new Rect(rect.x + 1f, rect.y + 1f, rect.width - 2f, rect.height - 2f),
                    new Color(accent.r, accent.g, accent.b, .12f));
            return GUI.Button(rect, text, pauseButton);
        }

        private void DrawControlHints()
        {
            if (cameraSettingsOpen || !DuelUi.Visible("combat.controls"))
                return;
            if (controlKey == null)
            {
                controlKey = DuelInterface.Text(12, DuelInterface.Ivory, TextAnchor.MiddleCenter, true);
                controlKey.wordWrap = false;
                controlKey.clipping = TextClipping.Clip;
                controlAction = DuelInterface.Text(12, DuelInterface.Ivory, TextAnchor.MiddleLeft);
                controlAction.wordWrap = false;
                controlAction.clipping = TextClipping.Clip;
            }
            roundSummary ??= DuelInterface.Text(15, DuelInterface.Ivory, TextAnchor.MiddleLeft, true);
            float scale = DuelHudSkin.Scale;
            float width = Mathf.Min(502f * scale, Screen.width - 32f);
            if (width < 224f)
                return;
            float row = Mathf.Max(18f, 28f * scale);
            bool extended = showDetails && Screen.height >= 420;
            float height = 24f * scale + (extended ? 12f : 11f) * row;
            var panel = new Rect(23f * scale, Screen.height - height - 19f * scale, width, height);
            using var layout = new DuelUi.Layout("combat.controls", panel);
            string summary = !comboTraining
                ? DuelUi.Format("combat.totals", "{0} 局 · {1} 胜 {2} 负 {3} 平", roundTotals.Played, roundTotals.Wins, roundTotals.Losses, roundTotals.Draws)
                : null;
            if (summary != null)
            {
                var ribbon = new Rect(panel.x, panel.y - 47f * scale, width * (376f / 417f), 40f * scale);
                DuelHudSkin.RoundPanel(ribbon);
                GUI.Label(new Rect(ribbon.x + 25f * scale, ribbon.y, ribbon.width - 25f * scale, ribbon.height), summary, roundSummary);
            }
            if (exportStatus != null)
                GUI.Label(new Rect(panel.x, panel.y - (summary == null ? row : 47f * scale + row), width, row), exportStatus, label);

            DuelHudSkin.ControlPanel(panel);
            float inset = 17f * scale, x = panel.x + inset, y = panel.y + 12f * scale;
            float half = (width - 2f * inset) * .5f;
            Hint(0, 0, DuelUi.Text("controls.wasd", "WASD"), DuelUi.Text("controls.move", "移动"));
            Hint(1, 0, DuelUi.Text("controls.shift", "Shift"), DuelUi.Text("controls.sprint", "冲刺"));
            Hint(0, 1, DuelUi.Text("controls.alt", "Alt"), DuelUi.Text("controls.walk", "慢走"));
            Hint(1, 1, DuelUi.Text("controls.ctrl", "Ctrl"), DuelUi.Text("controls.jump", "跳跃"));
            Hint(0, 2, DuelUi.Text("controls.left_mouse", "鼠标左键"), DuelUi.Text("controls.attack_chain", "攻击／续招"));
            Hint(1, 2, DuelUi.Text("controls.middle_mouse", "鼠标中键"), rig.LockRequested ? DuelUi.Text("controls.unlock", "解除锁定") : DuelUi.Text("controls.lock", "锁定"));
            Hint(0, 3, DuelUi.Text("controls.space", "空格"), DuelUi.Text("controls.slide", "滑步"));
            string guardKey = Application.platform == RuntimePlatform.WebGLPlayer
                ? WebGuardKey : DuelUi.Text("controls.right_mouse", "鼠标右键");
            Hint(1, 3, guardKey, DuelUi.Text("controls.guard_or_dive", "格挡／下踢"));
            Hint(0, 4, DuelUi.Text("controls.q", "Q"), DuelUi.Text("controls.parry", "弹反"));
            Hint(1, 4, DuelUi.Text("controls.x", "X"), DuelUi.Text("controls.mikiri", "识破"));
            Hint(0, 5, DuelUi.Text("controls.e", "E"), DuelUi.Text("controls.delay", "延迟击"));
            Hint(1, 5, DuelUi.Text("controls.t", "T"), DuelUi.Text("controls.thrust", "突刺"));
            Hint(0, 6, DuelUi.Text("controls.v", "V"), DuelUi.Text("controls.launch", "腾空拳"));
            Hint(1, 6, DuelUi.Text("controls.g", "G"), DuelUi.Text("controls.blink", "闪身拳"));
            if (player.StyleCount > 0)
            {
                Hint(0, 7, DuelUi.Text("controls.styles_key", "1–4 / C"), DuelUi.Text("controls.styles", "切换流式"));
                Hint(1, 7, DuelUi.Text("controls.branch_key", "Z + 左键"), DuelUi.Text("controls.branch", "连招变招"));
                Hint(0, 8, DuelUi.Text("controls.side_branch_key", "Z + A/D + 左键"), DuelUi.Text("controls.side_branch", "左／右支线"), wide: true);
            }
            else
                Hint(0, 7, DuelUi.Text("controls.c", "C"), DuelUi.Text("controls.combo", "连招起手"));
            Hint(0, 9, DuelUi.Text("controls.esc", "Esc"), paused ? DuelUi.Text("pause.continue", "继续") : DuelUi.Text("pause.title", "暂停"));
            Hint(1, 9, DuelUi.Text("controls.h", "H"), DuelUi.Text("controls.hide_hud", "隐藏 HUD"));
            Hint(0, 10, DuelUi.Text("controls.f1", "F1"), DuelUi.Text("controls.details", "详细信息"));
            Hint(1, 10, DuelUi.Text("controls.r", "R"), DuelUi.Text("controls.restart", "重开"));
            if (extended)
                GUI.Label(new Rect(x, y + 11f * row, width - 2f * inset, row),
                    DuelUi.Text("controls.tools", "F2 切换对手模式 · F3 导出 · F4 动作库 · F5 镜头"), controlAction);

            void Hint(int column, int index, string key, string action, bool wide = false)
            {
                float left = x + column * half, top = y + index * row;
                float cell = half * (wide ? 2f : 1f);
                float keyWidth = Mathf.Min(cell * .55f, controlKey.CalcSize(new GUIContent(key)).x + 8f);
                float indent = Mathf.Max(61f * scale, keyWidth + 5f);
                float capHeight = 24f * scale;
                var cap = new Rect(left, top + (row - capHeight) * .5f, keyWidth, capHeight);
                DuelHudSkin.ControlKey(cap);
                GUI.Label(cap, key, controlKey);
                GUI.Label(new Rect(left + indent, top, cell - indent - 2f, row), action, controlAction);
            }
        }
    }
}
