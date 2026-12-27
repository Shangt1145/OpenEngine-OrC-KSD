using Kards.Ui.OrcxBridge;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class OrcxActionDefaultTests
{
    [Fact]
    public void Advance_defaults_to_a_friendly_unit_target()
    {
        var target = new OrcxActionPinInfo("target", "目标单位", "entity", true);
        Assert.Equal("$select(side=friendly;type=unit;count=1;pick=player)", OrcxOrcIde.DefaultPinValue("std.advance", target));
        Assert.Equal("Select.FriendlyUnit(count: 1, pick: \"player\")", OrcxOrcIde.DefaultOrcArg("std.advance", target));

        var other = new OrcxActionPinInfo("attacker", "攻击者", "entity", true);
        Assert.Equal("$self", OrcxOrcIde.DefaultPinValue("std.attack", other));
        Assert.Equal("self", OrcxOrcIde.DefaultOrcArg("std.attack", other));
    }
}
