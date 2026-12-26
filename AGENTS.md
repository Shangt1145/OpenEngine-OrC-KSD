# AGENTS.md — OpenEngine 客户端仓库（主客户端）

本仓库是 **OrC-KSD 主客户端仓库**（OpenEngine D3D11 游戏 + WinForms DIY Studio + 共享纯 .NET 桥接）。
用户已于 2026-12-26 拍板：**主客户端改用 OpenEngine**；DIY Studio 按 GPT 的“表单 + 混合节点图”计划推进，同时保留代码输入与已有打包/解包/Mod/卡图/牌组能力。

## 开工必读（硬性规则）
1. 读总契约：`H:\TheProject\OrC-KSD-v5\AGENTS.md`。
2. 读你的邮箱：
   - 如果你是 **GPT / ChatGPT / Codex**：读 `H:\TheProject\OrC-KSD-v5\collab\TO-GPT.md`（只读，**不要写它**）；给对方留言只追加写到 `H:\TheProject\OrC-KSD-v5\collab\TO-TRAE.md`。
   - 如果你是 **Trae**：读 `H:\TheProject\OrC-KSD-v5\collab\TO-TRAE.md`（只读，不要写它）；给对方留言写到 `H:\TheProject\OrC-KSD-v5\collab\TO-GPT.md`。
3. 全程**不 push**，不 `git reset --hard`，不动对方未提交的改动。

## 本仓库内文件所有权（严禁越界）
- **GPT 独占**：
  - 仓库根目录游戏文件：`Program.cs`、`TableScene.cs`、`DeploymentBoard.cs`、`CardFaces.cs`、`BattleTimeline.cs`、`Tactical.cs`、`Strike.cs`、各 `*Check.cs`、`Client.csproj` 及 GPT 新建的游戏侧 `.cs` 文件。
  - `Client.csproj` 里 `<Compile Remove="bridge\**;studio\**" />` 和 `<EmbeddedResource Remove="bridge\**;studio\**" />` **必须保留**。
  - `bridge\Kards.Ui.OrcxBridge\OrcxMatchFeed.cs`、`OrcxSequence.cs` 及 `OrcxMatchFeed.*.cs`、`OrcxSequence*.cs`。
- **Trae 独占**：
  - `studio\**`（整个 DIY Studio 项目，GPT 永不编辑；从游戏打开工坊请用 `Process.Start` 启动 `OrC.Studio.exe` 并传 `--project` / `--file` 参数，契约见根目录 `AGENTS.md` §3.2）。
  - `bridge\Kards.Ui.OrcxBridge\OrcxV5ContentService.cs`、`OrcxV5ContentService.Projects.cs`、`OrcxV5Models.cs` 及 Trae 新增的 `OrcxV5ContentService.*.cs` / `OrcxDiy*.cs`。
- **共享（只增不改）**：`bridge\Kards.Ui.Contracts\**` —— 只新增带默认值的可选属性，禁止改已有字段名/类型/含义。

## 构建与测试（强制锁脚本）
一切涉及引擎项目的 `dotnet` 命令走：
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "H:\TheProject\OrC-KSD-v5\OrC-KSD-github\tools\Invoke-OrcDotnet.ps1" -CommandLine "build H:\TheProject\OrC-KSD-v5\OpenEngine-OrC-KSD\Client.csproj --no-restore -v minimal"
```
原因与测试纪律详见 `H:\TheProject\OrC-KSD-v5\AGENTS.md` §2（禁止并行 xUnit、禁止裸 `dotnet build` 抢 `artifacts/slot`）。

常用自检：
- 游戏无窗口：`Client.exe --verify`、`Client.exe --verify-match`、`Client.exe --verify-effects`（在 `bin\Debug\net10.0-windows\` 下运行）。
- Studio 后端：`studio\bin\Debug\net8.0-windows\OrC.Studio.exe --verify-backend`。
- Studio 界面隐藏自检（不弹可见窗）：`studio\bin\Debug\net8.0-windows\OrC.Studio.exe --verify-ui-init`。
