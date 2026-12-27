# 对战界面调研与实机核对

依据官方中文玩法说明、英文帮助中心、界面设计文章和更新记录梳理。官方材料跨多个版本，能确认操作含义与信息层级，不能据此断言当前每个分辨率下的像素尺寸。下列改动以本项目 1280 × 720 逻辑画布为基准。未抓取官方贴图或程序资源。

## 对战内的判断顺序

|玩家问题|参考依据|本轮处理与验收|
|---|---|---|
|谁在行动，能否结束回合|[中文玩法指南](https://www.kards.com/zh/how-to-play)|右侧主按钮区分己方、等待、敌方与终局。点击必须通过 CanEndTurn，结算期间另由宿主拦截。|
|哪张能出，哪个单位能行动|[卡牌与费用说明](https://support.kards.com/hc/en-us/articles/360026768151-Cards)|手牌左上显示部署费和行动费，作战卡突出行动费。可用数字为黄，不可用为白。用混合手牌核对同屏可用与不可用，悬浮时不可误亮。|
|我还剩多少指挥点|[战场界面设计文章](https://www.kards.com/news/spring-release-battle-ui-enhancements)|左下保留当前值、上限与费用格，数字滚动。拖拽攻击取 TotalOpCost，退费和消耗颜色区分，松手取消后恢复。|
|能否进入前线|[前线](https://support.kards.com/hc/en-us/articles/360026464712-Battlefield-elements-The-Frontline)和[支援线](https://support.kards.com/hc/en-us/articles/360026757171-Battlefield-elements-The-Support-Line)|空置时放低对比度的中线。占领后沿控制方边界标色和文字。拖拽合法单位才出现推进热区，指令和反制不显示部署框。|
|刚才发生了什么|[战斗历史改版](https://abc.kards.com/news/spring-release-24-patch-notes)|默认收起战报，去掉常驻历史卡。展开后可滚轮翻页，指向有公开卡牌的条目可看完整卡面。现有日志保留整局已识别的事件，未引入新的公开信息。|
|怎样阅读连锁和终局|[春季更新说明](https://abc.kards.com/news/spring-release-battle-ui-enhancements)|官方按事件来源区分连锁并提供终局回看。本轮保留本地事件顺序，后续需要按已解析效果分组、允许停留在终盘，并为没有卡牌实体的效果补描述。|

## 局外与横屏触控

[官方跨平台 UI 说明](https://www.kards.com/news/new-ui-coming-soon)把模式、选牌、牌组管理和收藏检查作为关联流程。保留项目现有合并式作战室。进入对局时应保留选中的牌组和筛选条件，返回后不重复选择。收藏和战报共用详情信息，桌面可悬浮，手机要有明确点按与返回路径。横屏验证应覆盖窄屏、超宽屏、安全区和手指遮挡。此次没有改 Android、主菜单或收藏页。

## 下一轮验证

- 同一单位同时拥有普通与额外收费目标时，预扣应随指向变化。无法行动的原因应能被点按查看。
- 用一张造成连锁阵亡的牌验证战报分组，分别检查公开目标、隐蔽手牌和消失实体。
- 回合交接或小游戏转场期间应冻结指令输入，返回后重新读取桥接快照。战斗历史与手牌在动画期间不能泄露结算后信息。
- 字体与热区在 16:9、16:10、21:9 和高 DPI 窗口下单独核对。现有主验证取 1280 × 720。

## 2026-12-27 前线与最近出牌

|参考|可核实的内容与用途|
|---|---|
|[KARDS 官方频道的 2024 世界赛决赛](https://www.youtube.com/watch?v=0mH1DJopxT8)|找到了官方完整比赛的播放入口。未逐帧核对，不能用它推断动画时长。|
|[Steam 对战截图](https://shared.steamstatic.com/store_item_assets/steam/apps/544810/ss_d836b0d536327d09de3ebd79dccc43499dc6c160.1920x1080.jpg?t=1737124202) 与 [游戏商店页](https://store.steampowered.com/app/544810/KARDS__The_WWII_Card_Game/)|对照手牌、场上单位与大卡预览的信息层次。仅链接，不打包截图。|
|[官方前线说明](https://support.kards.com/hc/en-us/articles/360026464712-Battlefield-elements-The-Frontline)|前线显示由可见单位区域确定，颜色和位置仅用于反馈，规则判定仍由桥接提供。|
|本机 H:/zzz足球/KardsUi/ 下的 OrC-KSD 旧版录像|19.05.15.01 在 02:30 能看到双窗口最近出牌栏。20.59.56.02 在 01:30 可见紧凑费用上下排布，02:30 可见占领后的低对比度齿线。23.24.02.03 的 02:30 可对照中立前线。录屏是旧版项目资料。|

对照测试使用 --verify-window 的 player-zone.png、aim.png 和 --verify-advance 的 enemy-zone.png。战报入口只保留最近三张部署、公开指令或已经触发的反制牌，未触发的反制和抽牌不列入。前线在 280 ms 内随呈现位置移动。换位只切换展示区域，血量仍按伤害演出更新。
