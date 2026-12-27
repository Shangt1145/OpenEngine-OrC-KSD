using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Orc.OrcToolchain;

namespace Kards.Ui.OrcxBridge;

/// <summary>语法高亮 token（Start/Length 对应源文本 UTF-16 下标）。</summary>
public sealed record OrcxSyntaxToken(string Kind, int Start, int Length);

/// <summary>补全片段展开后的占位符区间（相对插入文本起点）。</summary>
public sealed record OrcxSnippetPlaceholder(int Offset, int Length);

/// <summary>补全候选：InsertText 使用 $1{默认值} / $2{默认值} 标记占位符。</summary>
public sealed record OrcxCompletionItem(
    string Label,
    string InsertText,
    string Detail,
    string Kind,
    int ReplaceStart = 0,
    int ReplaceLength = 0,
    string FilterText = "");

/// <summary>展开后的片段文本与占位符列表（按出现顺序即 Tab 跳转顺序）。</summary>
public sealed record OrcxSnippetResult(string Text, IReadOnlyList<OrcxSnippetPlaceholder> Placeholders);

/// <summary>
/// 新版 Orc 语言 / .orcx 脚本 / 旧 JSON .orcard 的轻量 IDE 支持：
/// 语法高亮 tokenizer、上下文补全（Ctrl+Space / 输入触发）、片段展开与占位符跳转。
/// 纯逻辑、无 WinForms 依赖，供 Studio 与 xUnit 复用。
/// </summary>
public static class OrcxOrcIde
{
    public static readonly IReadOnlyList<string> KeywordKeys = new[]
    {
        "guard", "guarded", "ambush", "fury", "blitz", "smokescreen", "heavyArmor", "intel",
        "covert", "mobilize", "pincer", "salvage", "bond", "alpine", "noSuppress", "shock",
        "OnlySpawnable", "BecomesVeteran", "VeteranOf",
    };

    private static readonly HashSet<string> CSharpKeywords = new(StringComparer.Ordinal)
    {
        "using", "class", "public", "private", "protected", "internal", "override", "virtual", "static",
        "readonly", "void", "var", "return", "if", "else", "for", "foreach", "while", "switch", "case",
        "break", "continue", "new", "async", "await", "true", "false", "null", "this", "base", "namespace",
        "string", "int", "long", "bool", "double", "float", "object", "Task", "Math", "Convert", "Dictionary",
        "IReadOnlyList", "List", "Action", "Func", "get", "set",
    };

    private static readonly HashSet<string> CardTypes = new(StringComparer.Ordinal)
    {
        "UnitCard", "OrderCard", "CountermeasureCard",
    };

    private static readonly HashSet<string> AttributeNames = new(StringComparer.Ordinal)
    {
        "Trigger", "OncePerTurn", "StaticEffect",
    };

    private static readonly HashSet<string> Builtins = new(StringComparer.Ordinal)
    {
        "self", "ownerSeat", "enemySeat", "ownerHq", "enemyHq", "ctx",
    };

    private static readonly HashSet<string> Selectors = new(StringComparer.Ordinal)
    {
        "EnemyUnit", "FriendlyUnit", "RandomCard", "Select", "Selectors",
    };

    private static readonly HashSet<string> KeywordKeySet = new(KeywordKeys, StringComparer.OrdinalIgnoreCase);

    private static readonly (string Name, string[] HeadKeys)[] HeadProperties =
    {
        ("id", new[] { "id" }),
        ("name", new[] { "name" }),
        ("nameEn", new[] { "nameEn" }),
        ("faction", new[] { "faction" }),
        ("rarity", new[] { "rarity" }),
        ("cost", new[] { "cost" }),
        ("operationCost", new[] { "operationCost" }),
        ("attack", new[] { "attack" }),
        ("defense", new[] { "defense" }),
        ("unitTypes", new[] { "unitTypes" }),
        ("keywords", new[] { "keywords" }),
        ("text", new[] { "text" }),
        ("flavor", new[] { "flavor" }),
        ("set", new[] { "set" }),
        ("art", new[] { "art" }),
    };

    private static readonly string[] UnitOnlyProps = { "operationCost", "attack", "defense", "unitTypes" };

