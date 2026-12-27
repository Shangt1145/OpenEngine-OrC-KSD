using System.Runtime.InteropServices;
using Kards.Ui.OrcxBridge;
using OpenEngine.Windows;

internal static class WindowCheck
{
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr key, IntPtr position);

    public static void Attach(GameWindow3D window, OrcxMatchFeed feed, DeploymentBoard board, bool mixed, BattleTimeline timeline,bool advance)
    {
        Environment.ExitCode = 1;
        window.Shown += async (_,_) =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(100));
            async Task Wait(Func<bool> ready)
            {
                while (!ready() || timeline.Busy) await Task.Delay(40,timeout.Token);
                await Task.Delay(150,timeout.Token);
            }
            void Mouse(int message,int x,int y)
            {
                var p = board.ScreenPoint(x,y);
                SendMessage(window.Handle,message,message == 0x202 ? 0 : 1,p.X | (p.Y << 16));
            }
            try
            {
                await Wait(() => window.Frames > 1 && !feed.IsSubmitting && feed.CurrentView?.SelfHand.Count == 4);
                if (advance)
                {
                    bool seen=false;
                    board.Announcing+=kind=>{
                        if(kind!="intent.move" || seen) return;
                        seen=true;
                        window.BeginInvoke(async ()=>{
                            await Task.Delay(210);
                            if(!window.IsDisposed) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"advance.png"));
                        });
                    };
                    for(int turn=3;turn<=5;turn+=2)
                    {
                        Mouse(0x201,1187,463);
                        Mouse(0x202,1187,463);
                        await Wait(()=>feed.CurrentView!.Turn>=turn && feed.CurrentView.ActivePlayerSide=="self");
                    }
                    if(!seen || !feed.CurrentView!.EnemyLine.Any(c=>c.Zone=="frontline"))
                        throw new Exception("AI advance not presented");
                    await Wait(()=>Math.Abs(board.FrontHeight-427)<1);
                    window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"enemy-zone.png"));
                    Console.WriteLine("PASS AI advance preview and frontline");
                    Environment.ExitCode=0;
                    return;
                }
                if (mixed)
                {
                    board.Leave();
                    await Task.Delay(250);
                    foreach (var card in feed.CurrentView!.SelfHand)
                    {
                        if (!File.Exists(card.Definition.ArtPath)) throw new InvalidOperationException(card.CardId);
                        Console.WriteLine($"PASS {card.CardId} playable={card.CanPlayCard}");
                    }
                    if (!window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"mixed.png")))
                        throw new InvalidOperationException("Capture failed");
                    // A hidden test window receives WM_MOUSELEAVE from Windows.
                    var render=window.OnFrame;
                    window.OnFrame=(w,dt)=>{render?.Invoke(w,dt);board.Move(board.ScreenPoint(810,670));};
                    await Task.Delay(500,timeout.Token);
                    var artillery = feed.CurrentView.SelfHand[3];
                    if (!window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"inspect.png"))
                        || board.Inspected != artillery.Uid || string.IsNullOrWhiteSpace(artillery.Definition.Text))
                        throw new InvalidOperationException("Hover preview failed");
                    Console.WriteLine("PASS inspect effect");
                    if (board.SpriteDraws < 1 || board.Uploads != 0)
                        throw new InvalidOperationException("Unstable sprite cache");
                    Console.WriteLine($"PASS GPU draws={board.SpriteDraws} steady uploads={board.Uploads}");
                    Environment.ExitCode = 0;
                    return;
                }
                void Click(int x,int y)
                {
                    Mouse(0x201,x,y);
                    Mouse(0x202,x,y);
                }
                var taps=new List<TableProp>();
                board.DecorationClicked+=taps.Add;
                var originalSize=window.ClientSize;
                foreach(var size in new[]{new Size(1024,640),originalSize})
                {
                    window.ClientSize=size;
                    await Task.Delay(400,timeout.Token);
                    window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,$"desk-{size.Width}.png"));
                    taps.Clear();
                    Click(165,165); // old helmet position
                    Click(156,524);
                    Click(1128,150);
                    Click(1251,335);
                    Click(1070,320); // empty wood beside the blade
                    if(!taps.SequenceEqual(new[]{TableScene.Helmet,TableScene.Knife,TableScene.Knife}))
                        throw new InvalidOperationException($"Desk interaction failed {size}");
                }
                Console.WriteLine("PASS decoration clicks");
                Click(45,130);
                if(!board.LogOpen) throw new InvalidOperationException("Journal failed");
                Click(45,130);
                Click(1230,32);
                Click(1145,145);
                if(!board.ConfirmingConcede) throw new InvalidOperationException("Concede confirmation missing");
                Click(1010,190);
                if(board.ConfirmingConcede) throw new InvalidOperationException("Dismiss failed");
                Console.WriteLine("PASS journal and concede cancellation");
                var turnBefore=feed.CurrentView!.Turn;
                Mouse(0x201,1187,463);
                Mouse(0x200,1030,400);
                Mouse(0x202,1030,400);
                await Task.Delay(160,timeout.Token);
                if(feed.IsSubmitting || feed.CurrentView?.Turn!=turnBefore || timeline.Busy)
                    throw new InvalidOperationException("Turn ended despite release outside button");
                Console.WriteLine("PASS end turn drag-out cancellation");
                // Reapply the scripted position on frames without moving the user's OS cursor.
                var frame=window.OnFrame;
                var point=board.ScreenPoint(475,667);
                window.OnFrame=(w,dt)=>{frame?.Invoke(w,dt);board.Move(point);};
                try
                {
                    await Task.Delay(360,timeout.Token);
                    var focused=board.Inspected;
                    point=board.ScreenPoint(475,574);
                    await Task.Delay(140,timeout.Token);
                    if(focused==null || board.Inspected!=focused) throw new Exception($"Raised hand lost hover {focused} -> {board.Inspected}, pointer={board.Pointer}");
                }
                finally {window.OnFrame=frame;}
                Console.WriteLine("PASS raised hand hit area");
                Mouse(0x201,475,667);
                Mouse(0x204,475,667);
                Mouse(0x205,475,667);
                Mouse(0x202,475,500);
                if (window.MouseLook || feed.IsSubmitting || feed.CurrentView?.SelfHand.Count != 4)
                    throw new InvalidOperationException("Right-click cancellation or cursor failed");
                Console.WriteLine("PASS cursor and right-click cancel");
                if (!window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"table.png")))
                    throw new InvalidOperationException("D3D capture failed");
                Mouse(0x201,475,667);
                Mouse(0x202,100,400);
                await Task.Delay(350);
                if (feed.IsSubmitting || feed.CurrentView?.SelfHand.Count != 4) throw new InvalidOperationException("cancel failed");
                Mouse(0x201,475,667);
                Mouse(0x200,475,500);
                await Task.Delay(140);
                window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"drag.png"));
                Mouse(0x202,475,500);
                await Wait(() => !feed.IsSubmitting);
                Program.CheckDeployment(feed);
                Mouse(0x201,1187,463);
                Mouse(0x202,1187,463);
                await Wait(() => feed.CurrentView is { Turn: >= 3, ActivePlayerSide: "self" });
                Console.WriteLine($"PASS AI turn, draws={window.LastVisible}, frame={window.FrameMs:F1} ms");
                void OnCard(int message,string uid)
                {
                    var p=board.CenterOf(uid);
                    SendMessage(window.Handle,message,message==0x202?0:1,p.X | (p.Y << 16));
                }
                OnCard(0x201,feed.CurrentView!.SelfLine.Single().Uid);
                Mouse(0x202,800,350);
                await Wait(() => !feed.IsSubmitting);
                var view = feed.CurrentView!;
                if (view.SelfLine.Single().Zone != "frontline")
                    throw new InvalidOperationException(feed.LastRejectionReason ?? "Move failed");
                await Wait(()=>Math.Abs(board.FrontHeight-248)<1);
                window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"player-zone.png"));
                Console.WriteLine("PASS move and front seam");
                Mouse(0x201,1187,463);
                Mouse(0x202,1187,463);
                await Wait(() => feed.CurrentView is { Turn: >= 5, ActivePlayerSide: "self" });
                view = feed.CurrentView!;
                if (view.SelfLine.Any(c=>c.Zone=="frontline") && view.EnemyLine.Any(c=>c.Zone=="frontline"))
                    throw new InvalidOperationException("Both sides occupied the frontline");
                Console.WriteLine("PASS frontline exclusive during AI turn");
                var target = view.EnemyLine.FirstOrDefault(c => c.Zone == "frontline") ?? view.EnemyHq!;
                OnCard(0x201,view.SelfLine.Single(c=>c.Zone=="frontline").Uid);
                board.Move(board.CenterOf(target.Uid));
                window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"aim.png"));
                OnCard(0x202,target.Uid);
                await Wait(() => !feed.IsSubmitting);
                var after = feed.CurrentView!;
                var remaining = target.IsHq ? after.EnemyHq : after.EnemyLine.FirstOrDefault(c => c.Uid == target.Uid);
                if (feed.LastRejectionReason != null || remaining?.Health == target.Health)
                    throw new InvalidOperationException(feed.LastRejectionReason ?? "No attack damage");
                Console.WriteLine($"PASS attack {target.Health} -> {remaining?.Health ?? 0}");
                await Task.Delay(270);
                window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"battle.png"));
                await Wait(()=>!timeline.Busy);
                Click(60,210);
                if(!board.LogOpen)throw new InvalidOperationException("Recent card did not open history");
                Console.WriteLine("PASS recent card opens history");
                board.Move(board.ScreenPoint(176,228));
                window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"journal.png"));
                Click(45,130);
                bool sawLoss=false;
                board.MotionShown+=kind=>{
                    if(kind!="finale" || sawLoss) return;
                    sawLoss=true;
                    window.BeginInvoke(()=>window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"defeat.png")));
                };
                Click(1230,32);
                Click(1145,145);
                Click(1145,145);
                await Wait(()=>timeline.View?.Phase=="over");
                if(!sawLoss || timeline.View?.ResultReason!="concede" || timeline.View.ResultTitle!="失败")
                    throw new InvalidOperationException("Defeat hold missing");
                Console.WriteLine("PASS defeat hold after local concession");
                Environment.ExitCode = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { window.Close(); }
        };
    }
}
