using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Kards.Ui.OrcxBridge;

/// <summary>一次试打请求（由 Studio 一键试打或命令行 --trial 解析得到）。FirstSeat -1 表示随机先后手。</summary>
public sealed record OrcxTrialLaunchRequest(
    string RuntimePackDir,
    IReadOnlyList<string> PlayerDeckIds,
    IReadOnlyList<string>? OpponentDeckIds,
    int FirstSeat,
    int OpeningHandSize,
    bool HeadlessVerify)
{
    /// <summary>
    /// 组装 <see cref="OrcxMatchOptions"/>（游戏端 Program.cs 接 --trial 时直接调用）：
    /// FirstSeat=-1 时随机先后手；OpeningHandSize=0 时用 defaultOpeningHandSize。
    /// artLookup 传游戏侧卡图解析（如 CardFaces.FindArt）；自定义插画可用 OrcxV5ContentService.BuildArtMap() 优先映射。
    /// </summary>
    public OrcxMatchOptions ToMatchOptions(Func<string, string>? artLookup = null, int defaultOpeningHandSize = 4, int seed = 61)
    {
        return new OrcxMatchOptions
        {
            RuntimePackDir = RuntimePackDir,
            PlayerDeckCardIds = PlayerDeckIds,
            OpponentDeckCardIds = OpponentDeckIds,
            ArtLookup = artLookup,
            Seed = seed,
            FirstPlayerSeat = FirstSeat < 0 ? Random.Shared.Next(2) : FirstSeat,
            OpeningHandSize = OpeningHandSize > 0 ? OpeningHandSize : defaultOpeningHandSize,
        };
    }
}

/// <summary>
/// 试打命令行后端：解析游戏 Client.exe 的 --trial 参数（供 GPT 的 Program.cs 直接调用，避免在 UI 层重复写业务逻辑）。
/// 契约：
///   Client.exe --trial --runtime-pack &lt;dir&gt; --player-deck-file &lt;json&gt;
///              [--opponent-deck-file &lt;json&gt;] [--first-seat 0|1|-1] [--hand-size n] [--headless-verify]
/// 牌组 JSON 为 UTF-8 字符串数组（cardId 列表，可重复）。
/// </summary>
public static class OrcxTrialCli
{
    public static bool IsTrialInvocation(IReadOnlyList<string> args)
    {
        foreach (var a in args) { if (a == "--trial") { return true; } }
        return false;
    }

    /// <summary>非 --trial 调用返回 null；参数缺失/牌组文件非法时抛 InvalidDataException。</summary>
    public static OrcxTrialLaunchRequest? Parse(IReadOnlyList<string> args)
    {
        if (!IsTrialInvocation(args)) { return null; }

        string? runtimePack = null;
        string? playerFile = null;
        string? opponentFile = null;
        var firstSeat = 0;
        var handSize = 0;
        var headless = false;

        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            switch (a)
            {
                case "--runtime-pack":
                    runtimePack = NextValue(args, ref i, a);
                    break;
                case "--player-deck-file":
                    playerFile = NextValue(args, ref i, a);
                    break;
                case "--opponent-deck-file":
                    opponentFile = NextValue(args, ref i, a);
                    break;
                case "--first-seat":
                    firstSeat = ParseInt(NextValue(args, ref i, a), a);
                    break;
                case "--hand-size":
                    handSize = ParseInt(NextValue(args, ref i, a), a);
                    break;
                case "--headless-verify":
                    headless = true;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(runtimePack)) { throw new InvalidDataException("--trial 缺少 --runtime-pack <规则包目录>。"); }
        if (!Directory.Exists(runtimePack)) { throw new InvalidDataException($"规则包目录不存在：{runtimePack}"); }
        if (string.IsNullOrWhiteSpace(playerFile)) { throw new InvalidDataException("--trial 缺少 --player-deck-file <玩家牌组 JSON>。"); }
        if (!File.Exists(playerFile)) { throw new InvalidDataException($"玩家牌组文件不存在：{playerFile}"); }

        var playerDeck = ReadDeckFile(playerFile);
        if (playerDeck.Count == 0) { throw new InvalidDataException($"玩家牌组为空：{playerFile}"); }

        IReadOnlyList<string>? opponentDeck = null;
        if (!string.IsNullOrWhiteSpace(opponentFile))
        {
            if (!File.Exists(opponentFile)) { throw new InvalidDataException($"对手牌组文件不存在：{opponentFile}"); }
            opponentDeck = ReadDeckFile(opponentFile);
        }

        if (firstSeat is < -1 or > 1) { throw new InvalidDataException($"--first-seat 只能是 0、1 或 -1，收到 {firstSeat}。"); }
        if (handSize < 0) { throw new InvalidDataException($"--hand-size 不能为负数，收到 {handSize}。"); }

        return new OrcxTrialLaunchRequest(
            Path.GetFullPath(runtimePack),
            playerDeck,
            opponentDeck,
            firstSeat,
            handSize,
            headless);
    }