    private static readonly (string Trigger, string Method, bool OncePerTurn)[] CommonTriggers =
    {
        ("deploy", "Deploy", false),
        ("order", "Play", false),
        ("cm_enemy_order", "Counter", false),
        ("destruction", "Destroyed", false),
        ("turn_start", "TurnStart", false),
        ("turn_end", "TurnEnd", false),
        ("damaged", "Damaged", false),
        ("attack", "AttackDeclared", false),
        ("attack_resolved", "AttackResolved", false),
    };

    // ── 片段展开 ────────────────────────────────────────────────

    /// <summary>展开 $1{默认值} 标记：去掉标记并把占位符按出现顺序返回（$n 数字仅用于区分，不要求连续）。</summary>
    public static OrcxSnippetResult ExpandSnippet(string insertText)
    {
        insertText ??= "";
        var sb = new StringBuilder(insertText.Length);
        var placeholders = new List<OrcxSnippetPlaceholder>();
        var i = 0;
        while (i < insertText.Length)
        {
            if (insertText[i] == '$' && i + 1 < insertText.Length && char.IsDigit(insertText[i + 1]))
            {
                var j = i + 1;
                while (j < insertText.Length && char.IsDigit(insertText[j])) { j++; }
                var defaultText = "";
                if (j < insertText.Length && insertText[j] == '{')
                {
                    var end = insertText.IndexOf('}', j + 1);
                    if (end > j)
                    {
                        defaultText = insertText[(j + 1)..end];
                        j = end + 1;
                    }
                }
                var offset = sb.Length;
                sb.Append(defaultText);
                placeholders.Add(new OrcxSnippetPlaceholder(offset, defaultText.Length));
                i = j;
                continue;
            }
            sb.Append(insertText[i]);
            i++;
        }
        return new OrcxSnippetResult(sb.ToString(), placeholders);
    }

    // ── 上下文补全 ──────────────────────────────────────────────

