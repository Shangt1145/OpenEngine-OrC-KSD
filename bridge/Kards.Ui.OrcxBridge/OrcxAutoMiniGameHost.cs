using Orc.Orcx;

namespace Kards.Ui.OrcxBridge;

/// <summary>
/// 无头/自动化对局的默认小游戏宿主：不打开窗口，直接返回确定性结果（AI 胜）。
/// 客户端 UI 会用自己的窗口宿主覆盖它；Studio 试打/CI 则保持可自动结算。
/// </summary>
public sealed class OrcxAutoMiniGameHost : IOrcxMiniGameHost
{
    public Task<OrcxMiniGameResult> RunAsync(OrcxMiniGameSession session, CancellationToken ct)
        => Task.FromResult(new OrcxMiniGameResult(1, "auto-headless"));
}
