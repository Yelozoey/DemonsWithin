# 《心魔》胶囊移动、攻击碰撞盒与行为树

2026 年 12 月 21 日补充了[虚拟摇杆、移动习惯与出招衔接](AnalogFootwork.md)，其中有手柄与触屏的输入规则、步法参数和复验入口。

## 移动与滑步

原有角色模型跟着胶囊一起按 50 Hz 固定步跳到新坐标，Animator 同样按固定步采样，镜头则每个渲染帧更新。渲染快于战斗步时，屏幕会接连看到相同的角色坐标，再看到一次完整步长的变化。锁定移动的方向切换还会从零开始播放新片段，使脚步相位出现额外跳变。[Unity 物理插值说明](https://docs.unity3d.com/cn/2023.1/Manual/rigidbody-interpolation.html)

胶囊位置和碰撞由 CharacterController 更新。玩家在自由和锁定视角下都以镜头的水平朝向为移动基准。锁定时角色面向目标，实际速度换算到角色局部坐标后选择步态。心魔按与玩家的相对方向走位。用独立的步行加速度、奔跑加速度、刹车和反向加速度限制**速度向量**的变化，碰撞后用实际位移计算速度。`Avoid`、`Slide` 和 `Dodge` 使用烘焙的 Root 平面轨迹，`FightAvoid` 使用动作配置的闪避距离和时长。无敌窗口沿用动作资产防御帧。

玩家在地面按空格使用 `Slide` 方向动画。带方向键时向输入方向滑步，单按空格则向后滑步。空中仍可用右键下踢，落地后可滑步。心魔可从已配置的地面闪避动作中选招。

模型、地面标记和镜头使用相同的插值位姿，Animancer 每渲染帧取样。攻击根位移按固定步提交到胶囊，地面攻击收招淡入会在同一渲染帧提交余下根位移。贴墙或贴人时，胶囊随碰撞结果移动，双腿通过 IK 保持脚位并依次抬步收回。八方向走跑使用 Root 片段。Animancer 根据目标速度、剪辑根速度、角色比例调整播放速率。FighterRootMotion 在每个渲染帧采集平面根位移，DuelFighter.SampleStride 以速度形式交给固定步。移动方向仍服从输入，碰撞仍以胶囊为准。重定向、混合和转身时，RecoveryFootPlacement 限制支撑脚的水平滑移，抬脚时释放。靶向移动在方向分界加入滞后区，切换走路循环时保留步态相位。[Unity CharacterController.Move](https://docs.unity3d.com/ScriptReference/CharacterController.Move.html) · [Epic 步幅修正与胶囊速度](https://dev.epicgames.com/documentation/unreal-engine/pose-warping-in-unreal-engine)

## 动画的水平根参考

项目中的 Lucy Humanoid 动画统一将 `Root Transform Position (XZ)` 的 `Based Upon` 设为 **Center of Mass**。`Bake Into Pose`、Y 和根旋转按各片段配置。Lucy 动画包重新导入时，`DuelAnimationRootImport` 会应用同一 XZ 设置。Humanoid 动画以 Mecanim 的 Body Transform 表示身体质心。Origin 采用源文件定的水平根位置，Center of Mass 依据 Body Transform 选取水平根参考。混合时每段姿势都相对于自己的根，因此两段动画在交接点的相对骨骼坐标需要接近。[Unity 根运动手册](https://docs.unity3d.com/6000.0/Documentation/Manual/RootMotion.html) · [Unity 动画导入设置](https://docs.unity3d.com/6000.0/Documentation/Manual/class-AnimationClip.html#root-transform-position-xz)

在 Unity 6000.6.8f1 的训练场和对战场，以相同的 FBX 和过渡时长对照四种组合，两个片段都用 Origin 时，从 Stop 最后一帧到淡入 Idle 后 0.22 秒，髋骨和双脚中点各移动约 15 厘米。两段都用 Center of Mass 时，这两个值降到 0.3 和 0.6 毫米。四组在淡入期间的胶囊位移均为 0。刹停位移在 Stop 播放期间提交，改用 Center of Mass 后，空地的胶囊刹停距离在这组测量中从 1.04 米变为 1.12 米，贴墙时维持约 0.60 米。

上述位移数据来自 `Lucy_Run_F_Stop_Root` 和 `Lucy_Idle` 的对照。其他片段的根位移和交接脚位由各自的动画曲线决定。

刹停和跳跃落地的症状、回退过的修法与复测步骤见[开发经验](DevelopmentLessons.md)。

## 双人锁定与自由镜头

对战默认锁定双方，中键切换自由视角。锁定时沿双方连线斜向取景，贴身交叉时保持上一条稳定轴线，战斗连线的跟随转速上限为 112°/秒。焦点和连线分别阻尼，镜头距离留出 0.13 米缓冲。根据屏幕宽高比和两人头脚位置计算取景距离，拉远快、推近慢。升空后减小俯角，双方落地后平滑回到地面构图。Shift 冲刺会拉远锁定镜头，保持当前模式。

场边的隐形 Boundary 碰撞盒只限制角色移动。两个机位沿镜头臂检测遮挡时都略过这些碰撞盒，继续检查后面的实体障碍，避免侧滑到场边时镜头突然推近。

自由视角从右肩后方看向角色胸口，鼠标控制绕转。普通走跑、冲刺和锁定的默认垂直 FOV 分别是 **44°、50°、47°**。两个镜头和 Cinemachine 输出都以世界 Y 轴确定画面竖直方向。自由视角下停止冲刺时，FOV 向普通角度回落。

训练场和对战场按 **F5** 打开 Camera 面板。三个目标角度可在 **25°–85°** 内设定。首次加载旧预设时，三个角度会各减 4°，下限仍是 25°。`FOV response` 控制自由镜头进出冲刺的响应，默认 **5.7/s**，约 0.4 秒完成 90% 的视野变化。`Mode blend` 控制自由与锁定镜头之间的 Cinemachine 淡化，默认 **0.35 秒**。滑杆即时生效，可保持面板打开并用 WASD + Shift 试跑。按 Done、F5 或 Esc 关闭并保存到本机，Restore defaults 恢复场景默认值。

## 攻击碰撞盒

打开 **Tools → Demons Within → 动作编辑器**，选择攻击动作并拖动时间尺。蓝色线框是攻击盒，进入命中窗口时变红。默认盒由原招式距离和角度生成。在右侧预览拖动箭头、面手柄或旋转环即可编辑，首次拖动会保存为该动作的自定义盒。

实战在命中时间窗内用同一个盒和对方 CharacterController 胶囊求交。每招最多结算一次。预览展示的是相对于角色根节点的范围。当前每个动作使用一个盒，旋转和中心可调整。挂在刀尖并随帧移动的判定体属于后续扩展。AI 的出招接近距离仍读取招式的距离字段，改了自定义盒的前伸量时，可同步校准 AI 用的距离。

## 心魔行为树

打开 **Tools → Demons Within → 心魔行为树**。左侧画布显示运行时实际读取的 `DemonBehaviorTree` 资产。默认根节点是优先选择器，四个子节点从左到右按优先级排列。滚轮围绕指针缩放画布，中键拖动平移，「适合视图」重新显示整棵树。

点击根节点，在右侧参数区编辑出手余量与基线探测间隔。点击子节点，可编辑该节点的启用状态、优先级及相关数值。接近节点控制移动强度，站位节点控制后退强度与过近距离，攻击节点控制出手间隔。进入 Play 后，活跃节点与连线变为青色，右侧显示选中节点的状态。参数改动写入同一资产。

F2 循环切换本局自适应、固定轮换和 LLM 战术。使用 LLM 模式时，右侧同时显示请求或战术状态、最近一次实际出招和战术名称。接入方式见[同局 LLM 战术](LlmTactics.md)。