    public static IReadOnlyList<OrcxCompletionItem> GetCompletions(
        string source,
        int caret,
        bool orcMode,
        IReadOnlyList<OrcxActionInfo>? actions = null,
        IReadOnlyList<OrcxTriggerInfo>? triggers = null,
        IReadOnlyList<string>? staticOps = null,
        IReadOnlyList<string>? extraKeywords = null)
    {
        source ??= "";
        caret = Math.Clamp(caret, 0, source.Length);
        var before = source[..caret];
        var prefixStart = caret;
        while (prefixStart > 0 && (char.IsLetterOrDigit(before[prefixStart - 1]) || before[prefixStart - 1] == '_'))
        {
            prefixStart--;
        }
        var prefix = before[prefixStart..];
        var items = new List<OrcxCompletionItem>();

        if (!orcMode)
        {
            BuildOrcxCompletions(items, before, prefix, prefixStart, actions);
            return Filter(items, prefix);
        }

        var headBefore = before[..prefixStart];
        var dotMatch = Regex.Match(headBefore, @"(?<owner>[A-Za-z_][A-Za-z0-9_]*)\.\s*$");
        if (dotMatch.Success)
        {
            var owner = dotMatch.Groups["owner"].Value;
            if (CardTypes.Contains(owner))
            {
                AddHeadPropertyCompletions(items, owner, prefixStart, prefix.Length);
                return Filter(items, prefix);
            }
            if (owner == "Keywords")
            {
                foreach (var key in KeywordKeys.Where(k => k != "guarded" && k != "noSuppress"))
                {
                    var pascal = char.ToUpperInvariant(key[0]) + key[1..];
                    if (key is "heavyArmor" or "intel")
                    {
                        items.Add(new OrcxCompletionItem(pascal, $"{pascal}($1{{1}})", $"旧写法 → {key}1", "Property", prefixStart, prefix.Length));
                    }
                    else
                    {
                        items.Add(new OrcxCompletionItem(pascal, pascal, $"旧写法 → {key}", "Property", prefixStart, prefix.Length));
                    }
                }
                return Filter(items, prefix);
            }
            if (owner == "Static" && staticOps is not null)
            {
                foreach (var op in staticOps)
                {
                    var method = ToPascal(op);
                    items.Add(new OrcxCompletionItem(method, $"{method}($1{{1}});", $"静态算子 {op}", "Action", prefixStart, prefix.Length));
                }
                return Filter(items, prefix);
            }
            if (owner is "ctx" or "Ctx")
            {
                foreach (var name in new[] { "OwnerSeat", "EnemySeat", "Self", "OwnerHq", "EnemyHq" })
                {
                    items.Add(new OrcxCompletionItem(name, name, "旧写法 ctx 占位符（推荐用小写内置变量）", "Property", prefixStart, prefix.Length));
                }
                return Filter(items, prefix);
            }
            if (actions is not null)
            {
                foreach (var a in actions)
                {
                    var call = OrcxOrcDocument.OpToCallName(a.Op);
                    var parts = call.Split('.');
                    if (parts.Length < 2 || !string.Equals(parts[0], owner, StringComparison.Ordinal)) { continue; }
                    items.Add(new OrcxCompletionItem(parts[1], BuildActionSnippet(a, withClass: false), $"{a.Title} · {a.Op}", "Action", prefixStart, prefix.Length));
                }
            }
            return Filter(items, prefix);
        }

        // keywords 数组/对象内部
        if (TryGetKeywordsContext(before, out var insideBrace))
        {
            var keys = new List<string>(KeywordKeys);
            if (extraKeywords is not null)
            {
                foreach (var k in extraKeywords)
                {
                    if (!keys.Contains(k, StringComparer.OrdinalIgnoreCase)) { keys.Add(k); }
                }
            }
            foreach (var key in keys)
            {
                var isValued = key is "heavyArmor" or "intel";
                if (insideBrace)
                {
                    items.Add(isValued
                        ? new OrcxCompletionItem(key, $"{key}: $1{{1}} }}", $"带数值词条 → {key}1", "Keyword", prefixStart, prefix.Length)
                        : new OrcxCompletionItem(key, $"{key} }}", $"无值词条 {key}", "Keyword", prefixStart, prefix.Length));
                }
                else
                {
                    items.Add(isValued
                        ? new OrcxCompletionItem($"{{ {key} }}", $"{{ {key}: $1{{1}} }}", $"带数值词条 → {key}1", "Keyword", prefixStart, prefix.Length, $"{key} {key}1")
                        : new OrcxCompletionItem($"{{ {key} }}", $"{{ {key} }}", $"无值词条 {key}", "Keyword", prefixStart, prefix.Length));
                }
            }
            return Filter(items, prefix);
        }

        // 特性 [ ... ] 内部
        if (IsInAttribute(before))
        {
            items.Add(new OrcxCompletionItem("OncePerTurn", "OncePerTurn]", "每回合一次", "Attribute", prefixStart, prefix.Length));
            items.Add(new OrcxCompletionItem("StaticEffect", "StaticEffect]", "静态效果", "Attribute", prefixStart, prefix.Length));
            items.Add(new OrcxCompletionItem("Trigger", "Trigger(\"$1{deploy}\")]", "指定触发时机", "Attribute", prefixStart, prefix.Length));
            return Filter(items, prefix);
        }

        // 通用 / 语句上下文
        items.Add(new OrcxCompletionItem("using Kards.Core;", "using Kards.Core;", "引入卡牌/动作/关键词库", "Snippet", prefixStart, prefix.Length));
        foreach (var t in CardTypes)
        {
            items.Add(new OrcxCompletionItem(t + ".", t + ".", "头部属性前缀（输入 . 后弹出属性）", "Snippet", prefixStart, prefix.Length));
        }
        foreach (var t in CommonTriggers)
        {
            var attrs = t.Trigger is "deploy" or "order" or "cm_enemy_order" or "destruction" ? "" : $"[Trigger(\"{t.Trigger}\")]\n";
            var once = t.OncePerTurn ? "[OncePerTurn]\n" : "";
            var insert = $"{once}{attrs}void {t.Method}()\n{{\n    $1\n}}";
            items.Add(new OrcxCompletionItem($"void {t.Method}()", insert, $"触发 {t.Trigger}", "Snippet", prefixStart, prefix.Length, $"{t.Method} {t.Trigger} {t.Method}()"));
        }
        items.Add(new OrcxCompletionItem("void Static()", "void Static()\n{\n    Static.$1{LimitUnitTypes}(value: 2);\n}", "静态效果方法", "Snippet", prefixStart, prefix.Length, "Static"));
        if (triggers is not null && prefix.Length > 0)
        {
            var commonSet = new HashSet<string>(CommonTriggers.Select(t => t.Trigger), StringComparer.Ordinal);
            foreach (var trig in triggers)
            {
                if (commonSet.Contains(trig.Value)) { continue; }
                var method = "On" + string.Join("", trig.Value.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(ToPascal));
                items.Add(new OrcxCompletionItem($"void {method}()", $"[Trigger(\"{trig.Value}\")]\nvoid {method}()\n{{\n    $1\n}}", $"{trig.Label} · {trig.Value}", "Snippet", prefixStart, prefix.Length, $"{method} {trig.Value} {trig.Label}"));
            }
        }
        if (actions is not null)
        {
            foreach (var a in actions)
            {
                var call = OrcxOrcDocument.OpToCallName(a.Op);
                var method = call.Split('.').Last();
                items.Add(new OrcxCompletionItem(call, BuildActionSnippet(a, withClass: true), $"{a.Title} · {a.Op}", "Action", prefixStart, prefix.Length, $"{call} {method} {a.Title} {a.Op}"));
            }
        }
        foreach (var sel in new[] { "EnemyUnit()", "FriendlyUnit()", "RandomCard()" })
        {
            items.Add(new OrcxCompletionItem(sel, sel, "选择器", "Selector", prefixStart, prefix.Length));
        }
        foreach (var b in Builtins)
        {
            items.Add(new OrcxCompletionItem(b, b, "内置变量", "Builtin", prefixStart, prefix.Length));
        }
        items.Add(new OrcxCompletionItem("[OncePerTurn]", "[OncePerTurn]", "每回合一次特性", "Attribute", prefixStart, prefix.Length));
        items.Add(new OrcxCompletionItem("[StaticEffect]", "[StaticEffect]", "静态效果特性", "Attribute", prefixStart, prefix.Length));
        items.Add(new OrcxCompletionItem("[Trigger(\"deploy\")]", "[Trigger(\"$1{deploy}\")]", "指定触发时机", "Attribute", prefixStart, prefix.Length));

        return Filter(items, prefix);
    }

