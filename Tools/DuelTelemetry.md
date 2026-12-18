# 内测对局记录

## 后撤与暂停诱招

2026-12-14，Unity 编辑器套件 9 的 `DuelArena.VerifyBait` 比较三种招式、六档起始距离和六档出招时机。每个组合使用相同的初始位置和输入，读第一次实际判定。用 `py -3 Tools/duel_bait_pairs.py <目录>/bait.csv` 核对缺失、重复和未配对的样本。旧版短撤只复现其移动条件。四组都不使用格挡、闪避或反击。

| 条件 | 等待 | 旧短撤 | 延长普通后撤 | 延长冲刺后撤 |
| --- | ---: | ---: | ---: | ---: |
| 108 组中打空次数 | 0 | 0 | 47 | 71 |
| 向后位移中位数（米） | 0 | 0.476 | 1.713 | 2.049 |

同一套件的 `bait-live.csv` 固定模型计划、恢复行为树和战斗结算，24 组中有 14 次闪避、2 次打空伴随防御动作、8 次打空未伴随防御动作。前后两项实验覆盖的局面不同，不可相除计算提升比例。

Windows 各批保存于 `%LOCALAPPDATA%/DemonsWithin/Builds`。旧版三个批次的 13 条原始记录汇总在 `bait-x-baseline.json`，其中 7 次出现了新起手。

| 批次 | 独立验证 | 结果 |
| --- | --- | --- |
| TacticsCheck-y01 | 双轻击脚本，区分混合防御前的开发包 | 两次无人响应。第 1297 步请求剩余 3860 毫秒，模型风格候选只保留反击和模仿 |
| TacticsCheck-y02 | 三种脚本 × 三种模式 | 20 次请求、20 次选策、17 次激活、12 次模型起手。3 次后撤对应未响应、打空伴随防御、打空未伴随防御各一次 |
| TacticsCheck-y03 | 追打脚本另跑一局 | 3 次后撤中，2 次追打均打空且未伴随防御，另一次普通出招被闪避。只有 2 次追打样本 |
| TacticsCheck-y05、y06 | 正式体验包两份示范 | 456 和 585 帧，检查分离存储、跳转、拖动及视角。未测试前台点击手感 |

在下文隔离验证入口额外传入 `-reactCheck`，玩家脚本观察到距离小于 3 米、心魔向后速度超过 0.7 米每秒后，等 15 个战斗步尝试出手，期间不读取模型状态。用 `py -3 Tools/duel_model_audit.py <目录> --react` 区分反应按键和实际起手。两份示范分别用 `-duelFilmCheck -baitReplay`、`-duelFilmCheck -chainReplay` 验证。模型请求以窗口结束步核对最近结果和剩余冷却，运行时继续拦截提前后撤。

## 续招与反击验证

沿用下文 Windows 验证入口，额外传入 `-chainCheck` 执行连续双轻击脚本。用 `py -3 Tools/duel_model_audit.py <目录> --chain` 核对请求、支持次数、来源动作、录像和结算。回放测试独立使用 `-duelFilmCheck -chainReplay`，在新目录验证随包示范的跳转、返回、拖动、姿势和双视角。编辑器实验套件 9 另做受控派生、换招、平票、重置与距离测试。

2026-12-14 本机 `%LOCALAPPDATA%/DemonsWithin/Builds` 下各批独立统计。

| 目录 | 范围 | 可复核结果 |
| --- | --- | --- |
| TacticsCheck-x01 | 双轻击示范局 | 7 次选策，玩家第 1018 步的第二拳在第 1107 步被模仿。3 次反击命中，6 次诱招均未观察到打空 |
| TacticsCheck-x02 | 三种脚本和三种模式共九局 | 20 次请求，20 次选策，17 次激活，12 次模型起手。选策延迟中位数 476.5 毫秒，P90 为 516 毫秒。4 次反击命中，4 次诱招对应 2 次闪避、1 次防住、1 次无新起手 |
| TacticsCheck-x03 | 播放 x01 示范 | 585 帧，29 个交手标记。23.09 秒跳回 21.22 秒并返回，两个镜头和拖动通过 |
| TacticsCheck-x04 | 修正混用招式时的距离筛选后再跑双轻击 | 9 次选策，3 次改接第二拳。2 次反击命中，3 次诱招均未观察到新起手 |

反击仅统计起手的首次结算，未结算不进入命中率分母。后撤后观察到的打空还需要与同类局面下未后撤的结果对照。以上样本没有证明诱招有效，也没有验证真人能否辨认战术。

## 实时模型融合对照

2026-12-14 的 Windows 开发包在 `DEMONS_FILM_QA=1`、`DEMONS_FILM_TEST_OUTPUT` 指向新目录、附带参数 `-duelFilmCheck -duelModelCheck` 时执行隔离验证。另加 `-modelSmoke` 可只跑三局短测。完整批次用 `py -3 Tools/duel_model_audit.py <目录>` 检查模型输入、分支合法性、策略激活、真实起手、录像标记。独立测试档用构造的四次突刺和 320 毫秒节奏建立历史。测试用同一组按键和初始种子，命中停顿、战斗步及后续局面可分叉。固定模式使用原有自主滑步，本地学习与模型融合使用按示范滑步。

本机 `%LOCALAPPDATA%/DemonsWithin/Builds/TacticsCheck-w04` 批次每格一局，最多 930 次固定更新或倒地结束。表中数字为心魔实际起手，模型列括号内是有模型计划号的起手数。

