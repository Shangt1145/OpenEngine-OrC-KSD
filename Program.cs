using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;
using OpenEngine;
using OpenEngine.Core;
using OpenEngine.Modules;
using OpenEngine.Windows;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var trial=OrcxTrialCli.Parse(args);
            if(args.Contains("--headless-verify") && trial==null) throw new Exception("缺少 --trial");
            if(trial!=null)
            {
                var root=OrcxV5ContentService.ResolveBasePackRoot();
                var options=Trial.Options(trial,new OrcxV5ContentService(root));
                if(trial.HeadlessVerify)
                {
                    Trial.Verify(options,root).WaitAsync(TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();
                    return 0;
                }
                ApplicationConfiguration.Initialize();
                return Lobby(args,options,args.Contains("--verify-entry")?new OrcxV5ContentService(root):null);
            }
            ApplicationConfiguration.Initialize();
            if(args.Contains("--verify-mobile")) return CollectionWebPrototype.Run(true,null,true);
            if(args.Contains("--export-mobile")) return CollectionWebPrototype.Export();
            if(args.Contains("--collection-prototype") || args.Contains("--verify-collection"))
                return CollectionPrototype.Run(args.Contains("--verify-collection"));
            if(args.Contains("--collection-web") || args.Contains("--verify-collection-web"))
                return CollectionWebPrototype.Run(args.Contains("--verify-collection-web"));
            if(args.Contains("--verify-studio-builder"))
            {
                var svc=new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot());
                if(!File.Exists(Path.Combine(svc.WorkspaceRoot,".studio-smoke")))return 1;
                return CollectionWebPrototype.Run(false,null,false,new WebMenu{Check=true,Selected=-2},svc);
            }
            if(args.Contains("--verify-entry")) return EntryCheck.Run();
            return args.Length==0 ? Lobby(args,null,null) : Play(args,null);
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            if(!args.Contains("--headless-verify") && (args.Length==0 || args.Contains("--trial")))
                MessageBox.Show(ex.Message,"无法启动对局");
            return 1;
        }
    }

    private static IGameMenu MenuView()=>new WebMenu();
    private const int Again=80, Menu=81;
    internal static int Lobby(string[] args,OrcxMatchOptions? options,OrcxV5ContentService? test)
    {
        var service=test??new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot());
        int index=test==null?0:2, games=0;
        string? owned=null;
        try
        {
        while(true)
        {
            if(options==null)
            {
                var order=MenuView().Open(service,index,null,test!=null);
                if(order.Action!="start") return test==null?0:1;
                index=order.Deck;
                try {options=MatchDecks.Start(service,index); if(index>=2) owned=options.RuntimePackDir;}
                catch(Exception e) when(test==null){MessageBox.Show(e.Message,"无法使用牌组");continue;}
            }
            int result=Play(args,options,service);
            games++;
            if(result==Again) continue;
            if(result==Menu)
            {
                service.CleanupRuntimePack(owned);
                owned=null;
                options=null;
                if(test!=null)
                {
                    if(games!=2)return 1;
                    return MenuView().Open(service,-1,null,true).Action=="exit"?0:1;
                }
                continue;
            }
            return test==null?result:1;
        }
        }
        finally { service.CleanupRuntimePack(owned); }
    }
    private static int checks;

    private static int Play(string[] args,OrcxMatchOptions? options,OrcxV5ContentService? menuService=null)
    {
        if (args.Contains("--verify-match"))
        {
            MatchCheck.Run().WaitAsync(TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();
            return 0;
        }
        if (args.Contains("--verify-effects"))
        {
            EffectCheck.Run().WaitAsync(TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();
            return 0;
        }
        string[] units = ["1_infantry_regiment","12th_uan","146th_infantry_regiment",
            "104_panzergrenadier","3_7cm_flak_37","152mm_howitzer_gun",
            "20th_infantry_regiment","32nd_infantry_regiment","41st_bicycle_regiment","1st_yokosuka"];
        bool keyword=args.Contains("--verify-keywords") || args.Contains("--probe-keywords");
        bool combined=args.Contains("--verify-combined");
        if (!args.Contains("--verify-mixed")) units=CombinedCheck.Units;
        var deck = args.Contains("--verify") || args.Contains("--verify-window") || args.Contains("--verify-advance")
            ? Enumerable.Repeat("1_infantry_regiment", 20).ToArray()
            : Enumerable.Range(0, 4).SelectMany(i => i==3 && !combined && !args.Contains("--verify-mixed")
                ? units[..6].Concat(new[]{"bloody_sickle","bloody_sickle","careless_talk","careless_talk"})
                : units).ToArray();
        if(keyword) deck=KeywordCheck.Deck(0);
        else if(args.Length==0) deck=KeywordCheck.StandardDeck();
        using var feed = new OrcxMatchFeed(options ?? new OrcxMatchOptions
        {
            RuntimePackDir = OrcxV5ContentService.ResolveBasePackRoot(),
            ArtLookup = CardFaces.FindArt,
            PlayerDeckCardIds = deck,
            OpponentDeckCardIds = keyword?KeywordCheck.Deck(1):deck,
            OpponentStepSeconds=combined || keyword ? .06 : .75,
            Seed = deck.Length == 20 ? 42 : 2
        });
        if(args.Contains("--probe-keywords")) { KeywordCheck.Probe(feed).GetAwaiter().GetResult(); return 0; }
        var board = new DeploymentBoard();
        string? error = null;
        void Failed(string message){Console.Error.WriteLine(message);Volatile.Write(ref error,message);}
        feed.ErrorRaised+=Failed;
        if (args.Contains("--verify"))
        {
            feed.StartAsync().WaitAsync(TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();
            foreach (var width in new[]{1280,1920,2560})
            {
                board = new DeploymentBoard();
                board.Draw(width,width*9/16,feed.CurrentView,null);
                board.Press(board.ScreenPoint(475,667));
                if (board.Release(board.ScreenPoint(475,500)) is not PlayCard)
                    throw new InvalidOperationException($"Hit test failed at {width}");
            }
            board = new DeploymentBoard();
            board.Draw(1280,720,feed.CurrentView,null);
            board.Press(board.ScreenPoint(475,667));
            feed.SubmitAsync(board.Release(board.ScreenPoint(475,500))!).GetAwaiter().GetResult();
            CheckDeployment(feed);
            return 0;
        }

        var engine = new Engine(AppContext.BaseDirectory,new Logger { DebugEnabled = false });
        foreach (var module in CoreModules.All().Where(m => m.Id is not "core.presenter" and not "core.window"))
            engine.Modules.Discover(module);
        engine.Start();
        try
        {
            using var window = new GameWindow3D(engine,"OrC-KSD  /  对战",1280,720)
            {
                MinimumSize = new Size(820,500), CaptureMouseLookOnClick = false
            };
            var animateDesk=TableScene.Build(engine,window,board);
            var timeline=new BattleTimeline();
            feed.SequenceReady += timeline.Enqueue;
            Tuple<UiTargetRequest,IUiTargetResponder>? target=null;
            void Requested(UiTargetRequest request,IUiTargetResponder responder)=>Volatile.Write(ref target,Tuple.Create(request,responder));
            void Closed()=>Volatile.Write(ref target,null);
            feed.TargetRequested+=Requested;
            feed.TargetClosed+=Closed;
            bool finishing=false;
            int navigation=0;
            bool check=args.Contains("--verify-entry");
            using var deadline=new System.Windows.Forms.Timer{Interval=45000};
            if(check){deadline.Tick+=(_,_)=>window.Close();deadline.Start();}
            Task pending = Task.CompletedTask;
            bool Ready() => pending.IsCompletedSuccessfully && !feed.IsSubmitting && !timeline.Busy &&
                feed.CurrentView is { Phase: "play", ActivePlayerSide: "self" };
            void Send(UiCommand? command)
            {
                if (command != null && Ready()) pending = feed.SubmitAsync(command);
            }
            window.Shown += (_,_) => pending = feed.StartAsync();
            window.OnFrame = (_,dt) =>
            {
                animateDesk();
                timeline.Tick(board);
                if(check && Ready()) Send(new PlayCard(feed.CurrentView!.SelfHand.First().Uid));
                if(options!=null && !finishing && !timeline.Busy && timeline.View is {Phase:"over"} end)
                {
                    finishing=true;
                    window.BeginInvoke(()=>{
                        var report=new BattleReport(end.Outcome.ToString()=="Win"?"胜利":end.ResultTitle??"对局结束",
                            end.Turn,end.SelfHq?.Health,end.EnemyHq?.Health);
                        if(!check || (report.Enemy==0 && report.Turn==1))
                        {
                            var order=MenuView().Open(menuService!,
                                check?++checks:0,report,check);
                            navigation=order.Action switch {"again"=>Again,"home"=>Menu,_=>0};
                        }
                        window.Close();
                    });
                }
                board.Choice=Volatile.Read(ref target)?.Item1;
                if (!timeline.Busy && board.Choice==null) feed.Advance(dt);
            };
            window.SpriteDraw = sprites => board.Draw(sprites.Width,sprites.Height,timeline.View,
                Volatile.Read(ref error) ?? pending.Exception?.GetBaseException().Message ?? feed.LastRejectionReason,
                feed.CurrentActions,sprites);
            window.MouseLeave += (_,_) => board.Leave();
            window.MouseDown += (_,e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    board.Cancel();
                    if (Volatile.Read(ref target) is { } active) active.Item2.Cancel(active.Item1.RequestId);
                }
                if (e.Button == MouseButtons.Left && Ready()) Send(board.Press(e.Location));
            };
            window.MouseMove += (_,e) => board.Move(e.Location);
            window.MouseUp += (_,e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                if (Volatile.Read(ref target) is { } active)
                {
                    if (board.Pick(e.Location) is { } answer) active.Item2.Complete(active.Item1.RequestId,answer);
                    return;
                }
                Send(board.Release(e.Location));
            };
            window.Deactivate += (_,_) => board.Cancel();
            window.Resize += (_,_) => board.Cancel();
            window.KeyDown += (_,e) =>
            {
                if (e.KeyCode != Keys.Escape) return;
                board.Cancel();
                if (Volatile.Read(ref target) is { } active) active.Item2.Cancel(active.Item1.RequestId);
            };
            if (args.Contains("--verify-window") || args.Contains("--verify-mixed") || args.Contains("--verify-advance"))
                WindowCheck.Attach(window,feed,board,args.Contains("--verify-mixed"),timeline,args.Contains("--verify-advance"));
            if (combined) CombinedCheck.Attach(window,feed,timeline,board,Ready,Send);
            if(keyword) KeywordCheck.Attach(window,feed,board,timeline,Ready,Send);
            try { Application.Run(window); }
            finally
            {
                feed.SequenceReady-=timeline.Enqueue;
                feed.TargetRequested-=Requested;
                feed.TargetClosed-=Closed;
                feed.ErrorRaised-=Failed;
            }
            return options==null?Environment.ExitCode:navigation;
        }
        finally { engine.Shutdown(); }
    }

    internal static void CheckDeployment(OrcxMatchFeed feed)
    {
        if (feed.CurrentView is not { SelfHand.Count: 3, SelfLine.Count: 1, SelfKredits: 0 })
            throw new InvalidOperationException("部署状态异常");
        Console.WriteLine("PASS hand 4 -> 3, line 0 -> 1, credits 1 -> 0");
    }
}


