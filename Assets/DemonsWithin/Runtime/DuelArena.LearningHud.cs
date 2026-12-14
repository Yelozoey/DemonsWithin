using UnityEngine;

namespace DemonsWithin
{
    public sealed partial class DuelArena
    {
        private DuelBehaviorExecution lastBranch;
        private int branchesSelected, branchesStarted;
        private StrikeResult lastDemonStrike;
        private int lastDemonStrikeStep;
        private bool lastDemonStrikePerfect;
        private GUIStyle learningHeading, learningLine, learningMuted, learningRight;
        private bool showTree;

        private void RecordLearningBehavior(DuelBehaviorExecution behavior)
        {
            switch (behavior.branchState)
            {
                case "selected":
                    branchesSelected++;
                    break;
                case "started":
                    branchesStarted++;
                    break;
                default:
                    return;
            }
            lastBranch = behavior;
        }

        private void ResetLearningReadout()
        {
            lastBranch = default;
            branchesSelected = branchesStarted = 0;
            lastDemonStrike = StrikeResult.None;
        }

        private void RecordLearningStrike(StrikeResult result, bool perfect)
        {
            lastDemonStrike = result;
            lastDemonStrikePerfect = perfect;
            lastDemonStrikeStep = combatStep;
        }

        private void DrawLearningReadout()
        {
            float scale = DuelHudSkin.Scale;
            float width = Mathf.Min(428f * scale, Screen.width - 24f);
            float x = Screen.width - width - 9f * scale;
            float top = 36f * scale;
            float statusScale = Mathf.Min(scale, Mathf.Max(.1f, (Screen.width - 24f) / 972f));
            if (DuelUi.Visible("combat.status") && x < (Screen.width + 972f * statusScale) * .5f + 12f)
                top = 117f * statusScale + 16f;
            float height = Mathf.Min(394f * scale, Screen.height - top - 12f);
            if (width < 200f || height < 192f)
                return;

            CreateLearningStyles();
            if (showTree)
            {
                DrawTree(new Rect(x, top, width, height), scale);
                return;
            }
            var tactics = opponent.Tactics;
            Vector3 separation = Vector3.ProjectOnPlane(player.transform.position - demon.transform.position, Vector3.up);
            float distance = separation.magnitude;
            DuelDistance band = OpponentModel.Band(distance);
            var prediction = opponent.Model.Responses.PredictLatest(band, combatStep, Time.fixedDeltaTime);
            string seen = DuelUi.Format("ai.panel.seen", "{0} · {1:F1} m · {2}",
                PlayerActionLabel(player.Phase), distance, PlayerMovementLabel(separation));
            string evidence = prediction.state switch
            {
                "ready" => DuelUi.Format("ai.panel.prediction", "同招同距 {0} 次，预判你会{1}（{2:P0}）", prediction.samples,
                    ResponseLabel(prediction.response), prediction.probability),
                "recheck" => DuelUi.Format("ai.panel.change", "你改成{0}了，正在复查这个习惯。", ResponseLabel(prediction.lastResponse)),
                _ when prediction.samples > 0 => DuelUi.Format("ai.panel.sample", "刚才你选择{0}，还需再观察。", ResponseLabel(prediction.lastResponse)),
                _ => DuelUi.Text("ai.panel.no_sample", "这个距离尚无足够交手记录。")
            };
            if (observation.Pending?.SharedRetreatSteps is { Length: > 0 } steps)
                evidence = steps.Length > 1
                    ? DuelUi.Format("ai.panel.retreat_transfer", "同距预判后撤 · 证据步 {0}、{1}", steps[0], steps[1])
                    : DuelUi.Format("ai.panel.retreat_hint", "第 {0} 步曾后撤，只有一次线索。", steps[0]);
            var behavior = opponent.CurrentBehavior;
            string playerStyle = player.Style?.Name == "Fist" ? DuelUi.Text("combat.style.fist", "拳势") :
                player.Style?.Name ?? DuelUi.Text("ai.panel.default_style", "基础");
            string seenDetail = DuelUi.Format("ai.panel.player_style", "流式 {0} · 架势 {1:P0}", playerStyle,
                Mathf.Clamp01(player.Posture / player.CurrentMaxPosture));
            var (decision, decisionDetail) = LearningDecision(tactics, band, behavior.move);
            string next = Finished ? DuelUi.Text("ai.panel.next_round", "等待下一局。") :
                tactics.PauseReason == null && tactics.StrategyBranches is { Length: >= 2 } branches
                    ? DuelUi.Format("ai.panel.alternate", "备选 · {0}", PlannedBranchLabel(branches[1])) :
                opponent.IsLlmMode && !tactics.HasSettingsError
                    ? DuelUi.Format("ai.panel.next_window", "距下一次观察结算 {0:F1} 秒", tactics.ObservationRemaining)
                    : DuelUi.Text("ai.panel.decision_live", "随距离和攻防变化调整选择。");
            var (execution, executionDetail) = LearningExecution(behavior, tactics);
            string executionPhase = DuelUi.Format("ai.panel.execution_phase", "动作阶段 · {0}", DemonPhaseLabel());
            var panel = new Rect(x, top, width, height);
            using var layout = new DuelUi.Layout("combat.ai", panel);
            DuelHudSkin.MindPanel(panel);
            float padding = 20f * scale, innerWidth = width - 2f * padding;
            float left = x + padding, bar = top + 49f * scale;
            var header = new Rect(left, top + 7f * scale, innerWidth, 36f * scale);
            GUI.Label(header, DemonHudName, learningHeading);
            if (opponent.IsLlmMode)
                GUI.Label(header, DuelUi.Text("ai.mode_llm", "LLM"), learningRight);
            DuelHudSkin.Divider(new Rect(left, bar, innerWidth, 2f * scale));
            float sectionHeight = (panel.yMax - bar - 11f * scale) / 3f;
            Section(0, DuelUi.Text("ai.panel.section_seen", "看到"), seen, seenDetail, evidence);
            Section(1, DuelUi.Text("ai.panel.section_decision", "决策"), decision, decisionDetail, next);
            Section(2, DuelUi.Text("ai.panel.section_execution", "执行"), execution, executionPhase, executionDetail);

            void Section(int index, string heading, string summary, string middle, string detail)
            {
                float y = bar + index * sectionHeight;
                if (index != 0)
                    Fill(new Rect(left, y, innerWidth, 1f), DuelInterface.Border);
                DuelHudSkin.Bullet(new Rect(left - 2f * scale, y + 9f * scale, 12f * scale, 12f * scale), index == 1);
                GUI.Label(new Rect(left + 14f * scale, y + 4f * scale, innerWidth - 14f * scale, 24f * scale), heading, learningLine);
                GUI.Label(new Rect(left + 14f * scale, y + 29f * scale, innerWidth - 14f * scale, sectionHeight - 32f * scale),
                    summary + "\n" + middle + "\n" + detail, learningMuted);
            }
        }

