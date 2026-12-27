using OpenEngine.Audio;
using Kards.Ui.Contracts;
using Kards.Ui.OrcxBridge;
using Orc.UI.Contracts;
using OpenEngine.Windows;
using System.Collections.Concurrent;

internal static class CombinedCheck
{
    internal static readonly string[] Units=["1_infantry_regiment","506th_airborne","75mm_pack_howitzer","gladiator_mk_i",
        "swordfish_mk_i","bt7","type_97_shinhoto","75mm_pack_howitzer","i16_ishak","polikarpov_po2"];

    public static void Attach(GameWindow3D window,OrcxMatchFeed feed,BattleTimeline timeline,DeploymentBoard board,
        Func<bool> ready,Action<UiCommand?> send)
    {
        Environment.ExitCode=1;
        UiMatchView? previous=null;
        var expected=new ConcurrentQueue<string>();
        var errors=new ConcurrentQueue<string>();
        var types=new ConcurrentDictionary<string,int>();
        int counters=0,paid=0,free=0,frames=0;
        feed.ErrorRaised+=errors.Enqueue;
        feed.SequenceReady+=seq=>{
            var old=previous;
            var view=previous=seq.After;
            if(old==null) return;
            var all=old.SelfLine.Concat(old.EnemyLine).Append(old.SelfHq!).Append(old.EnemyHq!).ToDictionary(c=>c.Uid);
            foreach(var cue in seq.Cues.Where(c=>c.Kind is "move" or "attack"))
            {
                var a=all[(cue.Kind=="move"?cue.Target:cue.Source)!];
                var self=a.OwnerSide=="self";
                var spent=self?old.SelfKredits-view.SelfKredits:old.EnemyKredits-view.EnemyKredits;
                if(spent!=a.EffectiveOpCost) errors.Enqueue($"cost {spent} vs {a.EffectiveOpCost}");
                if(spent>0) paid++; else free++;
                if(cue.Kind=="move") continue;
                var d=all[cue.Target!];
                var type=a.Definition.UnitType;
                types.AddOrUpdate(type,1,(_,n)=>n+1);
                if(type is "tank" or "infantry" && a.Zone!="frontline" && d.Zone!="frontline") errors.Enqueue("range");
                if(type=="bomber" && d.Definition.UnitType!="fighter" &&
                   all.Values.Any(c=>c.OwnerSide==d.OwnerSide && (c.Zone=="frontline")== (d.Zone=="frontline") && c.Definition.UnitType=="fighter"))
                    errors.Enqueue("fighter cover");
                bool counter=!d.IsHq && d.Definition.UnitType!="bomber" && type!="artillery" &&
                    (type!="bomber" || d.Definition.UnitType=="fighter");
                expected.Enqueue(type);
                if(counter) expected.Enqueue(d.Definition.UnitType);
                expected.Enqueue("hit "+d.Uid);
                if(counter) { expected.Enqueue("hit "+a.Uid); counters++; }
                Console.WriteLine($"{old.Turn} {a.OwnerSide} {type}/{a.Zone} -> {(d.IsHq?"HQ":d.Definition.UnitType)}/{d.Zone} K{spent} counter={counter}");
            }
        };
        var saved=new HashSet<string>();
        board.MotionShown+=name=>{
            if(saved.Add(name)) window.BeginInvoke(()=>{
                if(!window.IsDisposed) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,name+".png"));
            });
        };
        int forecasts=0,denials=0,intents=0;
        var mix=new AudioMixer();
        var wave=new MemoryStream();
        var block=new float[2048];
        var pcm=new byte[4096];
        var captureClock=System.Diagnostics.Stopwatch.StartNew();
        long rendered=0;
        float peak=0;
        void MixUntil(long frame)
        {
            while(rendered<frame)
            {
                int count=(int)Math.Min(1024,frame-rendered);
                mix.Mix(block,count);
                for(int i=0;i<count*2;i++)
                {
                    peak=Math.Max(peak,Math.Abs(block[i]));
                    BitConverter.TryWriteBytes(pcm.AsSpan(i*2),AudioMixer.ToPcm16(block[i]));
                }
                wave.Write(pcm,0,count*4);
                rendered+=count;
            }
        }
        board.Sound!.Preview+=(clip,volume,pan)=>{
            MixUntil((long)(captureClock.Elapsed.TotalSeconds*44100));
            mix.Play(clip,volume,pan);
        };
        void SaveMix()
        {
            MixUntil(rendered+44100);
            if(!float.IsFinite(peak)||peak<.02f) throw new Exception("Invalid audio output");
            Console.WriteLine($"stereo peak={peak:F3}");
            using var writer=new BinaryWriter(File.Create(Path.Combine(AppContext.BaseDirectory,"battle-foley.wav")));
            writer.Write("RIFF"u8); writer.Write((int)wave.Length+36); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)2);
            writer.Write(44100); writer.Write(176400); writer.Write((short)4); writer.Write((short)16);
            writer.Write("data"u8); writer.Write((int)wave.Length);
            wave.WriteTo(writer.BaseStream);
            wave.Dispose();
        }
        foreach(var type in new[]{"infantry","fighter","bomber","tank","artillery"})
        {
            var min=DeploymentBoard.Volley.For(type,1);
            var max=DeploymentBoard.Volley.For(type,int.MaxValue);
            if(max!=DeploymentBoard.Volley.For(type,8) || min!=DeploymentBoard.Volley.For(type,int.MinValue) ||
                max.Duration>1.35f || max.Count>11 || max.Kick>18 ||
                type is "infantry" or "fighter" && min.Duration>=max.Duration ||
                type=="tank" && min.Kick>=max.Kick || type=="bomber" && max.Count!=6)
                throw new Exception("Invalid volley limits "+type);
        }
        int landings=0;
        board.Presented+=cue=>{
            if(cue.Kind is "deploy" or "summon" && cue.Card!=null) landings++;
            if(cue.Kind!="deploy" || cue.Card==null) return;
            string file="landing-"+cue.Card.OwnerSide;
            if(saved.Add(file)) window.BeginInvoke(async ()=>{
                await Task.Delay(115);
                if(!window.IsDisposed) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,file+".png"));
            });
        };
        board.Announcing+=kind=>{
            intents++;
            if(saved.Add(kind)) window.BeginInvoke(async ()=>{
                await Task.Delay(235);
                if(!window.IsDisposed) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,kind+".png"));
            });
        };
        var delays=new List<double>();
        board.ReturnFire+=seconds=>{
            delays.Add(seconds);
            if(saved.Add("crossfire")) window.BeginInvoke(async ()=>{
                await Task.Delay(65);
                if(!window.IsDisposed) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"crossfire.png"));
            });
        };
        board.StrikeRendered+=item=>{
            if(!item.StartsWith("hit ") && saved.Add(item))
                window.BeginInvoke(async () => {
                    await Task.Delay(item switch { "bomber"=>485,"fighter"=>375,"tank"=>320,"artillery"=>345,_=>205 });
                    if(!window.IsDisposed) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,item+".png"));
                });
            if(!expected.TryDequeue(out var next)||item!=next) errors.Enqueue($"expected {next} saw {item}");
            frames++;
        };
        window.Shown+=async (_,_)=>{
            try {
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(6));
                while(true)
                {
                    await Task.Delay(35,timeout.Token);
                    if(errors.TryDequeue(out var error)) throw new Exception(error);
                    if(timeline.Busy || feed.IsSubmitting || feed.CurrentView is not {} v) continue;
                    if(v.Phase=="over"){
                        Console.WriteLine($"turn={v.Turn} {v.Outcome} paid={paid} free={free} counters={counters} rendered={frames} types={string.Join(",",types)}");
                        if(types.Count!=5||!expected.IsEmpty||paid*free*counters==0||board.SpriteDraws==0) throw new Exception("Incomplete coverage");
                        Console.WriteLine($"forecasts={forecasts} blocked={denials} intents={intents}");
                        if(!saved.Contains("exchange") || forecasts==0 || denials==0 || !saved.Contains("intent.attack")) throw new Exception("Missing tactical feedback");
                        Console.WriteLine("motion="+string.Join(",",saved.Where(n=>n.StartsWith("turn-")||n.StartsWith("impact-")||n=="draw-flight")));
                        foreach(var motion in types.Keys.Select(type=>"impact-"+type).Concat(["turn-self","turn-enemy","draw-flight"]))
                            if(!saved.Contains(motion)) throw new Exception("Missing animation "+motion);
                        Console.WriteLine("return fire ms="+string.Join(",",delays.Select(d=>(int)(d*1000))));
                        if(delays.Count!=counters || delays.Any(d=>d<0 || d>.25))
                            throw new Exception("Counter was not concurrent");
                        SaveMix();
                        var audio=board.Sound??throw new Exception("No mixer");
                        Console.WriteLine($"landings={landings}/{board.Touchdowns} output={audio.Available} samples={audio.Frames} clips={string.Join(",",audio.Counts)}");
                        if(saved.Contains("fallback-landing") || landings==0 || landings!=board.Touchdowns || audio.Counts.GetValueOrDefault("place")!=landings)
                            throw new Exception("Landing replayed or missing");
                        foreach(var id in types.Keys.SelectMany(k=>new[]{"fire-"+k,"hit-"+k}).Concat(["draw","grip","slide"]))
                            if(!audio.Counts.ContainsKey(id)) throw new Exception("Missing sound "+id);
                        if(saved.Contains("air-overrun")) throw new Exception("Air card left its takeoff range");
                        if(!saved.Contains("finale") || audio.Available && audio.Frames==0)
                            throw new Exception("Missing result hold or silent device");
                        Console.WriteLine("PASS combined window"); Environment.ExitCode=0; break;
                    }
                    if(!ready()) continue;
                    // A casualty can close a gap under the cursor. Aim at the settled slot.
                    await Task.Delay(180,timeout.Token);
                    if(timeline.Busy || !ready() || feed.CurrentView!=v) continue;
                    foreach(var row in new[]{v.SelfLine.Append(v.SelfHq!),v.EnemyLine.Append(v.EnemyHq!)})
                    {
                        var support=row.Where(c=>c.IsHq || c.Zone=="support").OrderBy(c=>c.SlotIndex).ToArray();
                        if(!support.Select(c=>c.SlotIndex).SequenceEqual(Enumerable.Range(0,support.Length)))
                            throw new Exception("Support gap remained");
                    }
                    var actions=feed.CurrentActions;
                    if(denials==0 && v.SelfLine.FirstOrDefault(c=>actions.AttackBlocks.GetValueOrDefault(c.Uid)?.ContainsKey(v.EnemyHq!.Uid)==true) is {} blocked)
                    {
                        board.Press(board.CenterOf(blocked.Uid));
                        board.Move(board.CenterOf(v.EnemyHq!.Uid));
                        window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"blocked.png"));
                        if(board.Blocked==null || board.Reserved!=null || board.Release(board.CenterOf(v.EnemyHq.Uid))!=null)
                            throw new Exception("Blocked attack accepted");
                        denials++;
                    }
                    if(!saved.Contains("exchange") && actions.AttackPreviews.FirstOrDefault(a=>a.DamageToAttacker>0) is {} trade)
                    {
                        board.Press(board.CenterOf(trade.AttackerUid));
                        board.Move(board.CenterOf(trade.DefenderUid));
                        window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"exchange.png"));
                        if(board.Displayed!=trade || trade.AttackerRemaining==null || trade.DefenderRemaining==null)
                            throw new Exception("Exchange forecast missing");
                        saved.Add("exchange");
                        board.Cancel();
                    }
                    bool Missing(string uid)=>!types.ContainsKey(v.SelfLine.Concat(v.SelfHand).First(c=>c.Uid==uid).Definition.UnitType);
                    if(actions.AttackPreviews.OrderByDescending(a=>Missing(a.AttackerUid)).ThenByDescending(a=>a.DefenderUid==v.EnemyHq!.Uid).FirstOrDefault() is {} atk)
                    {
                        var source=board.CenterOf(atk.AttackerUid);
                        var target=board.CenterOf(atk.DefenderUid);
                        board.Press(source);
                        board.Move(target);
                        await Task.Delay(95,timeout.Token);
                        if(saved.Add("preview"+atk.DamageToAttacker)) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"preview"+atk.DamageToAttacker+".png"));
                        if(board.Displayed!=atk || board.Reserved!=(atk.TotalOpCost ?? v.SelfLine.Single(c=>c.Uid==atk.AttackerUid).EffectiveOpCost) ||
                            feed.CurrentView!.SelfKredits!=v.SelfKredits) throw new Exception($"Preview mismatch turn={v.Turn} {atk.AttackerUid} -> {atk.DefenderUid} displayed={board.Displayed} reserved={board.Reserved}");
                        if(forecasts++==0)
                        {
                            board.Cancel();
                            await Task.Delay(100,timeout.Token);
                            if(board.Reserved!=null || feed.CurrentView!.SelfKredits!=v.SelfKredits) throw new Exception("Reservation remained");
                            board.Press(source);
                        }
                        if(board.Release(target) is not AttackUnit cmd) throw new Exception("Release failed");
                        send(cmd);
                    }
                    else if(actions.Moves.FirstOrDefault(m=>v.SelfLine.Any(c=>c.Uid==m.Uid && c.Definition.UnitType is "tank" or "infantry")) is {} move)
                        send(new MoveUnit(move.Uid,move.ToZone));
                    else if(actions.PlayableUids.OrderByDescending(Missing).FirstOrDefault() is {} uid)
                    {
                        var from=board.HandPoint(uid);
                        var to=board.ScreenPoint(landings%3==0?930:landings%3==1?370:640,520);
                        var render=window.OnFrame;
                        var pointer=from;
                        window.OnFrame=(w,dt)=>{render?.Invoke(w,dt);board.Move(pointer);};
                        board.Move(from);
                        if(saved.Add("hand"))
                        {
                            await Task.Delay(320,timeout.Token);
                            if(board.Inspected!=uid) throw new Exception("Hover selected another card");
                            window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"hand.png"));
                        }
                        board.Press(from);
                        pointer=to;
                        board.Move(to);
                        await Task.Delay(150,timeout.Token);
                        if(saved.Add("drag")) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"mixed-drag.png"));
                        window.OnFrame=render;
                        if(board.Release(to) is not PlayCard play || play.Uid!=uid) throw new Exception("Drag failed");
                        send(play);
                    }
                    else send(new EndTurn());
                }
            } catch(Exception ex){ Console.Error.WriteLine(ex); }
            finally { window.Close(); }
        };
    }
}
