using Kards.Ui.OrcxBridge;

internal record BattleReport(string Title,int Turn,int? Self,int? Enemy);
internal record MenuOrder(string Action,int Deck=0);
internal interface IGameMenu
{
    MenuOrder Open(OrcxV5ContentService service,int selected,BattleReport? report,bool check);
}

internal sealed class WebMenu : IGameMenu
{
    internal MenuOrder Order=new("exit");
    internal BattleReport? Report;
    internal int Selected;
    internal bool Check;
    internal bool ShowIntro;
    internal bool VerifyNavigation;
    internal bool NavigationVerified;
    internal Func<int?,Task>? PrepareMatch;
    internal Func<BattleReport?>? RunMatch;
    public MenuOrder Open(OrcxV5ContentService service,int selected,BattleReport? report,bool check)
    {
        Selected=selected;Report=report;Check=check;
        if(CollectionWebPrototype.Run(false,null,false,this,service)!=0)
            throw new InvalidOperationException("无法加载游戏菜单");
        return Order;
    }

}

internal static class MatchDecks
{
    internal static object Presets()=>new[]{
        new {name="联合兵种",cardIds=Combined()},
        new {name="伏击与反制",cardIds=KeywordCheck.StandardDeck()}
    };
    static string[] Combined()=>Enumerable.Range(0,4).SelectMany(_=>CombinedCheck.Units).ToArray();
    internal static OrcxMatchOptions Start(OrcxV5ContentService service,int index)
    {
        // AI 对手牌组：优先使用大厅里启用/编辑过的 AI 对手卡组，未启用时回退默认「联合兵种」
        var opponent=service.ResolveActiveAiDeckCardIds(Combined()).ToArray();
        var cards=index switch {0=>Combined(),1=>KeywordCheck.StandardDeck(),_=>service.ListV5Decks()[index-2].CardIds.ToArray()};
        var root=index>=2?service.BuildRuntimePack():OrcxV5ContentService.ResolveBasePackRoot();
        try{return Trial.Options(new(root,cards,opponent,0,4,false),service);}
        catch{if(index>=2) service.CleanupRuntimePack(root);throw;}
    }
}