    public static List<string> ReadDeckFile(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        var ids = JsonSerializer.Deserialize<List<string>>(text)
                  ?? throw new InvalidDataException($"牌组文件不是有效的字符串数组：{path}");
        return ids.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToList();
    }

    private static string NextValue(IReadOnlyList<string> args, ref int i, string flag)
    {
        if (i + 1 >= args.Count) { throw new InvalidDataException($"{flag} 缺少参数值。"); }
        i++;
        return args[i];
    }

    private static int ParseInt(string raw, string flag)
        => int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)
            ? v
            : throw new InvalidDataException($"{flag} 需要整数，收到：{raw}");
}

/// <summary>Studio → 游戏跨进程试打：组装 Client.exe 命令行与牌组请求文件，两个 exe 互不引用对方程序集。</summary>
public static class OrcxTrialLauncher
{
    public static ProcessStartInfo BuildTrialProcessStartInfo(
        string clientExePath, string runtimePackDir,
        IReadOnlyList<string> playerDeckIds, IReadOnlyList<string>? opponentDeckIds,
        int firstSeat = 0, int openingHandSize = 0, bool headlessVerify = false, string? requestDir = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientExePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimePackDir);
        if (playerDeckIds.Count == 0) { throw new ArgumentException("试打牌组不能为空。", nameof(playerDeckIds)); }

        var dir = requestDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OrC-KSD", "v5", "trial-requests", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);

        var playerFile = Path.Combine(dir, "player-deck.json");
        File.WriteAllText(playerFile, JsonSerializer.Serialize(playerDeckIds.ToArray()), new UTF8Encoding(false));

        var psi = new ProcessStartInfo
        {
            FileName = clientExePath,
            WorkingDirectory = Path.GetDirectoryName(clientExePath) ?? Environment.CurrentDirectory,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("--trial");
        psi.ArgumentList.Add("--runtime-pack");
        psi.ArgumentList.Add(Path.GetFullPath(runtimePackDir));
        psi.ArgumentList.Add("--player-deck-file");
        psi.ArgumentList.Add(playerFile);
        psi.ArgumentList.Add("--first-seat");
        psi.ArgumentList.Add(firstSeat.ToString(CultureInfo.InvariantCulture));

        if (opponentDeckIds is { Count: > 0 })
        {
            var opponentFile = Path.Combine(dir, "opponent-deck.json");
            File.WriteAllText(opponentFile, JsonSerializer.Serialize(opponentDeckIds.ToArray()), new UTF8Encoding(false));
            psi.ArgumentList.Add("--opponent-deck-file");
            psi.ArgumentList.Add(opponentFile);
        }
        if (openingHandSize > 0)
        {
            psi.ArgumentList.Add("--hand-size");
            psi.ArgumentList.Add(openingHandSize.ToString(CultureInfo.InvariantCulture));
        }
        if (headlessVerify) { psi.ArgumentList.Add("--headless-verify"); }
        return psi;
    }

