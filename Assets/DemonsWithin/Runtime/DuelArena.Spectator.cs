using System;
using System.IO;
using UnityEngine;

namespace DemonsWithin
{
    internal enum DuelSparringStyle { Balanced, Pressure, Retreat, Flank }
    internal enum DuelSpectatorMode { Local, Mixed, DualModel }

    internal struct DuelSpectatorSetup
    {
        public DuelSpectatorMode Mode;
        public bool SwapSides;
        public bool DebugThinking;
        public DuelSparringStyle Style;

        public bool DualModel => Mode == DuelSpectatorMode.DualModel;
        public bool UsesModel(bool left) => DualModel || Mode == DuelSpectatorMode.Mixed && left != SwapSides;

        internal static string StyleName(DuelSparringStyle style) => style switch
        {
            DuelSparringStyle.Pressure => "持续抢攻",
            DuelSparringStyle.Retreat => "拉远后撤",
            DuelSparringStyle.Flank => "绕侧闪避",
            _ => "均衡打法"
        };
    }

    public sealed partial class DuelArena
    {
        [Serializable]
        internal struct SpectatorScore
        {
            public int attacks, modelAttacks, hits, selectedStrategies;
        }

        private const float SpectatorRoundSeconds = 75f;
        internal const float SharedModelWindowOffset = LlmTacticsPlanner.WindowSeconds * .5f;
        private DuelSpectatorSetup? spectatorSetup;
        private DuelOpponent leftOpponent;
        private DuelObservation leftObservation;
        private DuelRecording leftRecording;
        private SpectatorScore leftScore, rightScore;
        private float spectatorSeconds;
        private GUIStyle spectatorLine, spectatorHeading;
        private GUIStyle spectatorThinkingText;
        private Vector2 leftThinkingScroll, rightThinkingScroll;
        private string leftRenderedTrace, rightRenderedTrace;
        public bool IsSpectating => spectatorSetup.HasValue;
        private bool SpectatorTimeUp => IsSpectating && spectatorSeconds >= SpectatorRoundSeconds;
        private string SpectatorWinner => player.Health == demon.Health ? "draw" : player.Health > demon.Health ? "left" : "right";

#if UNITY_WEBGL && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void DuelWebDownloadSpectator(string name, string text);
#endif

        private void InitializeSpectator()
        {
            spectatorSetup = DuelNavigation.ConsumeSpectatorEntry(gameObject.scene);
            if (!IsSpectating)
                return;
            leftOpponent = player.gameObject.AddComponent<DuelOpponent>();
            leftRecording = new DuelRecording();
            leftObservation = new DuelObservation(leftOpponent.Model, leftRecording);
            leftObservation.Completed += leftOpponent.Tactics.Observe;
            rig.SetSpectating();
        }

        private void ConfigureSpectator()
        {
            var setup = spectatorSetup.Value;
            var tree = opponent.BehaviorTree;
            ConfigureSide(leftOpponent, player, left: true);
            ConfigureSide(opponent, demon, left: false);
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
#if UNITY_WEBGL && !UNITY_EDITOR
            Debug.Log($"[DuelWeb] spectator style={setup.Style} left={leftOpponent.ModeName} right={opponent.ModeName}");
#endif

            void ConfigureSide(DuelOpponent bot, DuelFighter fighter, bool left)
            {
                bool sparringSide = left == setup.SwapSides;
                float offset = setup.DualModel && sparringSide ? SharedModelWindowOffset : 0f;
                bot.Tactics.ConfigureSpectatorModel(setup.DualModel, offset, setup.DebugThinking && setup.UsesModel(left));
                bot.ConfigureSpectator(fighter, tree, setup.UsesModel(left),
                    !setup.DualModel && sparringSide ? setup.Style : DuelSparringStyle.Balanced);
            }
        }

        private void UpdateSpectator()
        {
            resetPressed |= Pressed("Reset");
            if (Pressed("ExportDuel"))
                ExportSpectator(download: true);
            if (Finished || resetPressed)
                return;
            double now = Time.realtimeSinceStartupAsDouble;
            var left = leftOpponent.Tactics;
            var right = opponent.Tactics;
            if (!spectatorSetup.Value.DualModel)
            {
                left.Tick(now, combatStep, demon, player);
                right.Tick(now, combatStep, player, demon);
                return;
            }

            // Release on the next frame so the transport can finish closing the previous request.
            bool occupied = left.HoldsSharedModel(now) || right.HoldsSharedModel(now);
            left.Tick(now, combatStep, demon, player, allowDispatch: false);
            right.Tick(now, combatStep, player, demon, allowDispatch: false);
            if (!occupied)
            {
                var first = left.ReadyWindowEnd <= right.ReadyWindowEnd ? left : right;
                first.DispatchRequest(now, combatStep);
            }
            if (occupied || left.IsRequestPending || right.IsRequestPending)
            {
                left.WaitForSharedModel(now, combatStep);
                right.WaitForSharedModel(now, combatStep);
            }
        }

