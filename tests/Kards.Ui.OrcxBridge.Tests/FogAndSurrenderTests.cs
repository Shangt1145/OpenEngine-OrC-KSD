using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;
using Orc.UI.Contracts;
using Xunit;

namespace Kards.Ui.OrcxBridge.Tests;

public class FogAndSurrenderTests
{
    [Fact]
    public async Task Fog_is_private_and_surrender_ends_both_seats_without_a_winner()
    {
        using var feed=new OrcxMatchFeed(new OrcxMatchOptions {
            RuntimePackDir=OrcxV5ContentService.ResolveBasePackRoot(),
            PlayerDeckCardIds=Enumerable.Repeat("battle_fog",40).ToArray(),
            OpponentDeckCardIds=Enumerable.Repeat("18th_british_infantry_division",40).ToArray(),
            ManualOpponent=true,RemoteHumanSeats=new[]{1}
        });
        UiMatchView? other=null;
        bool fog=false;
        feed.SeatPublished+=(seat,v,a,_)=>{if(seat==1){other=v;fog=a.Fogged;}};
        await feed.StartAsync();
        for(int turn=1;turn<=15;turn++){
            int seat=(turn-1)%2;
            async Task Send(UiCommand cmd){
                var result=await feed.SubmitForSeatAsync(seat,cmd);
                Assert.True(result.Accepted,result.Reason);
            }
            if(turn==7)await Send(new PlayCard(feed.CurrentView!.SelfHand.First().Uid));
            if(turn==14)await Send(new PlayCard(other!.SelfHand.First().Uid));
            Assert.False(feed.CurrentActions.Fogged);
            Assert.Equal(turn>=7,fog);
            await Send(new EndTurn());
        }
        Assert.False(fog);
        foreach(var v in new[]{feed.CurrentView!,other!}){
            Assert.Equal("over",v.Phase);
            Assert.Equal("mutual-surrender",v.ResultReason);
            Assert.Equal(UiMatchOutcome.None,v.Outcome);
        }
        Assert.False((await feed.SubmitForSeatAsync(1,new EndTurn())).Accepted);
    }
}