        private string PlayerMovementLabel(Vector3 separation)
        {
            if (player.IsAirborne)
                return DuelUi.Text("ai.panel.airborne", "空中");
            Vector3 move = Vector3.ProjectOnPlane(player.ActualVelocity, Vector3.up);
            float radial = Vector3.Dot(move, separation.normalized);
            if (Mathf.Abs(radial) >= .45f)
                return radial > 0f ? DuelUi.Text("ai.panel.retreat", "拉开距离") : DuelUi.Text("ai.panel.close", "靠近");
            return move.sqrMagnitude >= .36f ? DuelUi.Text("ai.panel.lateral", "横移") : DuelUi.Text("ai.panel.grounded", "地面");
        }

        private (string, string) LearningDecision(LlmTacticsPlanner tactics, DuelDistance band, string move)
        {
            if (Finished)
                return (DuelUi.Text("ai.panel.done", "对局结束"), DuelUi.Text("ai.panel.done_detail", "本轮策略已停止。"));
            if (tactics.PauseReason != null)
                return (DuelUi.Text("ai.panel.interrupted", "当前策略打断"), DuelUi.Text("ai.panel.interrupted_detail", "先处理眼前威胁，再找出手机会。"));
            if (tactics.ActivePlanId != 0)
            {
                string[] branches = tactics.StrategyBranches;
                string detail = branches is { Length: > 0 }
                    ? DuelUi.Format("ai.panel.first_choice", "优先 · {0}", PlannedBranchLabel(branches[0]))
                    : DuelUi.Text("ai.panel.find_window", "等待合适的距离和出招窗口。");
                return (DuelUi.Format("ai.panel.strategy", "{0} · 剩余 {1:F1} 秒", GoalLabel(tactics.StrategyGoal), tactics.StrategyRemaining), detail);
            }
            if (tactics.IsRecheckingAt(band))
                return (DuelUi.Text("ai.panel.recheck", "重新试探"), DuelUi.Text("ai.panel.recheck_detail", "先按新反应观察，确认后再改招。"));
            if (tactics.IsRequestPending)
                return (DuelUi.Text("ai.panel.choosing", "在选下一段策略"),
                    tactics.PendingCommentaryLine ?? DuelUi.Text("ai.panel.choosing_detail", "用刚才的交手判断下一招。"));
            if (opponent.IsLlmMode && tactics.Status == "Timeout")
                return (DuelUi.Text("ai.panel.timeout", "这次回复超时"), DuelUi.Text("ai.panel.timeout_detail", "先继续交手，下一轮再判断。"));
            if (opponent.IsLlmMode && tactics.IsWarmingUp)
                return (DuelUi.Text("ai.panel.warming", "模型准备中"), DuelUi.Text("ai.panel.warming_detail", "先观察你的起手和走位。"));
            if (opponent.IsLlmMode && tactics.HasSettingsError)
                return (DuelUi.Text("ai.panel.settings", "模型暂不可用"), DuelUi.Text("ai.panel.settings_detail", "按眼前的距离和招式找机会。"));
            return move switch
            {
                "circle" or "slide" or "avoid" => (DuelUi.Text("ai.panel.reposition", "先调整站位"),
                    DuelUi.Text("ai.panel.reposition_detail", "换个角度观察你的应对。")),
                "chase" or "blink_strike" => (DuelUi.Text("ai.panel.close_in", "先缩短距离"),
                    DuelUi.Text("ai.panel.close_in_detail", "接近后再找合适的出手时机。")),
                "guard" or "fight_avoid" or "dodge" => (DuelUi.Text("ai.panel.defend", "先应对眼前的威胁"),
                    DuelUi.Text("ai.panel.defend_detail", "等你这次进攻结束再找机会。")),
                _ => (DuelUi.Text("ai.panel.observing", "观察你的节奏"),
                    DuelUi.Text("ai.panel.observing_detail", "先用试探确认你会怎么应对。"))
            };
        }

