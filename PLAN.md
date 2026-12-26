# OpenEngine-OrC-KSD 开发计划

首个目标是从新客户端打出一张牌，再把这张牌换成 Studio 制作的原创卡。游戏与创作同等重要。以 Windows x64 为首个平台，每个阶段用可执行程序验收。

| 阶段 | 开发内容 | 通过条件 |
| --- | --- | --- |
| P0 宿主接入 | 独立 .NET 10 入口，OpenEngine 窗口与画布，引用纯 .NET v5 桥 | 从规则包开局，显示真实手牌，部署后核对手牌、支援线和费用。提供无窗口检查 |
| P1 混合 UI | D3D11 桌面白盒、GPU 2D 卡牌、保留模式控件、中文文本、缩放和指针捕获 | 720p、1080p、1440p 下卡面清晰，拖放与命中一致，取消和失焦无残留。记录帧时间 |
| P2 战场 | 参考 2.x 对战区域和拖拽习惯，接通选靶、攻击、移动、反制、AI、结算和重开 | 通过正常入口打完一局并重开，输入锁和动画顺序与规则状态一致 |
| P3 Studio 最小闭环 | 独立专业工作区，简易表单、执行流/数据流混合节点图、代码直编视图三视图并存，接入 v5 动作目录与完整打包/Mod/卡图/牌组后端 | 从界面创建原创卡（可用表单、节点图或代码），连入计算值，保存后重开一致，编译打包并在 P2 战场验证实际结果 |
| P4 创作与调试 | 文件夹自动生成跨边界引脚，嵌套、解组、撤销、共享子图、源节点定位、三视图无损互转（含代码视图） | 合并和解组前后效果一致，旧工程未知字段与多效果/if/oncePerTurn 无损，错误可定位跳行，卡包导入后可试打 |
| P5 游戏 UI | A 方案全景军事指挥室、作战准备、收藏、组牌、卡包管理与快捷导航 | 用保存的自组牌组从主菜单进入对局，退出重启后恢复选择。验证大卡池浏览和卡牌预览 |
| P6 发布 | 固定引擎和规则版本，打包依赖，迁移存档，冷启动与资源压力测试 | 新目录离线启动，完成对战与创作回归，记录峰值内存和失败日志 |

## 当前进度

> **【2026-12-26 用户最新决策与多 AI 分工】**
> 1. 主客户端正式切换为 OpenEngine；Godot 版本冻结保留，不删文件、不再加新 UI 功能。
> 2. Studio 在本计划的“简易表单 + 混合节点图”之外，**必须同时完整保留代码输入与 Trae 已做好的整套 DIY 能力**（保存/打包/解包/`.orcpak`、`.orcx` Mod 模板与注入、卡图导入与预览、自组牌组编辑与试打）。代码视图、表单视图、节点图视图共用同一份非破坏文档模型（`studio/StudioCore.cs` 的 `StudioDocument`）。
> 3. 双 AI 并行分工契约见 `H:\TheProject\OrC-KSD-v5\AGENTS.md`（本仓库 `AGENTS.md` 有速查）。**跨 AI 邮箱**：GPT 每次开工读 `H:\TheProject\OrC-KSD-v5\collab\TO-GPT.md`（不要写它），给 Trae 回信只追加写 `H:\TheProject\OrC-KSD-v5\collab\TO-TRAE.md`。
>
> **结构与验证更新（2026-12-26 12:55 实测）**：
> - `Kards.Ui.Contracts` 与 `Kards.Ui.OrcxBridge` 已迁出 Godot，迁入本仓库 `bridge/`（namespace 与程序集名不变），`Client.csproj` 与 Godot `Kards.Ui.csproj` 均 0 错误编译通过。
> - `studio/OrC.Studio.csproj`（Trae 独占，独立 WinForms exe `OrC.Studio.exe`）骨架已建好：代码输入 + 简易表单（无损回写）+ 效果结构预览、工程/散卡/已装包/官方模板源管理、打包/解包/Mod/动作目录/试打进程拉起。自检 `--verify-backend` 与 `--verify-ui-init` 均通过。
> - `--verify`、`--verify-match`（24 回合整局结算）、`--verify-effects` 已由 Trae 无窗口复跑通过；`--verify-keywords`（170 cues）与 `--verify-combined` 有 GPT 12:08 PASS 日志与截图。
> - **未达标/待 GPT 修复（详见 `TO-GPT.md`）**：全量 `Orc.Orcx.Tests` 串行实测 103 个中 3 个失败（此前只跑了 14 个过滤测试）；`std.move` 前线拦截误伤 `placement.orcx` 造成“卡在手牌容器但 `lineIndex=1` 且触发部署”分裂；P2 正常入口选牌组与重开未做（启动仍写死测试牌组，`MulliganRequested`/`CombatReady` 未触发）；`--trial`/`--headless-verify` 试打接缝待游戏端实现。
> - **构建纪律**：所有涉及引擎项目的 `dotnet restore/build/test` 一律走 `H:\TheProject\OrC-KSD-v5\OrC-KSD-github\tools\Invoke-OrcDotnet.ps1`（带跨进程锁，防 `artifacts/slot` 互踩与分页文件耗尽 OOM 崩溃），测试必须串行且验收跑全量。

