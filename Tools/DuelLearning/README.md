# 从对战记录训练心魔

这里的脚本离线运行。游戏不训练，不读取标注文件。训练只更新本机 Qwen2.5-1.5B Instruct Q4_K_M 最后一层的下投影，导出独立的 LoRA。原文件 SHA-256 固定在 `fit.BASE_HASH`。训练原理、运行时路径和已测结果见[逐招判断](../../Docs/MoveLearning.md)。

12 月 17 日的 R6～R10 训练、对照和本机复核命令见[从观察到实际动作](../../Docs/CombatIntent.md)。对照整场请用 `field_score.py`，只复验决策请用 `crossover.py` 提取未重复的观察，再用 `worker.py` 逐个权重生成。

## 复查已有结果

请先将 `DEMONS_REPLAYS` 设为脚本对战记录的根目录，`DEMONS_BUNDLE` 设为包含 `lib` 与 `models` 的本机运行目录。原始对局、训练样本和权重不在公开仓库中。在项目根目录用 PowerShell 7 运行。Python 3.12、NumPy 2.3.5、Windows x64 和与头文件匹配的本机 GGML 动态库用于本次训练。设置 `$python` 指向有 NumPy 的解释器。复查已保存的 CSV 和战斗报告不需要启动 Unity 或推理服务。

```powershell
$python = "python"
$t = "Tools/DuelLearning"
$replays = (Resolve-Path -LiteralPath $env:DEMONS_REPLAYS).Path
$lab = "$replays/weightlab"
$adapter = "Training/DuelEcho/DuelEcho-1216.gguf"
$check = Join-Path $replays ("review-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $check | Out-Null
Get-FileHash $adapter
& $python "$t/compare.py" "$lab/data01/test.jsonl" "$lab/baseline/test.csv" "$lab/focus8/test.csv" $adapter "$check/review.html"
& $python "$t/battle.py" $replays $lab "$check/rounds.csv" bq01-candidate-feint=focus8 bq01-base-feint=base
& $python Tools/duel_move_review.py "$replays/bq01-candidate-feint" --require-target
& $python -m unittest discover -s Tools -p "test_duel_learning.py"
```

`compare.py` 读取与每份 CSV 同名的元数据 JSON。数据、推理程序、乱序种子、行号和权重必须匹配。只计真实解码。报告中的“标注”是预先选择的策略目标，不能直接换算成胜率。`battle.py` 读取每局 `match/round.json` 与 `match/MoveReports/*.json`，要求只有一局、正确的权重指纹、实时 GPU 推理。每局单独计分，复活或下次启动时补答的记录另行分析。

## 重做训练

需要保留实验目录内各场原始对局和帧记录，详见 `corpus.py` 的 TRAIN、DEV、TEST 与下列新增对局。这里只用脚本对局。不会扫描玩家私人记录。重新运行请使用新目录，原实验留作回退及比对。下方例子沿用上面的变量。

```powershell
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true  # PowerShell 7.3+
$bundle = (Resolve-Path -LiteralPath $env:DEMONS_BUNDLE).Path
$lib = "$bundle/lib/ollama"
$model = "$bundle/models/blobs/sha256-183715c435899236895da3869489cc30ac241476b4971a20285b1a462818a5b4"
$headers = "$replays/sdk-6c01da627"
$bin = "$check/worker"
& Tools/Build-DuelInference.ps1 -Includes $headers -Destination $bin
& Tools/Build-DuelInference.ps1 -Includes $headers -Destination $bin -CaptureFeatures
& $python "$t/corpus.py" $replays "$check/first"
& $python "$t/feedback.py" $replays "$check/first" "$check/data" --extra bp01-r4-rapid bp01-r4-left bp02-r4-punch bp02-r4-spin bp02-r4-mix
foreach ($split in "train","dev") {
    & $python "$t/worker.py" $bin $lib $model "$check/data/$split.jsonl" "$check/features/$split.csv" --capture
}
$env:OPENBLAS_NUM_THREADS = "2"
$env:OMP_NUM_THREADS = "2"
& $python "$t/fit.py" $lib $model "$check/data" "$check/features" "$check/fit" --rank 8 --lr 0.0011 --anchor 0.025 --dropout 0.03 --epochs 53 --seed 997 --synthetic 1.0 --balance 0.43 --batch 64
& $python "$t/worker.py" $bin $lib $model "$check/data/dev.jsonl" "$check/fit/dev.csv" --adapter "$check/fit/duel.gguf" --shuffle
```