        private (string, string) LearningExecution(DuelBehaviorExecution behavior, LlmTacticsPlanner tactics)
        {
            string action = demon.Phase switch
            {
                FighterPhase.Down => DuelUi.Text("ai.panel.down", "倒地"),
                FighterPhase.Stagger => DuelUi.Text("ai.panel.stagger", "受击硬直"),
                FighterPhase.Broken => DuelUi.Text("ai.panel.broken", "架势已破"),
                _ => ActionLabel(behavior.move)
            };
            if (!string.IsNullOrEmpty(behavior.style) && behavior.segment > 0)
                action = DuelUi.Format("ai.panel.segment", "{0} · {1} 第 {2} 段", action, behavior.style, behavior.segment);

            string detail = PendingRouteLabel(tactics.PendingRoute);
            if (lastDemonStrike != StrikeResult.None && (combatStep - lastDemonStrikeStep) * Time.fixedDeltaTime <= 2f)
            {
                string result = lastDemonStrikePerfect ? DuelUi.Text("combat.perfect_dodge", "完美闪避") :
                    lastDemonStrike == StrikeResult.Guarded ? DuelUi.Text("ai.panel.guarded", "被格挡") : StrikeLabel(lastDemonStrike);
                detail = DuelUi.Format("ai.panel.result", "上一击 · {0}", result);
            }
            else if (behavior.branchState == "started")
                detail = DuelUi.Format("ai.panel.branch_started", "接出{0} · {1}", BranchLabel(behavior.clip), BranchReasonLabel(behavior.reason));
            else if (detail == null && showDetails && branchesSelected > 0 && lastBranch.clip != null)
                detail = DuelUi.Format("ai.panel.branch_counts", "{0} · 支线 {1} 次选中 / {2} 次出招", BranchLabel(lastBranch.clip), branchesSelected, branchesStarted);
            else if (detail == null)
                detail = behavior.move is "circle" or "slide" or "chase" or "avoid" ? DuelUi.Text("ai.panel.moving", "走位后再选择起手。") :
                    DuelUi.Text("ai.panel.positioning", "等待下一次有效交手。");
            return (action, detail);
        }

