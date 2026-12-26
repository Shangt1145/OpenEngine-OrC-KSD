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
        using var feed = new OrcxMatchFeed(new OrcxMatchOptions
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
        feed.ErrorRaised += message => { Console.Error.WriteLine(message); Volatile.Write(ref error,message); };
        if (args.Contains("--verify"))
        {
            feed.StartAsync().WaitAsync(TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();
            foreach (var width in new[]{1280,1920,2560})
            {
                board = new DeploymentBoard();
                board.Draw(width,width*9/16,feed.CurrentView,null);
                board.Press(board.ScreenPoint(475,640));
                if (board.Release(board.ScreenPoint(475,500)) is not PlayCard)
                    throw new InvalidOperationException($"Hit test failed at {width}");
            }
            board = new DeploymentBoard();
            board.Draw(1280,720,feed.CurrentView,null);
            board.Press(board.ScreenPoint(475,640));
            feed.SubmitAsync(board.Release(board.ScreenPoint(475,500))!).GetAwaiter().GetResult();
            CheckDeployment(feed);
            return 0;
        }

        ApplicationConfiguration.Initialize();
        var engine = new Engine(AppContext.BaseDirectory,new Logger { DebugEnabled = false });
        foreach (var module in CoreModules.All().Where(m => m.Id is not "core.presenter" and not "core.window"))
            engine.Modules.Discover(module);
        engine.Start();
        try
        {
            using var window = new GameWindow3D(engine,"OrC-KSD  /  战场白盒",1280,720)
            {
                MinimumSize = new Size(820,500), CaptureMouseLookOnClick = false
            };
            TableScene.Build(engine,window);
            var timeline=new BattleTimeline();
            feed.SequenceReady += timeline.Enqueue;
            Tuple<UiTargetRequest,IUiTargetResponder>? target=null;
            feed.TargetRequested += (request,responder) => Volatile.Write(ref target,Tuple.Create(request,responder));
            feed.TargetClosed += () => Volatile.Write(ref target,null);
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
                timeline.Tick(board);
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
            Application.Run(window);
            return Environment.ExitCode;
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