若检测不到 VS 2022，可为两个编译命令指定 `-VisualStudio` 安装根目录。头文件只读并核对校验和。这里编译两个独立的推理工具，不构建 Unity 游戏。普通程序无法使用采集器的标签优先路径。两者都通过标准输入输出与调用方通信。

* `corpus.py` 先按完整对局分组。相同输入会跨组去重。保留测试题来自第一轮，第二轮不为它重写答案。新增训练集里的 `reconstructed` 只读当时已结算的结果，`counterfactual` 和 `style_control` 为人为构造。它们不算作新的实战局数。
* `worker.py --capture` 只采集训练和调参集。既有第一轮完整缓存时，`extend_cache.py` 可以验证旧行并只追加增量。没有缓存直接采完整集即可。采集 CSV 的选择字段经过教师强制，严禁计作正确率。
* `fit.py` 计算候选词元交叉熵，按调参集成绩和残差幅度选择轮次。用 `fit.json` 和 `learning.csv` 核对。种子相同也可能因 GPU、BLAS 或驱动浮点计算不同产生不同字节。原始候选的指纹及选取依据随权重留在 `Training/DuelEcho`。
* 测试集已经公开。今后的训练需要额外封存未用过的对局。对已发布的对照做复算时，先固定权重，再执行以下命令。使用相同运行环境、种子、两轮预热和候选乱序。

```powershell
$test = "$check/first/test.jsonl"
$weights = "$check/fit/duel.gguf"
& $python "$t/worker.py" $bin $lib $model $test "$check/base.csv" --shuffle
& $python "$t/worker.py" $bin $lib $model $test "$check/trained.csv" --adapter $weights --shuffle
& $python "$t/compare.py" $test "$check/base.csv" "$check/trained.csv" $weights "$check/new-review.html"
```

在带 `DEMONS_FILM_CHECK` 的专用实战测试中，进程变量 `DEMONS_FILM_QA=1`、`DW_QA_ADAPTER` 和 `DW_QA_ADAPTER_SHA256` 指定候选及其校验和。对照组应在全新进程里清空两个适配器变量，核实逐招报告中的 `answer.weights` 为 `base`。不要改用户全局环境变量。此实验路径不改变正式版的默认模型。

## 第三轮增量

沿用前面的变量和第二轮生成的 `$check/data`、`$check/features`。本机归档中的对应目录为 `$lab/data03` 与 `$lab/collect03`。第三轮不读取游戏内按键或玩家私有存档。训练集新增的 144 条和调参集新增的 48 条均为受控构造。两个集合的起手次数不同。保持对手连招一致的成对样本由 `pair_loss.py` 从已有训练反例提取。配对前核对来源、动作编号、候选列表、其余观察及分歧词元。

```powershell
& $python "$t/profile_controls.py" "$check/data" "$check/first" "$check/data04"
& $python "$t/extend_cache.py" $bin $lib $model "$check/data" "$check/features" "$check/data04" "$check/collect04"
& $python "$t/fit.py" $lib $model "$check/data04" "$check/collect04" "$check/refine8" --rank 8 --lr 0.00012 --anchor 0.015 --dropout 0.01 --epochs 21 --seed 3345 --synthetic 1 --balance 0.46 --pair-weight 0.045 --resume $adapter
& $python "$t/select_profile.py" $lib $model "$check/data04" "$check/collect04" "$check/comparison" "$lab/focus8" "$check/refine8"
```

这里的 `--resume` 只读取两个低秩矩阵，重新初始化优化器。成对损失让同一段压制在不同自身状态下具有相反倾向。常规交叉熵同时约束各自的选择。开发集上的成对正确率只在两条均答对时记一次。配对会复用同一个局面，不视为独立玩家。

## 同场景交叉回放

`crossover.py` 接收若干 `原模型场次=候选场次`。先独立检查两局的真实执行和权重指纹，再用原始指令、观察和候选重建题目。分组时排除已有训练、调参和保留集的输入，重复观察只计一次。`--exclude` 允许追加要排除的回放。以下命令复查本机已有数据。