| 按键脚本 | 固定 | 本地学习 | 融合 |
| --- | ---: | ---: | ---: |
| 先静止，突刺后换延迟攻击 | 4 | 5 | 5（4） |
| 持续突刺 | 2 | 4 | 4（4） |
| 延迟攻击 | 4 | 6 | 6（5） |

三局融合共 20 个请求、20 次合法选择、17 次激活，选择延迟中位数 466 毫秒，第 90 百分位 533 毫秒。模型主导的 13 次起手中有 5 次模仿和 5 次收招反击，其余为既有战术。另记录到两次诱招后撤。验证了动作触发，无法用九局判断胜率、玩家上当率或候选顺序的独立贡献。

换招脚本中，第 18 步根据历史提前发出请求。第 681 步确认近期偏好改变，再次提前请求，返回后仍要等前一策略结束。回放的 0.96 秒、1.60 秒、9.33 秒和 16.75 秒分别为后撤诱招、跨局模仿突刺、收招反击和本局模仿。模型记录和本地动作分开计数。

随包启动器初次短测 W05 的空提示预热只加载了权重，前几次请求连续超时。改成实际生成两个词元以内的预热后，W06 从随包 Ollama 的独立端口复测，每局最多 670 次更新。15 次请求均返回，13 次激活，两次因前提变化拒绝。不能排除首次运行缓存对后续复测的影响。局内超时仍为三秒。编辑器 `DEMONS_TRACE_SUITE=8` 另检查禁用画像、旧响应、重复分支、跨目标分支和重规划最短间隔。

## 跨局记忆对照

2026-12-14 使用编辑器批处理入口 `DemonsWithin.DuelExperiment.Run`，环境变量 `DEMONS_TRACE_SUITE=8`，`DEMONS_EXPERIMENT_DIR` 指向尚不存在的输出目录。批次 `experiments-1214/v02` 中的 `style.csv` 与 U03 的 72 局单局对照逐字节相同。所有测试用独立存储键，不读写玩家正式档。

先分别在三份档案用突刺、地面左键和延迟攻击示范，保存后重开。保持玩家静止，每档使用 9、42、217 三个种子，另以「仅本局」跑相同输入。读取 `memory.csv` 中心魔实际起手，包含启动后同一步被打断的情况。

| 开局档案 | 3 次重复中真正改变起手的局数 | 触发步 | 说明 |
| --- | ---: | ---: | --- |
| 仅本局 | 0 | — | 初始起手沿用延迟攻击 |
| 记忆一 | 3 | 61 | 改为突刺 |
| 记忆二 | 3 | 61 | 改为 Lucy_Fist05_1_Root |
| 记忆三 | 3 | 195 | 第一招恰好相同，后续实际改招才算历史贡献 |

另在突刺档改用延迟攻击的脚本中，旧偏好未执行，记录到四次来自本局的延迟模仿。用构造的局末样本另测混合偏好淘汰、连续三局突刺后的两局反转、坏档保护和清空隔离。三次静止重复产生相同轨迹，适合做回归检查，不能据此推算真人识别率。Windows 另外验证了跨场景记忆、重启读档与回放只读。

## 单局模仿对照

2026-12-14 使用编辑器入口 `DemonsWithin.DuelExperiment.Run`，设置 `DEMONS_TRACE_SUITE=7` 和全新目录 `DEMONS_EXPERIMENT_DIR`。本机批次为 `experiments-1214/u03`。固定输入每 50 或 105 次更新尝试一次，偏移 1、13 或 26 次更新，单局上限 1200 次更新，死亡提前结束。四种输入各有六组开局，每组依次运行旧规则 original、仅跟随滑步 movement、跟随滑步并模仿起手与节奏 full。无模型请求。共 72 局。

| 玩家脚本 | 原版同招起手 | 仅跟随滑步 | 开启全部模仿 | 其中实际改招 |
| --- | ---: | ---: | ---: | ---: |
| T 突刺 | 0/18 | 0/25 | 18/30 | 18 |
| E 延迟攻击 | 6/30 | 6/33 | 30/45 | 24 |
| 左键地面起手 | 6/31 | 6/33 | 18/30 | 12 |

`style.csv` 的分母是心魔实际起手次数。动作先启动、同一步被打断，仍计为起手。全功能组的 18 局攻击脚本中，玩家未示范滑步，心魔本地滑步 0 次。另 6 局只示范滑步，心魔滑步 25 次，均有更早的示范。`attacks.csv` 中快慢突刺脚本各有 9 次模仿，平均设定等待分别为 0.798、1.452 秒。这是起手后排定的等待值，真实出手还受硬直、防御、距离等影响。

该实验比较整组规则。movement 与 full 使用相同滑步条件，后续距离随选招和节奏分叉。数据说明动作分布发生变化，尚无法分离节奏和招式各自的胜率贡献，也不能替代真人感知测试。

## 滑步来源与追击对照

单人原版的 `DuelOpponent.Approach` 在需要接近、已经冲刺、无来招、步法冷却结束且距离处于 (3.25, 4.7) 米时可以滑步。AI 对练的接近节点另要求对手正在后撤。模型的 `slide_intercept` 可由后撤证据或持续拉开距离进入候选。实际执行还要通过距离、冲刺等条件。三者都不要求玩家先展示滑步。用 `RecordStep`、`IsSliding` 和动作版本确认实际起动，模型来源还要求计划号和分支吻合。

