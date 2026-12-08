# 内测对局记录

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
