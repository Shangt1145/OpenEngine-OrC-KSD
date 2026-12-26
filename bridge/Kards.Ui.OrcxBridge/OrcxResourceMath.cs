namespace Kards.Ui.OrcxBridge;

/// <summary>对局资源数值规则（桥接层纯函数，便于单测）。</summary>
public static class OrcxResourceMath
{
    /// <summary>
    /// 指挥点退费口径（2026-12-26 定稿）：
    /// 1) 未溢出（current &lt;= cap）：退费后不超过上限 cap；
    /// 2) 已溢出（current &gt; cap，临时超出上限）：保留溢出并全额退还实付值，即 current + refund（如 (6,5,2) → 8）。
    /// </summary>
    public static int RefundResources(int current, int cap, int refund)
    {
        if (refund <= 0) { return current; }
        return current > cap ? current + refund : Math.Min(cap, current + refund);
    }
}
