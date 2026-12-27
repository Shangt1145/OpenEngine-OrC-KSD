# Windows 客户端场景资源与转场

## 用八角笼试打

运行 Client.exe --fps-cage-demo。打出「八角笼死斗」后使用 WASD 和鼠标移动及瞄准，按左键射击。Esc 沿用原有提前退出并判负的行为。场景胜负由 Orcx 返回，原有卡牌与规则动作负责总部伤害。

## 静态模型

在运行包的 mods 子目录内，脚本文件名与 AddMiniGame 注册的 kind 保持一致。GLB 和脚本同目录，文件名不含空格。文件开头写声明，一行一个别名。客户端自带的 Scenes/fps_cage.orcx 和 Carbine.glb 也是使用此协议。

```orc
// @glb carbine Carbine.glb
```

在 Orcx 的 onStart 或 onTick 中调用通用绘制接口。以下片段的 c 为 OrcxMiniGameContext。参数依次是实体编号、别名、世界坐标、以弧度表示的偏航俯仰翻滚、统一缩放。Y 朝上，相机前向为局部 -Z。重复提交同一个编号可移动实例。网格和模型共用编号空间，请使用不同编号。

```orc
var model = (Action<int,string,float,float,float,float,float,float,float>)c.State["oe.model"];
model(90,"carbine",0,1,-3,0,0,0,1);
```

移除实例可调用 ((Action<int>)c.State["oe.remove"])(90)。场景退出时宿主也会统一移除。实体变换、交互、动画时序、AI 和结算行为写在 Orcx，卡牌入口使用 Orc。美术文件只提供数据。不要将本地程序或额外脚本语言塞入卡包。

- 使用自包含 GLB 2.0，单个内嵌 BIN，默认场景，三角面，含 POSITION 与 NORMAL 的浮点顶点。支持多节点、矩阵或 TRS、多个图元、8/16/32 位索引或无索引。UV 使用浮点 TEXCOORD_0。
- 支持嵌入 PNG/JPEG 基色和法线贴图、基色因子、粗糙度和金属度标量、简单透明混合。当前不解析独立外链、压缩几何、稀疏访问器、蒙皮、动画轨、金属粗糙度合图或完整 glTF 扩展。
- 单文件最大 64 MiB，上限 100 万顶点、300 万索引、256 图元。单张贴图最大 4096 × 4096，单模型解码纹理预算 64 MiB。资源开发时先确认实际运行包中存在对应 GLB。打包工具对资源的自动收集和 Android 运行时接口需另行验证。
- 预加载读取牌组中直接声明 std.miniGame 的卡牌效果。间接触发的场景可能在首次调用才加载。用户 Mod 只预解码模型，不提前执行游戏脚本。仅带 @preview 的随客户端提供的适配脚本可在独立会话中执行零时长首帧并进行 160 × 90 离屏预热。首帧需能处理 dt=0，避免初始化之外的副作用。
- 同一对局复用 MeshLibrary、TextureLibrary 与 GPU 缓存，单次退出会回收场景实体和两张临时转场纹理，恢复相机、牌桌和鼠标。跨对局的 Orcx 程序集卸载仍由脚本宿主负责。

## 窗口检查

- Client.exe --verify-minigame 检查 AI 获胜、回收与总部结算。
- Client.exe --verify-minigame --aim-check --repeat-portal 在同一个窗口中直接开启两次会话，再打出一张牌。检查抬枪未命中、正常命中、两次缓存计数、实体与纹理释放以及对局结果。
- Client.exe --verify-minigame --aim-check --capture-portal 输出 portal-in.png、minigame-shot.png 和 portal-out.png。截图会阻塞渲染，不用于帧时间统计。
- 统计范围为小游戏活跃阶段的 OnFrame 回调间隔，含显示同步和线程调度，未包含启动、脚本编译、开局预热与加载等待，也不等于纯 GPU 耗时。
