namespace Kards.Ui.OrcxBridge;

/// <summary>代码工坊动作目录中的引脚说明（纯 BCL 类型，供 Kards.Ui.dll 直接消费）。</summary>
public sealed record OrcxActionPinInfo(string Name, string Label, string Type, bool Required);

/// <summary>代码工坊动作目录条目（内建 std.* + 已装载 Mod 动作）。</summary>
public sealed record OrcxActionInfo(string Op, string Title, string PackId, IReadOnlyList<OrcxActionPinInfo> Pins);

/// <summary>
/// 一个可编辑的 v5 DIY 卡包工程（纯文本源目录）：
/// project.orcdiy.json（作者元信息，不进 .orcpak）+ orc/（.orcard / mods）+ tex/（卡图插画）。
/// </summary>
public sealed record OrcxProjectInfo(
    string Id, string Name, string Version, string RootPath,
    IReadOnlyList<string> Requires, bool Enabled)
{
    public string OrcDir => Path.Combine(RootPath, "orc");
    public string TexDir => Path.Combine(RootPath, "tex");
    public string ModsDir => Path.Combine(OrcDir, "mods");
    public string MetaPath => Path.Combine(RootPath, "project.orcdiy.json");
}

/// <summary>工程或散卡目录中可在代码编辑器打开的文件条目。</summary>
public sealed record OrcxSourceFileItem(string RelativePath, string FullPath, string Kind, string Group);

/// <summary>v5 卡池中的一张可选卡牌（供代码工坊模板、牌组编辑器与试打选牌使用）。</summary>
public sealed record OrcxPoolCard(
    string CardId, string Name, string Type, string Faction,
    int Cost, int? Attack, int? Defense, string Text, string Set,
    string Origin, string ArtFilePath,
    string? UnitType = null, int? OperationCost = null,
    IReadOnlyList<string>? Keywords = null, string? Rarity = null);

/// <summary>一套保存的 v5 牌组（不经过旧引擎构筑限制，可直接交给 v5 单机开局）。</summary>
public sealed record OrcxV5DeckInfo(string Name, string FilePath, IReadOnlyList<string> CardIds);

/// <summary>AI 对手卡组列表与当前启用项（ActiveFilePath 为空表示使用默认对手牌组）。</summary>
public sealed record OrcxAiDeckState(IReadOnlyList<OrcxV5DeckInfo> Decks, string ActiveFilePath);

/// <summary>一张卡对应的可编辑源文件定位结果（供收藏页直接打开 Studio 编辑）。</summary>
public sealed record OrcxCardSourceInfo(string CardId, string FilePath, string? ProjectDir, bool ReadOnly, string Origin);

/// <summary>新建卡牌时可选的 Orc 母版。</summary>
public sealed record OrcxCardTemplateInfo(string Key, string Title, string Description);

/// <summary>effect.on 可选触发时机说明。</summary>
public sealed record OrcxTriggerInfo(string Value, string Label, string Group);

/// <summary>代码工坊发起的一场 v5 试打请求（FirstSeat -1 表示随机先后手）。</summary>
public sealed record OrcxV5TrialRequest(IReadOnlyList<string> PlayerDeckIds, IReadOnlyList<string>? OpponentDeckIds, int FirstSeat, int OpeningHandSize);

/// <summary>整包工程编译检查结果。</summary>
public sealed record OrcxProjectCheckResult(bool Ok, IReadOnlyList<string> Errors, int CardCount, int ModScriptCount);
