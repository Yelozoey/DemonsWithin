# Windows 内网热更新

客户端在主菜单检查更新。主菜单贴图通过 YooAsset 3.0.7 加载。心魔的候选生成参数和提示词偏好来自签名 JSON，Lua 可以调整已有候选的排序。首次离线启动使用内置贴图和战术规则。

已安装缓存时，客户端只下载缺失或损坏的文件。传入 `-demons-update-full` 可以重新下载目标版本的全部文件。磁盘缓存和清单放在应用数据目录的 `HotUpdate` 下。发布清单使用 RSA 签名，每个文件使用 SHA-256 校验。客户端验证资源和当前后端支持的策略内容后才保存版本指针。更新端暂时不可达或候选版本初始化失败时，继续尝试上一次成功启用的版本。

Windows Mono 和 IL2CPP 复用下载、验签、配置、Lua 和资源加载。Windows IL2CPP 构建需要安装与 Unity 6000.6.8f1 对应的 Windows Build Support。旧的 `--dll` 发布选项在 Mono 上仍可更新等待提示。IL2CPP 使用可随底包提前编译的 MoonSharp 解释器。MoonSharp 2.0.0 来自同名 NuGet 包的 `netstandard1.6` 程序集，许可证随程序集保存在 `Assets/DemonsWithin/Plugins/Lua`。

## 构建待发布内容

从工程根目录执行。准备 Python 3.11 及以上版本和 `cryptography`。已经生成过的签名私钥需要继续使用，私钥保存在 HTTP 目录之外。

```powershell
$unity = 'C:\Program Files\Unity\Hub\Editor\6000.6.8f1\Editor\Unity.exe'
$env:DEMONS_UPDATE_BUNDLE_OUTPUT = 'C:\DemonsWithinUpdates\bundles'
$env:DEMONS_UPDATE_ASSET_VERSION = 'art01'
& $unity -batchmode -nographics -quit -projectPath (Get-Location).Path -executeMethod DemonsWithin.Editor.DuelHotUpdateBuild.BuildReleaseAssets -logFile 'hot-update-assets.log'
```

构建器将 YooAsset 文件写入 `bundles/publish/art01/DuelLive`。仅改 JSON 或 Lua 时复用上次的资源包目录和版本号。

## 修改战术和战斗配置

`Payload/Tactics.json` 的 `schema` 为 1。它支持追击触发所需的后撤时长与距离、绕侧时长与距离、近身压制距离和站定观察时长。可选 `planningHint` 给模型添加简短战术偏好，`thinkingLabel` 为旧底包提供固定等待提示，也供支持点评的新底包回退使用。3 秒观测窗、JSON Schema、3 秒超时和行为树兜底由底包统一执行。

`Payload/Tactics.lua` 返回 `function(goal, observation)` 并给每个 Unity 已生成的目标返回 -100 至 100 的分数。相同分数保留原顺序。Lua 可读取 `distance`、`retreat_seconds`、`retreat_speed`、`strafe_seconds`、`stationary_seconds`、`attacks`、`dodges` 和 `incoming_winds`。Unity 以动作合法性和窗口为准。脚本调用有指令预算，运行时错误恢复 Unity 原有的候选顺序。

首次部署使用 `keygen` 生成签名材料。构建新的客户端前，将公开密钥和更新地址分别传入 `DEMONS_UPDATE_PUBLIC_KEY`、`DEMONS_UPDATE_ENDPOINT`，用 Unity CLI 执行 `DemonsWithin.Editor.DuelHotUpdateBuild.PrepareClient`。这个命令生成客户端的本地配置，内置服务器地址和公开密钥。

```powershell
py -3 Tools/HotUpdate/hot_update.py keygen --private 'C:\DemonsWithinUpdates\keys\signing.pem' --public 'C:\DemonsWithinUpdates\keys\public.json'
$env:DEMONS_UPDATE_PUBLIC_KEY = 'C:\DemonsWithinUpdates\keys\public.json'
$env:DEMONS_UPDATE_ENDPOINT = 'http://172.20.188.43:8767/'
& $unity -batchmode -nographics -quit -projectPath (Get-Location).Path -executeMethod DemonsWithin.Editor.DuelHotUpdateBuild.PrepareClient -logFile 'hot-update-client.log'
```

可选的 `combat` 对象与 `combatSchema: 1` 一并发布。这段配置需要支持战斗规则的新底包。缺少对象时使用角色预制体和原有战斗数值。有对象时下列字段都需要填写。