    private static void AddHeadPropertyCompletions(List<OrcxCompletionItem> items, string typePrefix, int replaceStart, int replaceLen)
    {
        var isUnit = typePrefix == "UnitCard";
        foreach (var (name, _) in HeadProperties)
        {
            if (!isUnit && UnitOnlyProps.Contains(name)) { continue; }
            string insert;
            string detail;
            switch (name)
            {
                case "unitTypes":
                    insert = "unitTypes = [\"$1{infantry}\"];";
                    detail = "兵种数组，如 [\"infantry\"]";
                    break;
                case "keywords":
                    insert = "keywords = [ { $1{guard} } ];";
                    detail = "词条键值对数组，如 [ { guard }, { heavyArmor: 1 } ]";
                    break;
                case "cost" or "operationCost" or "attack" or "defense":
                    insert = $"{name} = $1{{1}};";
                    detail = "整数属性";
                    break;
                default:
                    insert = $"{name} = \"$1{{}}\";";
                    detail = "字符串属性";
                    break;
            }
            items.Add(new OrcxCompletionItem(name, insert, detail, "Property", replaceStart, replaceLen));
        }
    }

    private static void BuildOrcxCompletions(List<OrcxCompletionItem> items, string before, string prefix, int prefixStart,
        IReadOnlyList<OrcxActionInfo>? actions)
    {
        // .orcx（C# 脚本）常用片段
        (string Label, string Insert, string Detail)[] snippets =
        {
            ("mod.AddKeyword", "mod.AddKeyword(\"$1{keyword}\");", "注册自定义关键词键"),
            ("mod.AddAction", "mod.AddAction(op: \"$1{diy.mod.action}\", title: \"$2{标题}\", pins: new[]\n{\n    mod.Pin(\"$3{target}\", \"对谁\", \"entity\", true),\n    mod.Pin(\"$4{amount}\", \"多少\", \"number\", true),\n}, handler: $5{HandlerAsync});", "注册自定义动作"),
            ("mod.AddWorld", "mod.AddWorld(\"$1{op}.world\", async world =>\n{\n    $2\n});", "订阅世界事件"),
            ("mod.Pin", "mod.Pin(\"$1{name}\", \"$2{标签}\", \"$3{number}\", true)", "动作引脚声明"),
            ("Handler", "async Task<object?> $1{HandlerAsync}(OrcxCall call)\n{\n    var target = call.Entity(\"target\");\n    var amount = Math.Max(0L, call.Arg<long>(\"amount\", 1L));\n    $2\n    return amount;\n}", "动作处理器"),
            ("call.Entity", "call.Entity(\"$1{target}\")", "读取实体参数"),
            ("call.Arg<long>", "call.Arg<long>(\"$1{amount}\", 1L)", "读取数值参数"),
            ("call.Kernel.Emit", "call.Kernel.Emit(\"$1{signal}\", new Dictionary<string, object?>\n{\n    $2\n});", "发出信号"),
            ("using", "using System;\nusing System.Threading.Tasks;", "常用 using"),
        };
        foreach (var (label, insert, detail) in snippets)
        {
            items.Add(new OrcxCompletionItem(label, insert, detail, "Snippet", prefixStart, prefix.Length));
        }
        foreach (var kw in new[] { "if", "else", "for", "foreach", "while", "return", "var", "true", "false", "null" })
        {
            items.Add(new OrcxCompletionItem(kw, kw, "C# 关键字", "Keyword", prefixStart, prefix.Length));
        }
        if (actions is not null && prefix.Length > 0)
        {
            foreach (var a in actions)
            {
                items.Add(new OrcxCompletionItem(a.Op, $"\"{a.Op}\"", $"{a.Title} · {a.Op}", "Action", prefixStart, prefix.Length, a.Op + " " + a.Title));
            }
        }
    }

