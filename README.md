# NavPilot（导航领航）v0.5.2

面向《坎巴拉太空计划》1.12.5 的“目的地驱动”轨道规划与自动驾驶插件。玩家选择目的地，插件负责计算轨道、生成机动节点并自动执行。

> **v0.5.2 重点**
> - **自动着陆末段改为反推软着陆。** 不再在把水平速度降到近零后切换到 `RadialOut` 竖直下降；现在全程保持表面对速度的 `Retrograde`，由按高度/推重比设定的安全速度包络调节反推油门，直到以约 2 m/s 触地。适用于无大气天体。
> - **添加自动生成火箭的配套方案。** 可选搭配开源 **KSPShipGenerator 1.1.2**（GPL-3.0，独立项目）：在 VAB 选择目标天体和任务类型后自动生成火箭、分级与飞行计划，使用游戏已加载的部件（含可用 MOD 部件）。
> - **新增 `NavPilot 动作组自动配置`（VAB 工具栏）**：为当前飞船写入自定义动作组 1–3（1 引擎总开关、2 展开太阳能板/散热器/天线、3 展开降落伞），并可一键清除自定义 1–10 组分配。
> - v0.5.1 的 SAS/自动分级修复仍然保留。
> - 本版本已编译并通过离线测试；尚未经过完整游戏内试飞。请先备份存档再测试自动着陆和自动建造。

> **v0.5.1 修正（由实机日志定位）**
> - **点火中不再因为 SAS 模式变化而停推或中止。** v0.5.0 的“暂停推力，等待自动恢复”仍会在燃烧尾声被原版清除 Maneuver 模式时卡住，3 秒后误终止；日志中的 775.9 m/s 注入正是如此。v0.5.1 只让真正的“推力方向偏差过大 / 无有效推力”来保护燃烧。
> - **修复自动分级从不触发。** 旧 `NeedsStaging` 在 `OperatingStageInfo` 中查找当前级；KSP 1.12.5 的 `useMultipleInfoLists = true` 模式下该公开列表不包含当前级，所以结果永远为 false。日志显示整个动力下降期间没有一次 `Auto-staged`，发动机烧空后仍不换级。v0.5.1 改为按**实际已点火发动机是否能产生推力 + 后续级剩余 Δv** 判断。
> - 关机残差容限从 0.1–0.5 m/s 收紧到 **0.02–0.1 m/s**，降低注入误差引起到达近拱点偏差的风险。
> - v0.5.0 的独立 **“自动着陆”** 模式、提前对准并快进到点火前 10 秒、加速重试、捕获/圆化修改继续保留。
> - 这些修复经过离线编译/测试，但仍需在游戏内验证。建议先在测试存档执行一次点火与独立自动着陆。

## 模式

### 1. 当前天体轨道

在当前天体同一轨道面内规划并执行圆轨道。填写目标高度 → **规划** → 检查节点 → **执行**。规划会清除现有全部机动节点。

### 2. 飞往目标天体

选择目标天体和最终轨道高度，程序自动生成多段航线：卫星/行星之间按天体树拼接，注入、巡航、捕获、最终圆化自动衔接。仍保留“抵达后自动着陆（仅无大气天体）”选项，供整段航线一次性执行。

### 3. 自动着陆（v0.5.0 新增，当前天体）

- **单独入口**：主窗口模式按钮第三项“自动着陆”，不需要航线规划或机动节点。
- **适用范围**：当前天体必须无大气、有固体表面；飞船处于环绕或亚轨道、可控。适用于 Mun、Minmus 等；有大气天体（Kerbin、Eve、Duna、Laythe 等）会明确拒绝。
- **流程（v0.5.2）**：
  1. 检查/准备可用的发动机级，必要时自动分级；
  2. 以表面对速度为参考、SAS `Retrograde`，先全推力反推制动；
  3. 水平速度降到约 20 m/s 后进入**反推软着陆段**：继续对准实际运动矢量的反方向，按安全速度包络和油门调节减速度，不再切换到 `RadialOut` 的竖直下降阶段；
  4. 自动展开着陆腿；接触地面后自动关机并恢复 SAS/速度显示模式。
- **需要**：足够燃料、当前着陆级推重比大于 1，并留足制动高度。建议在低环绕轨道使用；从高轨道直接着陆会消耗较多燃料，必要时自行先降轨。
- **“检查”与“执行”**：检查只验证当前条件并显示说明；“执行”会**清除现有全部机动节点**并立即开始着陆。**停止**立即切断油门、停止着陆并保留节点。
- **重要**：自动着陆尚未在游戏里由我验证；先按 F5，在测试存档/低轨道试用。它仍是简化控制器：不是全局最优制导，也不保证精确落点；从低轨道使用、预留足够燃料。离线点质量仿真中 TWR≥3（Mun 30 km 圆轨道）能以约 2 m/s 触地；TWR 低于约 2–3 会被预先拒绝或超出制动高度限制，实际以游戏内预检结果为准。