12 月 14 日用编辑器批处理入口 `DemonsWithin.DuelExperiment.Run`，每套设置新的 `DEMONS_EXPERIMENT_DIR`。无模型请求，每局最多 1500 次固定更新，死亡提前结束。匹配脚本、开局编号与反应随机种子。脚本根据来招反应，后续输入会随对局分叉。17 个开局中的 1 号用于静止对照，其余开局有不同起始移动。净伤害为玩家掉血减去心魔掉血。

| 批次 | 验证方法 | 结果 |
|---|---|---|
| T01～T02 | `DEMONS_TRACE_SUITE=5`，7 个脚本 × 17 个开局 × 3 种策略 | 357 局玩家实际滑步为零。完全静止的 1 号样本关闭或开启适应均在第 14、588、1162 步滑步。只在持续后撤时滑步则三次都未触发 |
| T03 | `DEMONS_TRACE_SUITE=6`，9 个脚本 × 新编号 224～239 × 4 种策略 | 576 局。原版、只追退、按有效交手限次、限次并允许历史权重提前触发分别滑步 607、268、50、50 次。相应总净伤害为 30113、31995、32413、32413 |
| T04 | Windows 单人和 AI 对练录制、回读及旧版示范片兼容检查 | DWM2 增加滑步来源与起手战术，DWM1 不推测来源 |

在 T03 持续逃跑脚本中，原版和限次版分别滑步 215 次和 20 次，至少造成一次玩家掉血的局数分别为 0/16、16/16。限次版把再次滑步推迟到有效交手计数发生变化后。这是规则改变。额外开放历史权重的 144 组全部与限次版一致，不能由此推断真人表现或模型策略的贡献。中途切换规则的手动对局只适合体验，不纳入配对实验。

运行 `py -3 Tools/duel_slide_audit.py <实验目录> --suite t01` 或 `--suite t02` 核对完整配对、实际滑步与行为事件。输出的 `historyChanged` 对比开关历史权重的两组记录，忽略唯一对局编号。

## 战术评估与失败案例

R01～R04 只在编辑器和离线报告中使用。打开生成的 HTML，默认看到原招、按预测换招、冻结收益表、固定突刺和固定延迟招的配对对照。固定招也要等到同一个选招机会。切换 1.2 秒与 2.4 秒可检查结论是否依赖结算时间。

- **行为画像**读取原招对照片段，也能导入单人记录或带 `record` 的 `.trace`。只统计已结束且标为 `Eligible` 的交手，起手时忙碌、距离过远等分别列出。按有效交手顺序分成两段。反应时间用战斗步差乘以每步秒数，跳过等待和缺失时间。单段变化不足以确定玩家风格。
- **失败案例**在相同时间窗内找出被其他实测动作超过的决策，区分直接亏损、保留原招错失收益、换招仍有更优解。可导出含决策快照、各分支统计和原招交手记录的 JSON。切换到行为画像后，虚线框标出预测依据。对手可能因换招改变反应，所以标签按原招分支核对。
- **复核样例**在 2.4 秒、冻结收益表下选择 `passive-random-194`。第 587、721、878 步记录后撤、格挡、后撤。第 1115 步预测格挡，原招下第 1122 步确实格挡。原招、突刺、延迟招的净伤害分别为 40、29、6，心魔均未掉血。收益表选突刺，少打 11 点。

### 选招与验证口径

`duel_value.py` 从 M03 两批、N02 一批共 384 组中取 144 次有效选招，按原招和预测类别分组。每个开局编号内先平均相对原招的净伤害差，再对编号等权重抽 4000 次，取 2.5% 和 97.5% 分位附近的值。至少 8 个开局编号且区间下界大于零才考虑换招，选下界更高的动作。七种组合中四种选突刺，其余保留原招。该筛选用于实验，未做多重比较校正。

冻结后用编号 176～207、四种反应脚本、允许反击与不反击两类条件形成 256 组。每组从同一开局实际运行五次。只改首次合法预测的出招，计入起手后最多 120 个固定更新步，提前结束沿用终值。净伤害为对手掉血减去心魔掉血。162 组未触发按增益零保留。核验五路决策前状态、动作执行、分支血量及证据步。按编号整组重抽，保留同编号所有脚本和反击条件。

| 2.4 秒对照 | 实际改招 | 优于原招 | 劣于原招 | 相对原招总增益 |
|---|---:|---:|---:|---:|
| 按预测换招 | 84 | 50 | 34 | +667 |
| 冻结收益表 | 63 | 58 | 4 | +1685 |
| 固定突刺 | 81 | 65 | 14 | +1778 |
| 固定延迟招 | 59 | 23 | 36 | +207 |

收益表相对固定突刺每组平均 −0.363 点，95% 重抽区间为 [−0.871, +0.027]。仅 18 组动作不同，均为原招 `Lucy_Kick_Combo03_1_Root`。收益表有 4 次换招亏损和 7 次保留原招错失收益。事后用相同历史数据只按原招重新估计，94 次选招无一改变。此检查复用已运行的动作结果，保留原触发条件。预测后撤 40 次、命中 17 次，预测格挡 54 次、命中 46 次。结果仅适用于这批脚本和短时间窗，不能推断真人整局胜率。

