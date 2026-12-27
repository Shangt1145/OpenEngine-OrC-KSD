using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;
using Orc.UI.Contracts;
using OpenEngine.Windows;

internal static class HotfixCheck
{
    const string Basic="1_infantry_regiment", Battalion="2_30_infantry_battalion",
        Division="18th_british_infantry_division", Fog="battle_fog",
        Close="close_quarters_combat", Nightmare="maginot_nightmare";
    public static string[] Deck(int seat)
    {
        string[] first=seat==0?[Basic,Basic,Battalion,Division]:[Close,Nightmare,Fog];
        var cards=first.Concat(Enumerable.Repeat(Basic,40-first.Length)).ToArray();
        var order=Enumerable.Range(0,40).ToArray();
        var rng=new Random(62+seat);
        for(int i=39;i>0;i--){ int j=rng.Next(i+1); (order[i],order[j])=(order[j],order[i]); }
        var deck=new string[40];
        for(int i=0;i<40;i++) deck[order[i]]=cards[i];
        return deck;
    }


    public static void Attach(GameWindow3D window,OrcxMatchFeed feed,BattleTimeline timeline)
    {
        Environment.ExitCode=1;
        UiMatchView? remote=null;
        bool remoteFog=false;
        feed.SeatPublished+=(seat,v,a,_)=>{if(seat==1){remote=v;remoteFog=a.Fogged;}};
        string path=AppContext.BaseDirectory;
        window.Shown+=async (_,_)=>{
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(140));
            void Log(string s)=>File.AppendAllText(path+"hf-check.log",s+Environment.NewLine);
            async Task Wait(){
                do{await Task.Delay(150,timeout.Token);}
                while(feed.IsSubmitting || timeline.Busy || feed.CurrentView==null || remote==null);
            }
            try{
                await Wait();
                for(int turn=1;turn<=14;turn++){
                    int seat=(turn-1)%2;
                    UiMatchView View()=>seat==0?feed.CurrentView!:remote!;
                    async Task SendCommand(UiCommand command){
                        Log($"{turn} {command}");
                        var result=await feed.SubmitForSeatAsync(seat,command);
                        if(!result.Accepted)throw new Exception(result.Reason);
                        await Wait();
                    }
                    async Task Play(string id){
                        var card=View().SelfHand.First(c=>c.CardId==id);
                        await SendCommand(id==Nightmare
                            ?new PlayCard(card.Uid,TargetUid:View().EnemyLine.First(c=>c.CardId==Battalion).Uid)
                            :new PlayCard(card.Uid,id==Battalion?1:0));
                    }
                    switch(turn){
                        case 1:await Play(Basic);break;
                        case 3:await SendCommand(new MoveUnit(View().SelfLine.First().Uid,"frontline"));break;
                        case 4:await Play(Close);
                            // 移除阵线：前线单位退回支援阵线（不消灭），此后前线不可再进入
                            if(View().EnemyLine.Any(c=>c.Zone=="frontline") || !View().EnemyLine.Any(c=>c.CardId==Basic))throw new Exception("frontline");
                            break;
                        case 5:await Play(Basic);
                            {
                                var refused=await feed.SubmitForSeatAsync(seat,new MoveUnit(View().SelfLine.First(c=>c.CardId==Basic).Uid,"frontline"));
                                if(refused.Accepted || refused.Reason==null || !refused.Reason.Contains("前线已被移除"))throw new Exception("frontline-removed: "+refused.Reason);
                            }
                            break;
                        case 7:await Play(Battalion);break;
                        case 8:
                            {
                                var before=View().EnemyLine.ToDictionary(c=>c.Uid);
                                await Play(Nightmare);
                                Log(string.Join(",",View().EnemyLine.Select(c=>c.CardId+"="+c.Health)));
                                var lost=before.Keys.Except(View().EnemyLine.Select(c=>c.Uid)).ToArray();
                                if(lost.Length>0 && View().EnemyLine.Any(c=>c.CardId==Battalion))throw new Exception("maginot-target");
                            }
                            break;
                        case 10:await Play(Fog);
                            if(!feed.CurrentActions.Fogged || remoteFog)throw new Exception("fog projection");
                            window.CaptureFrame(path+"hf-fog.png");break;
                        case 13:await Play(Division);break;
                    }
                    await SendCommand(new EndTurn());
                }
                if(feed.CurrentView?.Phase!="over" || remote?.Phase!="over" ||
                    feed.CurrentView.ResultReason!="mutual-surrender" || remote.ResultReason!="mutual-surrender" ||
                    feed.CurrentActions.Fogged || remoteFog)throw new Exception("draw projection");
                await Task.Delay(1800);
                window.CaptureFrame(path+"hf-result.png");
                Log("PASS");Environment.ExitCode=0;
            }catch(Exception ex){Log(ex.ToString());}
            finally{window.Close();}
        };
    }
}
