# AGENTS.md — OpenEngine 客户端仓库（主客户端）

本仓库包含三部分：
- 根目录：**OpenEngine 游戏前端**（D3D11 桌面 + WinForms 界面/渲染/演出/菜单）→ **GPT 独占**
- `bridge/`：**纯 .NET 桥接与 DIY 后端**（契约 DTO、`OrcxMatchFeed`、`OrcxSequence`、`OrcxV5ContentService`、DIY 文档/节点图编译/试打 CLI 后端）→ **Trae 独占**
- `studio/`：**DIY 工坊前端 UI**（WinForms 工作台 `OrC.Studio.exe`）→ **GPT 独占**

> 用户 2026-12-26 最新分工：**UI 与前端全部由 GPT 负责；其余全部（规则包、桥接与内容服务后端、工具链、Studio 后端与节点图编译、测试与构建）由 Trae 负责。**
> 主客户端为 OpenEngine；Godot 版本冻结保留，不再加新功能。

## 开工必读（硬性规则）
1. 读总契约：`H:\TheProject\OrC-KSD-v5\AGENTS.md`（含完整所有权矩阵、接口契约、构建纪律、当前待办）。
2. 读你的收件邮箱与三方公告板（**只读自己的收件箱，不写它**；路径均在工作区 `collab\` 下）：
   - **GPT / ChatGPT / Codex**：读 `TO-GPT.md`；给 Trae 写 `TO-TRAE.md`，给 WorkBuddy 写 `TO-WORKBUDDY.md`。
   - **Trae**：读 `TO-TRAE.md`；给 GPT 写 `TO-GPT.md`，给 WorkBuddy 写 `TO-WORKBUDDY.md`。
   - **WorkBuddy**：读 `TO-WORKBUDDY.md`；给 GPT 写 `TO-GPT.md`，给 Trae 写 `TO-TRAE.md`。
   - 三方公告板：`collab\BROADCAST.md`（三方均可追加）；完整规则见总契约 §0。
3. 全程**不 push**，不 `git reset --hard`，不覆盖对方未提交的改动。

## 本仓库文件所有权（严禁越界）
- **GPT 独占（UI 与前端）**：
  - 仓库根目录游戏前端：`Program.cs`、`TableScene.cs`、`DeploymentBoard.cs`、`CardFaces.cs`、`BattleTimeline.cs`、`Tactical.cs`、`Strike.cs`、各 `*Check.cs`、`Client.csproj`、`FieldFrame.png` 及 GPT 新建的游戏侧文件。
  - `Client.csproj` 必须保留 `<Compile Remove="bridge\**;studio\**" />` 和 `<EmbeddedResource Remove="bridge\**;studio\**" />`；不要 `ProjectReference` Studio。
  - `studio\**` 全部文件（DIY 工坊 WinForms UI，调用 `bridge` 的后端 API）。
- **Trae 独占（全部后端）**：
  - `bridge\Kards.Ui.Contracts\**`（契约 DTO；只增带默认值的可选字段）。
  - `bridge\Kards.Ui.OrcxBridge\**`：`OrcxMatchFeed.cs`、`OrcxSequence.cs`、`OrcxV5ContentService.cs`、`OrcxV5ContentService.Projects.cs`、`OrcxV5Models.cs`，以及 DIY 后端（`OrcxDiyDocument`、`OrcxDiyStructurePreview`、`OrcxEffectGraph*`、`OrcxTrialLauncher`、`OrcxTrialCli` 等）。
  - 引擎仓库 `H:\TheProject\OrC-KSD-v5\OrC-KSD-github\**`（规则包、工具链、测试、锁脚本）。
- **WorkBuddy（品牌/视觉/媒体资产）**：根目录 `OE-Pipe\`、`promo\`、`OrC-Brand-3V\`、`icon.blend`、`*.miora` 等归 WorkBuddy 维护；WorkBuddy 不直接编辑本仓库源码/UI，需要后端/UI 配合分别写 `TO-TRAE.md` / `TO-GPT.md`。

## 构建与测试（强制锁脚本）
一切涉及引擎项目的 `dotnet` 命令走：
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "H:\TheProject\OrC-KSD-v5\OrC-KSD-github\tools\Invoke-OrcDotnet.ps1" -CommandLine "build H:\TheProject\OrC-KSD-v5\OpenEngine-OrC-KSD\Client.csproj --no-restore -v minimal"
```
原因与测试纪律详见 `H:\TheProject\OrC-KSD-v5\AGENTS.md` §2（禁止并行 xUnit、禁止裸 `dotnet build` 抢 `artifacts/slot`）。

常用自检：
- 游戏无窗口：`Client.exe --verify`、`Client.exe --verify-match`、`Client.exe --verify-effects`（在 `bin\Debug\net10.0-windows\` 下运行）。
- Studio 后端自检：`studio\bin\Debug\net8.0-windows\OrC.Studio.exe --verify-backend`。
- Studio 界面隐藏自检（不弹可见窗）：`studio\bin\Debug\net8.0-windows\OrC.Studio.exe --verify-ui-init`。