### 本地复现

在工程根目录用 PowerShell 7.4 以上运行，先关闭该工程的编辑器。`$root` 下需有 `m03/payoff.json`、`m03/counter.json` 和 `n02/counter.json`。每次使用新目录，保留原始证据。

```powershell
$root = "$env:LOCALAPPDATA/DemonsWithin/Web/protocol-qa/experiments-1214"
$run = "$root/value-$(Get-Date -Format yyyyMMdd-HHmmss)"
$unity = "C:/Program Files/Unity/Hub/Editor/6000.6.8f1/Editor/Unity.exe"
py -3 Tools/duel_value.py $root --freeze "$run-rules.json"
if ($LASTEXITCODE) { throw "Freeze failed" }
$job = Start-Process $unity -PassThru -WindowStyle Hidden -Wait -Environment @{
  DEMONS_PAYOFF="3"
  DEMONS_VALUE_RULES="$run-rules.json"
  DEMONS_EXPERIMENT_DIR=$run
} -ArgumentList @("-batchmode","-nographics","-projectPath","`"$PWD`"","-executeMethod",
  "DemonsWithin.DuelExperiment.Run","-logFile","`"$run.log`"")
if ($job.ExitCode) { throw "See $run.log" }
py -3 Tools/duel_value.py $root --review $run --json "$run/review.json" --html "$run/review.html"
```

## 记忆与实战行为树

### Q01 记忆变化

在时间轴选择后撤或提前弹反。曲线按有效交手编号更新，横轴标出这次交手的起手步，点击时跳到结算后的下一步。选择一个距离后，整条曲线都按这个距离重算。默认跟随当前角色距离。没有逐步数据时按最近的有效交手距离回算。记录缺失时停用曲线。

每结算一次有效交手，旧样本的权重乘以 0.88，与经过了几秒无关。后撤统计全部有效起手，提前弹反统计快攻。同距证据权重不足 2.35 时合并各距离。习惯估计为（对应反应权重 + 0.5）除以（总权重 + 2）。初值为 25%。证据达到 2.35 且估计达到 58% 后才满足习惯门槛，选招另有距离、冷却和其他前提。这个数值与交手开启后 `DuelResponseModel` 给出的预测可能不同。

### Q02 实时节点

使用本轮源码运行单人血月对战，按 F6 切换右侧面板，再按一次恢复。无需启用逐步导出。面板显示当前战斗步、判定距离与冷却、节点状态、行为意图和新动作。优先展示当前节点及其之前的节点，最多五行。提前返回时会显示无节点接管。训练、双 AI 和相机设置不使用该面板。

`DuelOpponent.LiveTree` 保存当步条件，`StateAt` 读取实际节点状态，`RecordStep` 记录动作输入与起动。重开清空。用 `DEMONS_TRACE_SUITE=4` 运行血月编辑器实验，对三个脚本分别开启面板状态及完整追踪。控制组与追踪组的输入、行为、机会及结算一致。4346 步包含五类活动节点。无画面测试无法验证 F6 实际键入、布局和窗口显示。

### Q03 损益归因

重新生成换招复盘时，每个观察长度独立归类。未触发、触发但未改招先单列，其余按原策略下的反应与预测是否一致，以及相对原策略净伤害的正负归类。三批共 384 组，未触发 240 组、未改招 17 组、实际改招 127 组。120 次固定更新内，猜对后获益 53 组、吃亏 31 组、持平 2 组，猜错后获益 34 组、吃亏 7 组。第 103 号后撤先行脚本改招后对玩家少造成 31 点伤害，心魔多损失 6 点，合计少 37 点净伤害。60 次更新只记录净值，不进行拆分。这一分组不能证明误判导致损失。

### Q04 格挡后调整门槛

新增第 160～175 号，16 个开局编号各搭配 7 种反应脚本与 2 种策略。固定规则为跨招式后撤预测平时要求一次证据，如果此前 24 秒内出现过已结算的有效格挡，则要求两次。该条件不读取本次结果，与同招式预测分开。

| 同一批 224 局 | 命中 | 误报 | 漏报 |
| --- | --- | --- | --- |
| 正式规则要求两次 | 43 | 14 | 480 |
| 始终要求一次 | 85 | 172 | 438 |
| 根据近期格挡调整 | 77 | 78 | 446 |

两类交替脚本合计 165 次真实后撤，调整后命中 0 次，误报 12 次。该条件只用于离线复核，未调整正式决策。使用下方血月实验命令前设置 `$env:DEMONS_TRACE_SUITE = "4"`，运行完成后清除此变量。该批次包含追踪记录与 `guard-check` 目录。保留原始对局，选择新的输出文件名。

```powershell
Remove-Item Env:DEMONS_TRACE_SUITE -ErrorAction SilentlyContinue
$root = Join-Path $env:LOCALAPPDATA 'DemonsWithin/Web/protocol-qa/experiments-1214'
py -3 Tools/duel_inspector.py --verify "$root/q02" --out "$root/q02/memory.html" "$root/q02/adaptive-retreat-21.trace" "$root/q02/adaptive-alternating-103.trace" "$root/q02/adaptive-flip-54.trace"
py -3 Tools/duel_lab.py "$root/p04" --history "$root/l02" --guard "$root/q02" --out "$root/q02/lab.html" --report "$root/q02/summary.json"
py -3 Tools/duel_payoff.py "$root/m03/payoff.json" --counter "$root/m03/counter.json" --wide "$root/n02/counter.json" --html "$root/q02/attribution.html" --out "$root/q02/passive.json"
```

