using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Orc.OrcToolchain;

namespace Kards.Ui.OrcxBridge;

/// <summary>Orc 源码中的一条头部属性赋值（记录原文位置，供局部写回）。</summary>
public sealed record OrcxOrcHeadProperty(
    string Key, string PropertyName, string RawValue, int Line,
    int StatementStart, int StatementEnd, int ValueStart, int ValueEnd);

/// <summary>Orc 源码中的一个触发/静态方法。</summary>
public sealed record OrcxOrcMethodInfo(
    int Index, string MethodName, string Trigger, bool OncePerTurn, bool IsStatic, int Line,
    int Start, int End, int BodyOpenBrace, int BodyCloseBrace);

/// <summary>Orc 源码编译为 JSON/节点图时的结果。</summary>
public sealed record OrcxOrcCompileResult(
    bool Ok, OrcCard? Card, OrcxDiyDocument? Document, IReadOnlyList<OrcxSourceDiagnostic> Diagnostics);

/// <summary>
/// 新版 C# 风格 Orc 源码的非破坏文档模型（Studio 代码/表单/节点图/试做共用）。
/// 字段与效果局部写回只替换对应片段，保留原文其余内容与注释；旧 JSON 文档仍走 <see cref="OrcxDiyDocument"/>。
/// </summary>
public sealed class OrcxOrcDocument
{
    private static readonly string[] FlatPrefixes = { "UnitCard", "OrderCard", "CountermeasureCard" };

    private static readonly Dictionary<string, string> TypeToPrefix = new(StringComparer.OrdinalIgnoreCase)
    {
        ["unit"] = "UnitCard",
        ["order"] = "OrderCard",
        ["counter"] = "CountermeasureCard",
        ["countermeasure"] = "CountermeasureCard",
    };

    private static readonly Dictionary<string, string> PrefixToType = new(StringComparer.Ordinal)
    {
        ["UnitCard"] = "unit",
        ["OrderCard"] = "order",
        ["CountermeasureCard"] = "counter",
    };

    private static readonly Dictionary<string, string> HeadKeyToProperty = new(StringComparer.OrdinalIgnoreCase)
    {
        ["id"] = "Id", ["name"] = "Name", ["nameEn"] = "NameEn", ["text"] = "Text", ["textEn"] = "TextEn",
        ["set"] = "Set", ["faction"] = "Faction", ["rarity"] = "Rarity", ["flavor"] = "Flavor", ["art"] = "Art",
        ["cost"] = "Cost", ["opCost"] = "OperationCost", ["operationCost"] = "OperationCost",
        ["attack"] = "Attack", ["defense"] = "Defense", ["unitTypes"] = "UnitTypes", ["keywords"] = "Keywords",
    };