        private void ResetSpectator()
        {
            if (!IsSpectating)
                return;
            leftOpponent.ResetOpponent();
            leftOpponent.Tactics.Reset(combatStep);
            leftRecording.Reset(roundRules.Version);
            leftObservation.Reset();
            leftScore = rightScore = default;
            spectatorSeconds = 0f;
            leftThinkingScroll = rightThinkingScroll = default;
            leftRenderedTrace = rightRenderedTrace = null;
        }

        private void CloseSpectatorStep(float delta, StrikeResult leftStrike, int leftStrikeVersion)
        {
            if (leftStrike != StrikeResult.None)
                leftObservation.Close(combatStep, leftStrike);
            else if (leftStrikeVersion != player.ActionVersion || Finished)
                leftObservation.Close(combatStep, StrikeResult.None, interrupted: true);
            leftOpponent.ObserveTacticalStep(demon, combatStep, delta);
            if (!Finished || roundCounted)
                return;
            roundCounted = true;
            leftOpponent.Tactics.Stop("Spectator round finished", combatStep);
            opponent.Tactics.Stop("Spectator round finished", combatStep);
            ExportSpectator(download: false);
#if UNITY_WEBGL && !UNITY_EDITOR
            Debug.Log($"[DuelWeb] spectator end winner={SpectatorWinner} leftAttacks={leftScore.attacks} rightAttacks={rightScore.attacks}");
#endif
        }

        private static void CountSpectatorAttack(ref SpectatorScore score, DuelFighter fighter, int priorVersion,
            DuelBehaviorExecution behavior)
        {
            if (fighter.ActionVersion == priorVersion || fighter.Move == null)
                return;
            score.attacks++;
            if (behavior.planId != 0 || behavior.parentPlanId != 0)
                score.modelAttacks++;
        }

        private string ExportSpectator(bool download)
        {
            try
            {
                leftScore.selectedStrategies = leftOpponent.Tactics.SelectedCount;
                rightScore.selectedStrategies = opponent.Tactics.SelectedCount;
                string json = recording.CaptureSpectator(this, leftRecording, leftOpponent, opponent, spectatorSetup.Value,
                    combatStep, spectatorSeconds, Finished ? SpectatorWinner : null,
                    Finished ? player.Health == 0 || demon.Health == 0 ? "knockout" : "time" : null, leftScore, rightScore);
                string name = $"AI-Duel-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.json";
#if UNITY_WEBGL && !UNITY_EDITOR
                if (download)
                    DuelWebDownloadSpectator(name, json);
#endif
                string directory = Path.Combine(Application.persistentDataPath, "AiDuels");
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, name);
                File.WriteAllText(path, json);
#if UNITY_WEBGL && !UNITY_EDITOR
                DuelWebFlushSpectator();
#endif
                if (download)
                    exportStatus = "对练记录已导出";
                return path;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                exportStatus = "对练记录导出失败";
                Debug.LogWarning(error.Message, this);
                return null;
            }
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void DuelWebFlushSpectator();
#endif

        private string SpectatorName(bool left)
        {
            var setup = spectatorSetup.Value;
            bool sparring = left == setup.SwapSides;
            string side = left ? "左方" : "右方";
            if (setup.UsesModel(left))
                return side + (setup.DebugThinking ? " · Qwen3-0.6B" : " · LLM");
            return side + " · " + (sparring ? DuelSpectatorSetup.StyleName(setup.Style) : "行为树");
        }