## 对局研究室

P02～P04 用同一份离线 HTML 展示三类证据。双局页使用三组配对追踪，热图和阈值页另用四批脚本共 576 局、10627 次已结算交手。不同页面的开局编号可能相同，请按批次、模式、脚本和局号区分。

### 复现

分别用新目录运行下文血月编辑器入口 `DemonsWithin.DuelExperiment.Run`。历史批次使用默认环境，生成 `sweep`、`audit` 和 `sequences`。新批次使用 `$env:DEMONS_TRACE_SUITE = "3"`，生成三组对照和 `unseen`。本机分别为 `experiments-1214/l02` 和 `experiments-1214/p04`。将以下变量指向对应目录，使用未占用的输出文件名。

```powershell
Remove-Item Env:DEMONS_TRACE_SUITE -ErrorAction SilentlyContinue
$root = Join-Path $env:LOCALAPPDATA 'DemonsWithin/Web/protocol-qa/experiments-1214'
$history = Join-Path $root 'l02'
$fresh = Join-Path $root 'p04'
py -3 Tools/duel_lab.py "$fresh" --history "$history" --out "$fresh/lab.html" --report "$fresh/lab-scores.json"
```

### 双局对比

`VerifyPairedTrace` 先让固定策略面对会反应的脚本。保存每个有效战斗步的移动和格挡，然后按同一种子重跑固定策略两次和自适应策略一次，略过命中停顿。这三组脚本没有攻击按键。固定策略的两次逐步快照必须一致。页面允许导入两份完整的单人追踪，检查版本、步长、初始角色状态、逐步时间和已记录输入，只使用共同长度。手动导入时不能证明隐藏状态或场景完全相同。

两组出现差异的脚本都在第 576 步由近期格挡触发延迟攻击候选，直到第 614 步才实际出招。第 620 步出现生命差异。持续后撤第 21 号在 1432 步内两边的动作相同。冻结玩家输入适合排查第一处分歧，不能推断真人在分歧之后的反应。

### 应对热图与阈值实验

热图只把 Eligible 计入比例。按距离和起手点击单元格可查看该格全部有效交手，优先列出选中的反应。忙碌、范围外等排除项另可点击，原始记录按文件和起手步回查。

离线回算按整局清空记忆，只读当前起手之前已结算的反应。原规则需同距离的两次后撤证据，最多保留 24 秒。只在跨招式迁移分支调整最少证据 1～3 次和记忆 4～24 秒，每 4 秒一个取值。同招式预测、反应窗口及撤销条件保持不变。先用第 4～15 号 96 局按 F1 选参，F1 为精确率与召回率的调和平均值。第 16～31 号 128 局及第 32～47 号 128 局用于历史复查。新增第 144～159 号 224 局固定比较原参数和筛选结果。生成器逐一核对原规则回算和 Unity 记录中的预测状态、反应及证据。未明确预测时发生的后撤计作漏报。

| 新增 224 局 | 后撤命中 | 误报 | 漏报 | 精确率 | 召回率 |
| --- | --- | --- | --- | --- | --- |
| 2 次，24 秒 | 37 | 20 | 452 | 64.9% | 7.6% |
| 1 次，24 秒 | 98 | 131 | 391 | 42.8% | 20.0% |

降低证据门槛使持续后撤命中由 36 增加到 66。两类交替脚本合计 137 次真实后撤，两个规则均未命中，误报从 0 增到 43。该实验只统计跨招式迁移与同招式规则，不合并另行记录的交替预测。保留游戏原参数。各局共享脚本和开局，不能按独立真人解释。

## AI 决策时间轴

若要在游戏里拖动录像、看人物动作或切换视角，请从主菜单进入[对局回放](DuelReplay.md)。下面是面向开发和研究的离线工具。

本地直接打开 [duel_inspector.html](duel_inspector.html)，点击“导入本地记录”。接受单人 F3 导出的 JSON、单局遥测 JSON、带 `record` 的单局对象或下述 `.trace`。浏览器不会发起网络请求。旧记录只重建事件和已保存的请求上下文。每个文件对应一局，不拼接其他局的角色位置或模型解释。

### 采集与导出

1. 在包含本次代码的 Unity 编辑器或重新构建的 Windows 程序上使用。用 `-duelTrace` 参数启动，或在启动前设置进程环境变量 `DEMONS_DECISION_TRACE=1`。默认关闭。WebGL、训练和双 AI 不启用这套逐步导出。
2. 进入单人血月对战，按 F3 导出。普通 JSON 旁会多出同名 `.trace`，目录为 `Application.persistentDataPath/Duels`。仅手动导出包含逐步数据，自动上传的对局记录保持原格式。重开清空，最多保存最近 6000 个战斗步，按 50 步每秒约两分钟。超出时起点后移。模型请求与对局细节可能包含本机调试信息，分享前检查内容。
3. 拖动滑块、输入步号或在页面空白处使用左右键。用事件筛选器定位起招、误判和受阻。点击证据步、请求事件或最近事件回查。内置样本可通过地址末尾的 `#对局序号-战斗步` 定位，序号从 0 开始。导入的记录只在当前页面有效。

### 怎样读一帧

