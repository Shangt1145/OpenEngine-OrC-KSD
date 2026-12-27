using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;
using Orc.UI.Contracts;
using OpenEngine.Windows;

internal sealed class KeywordCheck
{
    const string Ambush="3rd_guards_regiment", Smoke="panzer_iia", Fury="41st_bicycle_regiment",
        Armor="sbd_3_dauntless", Guard="20th_infantry_regiment", Death="321st_rifle_regiment",
        Order="bloody_sickle", Counter="careless_talk";
    public static string[] StandardDeck()=>Enumerable.Range(0,4).SelectMany(_=>new[]{Ambush,Smoke,Fury,Armor,
        Guard,Death,Order,Counter,"i16_ishak","75mm_pack_howitzer"}).ToArray();
    public static string[] Deck(int seat)
    {
        string[] first=seat==0?[Counter,Ambush,Order,Smoke,Fury,"humber_mk_ii",Armor,Guard,"12th_uan"]:
            [Death,"i16_ishak",Armor,Armor,Guard,Smoke,Armor,Guard];
        var cards=first.Concat(Enumerable.Repeat(seat==0?"75mm_pack_howitzer":Guard,40-first.Length)).ToArray();
        var order=Enumerable.Range(0,40).ToArray();
        var rng=new Random(62+seat);
        for(int i=39;i>0;i--){ int j=rng.Next(i+1); (order[i],order[j])=(order[j],order[i]); }
        var deck=new string[40];
        for(int i=0;i<40;i++) deck[order[i]]=cards[i];
        return deck;
    }