    private static bool TryGetKeywordsContext(string before, out bool insideBrace)
    {
        insideBrace = false;
        var kw = before.LastIndexOf("keywords", StringComparison.OrdinalIgnoreCase);
        if (kw < 0) { return false; }
        var segment = before[kw..];
        var openBracket = segment.LastIndexOf('[');
        if (openBracket < 0) { return false; }
        var closeBracket = segment.LastIndexOf(']');
        if (closeBracket > openBracket) { return false; }
        insideBrace = segment.LastIndexOf('{') > segment.LastIndexOf('}');
        return true;
    }

    private static bool IsInAttribute(string before)
    {
        var open = before.LastIndexOf('[');
        if (open < 0) { return false; }
        var close = before.LastIndexOf(']');
        if (close > open) { return false; }
        var lineStart = before.LastIndexOf('\n') + 1;
        return open >= lineStart;
    }

    /// <summary>节点图/JSON 视图中动作引脚的默认值；进军等指定目标的动作不使用默认自指。</summary>
    public static string DefaultPinValue(string op, OrcxActionPinInfo pin)
    {
        if ((op == "std.advance" || op == "std.grantEffect") && pin.Name == "target")
        {
            return "$select(side=friendly;type=unit;count=1;pick=player)";
        }
        if (op == "std.grantEffect" && pin.Name == "trigger") { return "advance"; }
        if (op == "std.grantEffect" && pin.Name == "actions")
        {
            return "[{\"op\":\"std.attribute\",\"args\":{\"target\":\"$self\",\"attack\":1,\"defense\":1}}]";
        }
        return pin.Type switch
        {
            "number" => "1",
            "bool" => "true",
            "seat" => "$ownerSeat",
            "entity" => pin.Name.Contains("seat", StringComparison.OrdinalIgnoreCase) ? "$ownerSeat" : "$self",
            _ => "值",
        };
    }

    /// <summary>Orc 代码补全/插入中动作参数的默认表达式。</summary>
    public static string DefaultOrcArg(string op, OrcxActionPinInfo pin)
    {
        if ((op == "std.advance" || op == "std.grantEffect") && pin.Name == "target")
        {
            return "Select.FriendlyUnit(count: 1, pick: \"player\")";
        }
        if (op == "std.grantEffect" && pin.Name == "trigger") { return "\"advance\""; }
        if (op == "std.grantEffect" && pin.Name == "actions")
        {
            return "\"[{\\\"op\\\":\\\"std.attribute\\\",\\\"args\\\":{\\\"target\\\":\\\"$self\\\",\\\"attack\\\":1,\\\"defense\\\":1}}]\"";
        }
        return pin.Type switch
        {
            "number" => "1",
            "bool" => "true",
            "seat" => "ownerSeat",
            "entity" => pin.Name.Contains("seat", StringComparison.OrdinalIgnoreCase) ? "ownerSeat" : "self",
            _ => "\"\"",
        };
    }