        private void DrawSpectatorHud(float panelTop)
        {
            spectatorLine ??= DuelInterface.Text(13, DuelInterface.Ivory, TextAnchor.MiddleLeft);
            spectatorHeading ??= DuelInterface.Text(15, DuelInterface.Ivory, TextAnchor.MiddleCenter, true);
            float width = Mathf.Min(302f, (Screen.width - 36f) * .5f);
            float distance = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up).magnitude;
            if (width >= 146f && DuelUi.Visible("combat.ai"))
            {
                DrawSide(new Rect(12f, panelTop, width, 127f), leftOpponent, player, demon, leftScore, DuelInterface.Cyan);
                DrawSide(new Rect(Screen.width - width - 12f, panelTop, width, 127f), opponent, demon, player, rightScore,
                    DuelInterface.Coral);
            }
            if (DuelUi.Visible("combat.controls"))
            {
                GUI.Label(new Rect(12f, Screen.height - 31f, Screen.width - 24f, 22f),
                    $"AI 对练 · 剩余 {Mathf.CeilToInt(Mathf.Max(0f, SpectatorRoundSeconds - spectatorSeconds))} 秒    " +
                    (exportStatus ?? "R 重开    F3 导出    H 隐藏 HUD    Esc 暂停"), spectatorHeading);
            }

            void DrawSide(Rect box, DuelOpponent bot, DuelFighter subject, DuelFighter target, SpectatorScore score, Color accent)
            {
                DuelInterface.Panel(box, accent, bot == opponent);
                var tactics = bot.Tactics;
                var behavior = bot.CurrentBehavior;
                string mode = SpectatorName(bot == leftOpponent);
                string decision = Finished ? "对局结束" : tactics.PauseReason != null ? "战术中断 · 行为树接手" :
                    tactics.ActivePlanId != 0 ? GoalLabel(tactics.StrategyGoal) :
                    tactics.Status == "Timeout" ? "模型超时 · 行为树接手" :
                    tactics.WaitingForSharedModel ? "等待推理 · 行为树接手" :
                    tactics.IsRequestPending ? "模型判断中 · 行为树接手" : "行为树即时选招";
                string execution = subject.Phase is FighterPhase.Stagger or FighterPhase.Broken
                    ? "受击硬直" : ActionLabel(behavior.move);
                if (behavior.move != null)
                    execution += behavior.planId != 0 || behavior.parentPlanId != 0 ? " · LLM" : " · 行为树";
                Line(8f, mode);
                Line(30f, $"观察  {PlayerActionLabel(target.Phase)} · {distance:F1} 米");
                Line(52f, $"决策  {decision}");
                Line(74f, $"执行  {execution}");
                Line(96f, $"选中 {tactics.SelectedCount} · 出招 {score.attacks} · 命中 {score.hits}");
                if (tactics.ShowsThinking)
                {
                    var traceBox = new Rect(box.x, box.yMax + 6f, box.width,
                        Mathf.Min(195f, Screen.height - box.yMax - 50f));
                    if (traceBox.height >= 75f)
                    {
                        if (bot == leftOpponent)
                            DrawThinking(traceBox, tactics, accent, ref leftThinkingScroll, ref leftRenderedTrace);
                        else
                            DrawThinking(traceBox, tactics, accent, ref rightThinkingScroll, ref rightRenderedTrace);
                    }
                }

                void Line(float y, string line) =>
                    GUI.Label(new Rect(box.x + 10f, box.y + y, box.width - 20f, 22f), line, spectatorLine);
            }
        }

        private void DrawThinking(Rect box, LlmTacticsPlanner tactics, Color accent, ref Vector2 scroll, ref string previous)
        {
            DuelInterface.Panel(box, accent);
            string outcome = tactics.ThinkingOutcome;
            string title = string.IsNullOrEmpty(outcome) ? "推理原文" : "推理原文 · " + outcome;
            GUI.Label(new Rect(box.x + 10f, box.y + 6f, box.width - 20f, 22f), title, spectatorLine);
            if (spectatorThinkingText == null)
                spectatorThinkingText = new GUIStyle(spectatorLine)
                    { wordWrap = true, richText = false, alignment = TextAnchor.UpperLeft };
            string trace = tactics.ThinkingText;
            var content = new GUIContent(string.IsNullOrEmpty(trace) ? "等待模型返回推理" : trace);
            var viewport = new Rect(box.x + 10f, box.y + 31f, box.width - 20f, box.height - 39f);
            float width = viewport.width - 17f;
            float height = spectatorThinkingText.CalcHeight(content, width);
            if (trace != previous)
            {
                scroll.y = Mathf.Max(0f, height - viewport.height);
                previous = trace;
            }
            scroll = GUI.BeginScrollView(viewport, scroll, new Rect(0, 0, width, height));
            GUI.Label(new Rect(0, 0, width, height), content, spectatorThinkingText);
            GUI.EndScrollView();
        }
    }
}