玩家与 AI 共用普通移动、攻击、射程和行动费检查。运行 `dotnet run -- --verify-match` 可从开局自动打到结算，逐次核对双方行动费、越距攻击、前线互斥及反击信号。

P1 战斗演出已接入 v5 信号。客户端按动作顺序播放部署、移动、攻击、反击、伤害、死亡和抽牌，播放期间暂缓提交下一次动作。测试混编牌组加入「血红镰刀」和「无心漫谈」。从客户端目录运行 `dotnet run -- --verify-effects` 可验证反制武装、撤回退费、敌方部署死亡和指令伤害后抽牌。

P0 已通过。运行 `dotnet run -- --verify` 检查三档画布命中及部署。运行 `dotnet run -- --verify-window` 通过 Win32 鼠标消息验证真实窗口的取消、部署、AI 回合、推进和下一轮攻击，并在程序目录生成 table.png 和 battle.png。

P1 进行中。运行 `dotnet run` 进入固定步兵牌组的 D3D11 桌面白盒。拖手牌到我方支援，拖单位到前线或敌方目标，右键或 Esc 取消。当前卡面使用 SoftwareCanvas 与 GPU HUD 合成。下一步实现 GPU 批绘、动态窗口尺寸验证、选靶指示和可行动状态。

## 实现约定

- 游戏采用历史军事环境、原创工业设计与印刷风格。战场环境为 3D，操作卡牌为 2D。抬升和投影作为可选反馈。Studio 使用独立的桌面软件布局。
- 通用控件与画布归 OpenEngine，卡牌语义和节点编译归客户端工具链。优先复用 `OrcxMatchFeed` 与 `OrcxV5ContentService` 内容服务。**纯 .NET 契约与桥接已于 2026-12-26 完成迁出（位于本仓库 `bridge/`），两端编译均已核对通过；后续不再放 Godot 目录。**
- **Studio 文件边界（2026-12-26 13:10 用户最新分工）**：**UI 与前端全部由 GPT 负责**——`OpenEngine-OrC-KSD` 根目录游戏前端（`Program.cs` 等）与 `studio/**` 工坊 WinForms UI；**其余全部后端由 Trae 负责**——`OrC-KSD-github/**`（规则包、工具链、测试、锁脚本）与 `bridge/**`（契约、`OrcxMatchFeed`、`OrcxV5ContentService`、DIY 文档/节点图编译/试打 CLI 后端）。`Client.csproj` 中 `bridge\**;studio\**` 的 Compile Remove 必须保留。游戏与工坊互通只走跨进程接缝：Studio 用 `OrcxTrialLauncher` 拉起 `Client.exe --trial ...` 一键试打（GPT 在 `Program.cs` 调用 `OrcxTrialCli.Parse` 接入）；游戏按钮用 `Process.Start` 启动 `OrC.Studio.exe` 并传 `--project` / `--file` 参数。详见根目录 `AGENTS.md` 与 `collab/TO-GPT.md`。
- 节点编译到 v5 结构化效果（`steps` `{op,args,if,bind}`），可表达的部分提供 orc 代码预览/代码视图。复杂逻辑回到简易模式时保留原图和原字段；**代码、表单、节点图三视图同源互转，绝不静默丢失未知字段、多效果、`if`、`oncePerTurn`、`static`。** 文件夹只改变组织方式。

- 普通交战双方同时结算伤害，防守单位即使在交战中被消灭仍会反击。伏击等特殊效果按自身先后顺序处理。