    private static string BuildActionSnippet(OrcxActionInfo a, bool withClass)
    {
        var call = OrcxOrcDocument.OpToCallName(a.Op);
        if (!withClass)
        {
            var dot = call.LastIndexOf('.');
            if (dot >= 0) { call = call[(dot + 1)..]; }
        }
        var required = a.Pins.Where(p => p.Required).ToList();
        var args = new List<string>();
        for (var i = 0; i < required.Count; i++)
        {
            var p = required[i];
            var def = DefaultOrcArg(a.Op, p);
            args.Add($"{p.Name}: ${i + 1}{{{def}}}");
        }
        return $"{call}({string.Join(", ", args)});";
    }

    private static IReadOnlyList<OrcxCompletionItem> Filter(List<OrcxCompletionItem> items, string prefix)
    {
        IEnumerable<OrcxCompletionItem> query = items;
        if (prefix.Length > 0)
        {
            query = query.Where(i =>
                i.Label.Contains(prefix, StringComparison.OrdinalIgnoreCase)
                || i.FilterText.Contains(prefix, StringComparison.OrdinalIgnoreCase));
        }
        return query
            .GroupBy(i => i.Label, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(i => KindRank(i.Kind))
            .ThenBy(i => i.Label, StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .ToList();
    }

    private static int KindRank(string kind) => kind switch
    {
        "Property" => 0,
        "Keyword" => 1,
        "Attribute" => 2,
        "Action" => 3,
        "Selector" => 4,
        "Builtin" => 5,
        "Snippet" => 6,
        _ => 7,
    };

    private static string ToPascal(string name)
        => string.IsNullOrEmpty(name) ? name : char.ToUpperInvariant(name[0]) + name[1..];

    // ── 语法高亮 tokenizer ──────────────────────────────────────

    /// <summary>
    /// orcMode=true 按新版 Orc（C# 风格）词法着色；false 时若文本以 '{' 开头按 JSON 着色，否则按 .orcx C# 脚本着色。
    /// </summary>
    public static IReadOnlyList<OrcxSyntaxToken> Tokenize(string source, bool orcMode, IReadOnlyList<OrcxActionInfo>? actions = null)
    {
        source ??= "";
        var tokens = new List<OrcxSyntaxToken>();
        if (source.Length == 0) { return tokens; }
        var trimmed = source.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (!orcMode && trimmed.StartsWith('{')) { return TokenizeJson(source); }
        TokenizeCSharpLike(source, tokens, actions);
        return tokens;
    }

    private static IReadOnlyList<OrcxSyntaxToken> TokenizeJson(string source)
    {
        var tokens = new List<OrcxSyntaxToken>();
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            if (c == '"')
            {
                var start = i;
                i++;
                while (i < source.Length)
                {
                    if (source[i] == '\\') { i += 2; continue; }
                    if (source[i] == '"') { i++; break; }
                    i++;
                }
                var j = i;
                while (j < source.Length && char.IsWhiteSpace(source[j])) { j++; }
                tokens.Add(new OrcxSyntaxToken(j < source.Length && source[j] == ':' ? "Property" : "String", start, i - start));
                continue;
            }
            if (char.IsDigit(c) || (c == '-' && i + 1 < source.Length && char.IsDigit(source[i + 1])))
            {
                var start = i;
                i++;
                while (i < source.Length && (char.IsDigit(source[i]) || source[i] is '.' or 'e' or 'E' or '+' or '-')) { i++; }
                tokens.Add(new OrcxSyntaxToken("Number", start, i - start));
                continue;
            }
            if (char.IsLetter(c))
            {
                var start = i;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) { i++; }
                var word = source[start..i];
                if (word is "true" or "false" or "null") { tokens.Add(new OrcxSyntaxToken("Keyword", start, i - start)); }
                continue;
            }
            i++;
        }
        return tokens;
    }