- 横轴是 `DuelArena.AdvanceFrame` 递增的战斗步。暂停、命中停顿和渲染帧不会产生额外决策。俯视图显示决策前的角色位置和最近 36 步轨迹。
- `DuelOpponent.Decide` 记录距离、动作阶段、习惯权重与本步递减后的冷却。`TraceSelection` 读取实际节点和意图，`DuelRecording.Trace` 保存动作执行及结算后的双方状态。行为树提前返回时，未检查节点没有评估结论。最近起手的预测在观察器打开交手后才产生，不一定参与这次选招。
- 旧模型对局从 `requestId` 和 `planId` 查请求、选中、采纳、受阻、实际使用与结束。候选来自请求记录。看不到未记录的模型内部推理。下方可展开本步原始记录。时间轴标记与“整局诊断”使用全局信息，其余面板只显示截至选中步的记录。
- 整局诊断按请求号统计。采纳后出现结束且未见 `used` 才计入结束未用。只见半段记录则归入未完成或记录不足。明确预测和交替预测任一与已结算的有效反应不同，该交手计一次异常。

### 复测与打包

先按下方批处理方法使用新的目录运行 `DemonsWithin.DuelExperiment.Run`，启动前设置 `$env:DEMONS_TRACE_SUITE = "1"`。该分支对同三个脚本分别开关记录并保留控制组与追踪组。本机批次为 `experiments-1214/o01b`。

```powershell
Remove-Item Env:DEMONS_TRACE_SUITE
$d = $env:DEMONS_EXPERIMENT_DIR
py -3 Tools/duel_inspector.py --verify "$d" --out "$d/inspector.html" "$d/adaptive-retreat-21.trace" "$d/adaptive-alternating-103.trace" "$d/adaptive-flip-54.trace"
```

三组分别记录 1432、1447、1467 步。去掉局号后控制组与追踪组的普通记录一致。另有两局旧 Web 对战取自 `week1-1214-b/batch.jsonl` 前两行。编辑器批处理完成了追踪采集和对照。未单独打包或测试 Windows 发行版的 F3 导出。

## 编辑器复测与交互复盘

在工程根目录用 PowerShell 执行。先关闭占用同一工程的编辑器。使用与工程一致的 Unity 版本和 Python 3.11 以上。每次传入新的输出目录，保留批次之间的原始差异。编辑器进入 Play Mode 后由测试代码退出，命令不要追加 `-quit`。

```powershell
$editor = "C:\Program Files\Unity\Hub\Editor\6000.6.8f1\Editor\Unity.exe"
$root = Join-Path $env:LOCALAPPDATA "DemonsWithin\Web\protocol-qa"
New-Item -ItemType Directory -Force -Path $root | Out-Null
foreach ($method in "RunTraining","Run") {
    $env:DEMONS_EXPERIMENT_DIR = Join-Path $root ("experiment-" + $method + "-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
    $process = Start-Process -FilePath $editor -WindowStyle Hidden -PassThru -Wait -ArgumentList @(
        "-batchmode", "-nographics", "-projectPath", ('"' + $PWD.Path + '"'),
        "-executeMethod", "DemonsWithin.DuelExperiment.$method",
        "-logFile", ('"' + $env:DEMONS_EXPERIMENT_DIR + '.log"'))
    if ($process.ExitCode -ne 0) { throw "查看 $env:DEMONS_EXPERIMENT_DIR.log" }
}
py -3 Tools/duel_replay_view.py $env:DEMONS_EXPERIMENT_DIR
```

- 训练入口通过 `TrainingArena` 跳转到血月场景。检查双方角色、训练标志和 `training.txt`。第二轮直接打开血月场景，检查非训练标志，更新战斗并生成以下文件。两轮均不检验菜单鼠标交互或渲染画面。
- `retreat.json`、`window-*.json` 和 `switch.json` 隔离历史与当前局面。使用固定追击回复、近距复位和加速的复查，现实时间过期条件需在正常速度下另测。按 `startStep` 关联候选证据，按 `planId` 追踪计划的实际执行。
- `replay.json` 保存随机种子、规则版本、输入、固定步长和每步关键状态。第一个非空输入缓冲是检查点。还原时从局首重放输入前缀，不支持任意内存快照或跨平台恢复。三次重放必须与原始记录逐步相等。`timing.json` 的 `firstDifference` 为零起算的更新序号，-1 表示未发现差异。计时包括固定更新与状态采集，排除导入、渲染、推理和逐步比较。参考组按固定步长主动等待。
- `branches.json` 从首次滑步前一刻重建三条轨迹。后续玩家输入不变，只替换心魔的初始指令，等待仍有惯性。打开 `replay.html` 对照每次更新的距离、动作阶段和血量。上半页为受控变招，下半页为另一条固定模式轨迹。
- `continuous/` 固定种子 1214，固定与自适应各跑 6 条输入，分别在可见起手后第 1 至 6 个战斗步沿双方连线后撤，持续 18 步或直到起手变化。每局最多 1,500 次固定更新，局内不复位。短延迟只为测试边界。脚本回算历史并核对实时记录的预测状态、样本量和反应，写入 `continuous.json`。固定模式也会记录预测，记录预测和使用预测是两件事。

`continuous.json` 中的 `ignoreClipOffline` 在同一批交手上略去片段名，保留起手、距离、反应、时间和有效性筛选不变。`changedPredictions` 给出与原规则不同的预测步。这个对照不改变正在运行的对手。