    /// <summary>
    /// 定位游戏 Client.exe：环境变量 ORC_CLIENT_EXE 优先；否则从 Studio 所在目录向上逐级查找——
    /// 同目录 / 发布包 studio\ 的父目录下的 Client.exe，以及 dev 布局 bin\{Debug,Release}\net10.0-windows\Client.exe
    /// 和 OpenEngine-OrC-KSD\bin\{Debug,Release}\net10.0-windows\Client.exe。找不到返回 false，绝不返回不存在的路径。
    /// </summary>
    public static bool TryLocateClientExe(out string path) => TryLocateClientExe(out path, null);

    /// <summary>按指定起始目录（默认 AppContext.BaseDirectory）定位 Client.exe；找不到返回 false 且 path 为空串。</summary>
    public static bool TryLocateClientExe(out string path, string? startDirectory)
    {
        path = "";
        var env = Environment.GetEnvironmentVariable("ORC_CLIENT_EXE");
        if (!string.IsNullOrWhiteSpace(env))
        {
            try
            {
                var envFull = Path.GetFullPath(env.Trim().Trim('"'));
                if (File.Exists(envFull)) { path = envFull; return true; }
            }
            catch (ArgumentException) { /* 非法环境变量值：视为未设置，继续按目录查找 */ }
            catch (NotSupportedException) { }
            catch (IOException) { }
        }

        DirectoryInfo? dir;
        try
        {
            var start = string.IsNullOrWhiteSpace(startDirectory) ? AppContext.BaseDirectory : startDirectory!;
            dir = new DirectoryInfo(Path.GetFullPath(start));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
        {
            return false;
        }

        for (var d = dir; d is not null; d = d.Parent)
        {
            foreach (var candidate in CandidateClientExes(d.FullName))
            {
                if (File.Exists(candidate)) { path = candidate; return true; }
            }
        }
        return false;
    }

    /// <summary>单层目录下的候选位置：发布包（Client.exe 与 studio\ 同级或在 Studio 同目录）优先于 dev 输出目录。</summary>
    private static IEnumerable<string> CandidateClientExes(string baseDir)
    {
        yield return Path.Combine(baseDir, "Client.exe");
        yield return Path.Combine(baseDir, "bin", "Debug", "net10.0-windows", "Client.exe");
        yield return Path.Combine(baseDir, "bin", "Release", "net10.0-windows", "Client.exe");
        yield return Path.Combine(baseDir, "OpenEngine-OrC-KSD", "bin", "Debug", "net10.0-windows", "Client.exe");
        yield return Path.Combine(baseDir, "OpenEngine-OrC-KSD", "bin", "Release", "net10.0-windows", "Client.exe");
    }

    /// <summary>定位游戏 Client.exe（从 AppContext.BaseDirectory 起向上查找）；找不到抛 FileNotFoundException，不再返回凭空拼接的路径。</summary>
    public static string LocateClientExe() => LocateClientExe(null);

    /// <summary>从指定起始目录（默认 AppContext.BaseDirectory）定位 Client.exe；找不到抛 FileNotFoundException 并提示 ORC_CLIENT_EXE 与发布包布局。</summary>
    public static string LocateClientExe(string? startDirectory)
    {
        if (TryLocateClientExe(out var path, startDirectory)) { return path; }
        var start = string.IsNullOrWhiteSpace(startDirectory) ? AppContext.BaseDirectory : startDirectory;
        throw new FileNotFoundException(
            $"找不到游戏 Client.exe（已从 {start} 逐级向上查找 Client.exe、bin\\Debug|Release\\net10.0-windows\\Client.exe 与 OpenEngine-OrC-KSD\\bin\\Debug|Release\\net10.0-windows\\Client.exe）。" +
            "可设置环境变量 ORC_CLIENT_EXE 指向 Client.exe 的完整路径，或把 Studio 放在含 Client.exe 的发布包 studio\\ 子目录下再试。", "Client.exe");
    }
}