        private string DemonPhaseLabel() => demon.Phase switch
        {
            FighterPhase.Windup => DuelUi.Text("ai.panel.windup", "起手"),
            FighterPhase.Active => DuelUi.Text("ai.panel.active", "攻击生效"),
            FighterPhase.Recovery or FighterPhase.Landing => DuelUi.Text("ai.panel.recovery", "收招"),
            FighterPhase.Stagger or FighterPhase.Broken => DuelUi.Text("ai.panel.phase_stagger", "硬直"),
            FighterPhase.Down => DuelUi.Text("ai.panel.down", "倒地"),
            FighterPhase.Guard => DuelUi.Text("ai.panel.phase_guard", "格挡"),
            FighterPhase.Dodge => DuelUi.Text("ai.panel.phase_dodge", "闪避"),
            FighterPhase.Parry or FighterPhase.Mikiri => DuelUi.Text("ai.panel.phase_counter", "反制"),
            _ when demon.IsAirborne => DuelUi.Text("ai.panel.airborne", "空中"),
            _ => demon.WantsMovement ? DuelUi.Text("ai.panel.phase_moving", "移动中") : DuelUi.Text("ai.panel.phase_ready", "可行动")
        };

        private string PlannedBranchLabel(string branch)
        {
            int index = LlmTacticsPlanner.BranchStyle(branch, true);
            bool air = index >= 0;
            if (!air)
                index = LlmTacticsPlanner.BranchStyle(branch, false);
            if (index >= 0 && index < demon.StyleCount)
                return DuelUi.Format("ai.panel.named_branch", "{0} {1}", demon.Loadout.Styles[index].Name,
                    air ? DuelUi.Text("ai.panel.air_branch", "空中支线") : DuelUi.Text("ai.panel.ground_branch", "地面支线"));
            return ActionLabel(LlmTacticsPlanner.BranchActionName(branch));
        }

        private static string ResponseLabel(string response) => response switch
        {
            nameof(DuelResponse.Retreat) => DuelUi.Text("ai.read.retreat", "后撤"),
            nameof(DuelResponse.Approach) => DuelUi.Text("ai.read.approach", "靠近"),
            nameof(DuelResponse.Strafe) => DuelUi.Text("ai.read.strafe", "侧移"),
            nameof(DuelResponse.Dodge) => DuelUi.Text("ai.read.dodge", "闪避"),
            nameof(DuelResponse.Guard) => DuelUi.Text("ai.read.guard", "格挡"),
            nameof(DuelResponse.Attack) => DuelUi.Text("ai.read.attack", "抢攻"),
            nameof(DuelResponse.EarlyParry) or nameof(DuelResponse.Parry) => DuelUi.Text("ai.read.parry", "弹反"),
            nameof(DuelResponse.Mikiri) => DuelUi.Text("ai.read.mikiri", "识破"),
            _ => DuelUi.Text("ai.read.wait", "等待")
        };

        private string PendingRouteLabel(string tactic)
        {
            int index = LlmTacticsPlanner.BranchStyle(tactic, true);
            bool air = index >= 0;
            if (!air)
                index = LlmTacticsPlanner.BranchStyle(tactic, false);
            if (index < 0 || index >= demon.StyleCount)
                return null;
            return $"准备  {demon.Loadout.Styles[index].Name} · {(air ? DuelUi.Text("ai.air_ready", "等挑空机会") : DuelUi.Text("ai.ground_ready", "等地面起手"))}";
        }

        private static string NodeTitle(DuelBehavior type) => type switch
        {
            DuelBehavior.ReadThreat => "识别威胁",
            DuelBehavior.FinishCommitted => "完成当前动作",
            DuelBehavior.Approach => "接近",
            DuelBehavior.RecoverSpacing => "调整间距",
            DuelBehavior.Strike => "出招",
            _ => type.ToString()
        };

        private string TreeReason(int index)
        {
            var node = opponent.TreeNodes[index];
            if (!node.Enabled)
                return "已停用";
            var v = opponent.LiveTree;
            return opponent.StateAt(index) switch
            {
                DuelNodeState.Skipped => "未检查",
                DuelNodeState.Running => "执行中",
                DuelNodeState.Success => "已选中",
                _ when !v.Ready && node.Type != DuelBehavior.ReadThreat => "无法行动",
                _ => node.Type switch
                {
                    DuelBehavior.ReadThreat => !v.Threat ? "无来招" : !v.CanReact ? "无法应对" : "未选防御",
                    DuelBehavior.FinishCommitted => "可自由行动",
                    DuelBehavior.Approach => "在范围内",
                    DuelBehavior.RecoverSpacing => "冷却结束",
                    DuelBehavior.Strike => v.Wait > 0f ? "冷却中" : "距离不够",
                    _ => "未通过"
                }
            };
        }