    private readonly HashSet<string> seen=new();
    private readonly Dictionary<string,int> attacks=new();
    private UiMatchView? before;
    private int counterStep;
    private void Observe(OrcxSequence seq)
    {
        var old=before;
        var v=before=seq.After;
        if(old==null) return;
        var all=old.SelfLine.Concat(old.EnemyLine).Concat(old.SelfHand);
        foreach(var c in seq.Cues)
        {
            var a=all.FirstOrDefault(x=>x.Uid==c.Source);
            var d=all.FirstOrDefault(x=>x.Uid==c.Target);
            Console.WriteLine($"{v.Turn} {c.Kind} {a?.CardId} -> {d?.CardId??c.Card?.CardId} {c.Amount}");
            seen.Add(c.Kind);
            if(c.Kind=="attack" && a?.Keywords.Contains("fury")==true)
            {
                string key=v.Turn+a.Uid;
                if((attacks[key]=attacks.GetValueOrDefault(key)+1)==2) seen.Add("double");
            }
            if(c.Kind=="move" && d?.Keywords.Contains("smokescreen")==true &&
                v.SelfLine.Concat(v.EnemyLine).Any(x=>x.Uid==d.Uid&&!x.Keywords.Contains("smokescreen"))) seen.Add("removed");
            if(c.Kind=="move" && d?.Keywords.Contains("blitz")==true && seen.Contains("deployed"+v.Turn+d.Uid)) seen.Add("blitz");
            if(c.Kind=="deploy") seen.Add("deployed"+v.Turn+c.Target);
        }
    }
    private UiCommand Next(OrcxMatchFeed feed)
    {
        var v=feed.CurrentView!;
        var act=feed.CurrentActions;
        foreach(var block in act.AttackBlocks.Values.SelectMany(b=>b.Values))
        {
            if(block.Contains("守护")) seen.Add("guard");
            if(block.Contains("烟幕")) seen.Add("hidden");
        }
        UiCardView? Hand(string id)=>v.SelfHand.FirstOrDefault(c=>c.CardId==id && c.CanPlayCard);
        UiCardView? Move(string id)=>v.SelfLine.FirstOrDefault(c=>c.CardId==id && act.Moves.Any(m=>m.Uid==c.Uid));
        if(v.Turn==1 && counterStep<3 && Hand(Counter) is {} cm) { counterStep++; return new PlayCard(cm.Uid); }
        if(v.Turn==3 && Hand(Ambush) is {} amb) return new PlayCard(amb.Uid);
        if(v.Turn<5) return new EndTurn();
        if(Hand(Order) is {} o && v.EnemyLine.Count>0)
            return new PlayCard(o.Uid,TargetUid:v.EnemyLine.OrderBy(c=>c.Health).First().Uid);
        if(v.Turn==5 && Move(Ambush) is {} u) return new MoveUnit(u.Uid,"frontline");
        if(v.Turn==5 && Hand(Smoke) is {} smoke) return new PlayCard(smoke.Uid);
        if(v.Turn==5) return new EndTurn();
        if(Move(Smoke) is {} m) return new MoveUnit(m.Uid,"frontline");
        if(Hand(Fury) is {} f) return new PlayCard(f.Uid);
        if(Move(Fury) is {} march) return new MoveUnit(march.Uid,"frontline");
        if(Hand("humber_mk_ii") is {} h) return new PlayCard(h.Uid);
        if(Move("humber_mk_ii") is {} hm) return new MoveUnit(hm.Uid,"frontline");
        if(Hand(Guard) is {} g) return new PlayCard(g.Uid);
        var attack=act.AttackPreviews.OrderByDescending(a=>v.SelfLine.Any(c=>c.Uid==a.AttackerUid && c.CardId==Fury))
            .ThenByDescending(a=>!seen.Contains("armor") && v.EnemyLine.Any(c=>c.Uid==a.DefenderUid && c.CardId==Armor))
            .ThenByDescending(a=>a.DefenderUid==v.EnemyHq!.Uid).FirstOrDefault();
        if(attack!=null) return new AttackUnit(attack.AttackerUid,attack.DefenderUid);
        if(act.PlayableUids.FirstOrDefault() is {} id) return new PlayCard(id);
        if(act.Moves.FirstOrDefault() is {} move) return new MoveUnit(move.Uid,move.ToZone);
        return new EndTurn();
    }
    private void Finish(OrcxMatchFeed feed)
    {
        string[] required=["armed","disarmed","countermeasure.triggered","order.played","death","destruction","summon",
            "draw","ambush","armor","removed","blitz","blitz.action","fury.action","double","guard","hidden"];
        var missing=required.Except(seen).ToArray();
        Console.WriteLine($"turn={before?.Turn} {before?.Outcome} missing={string.Join(',',missing)}");
        if(missing.Length>0 || feed.CurrentView?.Phase!="over") throw new Exception("Incomplete coverage");
    }
    public static async Task Probe(OrcxMatchFeed feed)
    {
        var check=new KeywordCheck();
        feed.SequenceReady+=check.Observe;
        feed.ErrorRaised+=Console.Error.WriteLine;
        await feed.StartAsync();
        for(int n=0;n<4000 && feed.CurrentView!.Phase!="over";n++)
        {
            if(feed.IsSubmitting || feed.CurrentView.ActivePlayerSide=="enemy") {feed.Advance(.2);await Task.Delay(3);continue;}
            await feed.SubmitAsync(check.Next(feed)).WaitAsync(TimeSpan.FromSeconds(5));
            if(feed.LastRejectionReason!=null) throw new Exception(feed.LastRejectionReason);
        }
        check.Finish(feed);
    }
    public static void Attach(GameWindow3D window,OrcxMatchFeed feed,DeploymentBoard board,BattleTimeline timeline,
        Func<bool> ready,Action<UiCommand?> send)
    {
        Environment.ExitCode=1;
        var check=new KeywordCheck();
        var rendered=new List<string>();
        var expected=new System.Collections.Concurrent.ConcurrentQueue<OrcxCue>();
        var errors=new System.Collections.Concurrent.ConcurrentQueue<string>();
        var saved=new HashSet<string>();
        bool frontOnly=Environment.GetCommandLineArgs().Contains("--verify-front-gaps");
        MoveUnit? pendingAdvance=null;
        feed.ErrorRaised+=errors.Enqueue;
        feed.SequenceReady+=seq=>{
            foreach(var cue in seq.Cues.Where(c=>c.Kind!="declare")) expected.Enqueue(cue);
            check.Observe(seq);
        };
        board.Presented+=cue=>{
            if(cue.Kind.StartsWith("intent.")) return;
            if(!expected.TryDequeue(out var first) || first!=cue) errors.Enqueue($"Out of sequence: expected {first?.Kind} {first?.Target}, got {cue.Kind} {cue.Target}");
            rendered.Add(cue.Kind);
            if(cue.Kind is "ambush" or "armor" or "countermeasure.triggered" or "destruction" or "clear" && saved.Add(cue.Kind))
                window.BeginInvoke(async ()=>{
                    await Task.Delay(125);
                    if(!window.IsDisposed) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"p14-"+cue.Kind+".png"));
                });
        };
        window.Shown+=async (_,_)=>{
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(6));
            try
            {
                while(true)
                {
                    await Task.Delay(45,timeout.Token);
                    if(errors.TryDequeue(out var msg)) throw new Exception(msg);
                    if(feed.IsSubmitting || timeline.Busy || feed.CurrentView is not {} v) continue;
                    if(v.Phase=="over") break;
                    if(!ready()) continue;
                    if(feed.LastRejectionReason!=null) throw new Exception(feed.LastRejectionReason);
                    if(pendingAdvance is {} prior){
                        await Task.Delay(260,timeout.Token);
                        var row=v.SelfLine.Where(c=>c.Zone=="frontline").ToArray();
                        int index=Array.FindIndex(row,c=>c.Uid==prior.Uid);
                        if(index!=prior.SlotIndex || Math.Abs(board.CenterOf(prior.Uid).X-board.ScreenPoint((int)(640+(index-(row.Length-1)*.5f)*119),348).X)>4)
                            throw new Exception($"Advance landed at {index} instead of {prior.SlotIndex}");
                        Console.WriteLine($"FRONT_OK gap={index} count={row.Length}");
                        if(row.Length>1)window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,$"front-placed-{row.Length}.png"));
                        if(frontOnly && row.Length==3){
                            Console.WriteLine("PASS frontline left and middle insertion");
                            Environment.ExitCode=0;
                            return;
                        }
                        pendingAdvance=null;
                    }
                    var sample=v.SelfLine.FirstOrDefault(c=>c.CardId==Smoke && c.Keywords.Contains("smokescreen"));
                    if(sample!=null && saved.Add("insignia"))
                    {
                        await Task.Delay(400,timeout.Token);
                        board.Leave();
                        await Task.Delay(100,timeout.Token);
                        window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"p14-insignia.png"));
                        board.Move(board.CenterOf(sample.Uid));
                        await Task.Delay(500,timeout.Token);
                        if(board.Inspected!=sample.Uid)throw new Exception("Keyword hover failed");
                        window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"p14-inspect.png"));
                        board.Leave();
                    }
                    var cmd=check.Next(feed);
                    if(cmd is MoveUnit advance && advance.ToZone=="frontline")
                    {
                        await Task.Delay(330,timeout.Token);
                        int count=v.SelfLine.Count(c=>c.Zone=="frontline");
                        // Exercise every gap before committing the last drop.
                        for(int attempt=0;attempt<=count;attempt++){
                            int gap=count switch {
                                1 when frontOnly=>1-attempt,
                                2=>attempt switch {1=>2,2=>1,_=>0},
                                _=>attempt
                            };
                            board.Press(board.CenterOf(advance.Uid));
                            var point=board.ScreenPoint((int)(640+(gap-count*.5f)*119),348);
                            board.Move(point);
                            await Task.Delay(210,timeout.Token);
                            if(count is 1 or 2)window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,$"front-gap-{count}-{gap}.png"));
                            if(board.Release(point) is not MoveUnit actual || actual.SlotIndex!=gap || actual.Uid!=advance.Uid)
                                throw new Exception($"Front gap {gap}/{count} rejected");
                            cmd=pendingAdvance=actual;
                        }
                    }
                    if(cmd is PlayCard play && (play.TargetUid!=null || v.SelfHand.Any(c=>c.Uid==play.Uid && c.CardId==Counter)))
                    {
                        await Task.Delay(490,timeout.Token);
                        board.Press(board.CenterOf(play.Uid));
                        var pos=play.TargetUid!=null ? board.CenterOf(play.TargetUid) : board.ScreenPoint(540,490);
                        board.Move(pos);
                        if(play.TargetUid!=null) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"p14-order.png"));
                        if(board.Release(pos) is not PlayCard actual || actual.TargetUid!=play.TargetUid || actual.Uid!=play.Uid)
                            throw new Exception("Failed targeting drag");
                        cmd=actual;
                    }
                    board.Leave();
                    if(v.Turn==7 && saved.Add("field")) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"p14-field.png"));
                    send(cmd);
                }
                if(frontOnly)throw new Exception("Did not reach three units on the frontline");
                check.Finish(feed);
                string stages=string.Join("/",rendered);
                foreach(var chain in new[]{"armed/disarmed/armed","deploy/countermeasure.triggered/damage/death/destruction/summon",
                    "order.played/damage/death/damage/draw","ambush/damage/death","attack/armor/damage"})
                    if(!stages.Contains(chain)) throw new Exception("Missing "+chain);
                if(!saved.Contains("insignia") || !expected.IsEmpty || board.SpriteDraws==0) throw new Exception("Unplayed cues");
                Console.WriteLine($"PASS keyword window {rendered.Count} cues");
                Environment.ExitCode=0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);}
            finally{window.Close();}
        };
    }
}



