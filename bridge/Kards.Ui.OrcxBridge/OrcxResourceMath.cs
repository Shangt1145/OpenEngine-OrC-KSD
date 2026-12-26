namespace Kards.Ui.OrcxBridge;

/// <summary>对局资源数值规则（桥接层纯函数，便于单测）。</summary>
public static class OrcxResourceMath
{
    /// <summary>
    /// 指挥点退费：退费后不超过上限；若当前已高于上限（临时溢出）则保留当前值，不吞退费也不倒扣。
    /// </summary>
    public static int RefundResources(int current, int cap, int refund)
    {
        if (refund <= 0) { return current; }
        return current >= cap ? current : Math.Min(cap, current + refund);
    }
}