## 自动建造火箭（v0.5.2 配套）

可选用开源 [Pyrojen/KSPShipGenerator](https://github.com/Pyrojen/KSPShipGenerator) 1.1.2 作为独立配套：从其 GitHub Releases 下载后原样解压到 `GameData/KSPShipGenerator`（GPL-3.0）。它**不是 NavPilot 的代码**，不会包含在 NavPilot 的仓库或发行包中，可以单独卸载而不影响 NavPilot。

- **入口**：进入 VAB，点击工具栏的 **Ship Generator** 按钮。
- **用法**：在 Design 里选择要造的构型（capsule、satellite、lander、rover、orbiter+lander、Apollo 等）、火箭造型、载人/无人、目的地和任务；可点 **Another shape** 换布局，再点 **GENERATE**。生成的完整飞船会直接放到 VAB 地板上。
- **按目标自动设计**：该模组读取当前游戏可用部件（包括已安装 MOD 的部件；生涯/科研会限制为已解锁部件），会模拟发射到 80 km 轨道并迭代推力/燃料/级数，规划分级、整流罩、着陆腿和分离顺序。细节见它自己的 README/CHANGELOG。它是候选搜索+飞行模拟，不是联网大模型。
- **动作组**：Ship Generator 主要处理分级（以及着陆腿的 Gear 组），不会自动填写所有自定义动作组。生成后点击 VAB 工具栏新增的 **`NavPilot 动作组自动配置`**，再点“自动配置动作组”：
  - 自定义 1：所有发动机开/关切换；
  - 自定义 2：展开太阳能板、散热器、可展开天线；
  - 自定义 3：所有降落伞展开；
  - “仅清除自定义 1–10 组”可撤销上述分配。内置 Gear/Abort 等组不改。
- **边界**：自动生成的飞船仍需按 F5 后手动试飞确认；我没有启动游戏验证生成结果。它只造 VAB 火箭、不造飞机；是否使用模组部件取决于 Ship Generator 的读部件设置。另一个更偏“大模型 AI”的开源方案是 [fubuki11/KSP-AutoCraft](https://github.com/fubuki11/KSP-AutoCraft)，但它需要 KSP AI Hub、外部 Python 和模型凭据，因此本次未安装。

## v0.5.1 修复（由实机日志定位）

1. **SAS 模式在燃烧结束时被原版清理，不应视为故障。** v0.5.0 的日志显示：775.9 m/s 注入在 19:16:44.70 点火，19:17:22.18（约 37.5 秒后）SAS 模式变为不可用；而按节点时间估算总燃烧约 39.8 秒，失败发生在燃烧收尾处。v0.5.0 暂停推力并等待恢复，但原版在此时不会再允许恢复，3 秒后中止。v0.5.1 在 `Burning` 阶段绝不因 SAS 状态而停推或中止，只尝试重新启用；如果原版在燃烧末尾清掉 SAS，发动机继续工作直到积分残差满足或节点剩余冲量为零。真正会提前关机的条件只有：发动机实际推力方向持续偏离机动方向 >20° 达 1 秒，或连续 15 秒没有有效推力。
2. **自动分级 API 用错。** KSP 的 `OperatingStageInfo` 在 `useMultipleInfoLists=true` 时只列当前级以下的阶段；旧代码 `foundCurrent` 永远 false，`NeedsStaging` 永不触发。v0.5.1 的 `NeedsStaging` 先检查 `GetIgnitedThrust(vessel) > 0`（喷口未熄火且已点火的发动机，即使油门为 0 也算可用）；只有在无可用推力时才检查 `OperatingStageInfo` 中更低的阶段是否还有 Δv。着陆制动/反推软着陆阶段新增了 5 秒的零推力宽限，让连续分级、发动机点燃和稳定过程不会立刻被误判为“没有推力”。
3. **诊断日志增强。** 着陆在反推软着陆段开始、下降穿过 5 km/1 km/200 m/50 m 时，以及推力丢失时，会输出 `[NavPilot] Landing diagnostics (...)`：高度、当前级、推力、质量、是否需要分级、SAS 状态和 KSP 列出的后续级 Δv。下一次若仍失败，这些行能区分是燃料耗尽、分级映射错误还是姿态发散。

## v0.5.0–v0.5.1 技术变更

### SAS 误报修复

旧逻辑在预对准、最终对准和点火每一帧都要求 `Autopilot.Enabled && Mode == Maneuver`，一旦不相等就报“SAS 自动驾驶被关闭或切换了模式”并终止任务。实际日志表明，多次错误发生在**点火即将完成**的时刻（例如 262.4 m/s 的注入：点火 8.64 秒后失败，而估算燃烧时长约 8.8 秒），这是游戏在燃烧结束时清理 Maneuver 模式等正常行为，并非玩家操作。

现在改为：

- SAS 模式切换是可恢复的状态，不是任务立即失败条件。
- 预对准与点火前对准阶段会主动重新启用 `Maneuver` 模式；恢复成功后记录 `[NavPilot] SAS Maneuver mode restored...`。
- **点火中若模式丢失，不再暂停推力或中止**；程序仅记录 `SAS mode changed during burn ... keeping the burn running` 并继续尝试恢复。由实际推力方向/无推力检查保护安全。
- 用发动机实际推力方向与机动方向的夹角作为点火安全门槛；启动时需 ≤5°；燃烧中持续 >20° 超过 1 秒才提前关机。这比只看 SAS 模式更可靠。
- 先检查“是否已满足关机条件”，再检查 SAS。即使原版在燃烧完成时退出 Maneuver 模式，也会正常完成关机、移除节点并进入下一阶段。
- 自动着陆使用同样的 SAS 恢复逻辑：模式短暂变化时油门归零并自动恢复，不再直接终止。

### 节点执行与时间加速（v0.4.0 延续）

- **提前对准**：启用 SAS Maneuver 先朝机动方向预对准，再请求时间加速。
- **加速到点火前 10 秒**：`WarpLeadTime = 10s`；停止加速后再做最终对准。
- **加速重试**：原版自动加速在发动机刚关机、仍有残余加速度时可能立刻退回实时；现在会周期性重新请求自动加速，避免一直停在 1x。
- **自动分级**：当前级已没有可产生推力的发动机且更低级仍有 Δv 时调用原版分级；点火中途也能继续分级。
- **目标到达前的转移安全检查**：拒绝实际近拱点低于安全高度或会撞目标的转移窗口。
- **捕获与圆化**：捕获椭圆以最终目标高度为近拱点；返回目标天体后读取实际轨道再做最终圆化。捕获和圆化仍可能在低轨道花较长时间，请保留游戏窗口焦点或按需加速。

### 自动着陆参考

自动着陆的实现思路参考了公开开源项目 [MuMech/MechJeb2](https://github.com/MuMech/MechJeb2) 的 [Landing Autopilot](https://github.com/MuMech/MechJeb2/blob/master/MechJeb2/MechJebModuleLandingAutopilot.cs) 和 [Attitude Controller](https://github.com/MuMech/MechJeb2/blob/master/MechJeb2/MechJebModuleAttitudeController.cs)：采用基于推重比与高度的安全速度包络（`0.9 * sqrt(2 * (a - g) * h)` 一类的制动极限；本项目取更保守的 0.75 系数），将姿态控制和油门控制分开，并借鉴其不把原版 SAS 模式当作一次性致命检查的思路。代码为本项目独立实现的简化版本，不依赖或调用 MechJeb。

节点执行也对照了 MechJeb2 2.14 的实现：其 `MechJebModuleNodeExecutor` 通过自己的 Attitude/Thrust 控制器持续指向机动向量，并按剩余 Δv 决定关机，缓冲期间不会因为原版 SAS 的模式标志而中止燃烧。本项目没有引入 MechJeb 运行时依赖，而是采纳该原则：燃烧进行中只以实际推力方向和剩余冲量作为安全判据。

## 使用提醒

- 执行自动任务前先按 **F5**；不要在自动运行中切换飞船或读档。切换飞船会安全中止。
- 执行节点自动驾驶时展开 NavBall：首选原版 `node.startBurnIn` 来估算点火时长。
- 需要 SAS（飞行员或带 SAS 的探测器核心）；不自动使用 RCS 平移。
- 自动着陆只支持无大气天体。它不会自动变轨到低轨道；从高轨道运行前请确保 Δv 足够。
- 自动航线经过多段中间停泊，Δv 和时间通常高于最优直达线；界面没有整条航线的总 Δv。
- 目标转移依赖 KSP 1.12.5 的 `TransferMath` / `TransferTypeSimple` 和 patched-conic 预测，换版本需重新验证；`CONIC_PATCH_LIMIT = 3`。
- 恒星不能作为起点或目标；不实现发射入轨、RCS 平移、交会对接、精确落点、有大气着陆。
- 计划不持久化；切换飞船或重载存档后需要重新规划。

## 文件结构

| 路径 | 内容 |
|---|---|
| `src/NavPilotAddon.cs` | 工具栏与中文 GUI、三种模式（当前天体轨道/飞往目标天体/自动着陆）、任务生命周期 |
| `src/NodeExecutor.cs` | 节点自动驾驶：预对准 → 快进到 T-10s → 最终对准 → 点火与残差积分；SAS 恢复、自动分级、加速重试 |
| `src/LandingController.cs` | 无大气天体的独立/航线末尾动力着陆；自动分级、全推力反推制动、按安全速度包络的反推软着陆、着陆腿、SAS 恢复 |
| `src/VabActionGroupAddon.cs` | VAB 工具栏“NavPilot 动作组自动配置”：给当前飞船写自定义动作组 1–3 或清除自定义分配 |
| `src/MissionPlanner.cs` | 圆轨道规划、捕获规划与圆化节点 |
| `src/BodyTransferPlanner.cs` | 单段转移窗口、安全近拱点验证、注入/修正节点 |
| `src/BodyRoutePlanner.cs` | 任意非恒星天体间的多段航线 |
| `src/BodyMissionController.cs` | 单段任务：注入 → 巡航 → 捕获 → 圆化 → 可选的着陆 |
| `src/BodyRouteMissionController.cs` | 多段航线逐段自动衔接 |
| `src/StagingHelper.cs` | 保守的自动分级与点火推力查询 |
| `src/KspNodeUtil.cs` | 机动节点安装/清除/查询 |
| `src/AstroMath.cs` | 纯数学公式 |
| `tests/AstroMathTests.cs` | 9 项数学自测 |
| `tests/RouteTest.cs` | 假 CelestialBody/Orbit 的航线拓扑与目标排序测试 |
| `tests/BindingsTest.cs` | 程序集加载、版本和 KSP 反射绑定测试 |
| `docs/设计文档.md` | 设计与实现细节 |
| `dist/GameData/NavPilot/NavPilot.dll` | 当前编译产物（v0.5.2） |

## 编译、安装与测试

```powershell
# 只编译到 dist
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -KspPath "<KSP安装目录>"
# 编译并覆盖安装到 GameData（先完全退出游戏）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -KspPath "<KSP安装目录>" -Install
```

需要 KSP 已安装的 1.12.5 程序集和 .NET Framework 4.x 的 `csc.exe`。源码含中文，构建脚本使用 `/codepage:65001`。

离线测试：

```powershell
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /codepage:65001 /out:$env:TEMP\NavPilotAstroTests.exe .\src\AstroMath.cs .\tests\AstroMathTests.cs
& $env:TEMP\NavPilotAstroTests.exe
```

`tests/RouteTest.cs` 和 `tests/BindingsTest.cs` 分别是假天体对象测试与反射绑定测试（验证 12 组航线拓扑、2 组目标排序，以及 KSP 的 `TransferTypeSimple` 反射入口）。用同样方式分别编译为可执行文件，再传入 `<KSP>\KSP_x64_Data\Managed` 目录和 NavPilot.dll 的路径运行。

## 许可证与发布

- NavPilot 本体的源代码采用 **MIT License**，见 `LICENSE`。第三方参考和可选配套见 `THIRD_PARTY.md`；KSPShipGenerator 保持自己的 GPL-3.0 许可证，不包含在本项目发行包中。
- 安装包发布在 GitHub Releases。源代码仓库：<https://github.com/qiulaoniujackie/NavPilot>。
- **Steam 创意工坊**：KSP 自 1.4.4 起为创意工坊加入了 craft（飞船文件）支持，但没有代码插件/DLL 的发布入口；因此不能把 NavPilot 插件本身作为工坊物品发布。KSP 插件请使用 GitHub Releases（以及可选 SpaceDock/CKAN）。

## 日志与反馈

`KSP.log` 中 `[NavPilot]` 开头的行会记录规划参数、预对准角度、点火/完成/失败、SAS 恢复、自动分级、着陆阶段等。如果测试失败，请提供：

1. 模式、当前天体和轨道高度（自动着陆时还有当前级 TWR/高度）；
2. 状态栏最后文字；
3. `KSP.log` 中最近的 `[NavPilot]` 行（尤其是 `SAS Maneuver mode ...`, `Burn ... complete`, `Landing ...` 和失败行）。

详细设计说明见 [docs/设计文档.md](docs/设计文档.md)。