| 字段 | 默认单位或含义 |
|---|---|
| `maxHealth` | 双方最大血量，示例为 300 |
| `damageMultiplier` | 招式总伤害倍数。先按倍数四舍五入，然后按现有规则分给多段命中 |
| `playerDamageMultiplier` | 仅主角生效的额外伤害倍数，默认 2，和总伤害倍数相乘后再分给多段命中 |
| `maxPosture`、`postureRecoveryPerSecond` | 架势上限和每秒回复点数 |
| `postureRecoveryDelaySeconds`、`postureBreakSeconds` | 停止受压后的回复延迟及破防持续时间，单位为秒 |
| `groundComboWindowScale` | 地面连招表中的接续窗口倍率，受动作长度和最后一段命中保护 |
| `airOpenerWindowSeconds`、`airFollowupWindowSeconds` | 腾空和后续空中连招的窗口，单位为秒 |

双方在开局或重置时使用同一份规则。对局上传和手动导出均记录 `rulesVersion`，内置规则为 `builtin`。

心魔在等待策略时显示本轮观察依据。通过 `commentarySchema: 1`、`commentaryMode: "analysis"` 和 `commentaryLines` 配置分析短句。五组依次对应观察、抢攻、后撤、格挡和闪避，键名为 `observe`、`pressure`、`retreat`、`guard`、`dodge`。每组需要 2 至 8 条不同的单行短句，每条最多 20 个 UTF-16 单元。部分情境会直接显示本窗统计，使用 `ai.analysis.pressure`、`ai.analysis.retreat` 和 `ai.analysis.dodge` 调整格式。旧配置使用内置分析短句。

## 修改局内界面

支持此功能的客户端启动时读取 `uiSchema: 1` 与 `ui`。血条、训练统计、心魔面板、操作提示、结算、暂停、镜头设置、动作库和加载提示的显示可以由同一份签名配置调整。

- `texts` 和 `colors` 是带 `key`、`value` 的数组。玩家、心魔、陪练的名称分别是 `name.player`、`name.demon`、`name.sparring`。颜色采用 `#RRGGBB` 或 `#RRGGBBAA`。
- `fontScale` 可设在 0.8 至 1.3 之间。动态文案使用 `{0}`、`{1}` 等占位符，沿用原有顺序和格式时可保留实时数值。
- `panels` 接收形如 `{"key":"combat.ai","offsetX":-24,"offsetY":8,"width":300}` 的对象。可用的面板为 `combat.status`、`combat.ai`、`combat.controls`、`combat.result`、`combat.pause`、`combat.camera`、`combat.library`、`loading` 和 `menu.settings`。宽高为 0 或省略时沿用原来的尺寸。局内 HUD、镜头设置和动作库支持 `hidden`。暂停和加载界面始终留有可用入口和状态反馈。
- 省略字段时使用底包默认值。校验失败时保留上一份可用内容。布局、主题和文案随 JSON 更新，输入绑定和按钮回调由客户端执行。
- 血量卡、心魔面板、计局栏及键位区的图层使用 `DuelHudSkin.png`。资源构建默认纳入这张 1024×1024 图集。后续图片替换须沿用 `DuelHudSkin.cs` 中的切片位置，可通过 `DEMONS_UPDATE_HUD_SKIN` 指定同名纹理。支持图集的客户端会加载签名资源，旧资源清单会使用底包自带图集。

## 发布和启动服务

每次发布提高 `--sequence`。程序、资源和发布编号独立。回退上线内容时，用更高的序列号重新发布之前验证过的 DLL 和资源目录。

```powershell
py -3 Tools/HotUpdate/hot_update.py publish --root 'C:\DemonsWithinUpdates\public' --key 'C:\DemonsWithinUpdates\keys\signing.pem' --config Tools/HotUpdate/Payload/Tactics.json --lua Tools/HotUpdate/Payload/Tactics.lua --package 'C:\DemonsWithinUpdates\bundles\publish\art01\DuelLive' --assets art01 --version test01 --sequence 1
py -3 Tools/HotUpdate/hot_update.py serve --root 'C:\DemonsWithinUpdates\public' --host 172.20.188.43 --subnet '172.20.188.0/23' --port 8767
```

地址和网段按部署电脑修改。公司网络需要允许内测电脑访问下载端口。现有对局接收和面板继续使用 8765 和 8766。
