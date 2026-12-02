# GameEmergence

基于 [New2DObject](https://github.com/TaiTanw/New2DObject) 框架开发的 Unity 2022.3.54f1c1 项目。

## 运行关卡

- **正式流程**。打开 [BeginScenes](Assets/MyObjAssets/Scenes/BeginScenes.unity) 后按 Play。
- **单关运行**。打开 [L05_DepartureWorks](Assets/MyObjAssets/Scenes/Designed/L05_DepartureWorks.unity) 后按 Play。沿用该关的出生点和初始阶段。完成本关后停在当前场景，正式关序和存档独立。
- **配置其他关**。在有 `SceneLevelSetup` 的关卡场景中，照 L05 放一个「单关入口」节点。可把音乐的 AudioSource 放进默认禁用的「单关配件」直属子物体，再把子物体拖到 `StandaloneLevelEntry` 的 `Standalone Content`。共用地形、角色、机关和关卡数据放在正式的场景节点上。
- **教学关死亡重开**。在 Unity 的 **File → Build Settings → Scenes In Build** 中加入并勾选该教学场景，死亡时才能重新加载本关。

## 代码与配置入口

| 要找什么 | 入口 |
|---|---|
| 单关配件 | [StandaloneLevelEntry](Assets/Script/Framworker/AOTSystem/Mgr/Scheduling/StandaloneLevelEntry.cs)（单关入口）。在场景里指定「单关配件」。 |
| 出生点和关卡预设 | [SceneLevelSetup](Assets/Script/Framworker/AOTSystem/Mgr/Scheduling/SceneLevelSetup.cs)（关卡配置）。在场景里改角色出生点、精神体预制体和上涨水体。 |
| 主入口和关内流程 | [Main](Assets/Script/Framworker/Main.cs)（主入口）组装共用服务。[SceneChangeMgr](Assets/Script/Framworker/AOTSystem/Mgr/Scheduling/SceneChangeMgr.cs)（关卡流程）安置角色、交接输入、处理重开与通关。 |
| 输入、动作和运动 | [InputControlMgr](Assets/Script/Framworker/Function/Player/Mgr/InputControlMgr.cs)（输入接管）、[PlayerStateMachine](Assets/Script/Framworker/Function/Player/FSM/PlayerStateMachine.cs)（角色行为）、[CharacterPhysics](Assets/Script/Framworker/Function/Physics/Component/PlayerOBJ/CharacterPhysics.cs)（角色运动）。角色速度和起跳参数在预制体里。 |
| 物理更新 | [MonoPublicMgr](Assets/Script/Framworker/AOTSystem/Mgr/Scheduling/MonoPublicMgr.cs)（更新驱动）。按固定顺序更新场景、角色和箱子，再统一推进物理。 |
| 推箱提示 | [PresentationLayer](Assets/Script/Framworker/Function/Performance/Component/PresentationLayer.cs)（角色表现）的 `UpdateInteractHint` 定文字与颜色。[InteractionHintView](Assets/Script/Framworker/Function/Performance/Component/InteractionHintView.cs)（提示绘制）的 `Build` 定矩形框、线宽和材质，样式在代码里改。 |
| 界面、资源和存档 | [UIMgr](Assets/Script/Framworker/UISystem/Mgr/UIMgr.cs)（界面管理）、[AddresableMge](Assets/Script/Framworker/AOTSystem/Mgr/Scheduling/AddresableMge.cs)（资源加载）、[DataAndInitMgr](Assets/Script/Framworker/AOTSystem/Mgr/MemoryMgr/DataAndInitMgr.cs)（配置与存档）。 |

[文档索引](Docs/README.md)