        private void DrawTree(Rect panel, float scale)
        {
            using var layout = new DuelUi.Layout("combat.ai", panel);
            DuelHudSkin.MindPanel(panel);
            var v = opponent.LiveTree;
            float pad = 17f * scale, w = panel.width - pad * 2f, x = panel.x + pad;
            float y = panel.y + 10f * scale, row = (panel.height - 20f * scale) / 10f;
            GUI.Label(new Rect(x, y, w, row), $"行为树   #{v.Step}", learningHeading);
            GUI.Label(new Rect(x, y, w, row), "F6  返回", learningRight);
            y += row;
            DuelHudSkin.Divider(new Rect(x, y, w, 2f * scale));
            GUI.Label(new Rect(x, y, w, row), $"{v.Distance:F2} m    出招冷却 {v.Wait:F2} s", learningLine);
            y += row;
            int active = opponent.ActiveNode;
            int first = Mathf.Max(0, active - 4);
            for (int i = first; i < Mathf.Min(first + 5, opponent.TreeNodes.Count); i++)
            {
                var rect = new Rect(x, y, w, row);
                if (i == active)
                    Fill(rect, new Color(.12f, .58f, .52f, .36f));
                GUI.Label(rect, $" {i + 1}   {NodeTitle(opponent.TreeNodes[i].Type)}", i == active ? learningLine : label);
                GUI.Label(rect, TreeReason(i), i == active ? learningRight : healthStatusRight);
                y += row;
            }
            DuelHudSkin.Divider(new Rect(x, y, w, 2f * scale));
            string context = v.GuardAdjustment == "recentGuard" ? "近期格挡" :
                v.GuardAdjustment == "currentGuard" ? "当前格挡" :
                active < 0 ? "无节点接管" : NodeTitle(opponent.TreeNodes[active].Type);
            GUI.Label(new Rect(x, y, w, row), $"{context}   /   {v.Intent}", learningLine);
            GUI.Label(new Rect(x, y + row, w, row), $"候选 {v.Candidate}   ·   {(v.Consumed ? "已接收" : "未接收")}", label);
            GUI.Label(new Rect(x, y + 2f * row, w, row), $"{(v.Started ? "新动作" : "当前状态")}   /   {demon.Phase}", label);
        }

        private GUIStyle healthStatusRight;

        private void CreateLearningStyles()
        {
            if (learningLine != null)
                return;
            learningLine = DuelInterface.Text(14, DuelInterface.Cyan, TextAnchor.MiddleLeft, true);
            healthStatusRight = DuelInterface.Text(13, DuelInterface.Ivory, TextAnchor.MiddleRight);
            learningMuted = DuelInterface.Text(13, DuelInterface.Ivory, TextAnchor.UpperLeft);
            learningMuted.wordWrap = true;
            learningMuted.clipping = TextClipping.Clip;
            learningHeading = DuelInterface.Text(17, DuelInterface.Ivory, TextAnchor.MiddleLeft, true);
            learningRight = DuelInterface.Text(14, DuelHudSkin.MindAccent, TextAnchor.MiddleRight, true);
        }

        private static string PlayerActionLabel(FighterPhase phase) => phase switch
        {
            FighterPhase.Windup or FighterPhase.Active => DuelUi.Text("ai.phase.state0", "你在出招"),
            FighterPhase.Recovery or FighterPhase.Landing => DuelUi.Text("ai.phase.state1", "你在收招"),
            FighterPhase.Guard => DuelUi.Text("ai.phase.state2", "你在格挡"),
            FighterPhase.Dodge => DuelUi.Text("ai.phase.state3", "你在闪避"),
            FighterPhase.Stagger or FighterPhase.Broken => DuelUi.Text("ai.phase.state4", "你在硬直"),
            FighterPhase.Parry or FighterPhase.Mikiri => DuelUi.Text("ai.phase.state5", "你在反制"),
            _ => DuelUi.Text("ai.phase.state6", "你可行动")
        };

