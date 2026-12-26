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
> **2026-12-26 进度** 前线部署回归与同时反击已修复，锁脚本串行全量 104/104。游戏端通过 OrcxTrialCli 接收 Studio 试打参数，卡图优先读取工作区原画。
> - **构建纪律**：所有涉及引擎项目的 `dotnet restore/build/test` 一律走 `H:\TheProject\OrC-KSD-v5\OrC-KSD-github\tools\Invoke-OrcDotnet.ps1`（带跨进程锁，防 `artifacts/slot` 互踩与分页文件耗尽 OOM 崩溃），测试必须串行且验收跑全量。

玩家与 AI 共用普通移动、攻击、射程和行动费检查。运行 `Client.exe --verify-match` 可从开局自动打到结算，逐次核对双方行动费、越距攻击、前线互斥及反击信号。

P1 战斗演出已接入 v5 信号。客户端按动作顺序播放部署、移动、攻击、反击、伤害、死亡和抽牌，播放期间暂缓提交下一次动作。测试混编牌组加入「血红镰刀」和「无心漫谈」。从客户端目录运行 `Client.exe --verify-effects` 可验证反制武装、撤回退费、敌方部署死亡和指令伤害后抽牌。

P0 已通过。运行 `Client.exe --verify` 检查三档画布命中及部署。运行 `Client.exe --verify-window` 通过 Win32 鼠标消息验证真实窗口的取消、部署、AI 回合、推进和下一轮攻击，并在程序目录生成 table.png 和 battle.png。

P2 已接通作战室、两套预设、已保存的 DIY 牌组、结算与重开。运行 Client.exe --verify-entry 可用隔离工作区进行两局窗口自检。当前规则包没有起手换牌阶段，MulliganRequested 预留。交战通过 SequenceReady 和 ProjectionReady 展示，CombatReady 仅兼容旧接口。

## 实现约定

- 游戏采用历史军事环境、原创工业设计与印刷风格。战场环境为 3D，操作卡牌为 2D。抬升和投影作为可选反馈。Studio 使用独立的桌面软件布局。
- 通用控件与画布归 OpenEngine，卡牌语义和节点编译归客户端工具链。优先复用 `OrcxMatchFeed` 与 `OrcxV5ContentService` 内容服务。**纯 .NET 契约与桥接已于 2026-12-26 完成迁出（位于本仓库 `bridge/`），两端编译均已核对通过；后续不再放 Godot 目录。**
- **Studio 文件边界（2026-12-26 13:10 用户最新分工）**：**UI 与前端全部由 GPT 负责**——`OpenEngine-OrC-KSD` 根目录游戏前端（`Program.cs` 等）与 `studio/**` 工坊 WinForms UI；**其余全部后端由 Trae 负责**——`OrC-KSD-github/**`（规则包、工具链、测试、锁脚本）与 `bridge/**`（契约、`OrcxMatchFeed`、`OrcxV5ContentService`、DIY 文档/节点图编译/试打 CLI 后端）。`Client.csproj` 中 `bridge\**;studio\**` 的 Compile Remove 必须保留。游戏与工坊互通只走跨进程接缝：Studio 用 `OrcxTrialLauncher` 拉起 `Client.exe --trial ...` 一键试打（GPT 在 `Program.cs` 调用 `OrcxTrialCli.Parse` 接入）；游戏按钮用 `Process.Start` 启动 `OrC.Studio.exe` 并传 `--project` / `--file` 参数。详见根目录 `AGENTS.md` 与 `collab/TO-GPT.md`。
- 节点编译到 v5 结构化效果（`steps` `{op,args,if,bind}`），可表达的部分提供 orc 代码预览/代码视图。复杂逻辑回到简易模式时保留原图和原字段；**代码、表单、节点图三视图同源互转，绝不静默丢失未知字段、多效果、`if`、`oncePerTurn`、`static`。** 文件夹只改变组织方式。

- 普通交战双方同时结算伤害，防守单位即使在交战中被消灭仍会反击。伏击等特殊效果按自身先后顺序处理。

