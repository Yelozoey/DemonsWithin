# 心魔 · Demons Within

**如果对手学会了你最爱用的招式，你还会照原来的打法出手吗？**

一款 Unity 第三人称 1v1 动作对战原型。心魔观察你的起手、变招和走位，把学到的习惯带进下一次交锋。战斗中可以看到她如何判断，结算后可以回看每次选择的结果。

[**下载 71 秒完整实录 · 1080p / 50 fps**](https://github.com/Yelozoey/DemonsWithin/releases/download/showcase-r10/DemonsWithin-R10.mp4)　·　[视频发布页](https://github.com/Yelozoey/DemonsWithin/releases/tag/showcase-r10)　·　[本局逐招记录](Docs/Media/r10-duel.csv)　·　[开发环境](Docs/Setup.md)

[![白发玩家用旋踢起手，黑发心魔在受击后还以旋踢。点击下载完整对战](Docs/Media/duel.webp)](https://github.com/Yelozoey/DemonsWithin/releases/download/showcase-r10/DemonsWithin-R10.mp4)

*白发为脚本操作的玩家，黑发为实时决策的心魔。画面来自同一场 Unity 实机对战。演示开启强攻，双方各 600 生命，保留原伤害、硬直和命中判定。*

## 这一局看什么

| 片中时间 | 交锋 | 看右上角的「心魔研判」 |
| --- | --- | --- |
| 00:01 和 00:06 | 玩家两次延迟出手，心魔两次完美闪避，接拳后分别用拳势和弹踢挑空。 | 闪避和反打由本地战斗逻辑把握时间，第一拳命中才尝试挑空。 |
| 00:23 | 玩家连续以旋踢起手。心魔挨了一脚，硬直结束后还以旋踢。 | R10 选择「重复起手，模仿」。第 40 条判断带出了第 41 条动作。 |
| 00:31 和 00:51 | 玩家两次挑空成功，都以下砸收尾。 | 结算画像引用了这两套空连。 |
| 00:58 | 玩家后撤，心魔跟进，靠近后用闪身拳接旋踢。 | 第 100 条选择的是跟进，靠近后由本地逻辑选择出拳。 |
| 01:02 | 玩家仅剩 4 血，一记延迟击把心魔打到 49 血。 | 第 109 条选择模仿。第 110 条，同一招结束战斗。 |

> **本局结算画像**　「你的2套空连里，2套用下砸收尾。」

### 从一条判断追到一次命中

在[记录表](Docs/Media/r10-duel.csv)里找到第 40 行事件。玩家在 **23.43 秒**开始旋踢，模型用 **148 毫秒**给出模仿建议。Unity 在 **23.74 秒**采纳，等心魔恢复行动能力后，才在 **24.58 秒**实际发招。下一条记录的 `origin` 为 `40`，`strike` 为 `Hit`。

本局共 **110** 次逐招请求，均在 1.5 秒内收到完整有效回答，耗时中位数 **129.5 ms**，P95 **205 ms**。其中 **81** 条进入当前计划，**9** 条实际触发了动作或移动。受击、新动作和距离变化都可能让已采纳的建议失效。心魔共发动 54 次攻击，包含本地反击与连段。

<details>
<summary>如何读逐招记录</summary>

每行对应一次观察。时间取自录像中首次记录该战斗步的画面，单位为秒，与渲染帧可能相差一帧。

- `video_s`、`actor` 和 `event` 记录何时看到了谁的什么动作。该动作的结果见 `strike` 和 `damage`。
- `reply` 和 `elapsed_ms` 是这次观察获得的模型回答与耗时。模型回答可能在动作起手后才到达。
- `applied_s` 表示进入计划的时间，`used_s` 和 `tactic_used` 表示实际执行的时间与策略。空白表示未到达该阶段。
- `origin` 的数字指向发起当前动作的模型判断编号。另标出两种本地动作，`perfect_reply` 为完美闪避后反击，`riposte_launch` 为反击命中后尝试挑空。其他空白项不作来源推断。

</details>

## 战斗与 AI 的分工

| 问题 | 做法 | 代码入口 |
| --- | --- | --- |
| 怎么知道玩家喜欢哪一招？ | 记录已经发生的起手、接触结果、出招间隔和走位。把观察结果交给模仿与节奏判断。 | [DuelMirror](Assets/DemonsWithin/Runtime/DuelMirror.cs) · [DuelCadence](Assets/DemonsWithin/Runtime/DuelCadence.cs) · [DuelPerception](Assets/DemonsWithin/Runtime/DuelPerception.cs) |
| 模型如何参与一场实时战斗？ | 将局势压缩成观察和候选战术，本机异步推理。Unity 把短回答映射回具体意图，执行前复查时机、威胁与距离。 | [候选生成](Assets/DemonsWithin/Runtime/LlmTacticsPlanner.MoveChoices.cs) · [推理后端](Assets/DemonsWithin/Runtime/DuelMoveBackend.cs) · [计划更新](Assets/DemonsWithin/Runtime/LlmTacticsPlanner.Moves.cs) |
| 怎样追击、转身和反打？ | 行为树在可用动作中选择。虚拟摇杆连续控制方向和力度，战斗角色处理取消窗口、空连和落地，表现层衔接动作。 | [DuelOpponent](Assets/DemonsWithin/Runtime/DuelOpponent.cs) · [攻防时机](Assets/DemonsWithin/Runtime/DuelOpponent.Initiative.cs) · [DuelStickDriver](Assets/DemonsWithin/Runtime/DuelStickDriver.cs) · [DuelFighter](Assets/DemonsWithin/Runtime/DuelFighter.cs) · [FighterPresentation](Assets/DemonsWithin/Runtime/FighterPresentation.cs) |
| 如何复盘一次判断？ | 对照模型建议、计划编号、实际起手和命中。录像支持拖动时间轴和双视角查看。 | [DuelMoveReport](Assets/DemonsWithin/Runtime/DuelMoveReport.cs) · [录像回放](Tools/DuelReplay.md) · [闪避统计](Tools/duel_evasion_review.py) |

## R10 的训练与验证

本片使用 **Qwen2.5-1.5B Instruct Q4_K_M + R10**，通过 **llama.cpp / Vulkan** 在本机运行。局内学习更新的是这场对战的记忆。权重训练在局外进行，使用对战记录和反例，调整最后一层前馈网络下投影的低秩增量，保留原始模型供对照和回退。

固定相同的 696 条战斗观察和 14 条画像题，比较模型选择是否符合预设答案。R10 在这组题上多答对 262 条，推理耗时略有增加。

| 同题对照 | 符合预设 | 推理进程 P95 |
| --- | ---: | ---: |
| 原始模型 | 445 / 710 | 110.07 ms |
| R10 | 707 / 710 | 115.95 ms |

同题对照只测候选选择，实录耗时还包括请求排队与通信。两组数据采用不同计时范围，均不能推导真人胜率。

[训练代码](Tools/DuelLearning/fit_risk.py) · [训练记录](Training/DuelEcho/DuelEcho-1217-R10.fit.json) · [验证数据](Training/DuelEcho/DuelEcho-1217-R10.validation.json) · [中间协议与实战对照](Docs/CombatIntent.md)

## 继续浏览

- **动作系统**　[四种流式](Docs/StyleRoles.md) · [动作与连招编辑器](Docs/CombatAuthoring.md) · [流式特效](Docs/StyleEffects.md)
- **心魔行为**　[虚拟摇杆](Docs/AnalogFootwork.md) · [预测与闪避](Docs/AdaptiveEvasion.md) · [行为镜像](Docs/BehaviorMirror.md)
- **运行工程**　[Windows 配置与场景入口](Docs/Setup.md) · [开发文档](Docs/Development.md)

工程使用 Unity **6000.6.8f1**、C# 和 Animancer。仓库提供项目代码、配置、测试和筛选后的实测记录。Lucy、Animancer Pro、VRM 原件以及本地推理程序和模型权重需另行准备。配置脚本可接入 Ollama 基础模型，复现本片还需 R10 适配器与对应推理环境。