        private static string GoalLabel(string goal) => goal switch
        {
            "contain_pressure" => DuelUi.Text("ai.goal.contain_pressure", "等你收招再反打"), "pursue" => DuelUi.Text("ai.goal.pursue", "追上你的后撤"), "flank" => DuelUi.Text("ai.goal.flank", "侧移找空档"),
            "break_guard" => DuelUi.Text("ai.goal.break_guard", "压制你的格挡"), "test_stillness" => DuelUi.Text("ai.goal.test_stillness", "用快击试探"),
            "press_stillness" => DuelUi.Text("ai.goal.press_stillness", "趁你站定进攻"), "test_timing" => DuelUi.Text("ai.goal.test_timing", "换个出招时机"), _ => DuelUi.Text("ai.goal.state7", "寻找进攻机会")
        };

        private static string ActionLabel(string move) => move switch
        {
            "retreat" => "后撤",
            "delay_probe" => DuelUi.Text("ai.action.delay_probe", "延迟击"), "thrust_probe" => DuelUi.Text("ai.action.thrust_probe", "突刺"), "quick_probe" => DuelUi.Text("ai.action.quick_probe", "快击"),
            "ground_chain" => DuelUi.Text("ai.action.ground_chain", "地面连招"), "air_chain" => DuelUi.Text("ai.action.air_chain", "空中连招"), "guard" => DuelUi.Text("ai.action.guard", "格挡"),
            "fight_avoid" => DuelUi.Text("ai.action.fight_avoid", "战斗闪避"), "avoid" => DuelUi.Text("ai.action.avoid", "闪步"), "dodge" => DuelUi.Text("ai.action.dodge", "长闪"), "slide" => DuelUi.Text("ai.action.slide", "滑步"),
            "chase" => DuelUi.Text("ai.action.chase", "追击"), "circle" => DuelUi.Text("ai.action.circle", "侧移"), "blink_strike" => DuelUi.Text("ai.action.blink_strike", "闪现拳"), _ => DuelUi.Text("ai.action.state13", "等待机会")
        };

        private static string BranchReasonLabel(string reason) => reason switch
        {
            "air_window" => DuelUi.Text("ai.branch.air_window", "悬停可接"), "recovery" => DuelUi.Text("ai.branch.recovery", "抓收招"), "guard" => DuelUi.Text("ai.branch.guard", "压格挡"),
            "strafe" => DuelUi.Text("ai.branch.strafe", "跟横移"), "reach" => DuelUi.Text("ai.branch.reach", "够得着"), _ => DuelUi.Text("ai.branch.state5", "贴身追打")
        };

        private static string BranchLabel(string clip) => clip switch
        {
            "Lucy_FightFist08_Root" => DuelUi.Text("ai.clip.lucy_fightfist08_root", "短刺拳"), "Lucy_FightFist06_Root" => DuelUi.Text("ai.clip.lucy_fightfist06_root", "上勾拳"),
            "Lucy_Kick04_Root" => DuelUi.Text("ai.clip.lucy_kick04_root", "回旋高扫"), "Lucy_Fist04_Root" => DuelUi.Text("ai.clip.lucy_fist04_root", "双拳"),
            "Lucy_Kick20_Root" => DuelUi.Text("ai.clip.lucy_kick20_root", "右双段踢"), "Lucy_Kick21_Root" => DuelUi.Text("ai.clip.lucy_kick21_root", "左双段踢"),
            "Lucy_Air_Kick_02_Root" => DuelUi.Text("ai.clip.lucy_air_kick_02_root", "右后蹬"), "Lucy_Air_Kick_03_Root" => DuelUi.Text("ai.clip.lucy_air_kick_03_root", "左后蹬"),
            "Lucy_Air_Kick_01_Root" => DuelUi.Text("ai.clip.lucy_air_kick_01_root", "右起脚双段踢"), "Lucy_Air_Kick_04_Root" => DuelUi.Text("ai.clip.lucy_air_kick_04_root", "左起脚双段踢"),
            "Lucy_Air_Kick_05_Root" => DuelUi.Text("ai.clip.lucy_air_kick_05_root", "右高踢"), "Lucy_Air_Kick_06_Root" => DuelUi.Text("ai.clip.lucy_air_kick_06_root", "左高踢"), _ => DuelUi.Text("ai.clip.state12", "连招支线")
        };
    }
}