### 连续交手对照和后撤证据

在编辑器复测生成 `continuous`、`holdout`、`sweep`、`audit` 四个子目录后执行以下命令，输出路径必须是新文件。四组分别为原连续脚本、留出脚本、扩大延迟范围和单独复测。最后一组在 500 至 850 步之间改变策略。按记录文件重置历史。

```powershell
$batch = $env:DEMONS_EXPERIMENT_DIR
py -3 Tools/duel_retreat_report.py "$batch/continuous" --include "$batch/holdout" --include "$batch/sweep" --include "$batch/audit" --out "$batch/retreat-report.json" --html "$batch/retreat-report.html"
```

打开 HTML 切换对战组和输入序号。点击起手步查看预测，再点击同距证据步返回历史交手。脚本以 `strict`、`beforeReset` 和 `transfer` 分别回算严格匹配、静止撤销前和最终策略，逐项检查实际记录中的状态、样本量、预测反应、来源和证据步。旧记录按其字段选择对应版本。计算口径与反例见[连续后撤预测](../Docs/RetreatPrediction.md)。

## 本机批量验证血月对战

使用已预热的独立 Web 测试环境，地址限定为本机 IPv4 回环。需要 Node.js、可由 Node 加载的 Playwright、Microsoft Edge 和 Python 3.9 以上。测试从主菜单点击血月对战，使用真实模型服务，把浏览器发出的对局记录截取到本地。服务端的上传和入库需另测。

在工程根目录执行以下示例。端口按本机测试服务调整，输出目录须为新目录。末尾两个参数是重复次数与每段脚本的目标秒数。

```powershell
node Tools/Web/duel_batch.cjs http://127.0.0.1:18771 ./trial-01 1 18
python Tools/duel_batch_report.py ./trial-01/batch.jsonl --out ./trial-01/report.json
```

每轮依次切换 LLM、本局自适应和固定模式。每种模式先反复后撤、停步、前进，再跑同样开局并在过半后的下一周期改为短退、F 格挡、快击和前进。每局重开后核对模式，逐局写入原始记录。中断后可分析已写入的完整行，重试用新的目录。每轮预期 6 个不同局号。

到时重开记为 `abandoned/reset`，只用于行为分析。按键时间以现实时间为准，`guardInputStep` 和 `counterInputStep` 是实收输入步，实际反应见 `responses`。按局号和 `movement` 中的战斗步、计划编号追溯滑步。`pursueWithEvidence` 统计选中追击且引用历史证据的次数，选中后仍可能被拒绝。`planAttackStarts` 统计已结算交手中有计划编号的起手，包括无效应对机会。截断记录保留明细并排除在行为汇总之外。真人意图、胜率和因果关系需要各自的对照。

在 `choicePairs` 中，以每个 `selected` 事件对应的原始请求候选为输入，在同一回复步记录按顺序选第一个目标和前两个分支的规则结果。核对 `requestId` 和窗口号，分支顺序保留原值。没有选中的请求不进入配对。这里只比较选策，执行收益需要另跑对局。

把命令末尾的 `1 18` 替换为以下测试名，每次使用新目录。

- `reset` 暂存第一局的真实回复，重开后才尝试送达。新局首次请求延迟至超时，再放行后续请求。`reset.json` 中的两局原始数据可检查旧策略、超时步、本地动作和后续模型选择。
- `demo` 连续录制模型、本局自适应、固定三段变招脚本。输出无声画布录像 `duel.webm` 与 `segments.json`。按 `startMs` 找分段，用 `record.matchId` 查原始记录。战斗步乘 `fixedStepSeconds` 用于估算片段内位置，受击停顿和渲染延迟会影响精度。

对战分出胜负或打平后，游戏更新本机局数和胜负。启用内测上传时，交手中返回主菜单或正常关闭游戏会提交「未完成」记录，包含离开前的输入和决策。未完成记录在面板上单独统计。关闭时若未收到服务器确认，重开游戏后补传。强制结束进程、崩溃、训练和手动重开不生成这类记录。

## 在内网电脑上启动

使用 Python 3.9 或更新版本，数据库放在本机。以下 PowerShell 命令在工程根目录执行。

```powershell
py -3 Tools/start_duel_telemetry.py
```

默认后台监听 `127.0.0.1:8765`。启动脚本会生成 `demons-telemetry.json`、写入服务 PID，并检查 `/health`。内网联测时传入 `--host <主机内网 IPv4>` 和 `--allow-subnet <内测网段 CIDR>`。接收端会拒绝网段外的连接。可用 `--data-dir` 指定数据库、配置和日志所在目录。

如果 Windows 域防火墙拦截其他电脑的连接，需要由有权限的管理员给监听地址开放 TCP 8765 入站，规则限于域配置文件和内测网段。当前启动使用的网卡地址是 `172.20.188.43`，网段是 `172.20.188.0/23`，数据目录是 `%LOCALAPPDATA%\DemonsWithin\PlaytestServer`。跨网段部署可在内网反向代理终止 HTTPS。内测令牌只授予上传权限。汇总和导出均从服务器本机执行。

将下面的文件命名为 `demons-telemetry.json`，和打包出的游戏可执行文件放在同一目录。将地址换成接收服务器的内网 IP，令牌填入启动服务器时使用的同一值。安装目录和令牌只发给参加内测的同事。也可以使用 Unity 的 `Application.persistentDataPath` 下的同名文件覆盖安装目录配置。