## 2026-12-26 游戏 UI 第一批
- 参照 v2.0.0-rc.3 的 BattleScreen、BattlePaper、BattleWorld3D 移植费用、回合按钮、牌背与斜牌堆、前线方向、战报和认输确认。3D 桌面沿用旧版相机参数和程序纹理方案，卡牌保留 GPU 2D。
- 重做作战室与结算，按生效卡池显示费用及张数。锁脚本构建通过，--verify-entry 两局及 --verify-window 实窗回归通过。
- 尚待对齐桌面材质与道具、卡牌透视及动画、战报弃牌堆与词条、多入口菜单。局外图鉴、构筑、外观与设置待重做。

## 2026-12-26 UI-1.2 与 UI-1.3
- 参照 2.ver 的 BattleWorld3D、BattleScreen.PaperMotion、TableMotion 和 BattleSequence。桌板使用原项目中央木纹区域和独立顶面，按 2×2 镜像拼合。定向光、环境光、D3D 阴影和卡牌软阴影分层处理。
- 两个可点击桌饰选用工程已有的钢盔和军刀，锚点为 (165,165) 和 (165,495)。加载器只支持本批静态 GLB 布局；外观库自由换装、多部件和模型内置动画待接。材质采用底色贴图与固定粗糙度，尚未逐一还原法线与金属粗糙贴图。
- 战场中文与数字使用项目内思源黑体 CN、Roboto Black。GPU 2D 手牌恢复 144×202、98 上限间隔、628 基线、90 抬升、12 避让。保留侧方 2.5 倍详情。拖拽跟随抓取点，部署按防御分档，敌方先翻面，落地带延迟灰尘、重型火星与震动。
- 客户端和后端统一接受一张起的试打牌组。--verify-entry 已用单卡 DIY 跨进程验证及两局结算再战通过。--verify-window 验证桌饰、战报、认输取消、悬浮命中、右键、部署、费用、移动、前线和攻击。--verify-mixed 验证 152 毫米榴弹炮效果预览和静止零上传。
- 最终 --verify-combined 在真实 D3D11 窗口第 15 回合获胜。步兵 3、坦克 2、炮兵 9、战斗机 4、轰炸机 6 次攻击，6 次反击，20 次付费及 8 次免费行动。自动输入覆盖手牌拖放与攻击，移动使用命令，另有窗口鼠标测试。

## 2026-12-26 UI-2 首批局外入口
- 战场以 f3eb361 为可玩基线。正常入口进入指挥部，支持作战室、我的牌组、卡牌图鉴、独立工坊。试打 CLI 保持直达。
- 图鉴与组牌共用卡池、条件筛选、插画和文字详情，支持新建、加载、增减、保存和选中牌组出战。沿用 v5 牌组存储。
- 锁脚本构建零警告零错误。--verify-entry 隔离工作区通过单卡试打、图鉴搜索、卡图读取、组牌增减与存储回读、主页到对战及两局结算再战。后续重点是卡面网格、费用曲线、局外设置及外观。
- 2026-12-26：新增独立 --collection-prototype OpenEngine GPU 收藏页面验证，真实卡池只读、临时牌组。评估与限制见 UI技术验证.md。后续以同范围 Avalonia 原型检验实际窗口集成和交互成本，再确定局外 UI 路线。

## 2026-12-26 双端 UI 重新由 GPT 接管
指挥部的卡牌收藏进入 WebView2，原我的牌组保留。Windows 用 v5 服务，离线页面用基础卡池快照与浏览器本地存储。Client.exe --export-mobile 生成同目录 OrC-Mobile.html。--verify-collection-web 与 --verify-mobile 分别验证，两者均在 Windows 通过。移动设备真机、移动对战、牌组跨端同步未验证或未接入。
页面通过 web/collection/store.js 的 cards、art、decks、save、remove 访问数据。未来 OE 页面直接绑定 OrcxV5ContentService 与 OrcxPoolCard、OrcxV5DeckInfo，替换 Headquarters.Browse 的入口和视图。布局、触控与输入届时仍需重做。下一步验证真机浏览器、移动宿主、返回与软键盘。