```powershell
$r3 = "Training/DuelEcho/DuelEcho-1216-R3.gguf"
& $python "$t/crossover.py" $replays "$lab/data04" "$lab/data01" $r3 "$check/cross" br01-base-far=br01-r3-far br01-base-press=br01-r3-press br01-base-switch=br01-r3-switch --exclude "$lab/cross01/live.jsonl" "$lab/cross03/live.jsonl"
& $python "$t/pressure_check.py" "$check/cross/live.jsonl" "$lab/data04/train.jsonl" "$lab/data04/dev.jsonl" "$lab/data01/test.jsonl" "$lab/cross01/live.jsonl" "$lab/cross03/live.jsonl" --output "$check/probes"
```

分别对 `live.jsonl` 和 `pressure.jsonl` 使用上方的 `worker.py --shuffle` 调用，底模不传适配器，另外两次传第二、第三轮文件。每组保留 CSV 与同名元数据。对成对压力控制使用 `pressure_check.py pressure.jsonl base.csv r2.csv r3.csv`。每组五题分别覆盖低消耗、过半可闪、过半冷却、濒临破防可闪、濒临破防冷却。单题一致率与整组五题全对分开统计。这些题不能当作实际执行过的防守。

## 第四版、第五版与独立复查

第四版在第三版的基础上用架势与闪避任务增加一维。第五版从第三版重新开始，加入被打断的示范及对照，训练八维后再做同样的校准。下方复用本机保留的第三版和真实对局。保留输入的清单及已公开的旧题仅用于排除重叠。严禁把交叉回放、受控反例或盲测送给特征采集器。

```powershell
$env:OPENBLAS_NUM_THREADS="2"
$env:OMP_NUM_THREADS="2"
$r3 = "Training/DuelEcho/DuelEcho-1216-R3.gguf"
$r5 = "Training/DuelEcho/DuelEcho-1216-R5.gguf"
$prior = @("$lab/cross01/live.jsonl","$lab/cross03/live.jsonl","$lab/cross04/live.jsonl","$lab/controls04/pressure.jsonl")
& $python "$t/fit_pressure.py" $lib $model "$lab/data04" "$lab/collect04" $r3 "$check/margin04"
& $python "$t/interrupted.py" $replays "$lab/data04" "$check/data05" "$lab/data01/test.jsonl" @prior
$bin = "$lab/kernel01"
foreach ($s in "dev","train") {
    & $python "$t/worker.py" $bin $lib $model "$check/data05/$s.jsonl" "$check/collect05/$s.csv" --capture
}
& $python "$t/fit.py" $lib $model "$check/data05" "$check/collect05" "$check/repair8b" --rank 8 --lr 0.00012 --anchor 0.012 --dropout 0.012 --epochs 28 --seed 4364 --synthetic 1.0 --balance 0.40 --pair-weight 0.04 --resume $r3 --initial-scale 0.76
& $python "$t/fit_pressure.py" $lib $model "$check/data05" "$check/collect05" "$check/repair8b/duel.gguf" "$check/calibrate05"
Get-FileHash "$check/calibrate05/duel.gguf", $r5
```

本机复算用 `$lab/collect05` 可省去采集。特征由单独编译的采集程序生成，游戏程序无法加载教师强制通道。`fit_pressure.py` 仅用训练行拟合第九维，按调参集选择边距和正则强度。没有符合要求的结果时只写试验记录，不生成权重。新添的 `--initial-scale` 默认 1，缩放的只有旧适配器的输出增量。