    private static void TokenizeCSharpLike(string source, List<OrcxSyntaxToken> tokens, IReadOnlyList<OrcxActionInfo>? actions)
    {
        var actionClasses = new HashSet<string>(StringComparer.Ordinal) { "Std", "Static" };
        var actionMethods = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in OrcLanguageCompiler.TriggerMethodMap.Keys) { actionMethods.Add(name); }
        if (actions is not null)
        {
            foreach (var a in actions)
            {
                var call = OrcxOrcDocument.OpToCallName(a.Op);
                var parts = call.Split('.');
                actionClasses.Add(parts[0]);
                actionMethods.Add(parts[^1]);
            }
        }
        var i = 0;
        var n = source.Length;
        char lastNonWs = '\0';
        string? lastIdent = null;
        while (i < n)
        {
            var c = source[i];
            if (c == '/' && i + 1 < n && source[i + 1] == '/')
            {
                var start = i;
                while (i < n && source[i] != '\n') { i++; }
                tokens.Add(new OrcxSyntaxToken("Comment", start, i - start));
                lastIdent = null; lastNonWs = '\n';
                continue;
            }
            if (c == '/' && i + 1 < n && source[i + 1] == '*')
            {
                var start = i;
                i += 2;
                while (i + 1 < n && !(source[i] == '*' && source[i + 1] == '/')) { i++; }
                i = Math.Min(n, i + 2);
                tokens.Add(new OrcxSyntaxToken("Comment", start, i - start));
                lastIdent = null; lastNonWs = '/';
                continue;
            }
            if (c == '@' && i + 1 < n && source[i + 1] == '"')
            {
                var start = i;
                i += 2;
                while (i < n)
                {
                    if (source[i] == '"' && i + 1 < n && source[i + 1] == '"') { i += 2; continue; }
                    if (source[i] == '"') { i++; break; }
                    i++;
                }
                tokens.Add(new OrcxSyntaxToken("String", start, i - start));
                lastIdent = null; lastNonWs = '"';
                continue;
            }
            if (c == '"')
            {
                var start = i;
                i++;
                while (i < n)
                {
                    if (source[i] == '\\') { i += 2; continue; }
                    if (source[i] == '"') { i++; break; }
                    i++;
                }
                tokens.Add(new OrcxSyntaxToken("String", start, i - start));
                lastIdent = null; lastNonWs = '"';
                continue;
            }
            if (c == '\'')
            {
                var start = i;
                i++;
                while (i < n)
                {
                    if (source[i] == '\\') { i += 2; continue; }
                    if (source[i] == '\'') { i++; break; }
                    i++;
                }
                tokens.Add(new OrcxSyntaxToken("String", start, i - start));
                lastIdent = null; lastNonWs = '\'';
                continue;
            }
            if (char.IsDigit(c))
            {
                var start = i;
                i++;
                while (i < n && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) { i++; }
                tokens.Add(new OrcxSyntaxToken("Number", start, i - start));
                lastIdent = null; lastNonWs = '0';
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < n && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) { i++; }
                var ident = source[start..i];
                var afterDot = lastNonWs == '.';
                string? kind = null;
                if (AttributeNames.Contains(ident)) { kind = "Attribute"; }
                else if (CardTypes.Contains(ident)) { kind = "CardType"; }
                else if (Builtins.Contains(ident)) { kind = "Builtin"; }
                else if (Selectors.Contains(ident)) { kind = "Selector"; }
                else if (afterDot && lastIdent is not null && CardTypes.Contains(lastIdent)) { kind = "Property"; }
                else if (afterDot && lastIdent == "Keywords") { kind = "Property"; }
                else if (afterDot && lastIdent is not null && actionClasses.Contains(lastIdent) && actionMethods.Contains(ident)) { kind = "Action"; }
                else if (actionClasses.Contains(ident)) { kind = "Action"; }
                else if (actionMethods.Contains(ident)) { kind = "Action"; }
                else if (KeywordKeySet.Contains(ident)) { kind = "Keyword"; }
                else if (CSharpKeywords.Contains(ident)) { kind = "Keyword"; }
                if (kind is not null) { tokens.Add(new OrcxSyntaxToken(kind, start, i - start)); }
                lastIdent = ident;
                lastNonWs = ident[^1];
                continue;
            }
            if (!char.IsWhiteSpace(c))
            {
                if (c == '.')
                {
                    lastNonWs = '.';
                }
                else
                {
                    lastIdent = null;
                    lastNonWs = c;
                }
            }
            i++;
        }
    }
}
