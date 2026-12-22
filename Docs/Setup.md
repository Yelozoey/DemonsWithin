# 《心魔》开发环境与资源清单

[返回项目首页](../README.md) · [战斗协议与 R10 实测](CombatIntent.md)

## 克隆后配置 Windows 开发环境

```powershell
git clone https://github.com/Yelozoey/DemonsWithin.git
cd DemonsWithin
```

把以下已有授权的原件放到新电脑的「下载」。也可以放到单独的目录，通过 `-AssetsDirectory` 指定。

| 文件 | 来源 |
| --- | --- |
| `Lucy 1.0.unitypackage` | [Unity Asset Store](https://assetstore.unity.com/packages/3d/animations/lucy-238874) |
| `Animancer Pro v8 8.4.0.unitypackage` | [Unity Asset Store](https://assetstore.unity.com/packages/tools/animation/animancer-pro-v8-293522) |
| `AvatarSample_M.vrm`、`AvatarSample_B.vrm` | 保留的两份 pixiv VRoid Project 样例原件。请使用与工程对应的副本。[样例使用条款](https://vroid.pixiv.help/hc/en-us/articles/4402394424089-VRoidPreset-A-Z) · [VRM 1.0 许可字段](https://vrm.dev/licenses/1.0/) |

在仓库根目录运行一个命令，首次准备需要联网并为 Unity 导入留出时间。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tools\Setup-Development.ps1 -OpenUnity
```

如果资源存放在其他目录，使用 `-AssetsDirectory 'D:\UnityAssetPackages'`，也可以设置 `DEMONS_ASSET_PACKAGES` 指向同一目录。两个 Unity 包按原始文件校验 SHA-256。脚本直接恢复 Unity 导入路径和 GUID，并补齐当前 Lucy 的动画导入设置，包括 XZ **Center of Mass**、循环和项目保存的单片段设置。VRM 的 `.meta` 随仓库提供。首次打开工程前先跑配置脚本，避免 Unity 对缺少依赖的场景和预制体进行保存。

脚本使用现有安装，缺失时通过 Windows App Installer 的 `winget` 安装 Python 3.13、Unity Hub 或 Ollama，并通过 Hub 安装工程锁定的 **Unity 6000.6.8f1**。首次使用的 Unity 账号登录与许可证激活在 Hub 中完成。已有自定义安装路径可用 `-UnityEditor` 或 `-OllamaPath` 指定。若机器缺少 `winget`，可以先按官方说明安装所需软件，再运行同一命令。[Unity Hub 命令行](https://docs.unity.com/en-us/hub/use-hub-cli) · [Ollama for Windows](https://ollama.com/download/windows)

Ollama 通过本机 `127.0.0.1:11434` 提供 `qwen2.5:1.5b`。脚本检查服务和模型，需要时运行 `ollama pull qwen2.5:1.5b`。只配置工程资源时可传 `-SkipUnity -SkipOllama`，仅需要跳过某一项时单独传对应开关。这是基础模型的开发路径。演示中逐招推理使用 llama.cpp 与 R10 适配器，单独安装 Ollama 只会取得基础模型。[Ollama 模型页](https://ollama.com/library/qwen2.5:1.5b)

### 如何复现展示条件

进入血月对战场景，选中挂有 `DuelOpponent` 的对象，在 Inspector 中启用「强攻模式」。双方 `DuelFighter` 的 `Max Health` 设为 600 即可复现演示的血量。普通模式默认关闭强攻，双方生命值各为 300。推荐在 Play Mode 中调整，随后重新开局，避免把本地演示参数保存进场景。

演示所用的桌面推理程序、模型文件、适配器和本机路径配置都没有随仓库分发。推理接入与权重校验入口见 [DuelEditorInference](../Assets/DemonsWithin/Runtime/DuelEditorInference.cs) 与 [DuelMoveBackend](../Assets/DemonsWithin/Runtime/DuelMoveBackend.cs)。单独克隆源码无法复现 R10 的逐招决策。没有推理环境时可以运行本地规则对战。

### 依赖缓存与编辑器复测

如果 UniVRM 或 YooAsset 的 Git 下载受阻，另有一份可信且锁定版本相同的本机工程，可在**新克隆首次打开前**运行 `./Tools/Stage-DuelGitPackages.ps1 -SourceProject "旧工程根目录"`。脚本对照两份锁文件的版本和提交号，检查缓存包的名称和版本，再将三份包复制到新工程的 Packages。缓存内容来自本机，未经远端逐文件验证。只用于本地复现，保留原仓库的 Git 依赖，勿提交嵌入的包或本地锁文件变化。其他 Unity 注册表包仍可能需要网络。

[训练与血月场景批量复测、交互复盘及模型对照](../Tools/DuelTelemetry.md) · [后撤预测案例](DuelCase.md)

## 工程入口

| 功能 | 入口 |
| --- | --- |
| 主菜单与加载界面 | `Assets/DemonsWithin/Scenes/MainMenu.unity` |
| 训练 | `Assets/DemonsWithin/Scenes/TrainingArena.unity` |
| 血月对战 | `Assets/DemonsWithin/Scenes/OlympianSkyArenaDuskPolished.unity` |
| 旧庭院对战 | `Assets/DemonsWithin/Scenes/PhaseOneArena.unity` |
| 连招和动作编辑器 | Unity 菜单中的「心魔／战斗工具」，参见 [战斗操作与编辑器](CombatAuthoring.md) |
| Web 构建和网关 | Unity Hub 安装 WebGL Build Support。构建入口见 [DuelWebBuild.cs](../Assets/DemonsWithin/Editor/DuelWebBuild.cs)，内网启动脚本见 [Start-DemonsWeb.ps1](../Tools/Web/Start-DemonsWeb.ps1)。 |

工程内可版本化的场景、烘焙光照、渲染配置、预制体、HUD、动画与战斗配置随 Git 同步。四份授权原件、Ollama 程序、LLM 权重、Unity 缓存、对局数据库、内测口令和热更新签名私钥从本机准备。热更新和遥测在另一台电脑上按需生成本机配置。[Unity Asset Store EULA](https://unity.com/legal/as-terms)

Web 界面内置的 `DuelWebFont` 由 Noto Sans SC 转为静态常规字重并重新命名。[字体来源](https://github.com/google/fonts/tree/main/ofl/notosanssc) · [SIL OFL 1.1](Licenses/NotoSansSC-OFL.txt)

- [长期开发路线图与一周交付计划](Roadmap.md)
- [游戏内对局回放、时间轴与双视角](../Tools/DuelReplay.md)
- [本局模仿、滑步跟随和出招节奏](OpponentAdaptation.md#本局模仿) · [72 局对照](../Tools/DuelTelemetry.md#单局模仿对照)
- [跨局记忆与换招](OpponentAdaptation.md#跨局记忆) · 主菜单「设置」可选择三份本地档案，默认只在本局学习
- [实时模型融合](LlmTactics.md#实时风格融合) · [三模式实战对照](../Tools/DuelTelemetry.md#实时模型融合对照)
- [开发文档](Development.md)
- [开发经验](DevelopmentLessons.md)
- [LLM 策略配置](LlmTactics.md)
- [热更新构建与发布](../Tools/HotUpdate/README.md)
- [对局数据服务器与面板](../Tools/DuelTelemetry.md)
