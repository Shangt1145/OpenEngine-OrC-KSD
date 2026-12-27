using Kards.Ui.Contracts;
using System.Diagnostics;
using Kards.Ui.OrcxBridge;
using OpenEngine;
using OpenEngine.Core;
using OpenEngine.Modules;
using OpenEngine.Windows;

internal static class Program
{
    /// <summary>直接运行 Client.exe 但工作区被写保护时，自动改用 dotnet 宿主启动同一份 Client.dll（保留 AppData 数据）。</summary>
    private static bool TryRelaunchThroughDotnet(string[] args)
    {
        if (args.Contains("--no-dotnet-relaunch")) return false;
        bool interactive = args.Length == 0
            || args.Contains("--fps-cage-demo")
            || (args.Contains("--trial") && !args.Contains("--headless-verify"))
            || args.Contains("--collection-web")
            || args.Contains("--collection-prototype");
        if (!interactive) return false;

        var process = Environment.ProcessPath;
        if (string.IsNullOrEmpty(process) || !Path.GetFileName(process).Equals("Client.exe", StringComparison.OrdinalIgnoreCase)) return false;
        var dll = Path.Combine(AppContext.BaseDirectory, "Client.dll");
        if (!File.Exists(dll)) return false;

        if (OrcxV5ContentService.IsDirectoryWritable(OrcxV5ContentService.AppDataWorkspaceRoot()))
        {
            return false;
        }

        var dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        if (!File.Exists(dotnet)) dotnet = "dotnet";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = dotnet,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            psi.ArgumentList.Add(dll);
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (TryRelaunchThroughDotnet(args)) return 0;
            args = args.Where(a => a != "--no-dotnet-relaunch").ToArray();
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
            if(args.Contains("--verify-deck-save"))
            {
                var svc=new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot());
                var path=svc.SaveV5Deck("__probe__",new[]{"1_infantry_regiment"});
                svc.DeleteV5Deck(path);
                Console.WriteLine("DECK_SAVE_OK "+svc.WorkspaceRoot);
                return 0;
            }
            if (args.Contains("--verify-launcher")) return RunLauncher(true);
            if (args.Length != 0) return Play(args,null);
            return RunLauncher();
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            if(!args.Contains("--headless-verify") && (args.Length==0 || args.Contains("--trial")))
                MessageBox.Show(ex.Message,"无法启动对局");
            return 1;
        }
    }

    private static int RunLauncher(bool verify = false)
    {
        var service = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot());
        OrcxMatchOptions? prepared = null;
        string? ownedPack = null;
        var menu = new WebMenu
        {
            ShowIntro = !verify,
            VerifyNavigation = verify,
            PrepareMatch = async choice =>
            {
                if (choice == null && prepared != null) return;
                var next = await Task.Run(() => MatchDecks.Start(service, choice ?? 0));
                service.CleanupRuntimePack(ownedPack);
                prepared = next;
                ownedPack = choice >= 2 ? next.RuntimePackDir : null;
            },
            RunMatch = () =>
            {
                BattleReport? result = null;
                Play(verify ? ["--verify-launcher-battle"] : [], prepared!, service, report => result = report);
                return result;
            },
        };
        try { menu.Open(service, 0, null, false); return verify && !menu.NavigationVerified ? 1 : 0; }
        finally { service.CleanupRuntimePack(ownedPack); }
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

    private static int Play(string[] args,OrcxMatchOptions? options,OrcxV5ContentService? menuService=null, Action<BattleReport>? showReport=null)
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
        bool miniCheck = args.Contains("--verify-minigame");
        bool fpsDemo = args.Contains("--fps-cage-demo");
        if ((miniCheck || fpsDemo) && options == null)
        {
            var demoDeck = miniCheck
                ? Enumerable.Repeat("octagon_cage", 4).ToArray()
                : Enumerable.Repeat("octagon_cage", 20).ToArray();
            var svc = new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot());
            options = new OrcxMatchOptions
            {
                RuntimePackDir = svc.BuildRuntimePack(),
                PlayerDeckCardIds = demoDeck,
                OpponentDeckCardIds = demoDeck,
                Seed = 7,
                OpponentStepSeconds = miniCheck ? .01 : .75,
            };
        }
        string[] units = ["1_infantry_regiment","12th_uan","146th_infantry_regiment",
            "104_panzergrenadier","3_7cm_flak_37","152mm_howitzer_gun",
            "20th_infantry_regiment","32nd_infantry_regiment","41st_bicycle_regiment","1st_yokosuka"];
        bool hotfix=args.Contains("--verify-hotfix");
        bool keyword=args.Contains("--verify-keywords") || args.Contains("--probe-keywords");
        bool combined=args.Contains("--verify-combined");
        if (!args.Contains("--verify-mixed")) units=CombinedCheck.Units;
        var deck = args.Contains("--verify") || args.Contains("--verify-window") || args.Contains("--verify-advance")
            ? Enumerable.Repeat("1_infantry_regiment", 20).ToArray()
            : Enumerable.Range(0, 4).SelectMany(i => i==3 && !combined && !args.Contains("--verify-mixed")
                ? units[..6].Concat(new[]{"bloody_sickle","bloody_sickle","careless_talk","careless_talk"})
                : units).ToArray();
        if(hotfix) deck=HotfixCheck.Deck(0);
        if(keyword) deck=KeywordCheck.Deck(0);
        else if(args.Length==0) deck=KeywordCheck.StandardDeck();
        using var feed = new OrcxMatchFeed(options ?? new OrcxMatchOptions
        {
            RuntimePackDir = OrcxV5ContentService.ResolveBasePackRoot(),
            ArtLookup = CardFaces.FindArt,
            PlayerDeckCardIds = deck,
            ManualOpponent=hotfix, RemoteHumanSeats=hotfix?[1]:null, OpeningHandSize=hotfix?6:4,
            OpponentDeckCardIds = hotfix?HotfixCheck.Deck(1):keyword?KeywordCheck.Deck(1):deck,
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
                Icon = GameBrand.Icon,
                MinimumSize = new Size(820,500), CaptureMouseLookOnClick = false
            };
            using var miniGame = new MiniGameHost(window,engine,options?.RuntimePackDir ?? OrcxV5ContentService.ResolveBasePackRoot(),
                (options?.PlayerDeckCardIds ?? deck).Concat(options?.OpponentDeckCardIds ?? deck));
            feed.MiniGameHost = miniGame;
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
            bool miniPlayed=false;
            var sceneProbe=miniCheck?new MiniGameCheck(args.Contains("--aim-check")):null;
            using var launcherProbe = new System.Windows.Forms.Timer { Interval = 8200 };
            bool verifyFace=Environment.GetCommandLineArgs().Contains("--verify-face-battle");
            bool faceHand=false,faceField=false;
            bool lookGame=args.Contains("--verify-launcher-battle") && Environment.GetCommandLineArgs().Contains("--full-look");
            if(args.Contains("--verify-launcher-battle") && !lookGame)
            {
                launcherProbe.Tick += (_,_) => { launcherProbe.Stop(); window.Close(); };
                window.Shown += (_,_) => launcherProbe.Start();
            }
            using var deadline=new System.Windows.Forms.Timer{Interval=45000};
            if(check || miniCheck)
            {
                deadline.Tick+=(_,_) =>
                {
                    if(miniCheck){Console.Error.WriteLine("MINIGAME_SMOKE FAIL timeout");navigation=1;}
                    window.Close();
                };
                deadline.Start();
            }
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
                if (miniGame.Active)
                {
                    sceneProbe?.Input(window,miniGame);
                    miniGame.CaptureInput(dt);
                    sceneProbe?.Observe(window,miniGame);
                    return;
                }
                miniGame.Warm();
                animateDesk();
                timeline.Tick(board);
                if(lookGame && Ready() && timeline.View is { } current)
                {
                    if(verifyFace)
                    {
                        void Shot(string name)=>window.BeginInvoke(()=>{if(!window.IsDisposed)window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,name+".png"));});
                        if(!faceHand && current.SelfHand.Any(c=>c.CardId=="art_check")){
                            Shot("face-hand");faceHand=true;return;
                        }
                        if(!faceField && current.SelfLine.Any(c=>c.CardId=="art_check")){
                            Shot("face-deployed");faceField=true;return;
                        }
                    }
                    var moves=feed.CurrentActions;
                    if((moves.AttackPreviews.FirstOrDefault(a=>a.DefenderUid==current.EnemyHq?.Uid)
                        ?? moves.AttackPreviews.FirstOrDefault()) is {} hit) {
                        if(verifyFace && current.SelfLine.Any(c=>c.Uid==hit.AttackerUid && c.CardId=="art_check"))
                            Console.WriteLine($"FACE_ATTACK turn={current.Turn} from={hit.AttackerUid} to={hit.DefenderUid}");
                        Send(new AttackUnit(hit.AttackerUid,hit.DefenderUid));
                    }
                    else if(moves.Moves.FirstOrDefault(m=>current.SelfLine.Any(c=>c.Uid==m.Uid && c.Definition.UnitType is "tank" or "infantry")) is {} step)
                        Send(new MoveUnit(step.Uid,step.ToZone));
                    else if(moves.PlayableUids.FirstOrDefault(id=>current.SelfHand.Any(c=>c.Uid==id && c.Definition.CardType=="unit")) is {} uid)
                        Send(new PlayCard(uid));
                    else Send(new EndTurn());
                }
                if(check && Ready()) Send(new PlayCard(feed.CurrentView!.SelfHand.First().Uid));
                if(miniCheck && Ready() && !miniPlayed)
                {
                    if(sceneProbe!.Repeat(window,miniGame,feed.Runtime))return;
                    var cage=feed.CurrentView!.SelfHand.FirstOrDefault(c=>c.CardId=="octagon_cage");
                    if(cage!=null){miniPlayed=true;Send(new PlayCard(cage.Uid));}
                }
                if(miniCheck && !finishing && !miniGame.Active && feed.CurrentView is {Phase:"over"} mv)
                {
                    finishing=true;
                    bool ok=sceneProbe!.Passed(window,miniGame,mv.SelfHq?.Health,mv.EnemyHq?.Health);
                    if(ok) Console.WriteLine($"MINIGAME_SMOKE OK card=octagon_cage selfHq={mv.SelfHq?.Health} enemyHq={mv.EnemyHq?.Health} winner={(mv.SelfHq?.Health==0?"ai":"player")}");
                    else Console.Error.WriteLine($"MINIGAME_SMOKE FAIL phase={mv.Phase} selfHq={mv.SelfHq?.Health} enemyHq={mv.EnemyHq?.Health} turn={mv.Turn} played={miniPlayed} host={feed.Runtime.MiniGameHost?.GetType().Name} err={Volatile.Read(ref error) ?? pending.Exception?.GetBaseException().Message ?? feed.LastRejectionReason}");
                    navigation=ok?0:1;
                    window.BeginInvoke(window.Close);
                }
                if(options!=null && !miniCheck && !finishing && !timeline.Busy && timeline.View is {Phase:"over"} end)
                {
                    finishing=true;
                    window.BeginInvoke(()=>{
                        var report=new BattleReport(end.Outcome.ToString()=="Win"?"胜利":end.ResultTitle??"对局结束",
                            end.Turn,end.SelfHq?.Health,end.EnemyHq?.Health);
                        if(showReport!=null) showReport(report);
                        else if(!check || (report.Enemy==0 && report.Turn==1))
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
            void PaintTable(OpenEngine.Gpu.SpritePass sprites) =>
                board.Draw(sprites.Width,sprites.Height,timeline.View,
                    Volatile.Read(ref error) ?? pending.Exception?.GetBaseException().Message ?? feed.LastRejectionReason,
                    feed.CurrentActions,sprites);
            window.SpriteDraw = sprites =>
            {
                if(miniGame.Active) miniGame.Render(sprites,PaintTable);
                else PaintTable(sprites);
            };
            window.MouseWheel += (_,e) => { if(!miniGame.Active) board.ScrollJournal(e.Delta); };
            window.MouseLeave += (_,_) => { if (!miniGame.Active) board.Leave(); };
            window.MouseDown += (_,e) =>
            {
                if (miniGame.Active) return;
                if (e.Button == MouseButtons.Right)
                {
                    board.Cancel();
                    if (Volatile.Read(ref target) is { } active) active.Item2.Cancel(active.Item1.RequestId);
                }
                if (e.Button == MouseButtons.Left && Ready()) Send(board.Press(e.Location));
            };
            window.MouseMove += (_,e) => { if (!miniGame.Active) board.Move(e.Location); };
            window.MouseUp += (_,e) =>
            {
                if (miniGame.Active) return;
                if (e.Button != MouseButtons.Left) return;
                if (Volatile.Read(ref target) is { } active)
                {
                    if (board.Pick(e.Location) is { } answer) active.Item2.Complete(active.Item1.RequestId,answer);
                    return;
                }
                Send(board.Release(e.Location));
            };
            window.Deactivate += (_,_) => { if (!miniGame.Active) board.Cancel(); };
            window.Resize += (_,_) => { if (!miniGame.Active) board.Cancel(); };
            window.KeyDown += (_,e) =>
            {
                if (miniGame.Active || e.KeyCode != Keys.Escape) return;
                board.Cancel();
                if (Volatile.Read(ref target) is { } active) active.Item2.Cancel(active.Item1.RequestId);
            };
            if (args.Contains("--verify-window") || args.Contains("--verify-mixed") || args.Contains("--verify-advance"))
                WindowCheck.Attach(window,feed,board,args.Contains("--verify-mixed"),timeline,args.Contains("--verify-advance"));
            if (combined) CombinedCheck.Attach(window,feed,timeline,board,Ready,Send);
            if(hotfix) HotfixCheck.Attach(window,feed,timeline);
            if(keyword) KeywordCheck.Attach(window,feed,board,timeline,Ready,Send);
            try { if (showReport == null) Application.Run(window); else window.ShowDialog(); }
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