    private static readonly Dictionary<string, string> PropertyToFlatName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Id"] = "id", ["Name"] = "name", ["NameEn"] = "nameEn", ["Text"] = "text", ["TextEn"] = "textEn",
        ["Set"] = "set", ["Faction"] = "faction", ["Rarity"] = "rarity", ["Flavor"] = "flavor", ["Art"] = "art",
        ["Cost"] = "cost", ["OperationCost"] = "operationCost", ["Attack"] = "attack", ["Defense"] = "defense",
        ["UnitTypes"] = "unitTypes", ["Keywords"] = "keywords",
    };

    private static readonly HashSet<string> StringPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Id", "Name", "NameEn", "Text", "TextEn", "Set", "Faction", "Rarity", "Flavor", "Art",
    };

    private static readonly HashSet<string> IntPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cost", "OperationCost", "Attack", "Defense",
    };

    private static readonly Dictionary<string, string> TriggerToMethod = new(StringComparer.Ordinal)
    {
        ["deploy"] = "Deploy", ["order"] = "Play", ["cm_enemy_order"] = "Counter", ["destruction"] = "Destroyed",
        ["damaged"] = "Damaged", ["attack"] = "AttackDeclared", ["attack_resolved"] = "AttackResolved",
        ["attack_destroyed"] = "AttackDestroyed", ["turn_start"] = "TurnStart", ["turn_end"] = "TurnEnd",
        ["friendly_drawn"] = "Drawn", ["discarded"] = "Discarded", ["muster"] = "Muster", ["advance"] = "Advance",
        ["enter_frontline"] = "EnterFrontline", ["revealed"] = "Revealed", ["salvaged"] = "Salvaged",
        ["pincer_paired"] = "PincerPaired", ["bond"] = "Bond", ["intel"] = "Intel", ["mobilize_lost"] = "MobilizeLost",
        ["deals_hq_damage"] = "DealsHqDamage", ["returned_to_hand"] = "ReturnedToHand",
        ["friendly_deploy"] = "FriendlyDeploy", ["enemy_deploy"] = "EnemyDeploy",
        ["friendly_destroyed"] = "FriendlyDestroyed", ["enemy_destroyed"] = "EnemyDestroyed",
        ["any_destroyed"] = "AnyDestroyed", ["friendly_order"] = "FriendlyOrder", ["any_order"] = "AnyOrder",
        ["enemy_drawn"] = "EnemyDrawn", ["friendly_muster"] = "FriendlyMuster", ["enemy_muster"] = "EnemyMuster",
        ["friendly_advance"] = "FriendlyAdvance", ["enemy_advance"] = "EnemyAdvance",
        ["attacked"] = "Attacked", ["deals_damage"] = "DealsDamage", ["friendly_discarded"] = "FriendlyDiscarded",
    };

    private string _source;
    private readonly List<OrcxOrcHeadProperty> _headProps;
    private readonly List<OrcxOrcMethodInfo> _methods;
    private readonly bool _isClassStyle;
    private readonly int _classInsertOffset;
    private string _typePrefix;

    public string CardType { get; private set; }
    public bool HasSyntaxErrors { get; }
    public string SyntaxError { get; }
    public IReadOnlyList<OrcxOrcHeadProperty> HeadProperties => _headProps;
    public IReadOnlyList<OrcxOrcMethodInfo> Methods => _methods;

    private OrcxOrcDocument(string source, bool isClassStyle, string cardType, string typePrefix,
        List<OrcxOrcHeadProperty> headProps, List<OrcxOrcMethodInfo> methods, int classInsertOffset,
        bool hasSyntaxErrors, string syntaxError)
    {
        _source = source;
        _isClassStyle = isClassStyle;
        CardType = cardType;
        _typePrefix = typePrefix;
        _headProps = headProps;
        _methods = methods;
        _classInsertOffset = classInsertOffset;
        HasSyntaxErrors = hasSyntaxErrors;
        SyntaxError = syntaxError;
    }

    /// <summary>首字符非 '{' 视为新版 Orc 源码；'{' 开头仍按旧 JSON .orcard 处理。</summary>
    public static bool IsOrcSource(string? text)
    {
        var trimmed = (text ?? "").TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return trimmed.Length > 0 && trimmed[0] != '{';
    }

    public static OrcxOrcDocument Parse(string source)
    {
        source ??= "";
        var masked = MaskKeywordObjects(source);
        var tree = CSharpSyntaxTree.ParseText(masked, new CSharpParseOptions(LanguageVersion.CSharp12));
        var diag = tree.GetDiagnostics().FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        var syntaxError = diag is null ? "" : diag.GetMessage(CultureInfo.InvariantCulture);
        var root = tree.GetCompilationUnitRoot();
        var headProps = new List<OrcxOrcHeadProperty>();
        var methods = new List<OrcxOrcMethodInfo>();
        var isClass = false;
        var cardType = "unit";
        var prefix = "UnitCard";
        var classInsert = 0;

        var cls = root.Members.OfType<ClassDeclarationSyntax>().FirstOrDefault();
        if (cls is not null)
        {
            isClass = true;
            var baseName = LastIdentifier(cls.BaseList?.Types.FirstOrDefault()?.Type);
            if (baseName is not null && PrefixToType.TryGetValue(baseName, out var mapped))
            {
                cardType = mapped;
                prefix = baseName;
            }
            classInsert = cls.OpenBraceToken.Span.End;
            foreach (var member in cls.Members)
            {
                switch (member)
                {
                    case PropertyDeclarationSyntax prop:
                        AddClassProperty(headProps, source, prop.Identifier.ValueText, prop.ExpressionBody?.Expression
                            ?? prop.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration))?.ExpressionBody?.Expression
                            ?? prop.Initializer?.Value, prop.Span.Start, prop.Span.End, prop.GetLocation());
                        break;
                    case FieldDeclarationSyntax field:
                        foreach (var v in field.Declaration.Variables)
                        {
                            AddClassProperty(headProps, source, v.Identifier.ValueText, v.Initializer?.Value, field.Span.Start, field.Span.End, v.GetLocation());
                        }
                        break;
                    case MethodDeclarationSyntax m:
                        methods.Add(BuildMethod(source, methods.Count, m.Identifier.ValueText,
                            m.AttributeLists.SelectMany(l => l.Attributes), m.Body, m.ExpressionBody,
                            m.Span.Start, m.Span.End, m.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
                        break;
                }
            }
        }
        else
        {
            foreach (var global in root.Members.OfType<GlobalStatementSyntax>())
            {
                var stmt = global.Statement;
                if (stmt is LocalFunctionStatementSyntax lf)
                {
                    methods.Add(BuildMethod(source, methods.Count, lf.Identifier.ValueText,
                        lf.AttributeLists.SelectMany(l => l.Attributes), lf.Body, lf.ExpressionBody,
                        lf.Span.Start, lf.Span.End, lf.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
                    continue;
                }
                if (stmt is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assign }
                    && assign.IsKind(SyntaxKind.SimpleAssignmentExpression)
                    && assign.Left is MemberAccessExpressionSyntax member
                    && member.Expression is IdentifierNameSyntax typeId
                    && PrefixToType.TryGetValue(typeId.Identifier.ValueText, out var flatType))
                {
                    if (cardType == "unit" && prefix == "UnitCard" && flatType != "unit") { cardType = flatType; prefix = typeId.Identifier.ValueText; }
                    else if (headProps.Count == 0 && methods.Count == 0) { cardType = flatType; prefix = typeId.Identifier.ValueText; }
                    var propName = CanonicalProperty(member.Name.Identifier.ValueText);
                    if (propName is null) { continue; }
                    var valueExpr = assign.Right;
                    headProps.Add(new OrcxOrcHeadProperty(
                        PropertyToFlatName[propName], propName, source.Substring(valueExpr.Span.Start, valueExpr.Span.Length),
                        stmt.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                        stmt.Span.Start, stmt.Span.End, valueExpr.Span.Start, valueExpr.Span.End));
                    classInsert = Math.Max(classInsert, stmt.Span.End);
                }
            }
        }
        return new OrcxOrcDocument(source, isClass, cardType, prefix, headProps, methods, classInsert, syntaxError.Length > 0, syntaxError);
    }

    private static void AddClassProperty(List<OrcxOrcHeadProperty> list, string source, string name, ExpressionSyntax? value,
        int stmtStart, int stmtEnd, Location location)
    {
        var propName = CanonicalProperty(name);
        if (propName is null || value is null) { return; }
        list.Add(new OrcxOrcHeadProperty(
            PropertyToFlatName[propName], propName, source.Substring(value.Span.Start, value.Span.Length),
            location.GetLineSpan().StartLinePosition.Line + 1,
            stmtStart, stmtEnd, value.Span.Start, value.Span.End));
    }

    private static OrcxOrcMethodInfo BuildMethod(string source, int index, string methodName,
        IEnumerable<AttributeSyntax> attributes, BlockSyntax? body, ArrowExpressionClauseSyntax? exprBody,
        int start, int end, int line)
    {
        var trigger = "";
        var once = false;
        var isStatic = false;
        foreach (var attr in attributes)
        {
            var name = LastIdentifier(attr.Name);
            switch (name)
            {
                case "Trigger":
                    if (attr.ArgumentList?.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax lit
                        && lit.IsKind(SyntaxKind.StringLiteralExpression))
                    {
                        trigger = lit.Token.ValueText;
                    }
                    break;
                case "OncePerTurn": once = true; break;
                case "StaticEffect": isStatic = true; break;
            }
            if (attr.ArgumentList?.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax)
            {
                // handled above
            }
        }
        if (methodName is "Static" or "OnStatic") { isStatic = true; }
        if (trigger.Length == 0 && !isStatic)
        {
            if (OrcLanguageCompiler.TriggerMethodMap.TryGetValue(methodName, out var mapped)) { trigger = mapped; }
        }
        if (isStatic) { trigger = "static"; }
        var open = body?.OpenBraceToken.Span.Start ?? -1;
        var close = body?.CloseBraceToken.Span.Start ?? -1;
        if (body is null && exprBody is not null)
        {
            open = exprBody.ArrowToken.Span.Start;
            close = exprBody.Expression.Span.End;
        }
        return new OrcxOrcMethodInfo(index, methodName, trigger, once, isStatic, line, start, end, open, close);
    }

    private static string? CanonicalProperty(string name)
    {
        foreach (var candidate in new[]
                 {
                     "Id", "Name", "NameEn", "Text", "TextEn", "Set", "Faction", "Rarity", "Flavor", "Art",
                     "Keywords", "UnitTypes", "Cost", "OperationCost", "Attack", "Defense",
                 })
        {
            if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase)) { return candidate; }
        }
        if (string.Equals(name, "OpCost", StringComparison.OrdinalIgnoreCase)) { return "OperationCost"; }
        return null;
    }

    public string GetHeadText(string key, string fallback = "")
    {
        var prop = FindHeadProperty(key);
        if (prop is null) { return fallback; }
        var expr = ParseExpression(prop.RawValue);
        if (expr is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) { return lit.Token.ValueText; }
        if (expr is LiteralExpressionSyntax num && num.IsKind(SyntaxKind.NumericLiteralExpression)) { return num.Token.ValueText; }
        return prop.RawValue.Trim().Trim('"');
    }

    public int GetHeadInt(string key, int fallback = 0)
    {
        var prop = FindHeadProperty(key);
        if (prop is null) { return fallback; }
        var expr = ParseExpression(prop.RawValue);
        if (expr is LiteralExpressionSyntax num && num.IsKind(SyntaxKind.NumericLiteralExpression)
            && long.TryParse(num.Token.ValueText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
        {
            return (int)n;
        }
        return int.TryParse(prop.RawValue.Trim(), out var parsed) ? parsed : fallback;
    }

    public IReadOnlyList<string> GetUnitTypes()
    {
        var prop = FindHeadProperty("unitTypes");
        if (prop is null) { return Array.Empty<string>(); }
        var expr = ParseExpression(prop.RawValue);
        return ExtractStringArray(expr);
    }

    /// <summary>读取 keywords 并降级为运行时字符串 id（guard / heavyArmor1 / intel2 等）。</summary>
    public IReadOnlyList<string> GetKeywords()
    {
        var prop = FindHeadProperty("keywords");
        return prop is null ? Array.Empty<string>() : ParseKeywordsRaw(prop.RawValue);
    }

    public string GetEffectBody(int index)
    {
        if (index < 0 || index >= _methods.Count) { return ""; }
        var m = _methods[index];
        if (m.BodyOpenBrace < 0 || m.BodyCloseBrace <= m.BodyOpenBrace) { return ""; }
        var raw = _source.Substring(m.BodyOpenBrace + 1, m.BodyCloseBrace - m.BodyOpenBrace - 1);
        return raw.Replace("\r\n", "\n").Trim('\n', '\r');
    }

    public int EffectCount => _methods.Count;

    /// <summary>
    /// 容错地把当前 Orc 源码（即使尚未完整通过编译）映射成节点图可用的文档。
    /// 只依赖语法树中的头部赋值与方法体，不要求先写出合法可编译的整卡；用于 Studio 表单/节点图直接打开。
    /// </summary>
    public OrcxDiyDocument ToTolerantDiyDocument()
    {
        var head = new JsonObject();
        foreach (var prop in _headProps)
        {
            switch (prop.Key)
            {
                case "cost":
                case "opCost":
                case "attack":
                case "defense":
                    head[prop.Key] = GetHeadInt(prop.Key);
                    break;
                case "keywords":
                {
                    var arr = new JsonArray();
                    foreach (var k in GetKeywords()) { arr.Add(k); }
                    head[prop.Key] = arr;
                    break;
                }
                case "unitTypes":
                {
                    var arr = new JsonArray();
                    foreach (var u in GetUnitTypes()) { arr.Add(u); }
                    head[prop.Key] = arr;
                    break;
                }
                default:
                    head[prop.Key] = GetHeadText(prop.Key);
                    break;
            }
        }
        var effects = new JsonArray();
        foreach (var m in _methods)
        {
            var obj = new JsonObject
            {
                ["on"] = m.IsStatic ? "static" : (m.Trigger.Length > 0 ? m.Trigger : InferTriggerFromMethod(m.MethodName)),
            };
            if (m.OncePerTurn) { obj["oncePerTurn"] = true; }
            var body = GetEffectBody(m.Index);
            if (body.Length > 0) { obj["body"] = body; }
            effects.Add(obj);
        }
        var root = new JsonObject { ["head"] = head };
        if (effects.Count == 1)
        {
            var single = effects[0]!;
            effects.RemoveAt(0);
            root["effect"] = single;
        }
        else if (effects.Count > 1)
        {
            root["effect"] = effects;
        }
        return new OrcxDiyDocument(root);
    }

    private static string InferTriggerFromMethod(string methodName)
    {
        foreach (var pair in TriggerToMethod)
        {
            if (string.Equals(pair.Value, methodName, StringComparison.OrdinalIgnoreCase)) { return pair.Key; }
        }
        return "deploy";
    }

    /// <summary>容错读取指定效果的节点图（不要求整卡编译通过）；无对应方法时返回空图（触发默认 deploy）。</summary>
    public OrcxEffectGraph GetEffectGraphTolerant(int index, IReadOnlyList<OrcxActionInfo>? catalog = null)
        => ToTolerantDiyDocument().GetEffectGraph(index, catalog);

    private OrcxOrcHeadProperty? FindHeadProperty(string key)
    {
        var propName = HeadKeyToProperty.TryGetValue(key, out var mapped) ? mapped : CanonicalProperty(key);
        if (propName is null) { return null; }
        return _headProps.FirstOrDefault(p => string.Equals(p.PropertyName, propName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>把任意属性值写入 Orc 源码（局部替换 RHS，不存在则插入新赋值，保留注释与其它文本）。</summary>
    public void SetHeadValue(string key, JsonNode? value)
    {
        if (string.Equals(key, "type", StringComparison.OrdinalIgnoreCase))
        {
            SetCardType(value?.ToString() ?? "unit");
            return;
        }
        var propName = HeadKeyToProperty.TryGetValue(key, out var mapped) ? mapped : CanonicalProperty(key)
            ?? throw new InvalidDataException($"未知卡牌属性：{key}");
        var formatted = FormatPropertyValue(propName, value);
        var existing = _headProps.FirstOrDefault(p => string.Equals(p.PropertyName, propName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ReplaceRange(existing.ValueStart, existing.ValueEnd, formatted);
            return;
        }
        var flatName = PropertyToFlatName[propName];
        string insertion = _isClassStyle
            ? $"    public {ClassPropertyType(propName)} {propName} => {formatted};\n"
            : $"{_typePrefix}.{flatName} = {formatted};\n";
        InsertHeadLine(insertion);
    }

    public void SetHeadText(string key, string value) => SetHeadValue(key, JsonValue.Create(value));
    public void SetHeadInt(string key, int value) => SetHeadValue(key, JsonValue.Create(value));

    public void SetUnitTypes(IEnumerable<string> unitTypes)
    {
        var arr = new JsonArray(unitTypes.Select(u => (JsonNode)JsonValue.Create(u)!).ToArray());
        SetHeadValue("unitTypes", arr);
    }

    public void SetKeywords(IEnumerable<string> runtimeIds)
    {
        var items = runtimeIds.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => FormatKeywordIdToOrc(k.Trim())).ToArray();
        SetHeadValue("keywords", items.Length == 0 ? "[]" : "[ " + string.Join(", ", items) + " ]");
    }

    public void SetCardType(string newType)
    {
        var normalized = newType.Trim().ToLowerInvariant() switch
        {
            "countermeasure" => "counter",
            "counter" => "counter",
            "order" => "order",
            _ => "unit",
        };
        var newPrefix = TypeToPrefix[normalized];
        if (string.Equals(newPrefix, _typePrefix, StringComparison.Ordinal) && string.Equals(normalized, CardType, StringComparison.Ordinal)) { return; }
        var updated = _source;
        if (_isClassStyle)
        {
            foreach (var p in FlatPrefixes)
            {
                updated = Regex.Replace(updated, $@"(\bclass\s+\w+\s*:\s*){Regex.Escape(p)}\b", "${1}" + newPrefix);
            }
        }
        else
        {
            foreach (var p in FlatPrefixes)
            {
                updated = Regex.Replace(updated, $@"\b{Regex.Escape(p)}\s*\.", newPrefix + ".");
            }
        }
        ReplaceAll(updated);
        CardType = normalized;
        _typePrefix = newPrefix;
    }

    /// <summary>替换指定效果的方法体（保留方法签名/特性与其它效果；无对应方法时在末尾追加默认触发方法）。</summary>
    public void SetEffectBody(int index, string bodyStatements)
    {
        if (index < 0) { throw new ArgumentOutOfRangeException(nameof(index)); }
        var normalizedBody = bodyStatements.Replace("\r\n", "\n");
        if (index < _methods.Count)
        {
            var m = _methods[index];
            if (m.BodyOpenBrace >= 0 && m.BodyCloseBrace > m.BodyOpenBrace)
            {
                var indent = LineIndentAt(m.Start);
                var inner = IndentBlock(normalizedBody, indent + "    ");
                var replacement = m.BodyOpenBrace >= 0 && m.BodyCloseBrace >= 0
                    ? "{\n" + inner + "\n" + indent + "}"
                    : normalizedBody;
                ReplaceRange(m.BodyOpenBrace, m.BodyCloseBrace + 1, replacement);
                Refresh();
                return;
            }
        }
        var trigger = CardType == "order" ? "order" : CardType == "counter" ? "cm_enemy_order" : "deploy";
        var methodName = TriggerToMethod[trigger];
        var method = $"\nvoid {methodName}()\n{{\n{IndentBlock(normalizedBody, "    ")}\n}}\n";
        ReplaceAll(_source.TrimEnd() + method);
    }

    /// <summary>用效果 JSON 生成新版 Orc 方法并局部写回源码；无法表达时返回 false 并给出诊断。</summary>
    public bool SetEffectFromJson(int index, JsonObject effect, out IReadOnlyList<OrcxSourceDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var existing = index >= 0 && index < _methods.Count ? _methods[index] : null;
        var code = FormatEffectMethod(effect, index, existing, out diagnostics);
        if (diagnostics.Any(d => d.Severity == "error")) { return false; }
        if (existing is not null)
        {
            ReplaceRange(existing.Start, existing.End, code);
        }
        else
        {
            var sep = _source.Length == 0 || _source.EndsWith('\n') ? "\n" : "\n\n";
            ReplaceAll(_source.TrimEnd() + sep + code + "\n");
        }
        return true;
    }

    public string ToSource() => _source;

    private void Refresh()
    {
        var refreshed = Parse(_source);
        _headProps.Clear();
        _headProps.AddRange(refreshed._headProps);
        _methods.Clear();
        _methods.AddRange(refreshed._methods);
        CardType = refreshed.CardType;
        _typePrefix = refreshed._typePrefix;
    }

    private void ReplaceRange(int start, int end, string replacement)
    {
        if (start < 0 || end < start || end > _source.Length) { throw new InvalidOperationException("Orc 源位置越界。"); }
        ReplaceAll(_source[..start] + replacement + _source[end..]);
    }

    private void ReplaceAll(string newSource)
    {
        _source = newSource;
        Refresh();
    }

    private void InsertHeadLine(string insertion)
    {
        var offset = _classInsertOffset;
        if (_headProps.Count > 0)
        {
            offset = _headProps.Max(p => p.StatementEnd);
        }
        var prefix = offset > 0 && _source[offset - 1] != '\n' ? "\n" : "";
        ReplaceRange(offset, offset, prefix + insertion);
    }

    private string LineIndentAt(int offset)
    {
        var lineStart = _source.LastIndexOf('\n', Math.Max(0, offset - 1)) + 1;
        var p = lineStart;
        while (p < _source.Length && (_source[p] == ' ' || _source[p] == '\t')) { p++; }
        return _source[lineStart..p];
    }

    private static string IndentBlock(string text, string indent)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        return string.Join("\n", lines.Select(l => l.Length == 0 ? "" : indent + l));
    }

    private static ExpressionSyntax? ParseExpression(string raw)
        => SyntaxFactory.ParseExpression(raw);

    private static List<string> ExtractStringArray(ExpressionSyntax? expr)
    {
        var list = new List<string>();
        if (expr is null) { return list; }
        IEnumerable<ExpressionSyntax>? items = expr switch
        {
            CollectionExpressionSyntax c => c.Elements.OfType<ExpressionElementSyntax>().Select(e => e.Expression),
            ArrayCreationExpressionSyntax a => a.Initializer?.Expressions,
            ImplicitArrayCreationExpressionSyntax ia => ia.Initializer.Expressions,
            InitializerExpressionSyntax init => init.Expressions,
            _ => null,
        };
        if (items is null) { return list; }
        foreach (var item in items)
        {
            if (item is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) { list.Add(lit.Token.ValueText); }
        }
        return list;
    }

    private static string LastIdentifier(SyntaxNode? node) => node switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText,
        GenericNameSyntax generic => generic.Identifier.ValueText,
        QualifiedNameSyntax q => LastIdentifier(q.Right),
        MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
        _ => "",
    };

    // ── 格式化：值 / 关键词 / 效果 / 方法 ─────────────────────────

    private static string FormatPropertyValue(string propName, JsonNode? value)
    {
        if (string.Equals(propName, "Keywords", StringComparison.OrdinalIgnoreCase))
        {
            if (value is JsonArray arr)
            {
                var items = arr.Select(x => FormatKeywordIdToOrc(x?.ToString() ?? "")).Where(x => x.Length > 0).ToArray();
                return items.Length == 0 ? "[]" : "[ " + string.Join(", ", items) + " ]";
            }
            if (value is JsonValue jv && jv.TryGetValue<string>(out var raw)) { return raw; }
            return "[]";
        }
        if (string.Equals(propName, "UnitTypes", StringComparison.OrdinalIgnoreCase))
        {
            if (value is JsonArray arr)
            {
                var items = arr.Select(x => Quote(x?.ToString() ?? "")).ToArray();
                return items.Length == 0 ? "[]" : "[ " + string.Join(", ", items) + " ]";
            }
            return "[]";
        }
        if (IntPropertyNames.Contains(propName))
        {
            if (value is JsonValue iv && iv.TryGetValue<int>(out var n)) { return n.ToString(CultureInfo.InvariantCulture); }
            return value?.ToString() ?? "0";
        }
        if (value is JsonValue sv && sv.TryGetValue<string>(out var s)) { return Quote(s); }
        return value?.ToJsonString() ?? Quote("");
    }

    private static string ClassPropertyType(string propName)
        => propName is "UnitTypes" or "Keywords" ? "string[]" : IntPropertyNames.Contains(propName) ? "int" : "string";

    public static string FormatKeywordIdToOrc(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) { return ""; }
        var colon = id.IndexOf(':');
        if (colon > 0)
        {
            return $"{{ {id[..colon]}: {Quote(id[(colon + 1)..])} }}";
        }
        var m = Regex.Match(id, @"^([A-Za-z_][A-Za-z0-9_]*?)(\d+)$");
        if (m.Success)
        {
            return $"{{ {m.Groups[1].Value}: {m.Groups[2].Value} }}";
        }
        return IsIdentifierText(id) ? $"{{ {id} }}" : $"{{ {Quote(id)} }}";
    }

    private static string Quote(string value)
        => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";

    private static bool IsIdentifierText(string text)
        => text.Length > 0 && (char.IsLetter(text[0]) || text[0] == '_')
           && text.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static string ToPascal(string name)
        => string.IsNullOrEmpty(name) ? name : char.ToUpperInvariant(name[0]) + name[1..];

    private static string ToCamel(string name)
        => string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];

    public static string OpToCallName(string op)
    {
        var parts = op.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) { return op; }
        var method = ToPascal(parts[^1]);
        var cls = parts.Length >= 2 ? ToPascal(parts[^2]) : "Std";
        return cls + "." + method;
    }

    private static string FormatValueExpr(JsonNode? value)
    {
        if (value is null) { return "\"\""; }
        if (value is JsonValue jv)
        {
            if (jv.TryGetValue<bool>(out var b)) { return b ? "true" : "false"; }
            if (jv.TryGetValue<int>(out var i)) { return i.ToString(CultureInfo.InvariantCulture); }
            if (jv.TryGetValue<long>(out var l)) { return l.ToString(CultureInfo.InvariantCulture); }
            if (jv.TryGetValue<string>(out var s))
            {
                if (s == "$self") { return "self"; }
                if (s == "$ownerSeat") { return "ownerSeat"; }
                if (s == "$enemySeat") { return "enemySeat"; }
                if (s == "$ownerHq") { return "ownerHq"; }
                if (s == "$enemyHq") { return "enemyHq"; }
                if (s.StartsWith("$v:", StringComparison.Ordinal))
                {
                    var bindKey = s[3..];
                    return IsIdentifierText(bindKey) ? bindKey : Quote(s);
                }
                return Quote(s);
            }
        }
        return Quote(value.ToJsonString());
    }

    private static string FormatEffectMethod(JsonObject effect, int index, OrcxOrcMethodInfo? existing,
        out IReadOnlyList<OrcxSourceDiagnostic> diagnostics)
    {
        var diags = new List<OrcxSourceDiagnostic>();
        diagnostics = diags;
        var on = effect["on"]?.ToString() ?? "deploy";
        var once = effect["oncePerTurn"] is JsonValue ov && ov.TryGetValue<bool>(out var ob) && ob;
        var hasStatic = effect["static"] is JsonArray { Count: > 0 };
        var hasSteps = effect["steps"] is JsonArray { Count: > 0 };
        var isStatic = string.Equals(on, "static", StringComparison.Ordinal) || (hasStatic && !hasSteps);
        if (hasStatic && hasSteps)
        {
            diags.Add(new OrcxSourceDiagnostic("<orc>", 0, 0, "orc-unrepresentable", "同一效果同时包含 static 与 steps，Orc 源码需拆成静态方法 + 触发方法。", index));
        }
        foreach (var kv in effect)
        {
            if (kv.Key is "on" or "steps" or "body" or "if" or "static" or "oncePerTurn") { continue; }
            diags.Add(new OrcxSourceDiagnostic("<orc>", 0, 0, "orc-unrepresentable", $"效果字段 {kv.Key} 无法用新版 Orc 源码无损表达。", index));
        }

        var lines = new List<string>();
        if (effect["if"] is JsonObject effIf)
        {
            if (!IsSimpleCondition(effIf, out var condText))
            {
                diags.Add(new OrcxSourceDiagnostic("<orc>", 0, 0, "orc-unrepresentable", "效果级复杂 if 条件（all/any/not）无法用新版 Orc 源码表达。", index));
            }
            else
            {
                var inner = BuildEffectStatements(effect, isStatic, index, diags);
                lines.Add($"if ({condText})");
                lines.Add("{");
                foreach (var l in inner) { lines.Add("    " + l); }
                lines.Add("}");
            }
        }
        else
        {
            lines.AddRange(BuildEffectStatements(effect, isStatic, index, diags));
        }

        var methodName = existing?.MethodName;
        if (string.IsNullOrEmpty(methodName))
        {
            if (isStatic) { methodName = "Static"; }
            else if (TriggerToMethod.TryGetValue(on, out var preferred)) { methodName = preferred; }
            else { methodName = "OnTrigger" + (index + 1).ToString(CultureInfo.InvariantCulture); }
        }
        var sb = new StringBuilder();
        var needTriggerAttr = !isStatic && (!TriggerToMethod.TryGetValue(on, out var mappedName) || mappedName != methodName);
        if (isStatic && methodName != "Static") { sb.AppendLine("[StaticEffect]"); }
        if (needTriggerAttr) { sb.AppendLine($"[Trigger({Quote(on)})]"); }
        if (once) { sb.AppendLine("[OncePerTurn]"); }
        sb.AppendLine($"void {methodName}()");
        sb.AppendLine("{");
        foreach (var l in lines) { sb.AppendLine(l.Length == 0 ? "" : "    " + l); }
        sb.Append('}');
        return sb.ToString();
    }

    private static bool IsSimpleCondition(JsonObject cond, out string text)
    {
        text = "";
        if (cond["lhs"] is null || cond["op"] is null || cond["rhs"] is null || cond.Count != 3) { return false; }
        var op = cond["op"]!.ToString();
        if (op is not ("==" or "!=" or ">" or ">=" or "<" or "<=")) { return false; }
        text = $"{FormatConditionOperand(cond["lhs"])} {op} {FormatConditionOperand(cond["rhs"])}";
        return true;
    }

    private static string FormatConditionOperand(JsonNode? value)
    {
        if (value is JsonValue jv)
        {
            if (jv.TryGetValue<bool>(out var b)) { return b ? "true" : "false"; }
            if (jv.TryGetValue<int>(out var i)) { return i.ToString(CultureInfo.InvariantCulture); }
            if (jv.TryGetValue<string>(out var s))
            {
                if (s is "$self" or "$ownerSeat" or "$enemySeat" or "$ownerHq" or "$enemyHq")
                {
                    return s[1..];
                }
                return Quote(s);
            }
        }
        return Quote(value?.ToString() ?? "");
    }

    private static List<string> BuildEffectStatements(JsonObject effect, bool isStatic, int index, List<OrcxSourceDiagnostic> diags)
    {
        var lines = new List<string>();
        if (isStatic)
        {
            if (effect["static"] is JsonArray statics)
            {
                foreach (var item in statics)
                {
                    if (item is not JsonObject so || so["op"] is null)
                    {
                        diags.Add(new OrcxSourceDiagnostic("<orc>", 0, 0, "orc-unrepresentable", "static 条目缺少 op。", index));
                        continue;
                    }
                    var op = ToPascal(so["op"]!.ToString());
                    var args = new List<string>();
                    foreach (var kv in so)
                    {
                        if (kv.Key == "op") { continue; }
                        if (!IsIdentifierText(kv.Key))
                        {
                            diags.Add(new OrcxSourceDiagnostic("<orc>", 0, 0, "orc-unrepresentable", $"静态算子参数名 {kv.Key} 不是合法标识符。", index));
                            continue;
                        }
                        args.Add($"{kv.Key}: {FormatValueExpr(kv.Value)}");
                    }
                    lines.Add($"Static.{op}({string.Join(", ", args)})");
                }
            }
            return lines;
        }
        if (effect["steps"] is JsonArray steps)
        {
            foreach (var item in steps)
            {
                if (item is not JsonObject step || step["op"] is null)
                {
                    diags.Add(new OrcxSourceDiagnostic("<orc>", 0, 0, "orc-unrepresentable", "steps 条目缺少 op。", index));
                    continue;
                }
                var bindLocals = new List<string>();
                if (step["bind"] is JsonObject bind)
                {
                    foreach (var kv in bind)
                    {
                        if (!IsIdentifierText(kv.Key))
                        {
                            diags.Add(new OrcxSourceDiagnostic("<orc>", 0, 0, "orc-unrepresentable", $"bind 键名 {kv.Key} 不是合法标识符。", index));
                            continue;
                        }
                        bindLocals.Add($"var {kv.Key} = {FormatValueExpr(kv.Value)};");
                    }
                }
                var call = OpToCallName(step["op"]!.ToString());
                var argParts = new List<string>();
                if (step["args"] is JsonObject args)
                {
                    foreach (var kv in args)
                    {
                        if (kv.Key.StartsWith("if.", StringComparison.Ordinal)) { continue; }
                        if (!IsIdentifierText(kv.Key))
                        {
                            diags.Add(new OrcxSourceDiagnostic("<orc>", 0, 0, "orc-unrepresentable", $"参数名 {kv.Key} 不是合法标识符。", index));
                            continue;
                        }
                        argParts.Add($"{kv.Key}: {FormatValueExpr(kv.Value)}");
                    }
                }
                foreach (var kv in step)
                {
                    if (kv.Key is "op" or "args" or "bind" or "if") { continue; }
                    diags.Add(new OrcxSourceDiagnostic("<orc>", 0, 0, "orc-unrepresentable", $"步骤字段 {kv.Key} 无法用新版 Orc 源码无损表达。", index));
                }
                var callLine = $"{call}({string.Join(", ", argParts)});";
                lines.AddRange(bindLocals);
                if (step["if"] is JsonObject cond)
                {
                    if (IsSimpleCondition(cond, out var condText))
                    {
                        lines.Add($"if ({condText})");
                        lines.Add("{");
                        lines.Add("    " + callLine);
                        lines.Add("}");
                    }
                    else
                    {
                        diags.Add(new OrcxSourceDiagnostic("<orc>", 0, 0, "orc-unrepresentable", "复杂 if 条件（all/any/not）无法用新版 Orc 源码表达。", index));
                    }
                }
                else
                {
                    lines.Add(callLine);
                }
            }
            return lines;
        }
        if (effect["body"] is JsonValue bv && bv.TryGetValue<string>(out var body) && !string.IsNullOrWhiteSpace(body))
        {
            diags.Add(new OrcxSourceDiagnostic("<orc>", 0, 0, "orc-unrepresentable", "旧 orc 语句 body 需要动作目录转换后再写回 Orc 源码。", index));
        }
        return lines;
    }

    /// <summary>旧 JSON .orcard → 新版 Orc 源码（无法表达的字段/条件/步骤会给出诊断）。</summary>
    public static string FromJson(string jsonText, OrcActionCatalog? catalog, out IReadOnlyList<OrcxSourceDiagnostic> diagnostics)
    {
        var diags = new List<OrcxSourceDiagnostic>();
        diagnostics = diags;
        OrcxDiyDocument doc;
        try { doc = OrcxDiyDocument.Parse(jsonText); }
        catch (Exception ex)
        {
            diags.Add(new OrcxSourceDiagnostic("<json>", 0, 0, "bad-json", ex.Message));
            return "";
        }
        var root = doc.Root;
        foreach (var kv in root)
        {
            if (kv.Key is "format" or "head" or "effect") { continue; }
            diags.Add(new OrcxSourceDiagnostic("<json>", 0, 0, "orc-unrepresentable", $"根字段 {kv.Key} 无法用新版 Orc 源码无损表达。"));
        }
        var head = doc.Head;
        var type = head["type"]?.ToString() ?? "unit";
        var prefix = TypeToPrefix.TryGetValue(type, out var p) ? p : "UnitCard";
        var lines = new List<string> { "using Kards.Core;", "" };
        string[] order = { "id", "name", "nameEn", "faction", "rarity", "cost", "opCost", "attack", "defense", "unitTypes", "keywords", "text", "flavor", "textEn", "set", "art" };
        var headAllowed = new HashSet<string>(order.Append("type"), StringComparer.OrdinalIgnoreCase);
        foreach (var kv in head)
        {
            if (!headAllowed.Contains(kv.Key))
            {
                diags.Add(new OrcxSourceDiagnostic("<json>", 0, 0, "orc-unrepresentable", $"头部字段 {kv.Key} 无法用新版 Orc 源码无损表达。"));
            }
        }
        foreach (var key in order)
        {
            if (head[key] is not { } node) { continue; }
            var propName = HeadKeyToProperty[key];
            var flat = PropertyToFlatName[propName];
            var formatted = FormatPropertyValue(propName, node);
            if (string.Equals(propName, "Keywords", StringComparison.OrdinalIgnoreCase) && formatted == "[]") { continue; }
            lines.Add($"{prefix}.{flat} = {formatted};");
        }
        var effects = doc.GetEffects();
        for (var i = 0; i < effects.Count; i++)
        {
            var effect = effects[i].DeepClone().AsObject();
            if (effect["body"] is JsonValue bv && bv.TryGetValue<string>(out var bodyText) && !string.IsNullOrWhiteSpace(bodyText))
            {
                if (catalog is null)
                {
                    diags.Add(new OrcxSourceDiagnostic("<json>", 0, 0, "orc-unrepresentable", "旧 body 效果需要动作目录才能转换为新版 Orc 语句。", i));
                }
                else
                {
                    var parsed = OrcBodyCodec.Parse(bodyText, catalog);
                    if (!parsed.Ok)
                    {
                        diags.Add(new OrcxSourceDiagnostic("<json>", 0, 0, "bad-body", "旧 body 解析失败：" + string.Join("；", parsed.Errors.Select(e => e.Message)), i));
                    }
                    else
                    {
                        effect.Remove("body");
                        effect["steps"] = parsed.Steps;
                    }
                }
            }
            var code = FormatEffectMethod(effect, i, null, out var effDiags);
            diags.AddRange(effDiags);
            lines.Add("");
            lines.Add(code);
        }
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>Orc 编译产物（OrcCard）→ 旧 JSON 文档模型，供节点图/表单/结构预览/预览图复用。</summary>
    public static OrcxDiyDocument ToDiyDocument(OrcCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var h = card.Head;
        var head = new JsonObject
        {
            ["id"] = h.Id,
            ["name"] = h.Name,
            ["type"] = h.Type,
            ["unitTypes"] = new JsonArray(h.UnitTypes.Select(u => (JsonNode)JsonValue.Create(u)!).ToArray()),
            ["cost"] = h.Cost,
        };
        if (h.OpCost is { } opCost) { head["opCost"] = opCost; }
        if (h.Attack is { } attack) { head["attack"] = attack; }
        if (h.Defense is { } defense) { head["defense"] = defense; }
        head["faction"] = h.Faction;
        head["rarity"] = h.Rarity;
        head["keywords"] = new JsonArray(h.Keywords.Select(k => (JsonNode)JsonValue.Create(k)!).ToArray());
        head["text"] = h.Text;
        head["flavor"] = h.Flavor;
        if (h.NameEn is not null) { head["nameEn"] = h.NameEn; }
        if (h.TextEn is not null) { head["textEn"] = h.TextEn; }
        if (h.Set is not null) { head["set"] = h.Set; }
        if (h.Art is not null) { head["art"] = h.Art; }
        var root = new JsonObject { ["format"] = "orcard/1", ["head"] = head };
        var effects = new JsonArray();
        foreach (var eff in card.Effects)
        {
            var obj = new JsonObject { ["on"] = eff.On };
            if (eff.Steps is { Count: > 0 })
            {
                var steps = new JsonArray();
                foreach (var step in eff.Steps) { steps.Add(JsonNode.Parse(step.GetRawText())); }
                obj["steps"] = steps;
            }
            if (eff.Static is { Count: > 0 })
            {
                var statics = new JsonArray();
                foreach (var s in eff.Static) { statics.Add(JsonNode.Parse(s.GetRawText())); }
                obj["static"] = statics;
            }
            if (eff.OncePerTurn) { obj["oncePerTurn"] = true; }
            if (eff.If is { } ifEl) { obj["if"] = JsonNode.Parse(ifEl.GetRawText()); }
            if (eff.TextZh is not null) { obj["textZh"] = eff.TextZh; }
            if (!string.IsNullOrEmpty(eff.Body)) { obj["body"] = eff.Body; }
            effects.Add(obj);
        }
        if (effects.Count > 0) { root["effect"] = effects; }
        return new OrcxDiyDocument(root);
    }

    // ── keywords 原文解析与等长掩码 ─────────────────────────────

    private static List<string> ParseKeywordsRaw(string raw)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) { return list; }
        if (raw.Contains('{'))
        {
            var p = 0;
            while (p < raw.Length)
            {
                if (raw[p] == '{')
                {
                    var end = FindMatching(raw, p, '{', '}');
                    if (end < 0) { break; }
                    ParseKeywordObject(raw[(p + 1)..end], list);
                    p = end + 1;
                    continue;
                }
                p++;
            }
            if (list.Count > 0 || raw.Contains(":") || raw.Contains("guard")) { return list; }
        }
        foreach (Match m in Regex.Matches(raw, @"Keywords\.(\w+)(?:\((\d+)\))?"))
        {
            if (m.Groups[1].Value == "From") { continue; }
            var key = ToCamel(m.Groups[1].Value);
            list.Add(m.Groups[2].Success ? key + m.Groups[2].Value : key);
        }
        foreach (Match m in Regex.Matches(raw, @"Keywords\.From\s*\(\s*""((?:[^""\\]|\\.)*)""\s*\)"))
        {
            list.Add(Regex.Unescape(m.Groups[1].Value));
        }
        foreach (Match m in Regex.Matches(raw, @"""(?:[^""\\]|\\.)*"""))
        {
            var value = Regex.Unescape(m.Value[1..^1]);
            if (!value.StartsWith("$", StringComparison.Ordinal)) { list.Add(value); }
        }
        return list;
    }

    private static void ParseKeywordObject(string inner, List<string> list)
    {
        foreach (var rawEntry in SplitTopLevel(inner, ','))
        {
            var entry = rawEntry.Trim();
            if (entry.Length == 0) { continue; }
            var colon = entry.IndexOf(':');
            var key = (colon < 0 ? entry : entry[..colon]).Trim().Trim('"');
            var value = colon < 0 ? "" : entry[(colon + 1)..].Trim();
            if (key.Length == 0) { continue; }
            if (value.Length == 0 || value is "true" or "null") { list.Add(key); continue; }
            if (value == "false") { continue; }
            if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) { list.Add(key + value); continue; }
            if (value.StartsWith('"') && value.EndsWith('"') && value.Length >= 2)
            {
                list.Add(key + ":" + Regex.Unescape(value[1..^1]));
                continue;
            }
            list.Add(key);
        }
    }

    private static List<string> SplitTopLevel(string text, char sep)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '\\') { i += 2; continue; }
                    if (text[i] == '"') { break; }
                    i++;
                }
                continue;
            }
            if (c is '(' or '[' or '{') { depth++; }
            else if (c is ')' or ']' or '}') { depth = Math.Max(0, depth - 1); }
            else if (c == sep && depth == 0) { parts.Add(text[start..i]); start = i + 1; }
        }
        parts.Add(text[start..]);
        return parts;
    }

    private static int FindMatching(string text, int openIndex, char open, char close)
    {
        var depth = 0;
        for (var i = openIndex; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '\\') { i += 2; continue; }
                    if (text[i] == '"') { break; }
                    i++;
                }
                continue;
            }
            if (c == open) { depth++; }
            else if (c == close)
            {
                depth--;
                if (depth == 0) { return i; }
            }
        }
        return -1;
    }

    /// <summary>把 keywords 数组里的 { ... } 对象替换成等长字符串占位，保证 Roslyn 可解析且偏移/行号与原源码一致。</summary>
    private static string MaskKeywordObjects(string source)
    {
        if (string.IsNullOrEmpty(source) || !source.Contains('{')) { return source; }
        var sb = new StringBuilder(source.Length);
        var n = source.Length;
        var i = 0;
        while (i < n)
        {
            if (char.IsLetter(source[i]) || source[i] == '_')
            {
                var start = i;
                while (i < n && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) { i++; }
                var ident = source[start..i];
                sb.Append(ident);
                if (!ident.Equals("keywords", StringComparison.OrdinalIgnoreCase)) { continue; }
                var j = i;
                while (j < n && char.IsWhiteSpace(source[j])) { j++; }
                if (j >= n || source[j] != '=') { continue; }
                j++;
                if (j < n && source[j] == '>') { j++; }
                while (j < n && char.IsWhiteSpace(source[j])) { j++; }
                if (j >= n || source[j] != '[') { continue; }
                sb.Append(source, i, j + 1 - i);
                i = j + 1;
                var depth = 1;
                while (i < n && depth > 0)
                {
                    var c = source[i];
                    if (c == '"')
                    {
                        var s0 = i;
                        i++;
                        while (i < n)
                        {
                            if (source[i] == '\\') { i += 2; continue; }
                            if (source[i] == '"') { i++; break; }
                            i++;
                        }
                        sb.Append(source, s0, Math.Min(i, n) - s0);
                        continue;
                    }
                    if (c == '[') { depth++; sb.Append(c); i++; continue; }
                    if (c == ']') { depth--; sb.Append(c); i++; continue; }
                    if (c == '{' && depth == 1)
                    {
                        var end = FindMatching(source, i, '{', '}');
                        if (end > i)
                        {
                            var len = end - i + 1;
                            sb.Append("\"\"");
                            if (len > 2) { sb.Append(' ', len - 2); }
                            i = end + 1;
                            continue;
                        }
                    }
                    sb.Append(c);
                    i++;
                }
                continue;
            }
            sb.Append(source[i]);
            i++;
        }
        return sb.ToString();
    }
}