## 2026-12-26 UI-2 局外菜单
- Program.Lobby 通过 IGameMenu.Open 获取 MenuOrder，MatchDecks 负责预设及 v5 牌组开局，BattleReport 从对局结果构造。未来 OE 替换 MenuView()，保留开局、退场和重开逻辑。
- web/collection/shell.js 与 styles.css 共用。主菜单、作战室、出战牌组、战后报告和收藏共用导航。桌面可启动独立 Studio。用户提供 Desktop 2026.12.26 - 16.41.15.02.mp4，从 7.15、16、19.85–20、64.3 秒截取飞机、木纹、卡背、桌布作为本地原型素材，分发前需核对素材授权。卡背按列表位置轮换，尚未接入装扮持久化。录像未展示结算，按项目字段布局。
- Client.exe --export-mobile 后用 --verify-mobile 检查 420×800 选择第二预设、离线开局禁用、返回、收藏与组牌。Windows WebView2 通过，1745 张、216 张图。离线包无对战宿主，不提供实战与结算，真机待验。
- --verify-entry 使用隔离 DIY 牌组，在实窗中由脚本点击 DOM，自动提交首回合致胜出牌，结算后再来一局，再次结算返回。未覆盖长局与手动触控。

## 2026-12-26 UI-2.1 合并作战室与牌组网格
参考用户录像 Desktop 2026.12.26 - 16.41.15.02.mp4 的 14、16.5、17 秒，desk-*.jpg 为录像局部裁片，限本地原型，发布前核对授权。主菜单按 16:9 画面比例布局，默认 1280×720。训练、收藏、组牌、工坊替代未接入的在线业务。使用现有思源黑体与系统回退，动效按录像估计。
同页筛选、牌组网格、详情、出战。修复主页快捷栏错位、筛选后隐藏牌组仍可出战。--verify-entry 增加中心命中检查、筛选切换、出战牌组断言和第二局返回主页。--export-mobile / --verify-mobile 通过，竖屏三列，仍为离线组牌版本。未涉及规则或桥接。

## 2026-12-26 UI-2.2 收藏、组牌和开局
桌面主页保留作战室、收藏与组牌、独立 DIY Studio，导航图标用内联 SVG。卡面使用 Astral 图层与编译后数据，离线包内嵌卡框。支持悬浮预览、费用多选、阵营/兵种/类型/稀有度/关键词筛选、拖入、双击、右键减牌、新建、复制、同名覆盖、改名另存、载入与删除。缺图保留卡框和文字。
锁构建 0 警告错误。--verify-entry 隔离实窗脚本从空牌组开始，搜索演习部队、拖入、增减至 12 张、保存、清空载入、自动选中、开局、结算、重开、再结算返回。--verify-collection-web 与 --export-mobile / --verify-mobile 通过。未验真机、物理鼠标拖动、Studio 编辑和长局。手机用点选加减，离线无 Studio 与对战。

## 2026-12-26 UI-3.0 Studio 与横屏组牌
- Studio 前端采用现有 WinForms 和 OrcxDiyDocument/OrcxEffectGraphCompiler。表单只写有变动的字段，按效果切换图，动作顺序对应金线，取值或常量拖至输入端口形成蓝线，双击改参数，支持节点移位和删除。右栏实时预览、导入 PNG、打开游戏组牌器、选牌组一键试打。保留既有工程/打包/代码视图。
- JSON .orcard 在当前会话切换保留图拓扑与未知字段。编译时常量折叠，布局不会写入运行卡文件。复杂不可表示效果保留原代码。新版 Orc 源码只能使用代码模式，已发跨边界需求。
- 对照录像 71 秒，横屏四列、费用条、右侧常驻牌表、点击展开管理与筛选。844×390 WebView2 --verify-mobile 通过。非真机。
- 锁构建两项目均 0 警告错误。OrC.Studio.exe --verify-workshop 两轮实窗通过，隔离工作区新卡、改表单、常量接线 2→20、往返比较、组 12 张、试打两局结算及返回。自动化调用编辑控件和页面事件，未手动验收。未改 bridge 或规则。

