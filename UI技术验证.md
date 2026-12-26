# 卡牌收藏 UI 技术验证

日期：2026-12-26

运行仓库根目录的 `启动卡牌收藏验证.cmd`，或运行 `bin/Debug/net10.0-windows/Client.exe --collection-prototype`。真实玩家卡池只读；临时牌组仅在本次窗口内存在。点击搜索框输入，退格删除，点击类型筛选，鼠标滚轮翻页，点击查看，双击卡片或点击右侧按钮加入。Esc 结束输入，之后 Esc 关闭。

验证性质：OpenEngine GameWindow3D + D3D11 SpritePass，复用真实内容后端、GDI+ 字体及现有卡图裁剪。卡面是验证用的简化重绘，非最终卡框。网格、分页、命中、状态、键盘处理和缓存由客户端实现，未使用 UiService 的控件树。搜索使用 WinForms KeyPress 事件，中文输入法组合与候选窗未验证。输入限制、文本选择、复制粘贴、焦点链、无障碍未实现。详情区域长文本可能截断，临时牌组无删除和保存。页面只渲染每页 12 张，纹理缓存上限 96，无法据此推断滚动大卡池时帧率或生产内存。

本次代码检查：UiService 提供节点树、绝对坐标、按钮与命中测试，Draw 输出到 SoftwareCanvas，使用 BitmapFont。未见文本编辑、滚动容器、裁剪与虚拟化控件。游戏现用 SpritePass 和 GDI 字体与该 UiService 为不同绘制路径。涉及中文、复杂布局、焦点、拖拽、可访问性和动画时需要补齐基础设施。此结论只针对仓库当前代码，不代表该引擎永远无法实现。

其他候选方案需做同场基准与集成验证。Avalonia 自绘控件、布局、样式和文本输入能力成熟，虚拟化与 Direct3D 宿主集成需按实际控件验证。WebView2 可使用 HTML/CSS/JS，但需要处理 Runtime、双向通信、输入和嵌入 D3D 窗口的合成。NoesisGUI 面向游戏实时渲染和 XAML，需要检查商业许可、D3D 接口和 .NET 兼容。WinForms 继续适合工具表单，但高完成度游戏界面需大幅自绘。建议先对 Avalonia 做同范围原型与实际窗口集成，再作路线决定。

---

# WebView2 同范围对照原型（Trae，2026-12-26）

> 用户后续明确「OpenEngine 后面需要双端支持，加移动端」；经比较 WPF/WinForms（仅 Windows）、Avalonia（移动端弱）、NoesisGUI（商业许可+引擎移动后端未就绪）、OpenEngine 自绘（等于重做 UI 框架+移动引擎后端）后，选择 **Web 技术栈做局外 UI**：同一套静态 HTML/CSS/JS 资源，Windows 先用 WebView2 承载，移动端后续用 WebView/MAUI Blazor Hybrid 承载；战斗 HUD/战场仍由 OpenEngine 渲染。

## 运行方式

- 交互查看：仓库根目录 `启动卡牌收藏Web验证.cmd`，或 `bin/Debug/net10.0-windows/Client.exe --collection-web`。
- 自动验收：`bin/Debug/net10.0-windows/Client.exe --verify-collection-web`（使用隔离临时工作区，不读写玩家真实牌组；结束后清理）。

## 实现结构

- 页面资源：[web/collection/](web/collection/)（`index.html`、`styles.css`、`app.js`，纯静态、无 npm 构建步骤，便于移动端 WebView 复用）。
- 桌面宿主：[CollectionWebPrototype.cs](CollectionWebPrototype.cs)（WinForms 窗口 + `Microsoft.Web.WebView2` 1.0.4443.33；`https://orc.local/*` 全部经 `WebResourceRequested` 响应：静态文件、`/api/cards`、`/api/decks`、`/api/deck/save`、`/api/deck/delete`、`/api/art/{id}`、`/api/font/{name}`）。
- 数据真源：全部走 `OrcxV5ContentService`（`GetCardPool`、`BuildArtMap`、`ListV5Decks`、`SaveV5Deck`、`DeleteV5Deck`），未复制或缓存业务规则。
- 功能：1745 卡池连续滚动 + 行级虚拟化（只保留可视区附近 DOM 节点）；搜索（中文 IME 组合期间不触发筛选，`compositionend` 后再筛选，支持清空/Esc/`/` 聚焦）；类型/阵营筛选与排序；详情面板（完整长文本可滚动、可选中复制）；单击查看、双击加入牌组、键盘方向键/Enter 导航；临时牌组增删、保存/载入/删除已保存牌组（真实落盘到 v5 工作区）；窄屏（≤760px）自动切 compact 布局（3 列网格 + 详情/牌组上下排）；卡图经 `/api/art` 懒加载，字体用仓库内 SourceHanSansCN。

## 自动验收实测（`--verify-collection-web`，exit=0）

```text
COLLECTION_WEB OK pool=1745 rendered=30 bottomRendered=29 lastIndex=1744
scrollFrames=68 scrollAvgMs=10.42 scrollP95Ms=20.80 renderAvgMs=0.88
jsHeapMB=1.4 browserMB=119.2 compactCols=3 savedDeck=1
```

覆盖项：卡池数量与后端一致；初始仅渲染 30 个 DOM 节点（虚拟化生效）；IME 组合期间 `filtered` 不变、`compositionend` 后筛选出「伤害」相关卡；类型筛选全部为单位卡；滚到底部仍只渲染 29 个节点且最后索引 1744；rAF 连续滚动 700ms 平均帧间隔 10.42ms / P95 20.80ms、单次虚拟化渲染平均 0.88ms；选牌/双击加入 2 张、保存牌组落盘到 `ListV5Decks()`、UI 删除后从工作区消失；窄屏切换 compact 且 3 列；截图 [collection-web.png](bin/Debug/net10.0-windows/collection-web.png) 与 [collection-web-mobile.png](bin/Debug/net10.0-windows/collection-web-mobile.png)（运行后生成在输出目录）。

同时回归：`Client.exe --verify`（PASS hand…）、`--verify-collection`（`COLLECTION OK pool=1745 frame=0.3ms draws=0`）仍通过；锁脚本构建 Client 0 警告 0 错误。

## 已知限制 / 后续

- 自动验收的输入用 DOM 事件模拟（含 `compositionstart/input/end` 组合序列），**未做真实鼠标/键盘/微软拼音候选窗的自动化端到端**；WebView2 为 Chromium 原生输入，真实 IME/选区/复制粘贴预期开箱可用，建议用 `--collection-web` 手动实测一次中文输入法与 125%/150% DPI。
- 当前是本机 WinForms + WebView2 原型：未接入现有 `GameWindow3D` 主流程/主菜单切换，未做全屏/窗口切换、多显示器、移动端真实设备 WebView 验证；卡面为 HTML/CSS 简化重绘，非最终卡框。
- 移动端复用路径：静态资源可直接放入 Android/iOS WebView 或 MAUI Blazor Hybrid；需把 `/api/*` 映射为本地 HTTP 服务/原生桥接，并验证软键盘、返回键、安全区、生命周期；本机尚未安装 .NET MAUI 工作负载。
- 内存口径：`jsHeapMB` 为 JS 堆，`browserMB` 为 WebView2 浏览器进程工作集（不含全部子进程），仅作相对参考。