```powershell
$games = "far","fade","rapid","switch"
$pairs = $games | ForEach-Object { "bs04-base-$_=bs04-r5-$_" }
$both = $games | ForEach-Object { "bs04-base-$_=base"; "bs04-r5-$_=calibrate05" }
& $python "$t/battle.py" $replays $lab "$check/check.csv" @both
& $python "$t/crossover.py" $replays "$lab/data05" "$lab/data01" $r5 "$check/cross05" @pairs --exclude @prior
$exclude = @("$lab/data05/train.jsonl","$lab/data05/dev.jsonl","$lab/data01/test.jsonl") + $prior
& $python "$t/pressure_check.py" "$check/cross05/live.jsonl" @exclude --output "$check/controls05"
& $python "$t/copy_check.py" "$check/cross05/live.jsonl" @exclude --output "$check/history05"
foreach ($part in "cross05/live","controls05/pressure","history05/history") {
    $inputPath = "$check/$part.jsonl"
    $dest = Split-Path -Parent $inputPath
    & $python "$t/worker.py" $bin $lib $model $inputPath "$dest/base.csv" --shuffle
    foreach ($v in "5","3","4") {
        & $python "$t/worker.py" $bin $lib $model $inputPath "$dest/r$v.csv" --adapter "Training/DuelEcho/DuelEcho-1216-R$v.gguf" --shuffle
    }
}
& $python "$t/compare.py" "$check/cross05/live.jsonl" "$check/cross05/base.csv" "$check/cross05/r5.csv" $r5 "$check/live.html" --bouts $replays
& $python "$t/pressure_check.py" "$check/controls05/pressure.jsonl" "$check/controls05/base.csv" "$check/controls05/r5.csv"
& $python "$t/copy_check.py" "$check/history05/history.jsonl" "$check/history05/base.csv" "$check/history05/r5.csv"
```

`battle.py` 同时校验 `round.json`、逐招报告以及画像和逐招权重指纹。字段 `brokenPairs` 按实际被第二招打断的攻击计数，`citedPairs` 按被再次引用的不同攻击计数，`mentions` 包含同一条证据被多次看见。`firstCounter`、`firstRepeat`、`noFollowUp` 以每个被引用的中断编号为单位，仅考虑随后实际执行的收招反击或模仿。`counterOrders` 按所有实际执行的收招反击计数。

`copy_check.py` 保持战术菜单不变，构造一次被打断、两次被打断、上次命中、无可比尝试四种历史。340 组里有 272 条与本次交叉回放重叠，其余是改写观察。四题一致率不能当作 1,360 次独立实战。

## 复查第二拍的出手时间与动画

使用上文的 `$games` 与 `$replays`。这些命令只读取已经录好的实战。初次调整模仿时机使用 `bs12`，保留等待前步态后使用 `bs15`。后者的两组共用同一个游戏程序集。

```powershell
$pairs = @($games | ForEach-Object { "bs15-base-${_}=base" })
$pairs += @($games | ForEach-Object { "bs15-r5-${_}=calibrate05" })
& $python "$t/battle.py" $replays $lab "$check/bs15.csv" @pairs
foreach ($batch in "bs12","bs15") {
    $recordings = $games | ForEach-Object { "$replays/$batch-r5-$_" }
    & $python "$t/beat_motion.py" "$check/$batch-motion.csv" @recordings
}
```

`beat_motion.py` 按原始行顺序对齐 `frames.csv` 和 `motor.csv` 的心魔轨道，时间戳不一致即报错。一个战斗步可能对应多个渲染帧。`newStarts` 空白表示缺少前一帧或区间本身没有被渲染，零表示没有新切入走或跑的起步动画。读取首个后续动作只用于复查。

## 在 Windows 编辑器使用已有权重

在停止播放时配置。推理程序与 Unity 编辑器通过本机管道通信。下方第一行只把普通推理程序复制进项目的 `Library`，把路径、程序指纹和权重选择保存在本机的 `UserSettings`，不写入安装目录。首次配置默认保留原连接。界面入口为 `Tools → Demons Within → LLM 战术`。

```powershell
& Tools/Set-DuelEditorInference.ps1 -Worker "$lab/kernel01/DuelInference.exe" -Bundle $env:DEMONS_BUNDLE
$env:DW_TEST_DUEL_CHOICE="DuelEcho-1216-R5"
$unity="C:/Program Files/Unity/Hub/Editor/6000.6.8f1/Editor/Unity.exe"
& $unity -batchmode -nographics --burst-disable-compilation -projectPath $PWD.Path -executeMethod DemonsWithin.DuelEditorInference.VerifyWorker -logFile "$check/worker.log" | Out-Null
Select-String -LiteralPath "$check/worker.log" -SimpleMatch "[DuelEditor]"
```

批处理只验证内存中的临时选择，不会改变编辑器已保存的选项，不会读取玩家历史。完成后进程退出。若缺少模型文件或本机计算环境不兼容，请核对文件与版本，切回原连接仍可使用原有配置。