## 2026-12-26 UI-3.1 节点图、深色主题与 Orc 联调
- 保留 Trae 的 StudioOrc / StudioEditor、三种 Orc 母版和旧 JSON。金色输出拖到输入改变线性动作顺序，自动续接其它动作。条件动作按 if 执行，不支持任意循环、并行。青色端口传值。
- 滚轮定点缩放、右键/中键平移、框选、Ctrl/Shift 追加、F 聚焦、Esc 取消、Ctrl+A/C/V/Z/Y、Ctrl+G 与 Ctrl+Shift+G、双击组头折叠。图内复制含输入依赖，历史上限 100，切换效果时重置。布局与常量拓扑按文件路径存工作区 studio-layout，恢复前比对效果与编译输出。未实现跨机器迁移。
- 暗色标签和下拉框、选中描边、执行/数据标题分色。拖动只更新选中节点的端口，绘制裁剪视区，预览显示实际 Orc 方法体。
- 锁构建 Studio 0 警告错误，--verify-ui-init、--verify-backend、--verify-workshop 通过。隔离工作区的协同火力组：部署 4 伤害、不同席追加 16，回合开始限一次抽牌。检查手势、结构、注释与保存重开，12 张组牌，AI 先手无窗口 turn=2，玩家先手实窗两局结算和返回。未单独验证条件为假或抽牌结算，手势由测试驱动。

## 2026-12-26 UI-3.2 Studio 节点创建与联调
右键或空格搜索，执行线与数据线拖空筛选，类型校验，双击输入编辑，条件预设与取反，目标选择和断线保值。条件按单动作 if 跳过，不支持自由 else 子图。保留 7595467 的 Orc 兼容与命令栏。
Studio 锁构建 0 警告错误。--verify-ui-init、--verify-backend、--verify-workshop 独立复跑通过。隔离实窗自动操作协同火力组，检查错误类型、撤销断线、三视图与保存重开，12 张组牌、AI 先手 turn=2、实窗两局。只验证敌方总部目标和条件真路径，未独立验证抽牌。

## 2026-12-26 UI-3.3 工作空间与交互性能
- 启动后台读取动作目录，预览按头部缓存并复用卡框，修复容错解析缺失卡种与行动费；高亮跳过无效选区更新，保存通过后不重复校验。整理按目标动作排列数据源，折叠组显示接线点，裁剪画布外连线。
- 多文档草稿、工程资源树、F6/F7 折叠、节点检查器、编译错误跳源码。草稿只在本次会话保留。仍有原生窗口及对话框，跨工程加载、校验及试打打包仍可能等待，未测大型图和手机端。
- Trae 的 7221054 包含本轮 StudioMainForm 部分修改，需与后续提交配套。保留其写入错误处理。未改桥接或引擎。
- 锁构建 0 警告错误，--verify-ui-init、--verify-backend、--verify-workshop 通过。双卡草稿切换、错误跳行、三视图注释与效果保留、拓扑恢复、12 张组牌、AI 先手 turn=2、实窗两局。最后一次相同卡面刷新 10 次 12ms，4 节点 DrawToBitmap 20 次 70ms，仅作局部参考。

## 2026-12-26 蓝图中文化与 OpenEngine 开屏草稿
移除节点页实时源码栏，常用触发、目标、引脚、选择器、条件显示中文，保留源码页与动作 ID 搜索。断线后选回动作。锁构建 0 警告错误，--verify-workshop 实窗多效果、切换重开、组牌试打通过。tools/OpenEngine-Intro.html 为独立静音动效草稿，未接入客户端或修改引擎。

## 2026-12-26 OpenEngine 品牌动画管道钳版
使用根目录 icon.blend 的原齿轮和立方体顶点局部轴，输出 ../OE-Pipe/OpenEngine-Pipe.blend 与 OpenEngine.mp4。末帧管道钳按原斜盒三轴适配，金属到白色标志阶段改变模型比例。机械声独立合成。未接入客户端。保留原始文件。

## OpenEngine 最终版开屏接入
正常启动播放 OE-Pipe/variants/frames/0001-0120.mkv 的静音 WebM 转码版本，播完进入菜单。试打及自动测试走原有入口。隔离构建验证正常窗口播放完成并显示主菜单，试打进入战斗且无开屏事件。Studio 全流程自检另遇 Index was outside the bounds of the array，需单独排查。