```json
{"enabled":true,"endpoint":"http://127.0.0.1:8765/v1/matches","token":"REPLACE_WITH_PLAYTEST_TOKEN"}
```

有启用的配置时，菜单会显示记录提示。记录以随机安装 ID 关联同一客户端。数据来自对战中的游戏输入事件、策略候选、模型输出、采纳或拒绝理由、动作和命中。客户端不读取系统级键盘事件。网络断开时文件进入本机待发目录，服务恢复后重试。服务用 `matchId` 去重，客户端在收到确认后删除待发文件。未完成的局外输入不进入记录。首轮联测后可删除内测配置停止上传。

## 本机对局面板

接收服务运行时，可启动独立的只读面板。以下命令使用当前服务的数据目录和接收地址。

```powershell
py -3 Tools/duel_dashboard.py --db "$env:LOCALAPPDATA/DemonsWithin/PlaytestServer/rounds.sqlite" --receiver-host 172.20.188.43
```

打开 [本机面板](http://127.0.0.1:8766/)。页面每 5 秒刷新状态和最近对局。点击接收时间可查看操作、决策和出招。面板监听本机回环地址，读取同一 SQLite 数据库。标为「验证局」的记录来自 Unity 上传验证，训练集可依据 `validationRun` 排除它们。

对局明细里的「玩家反应回放」并排显示出招前的预测和随后实际发生的反应。新版客户端记录实时预测，旧局根据当时已经结束的交手回算。预测按起手动作、动画和距离分开统计，只看最近 7.5 秒内最多 8 次有效交手。至少两次同类反应且证据足够才给出预测，玩家第一次变招后转为复查。重开时从头观察。

## 数据格式和导出

每局一个 UTF-8 JSON，`schemaVersion=3`。以 `POST /v1/matches` 发送，`Content-Type: application/json`，`Content-Encoding: gzip`。SQLite 保存完整压缩记录和用于统计的结果字段。导出的 JSONL 每行一局。

| 字段 | 内容 |
|---|---|
| `matchId`, `clientId`, `arena`, `gameVersion` | 对局、安装、场景和版本标识 |
| `rulesVersion` | 本局锁定的签名规则版本。内置规则为 `builtin`，早期客户端可能省略此字段 |
| `outcome`, `finishedUtc`, `playerHealth`, `demonHealth` | 对局结果和结束状态。`abandoned` 表示未完成 |
| `exitReason` | 未完成时为 `menu`（返回主菜单）或 `quit`（关闭游戏） |
| `fixedStepSeconds`, `step`, `input` | 输入的模拟步、动作名、触发阶段与移动轴 |
| `llm` | 模型观察窗 `contextJson`、候选、所选条件分支、超时或拒绝原因、实际动作 |
| `opponentBehaviors`, `strikes`, `opportunities` | 行为来源、实际动画、打击结果和观察样本 |
| `dropped*` | 超长对局中滚动记录覆盖的条数。训练前可筛掉不完整样本 |

```powershell
py -3 Tools/duel_telemetry_server.py --db ./PlaytestData/rounds.sqlite stats
py -3 Tools/duel_telemetry_server.py --db ./PlaytestData/rounds.sqlite export --out ./PlaytestData/rounds.jsonl
```

导出反应预测训练样本时，每行是一轮有效交手，包含出招时的上下文、已完成的历史反应，以及随后发生的标签 `actual`。验证局和交手记录被截断的对局默认跳过。做离线评估时按整局和安装 ID 切分，结束后的 `actual`、`result`、`endStep` 和 `responseStep` 只能用于标签、评估或筛选。

```powershell
py -3 Tools/duel_response_replay.py --db "$env:LOCALAPPDATA/DemonsWithin/PlaytestServer/rounds.sqlite" --out ./response-training.jsonl
```

## 按安装和整局留出的模型对照

留出表示把完整安装组保留给评估。使用新的输出路径。先生成数据集并运行离线回归，最后一条命令依赖已启动的本机 Ollama，端口按实际调整。默认模型为 `qwen2.5:1.5b` 和 `qwen3:4b-instruct-2507-q4_K_M`，可用 `--models` 指定本机已有的两个名称。

```powershell
$db = "$env:LOCALAPPDATA/DemonsWithin/PlaytestServer/rounds.sqlite"
py -3 Tools/duel_response_replay.py --db $db --split-dir ./split-01
py -3 -m unittest discover -s Tools -p "test_duel*.py"
py -3 Tools/duel_holdout.py --db $db --split-dir ./split-01 --port 18772 --out ./comparison-01.json
```

`manifest.json` 记录剔除原因。验证、未完成、有截断、缺少身份或没有有效交手的记录不参与切分。安装标识经散列后分组，同一人换机器仍可能被当作不同对手。训练文件的 `labels` 只用于监督或评估。

模型对照只拿评估局的原始请求窗，过滤未来信息并复查分支合法性。使用完整观察 JSON、相同提示、温度 0 和相同输出约束。规则取首目标和前两个分支。每个模型另做一次预热，耗时从本机请求发出计至完整响应返回。每组串行运行，硬件负载与缓存会影响结果。这里的 3 秒只统计超时次数，没有模拟游戏取消请求。首选一致率不能换算成血量或胜率差异。
