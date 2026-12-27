using Kards.Ui.OrcxBridge;
using OpenEngine.Gpu;
using Kards.Ui.Contracts;
using OpenEngine.Render;
using OpenEngine.Windows;
using Orc.UI.Contracts;

internal sealed partial class DeploymentBoard
{
    private readonly Dictionary<(string, int, Rgba), Texture> labels = new();
    private readonly List<(Rectangle Bounds, UiCardView Card, bool Hand)> slots = new();
    private static readonly Rgba Paper = new(235, 227, 201);
    private static readonly Rgba Ink = new(25, 34, 34);
    private static readonly Rgba Gold = new(246, 187, 79);
    private static readonly Rectangle End = new(1105, 438, 153, 50);
    private static readonly Rectangle Support = new(188, 439, 904, 160);
    private static readonly Rectangle Front = new(188, 270, 904, 169);
    private readonly CardFaces faces = new();
    private readonly Dictionary<string,PointF> positions = new();
    private readonly Dictionary<string,int> health = new();
    private readonly List<(Point Position,int Damage,double Start)> hits = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private UiBattleActions actions = new();
    private double previousTime;
    private float ease;
    private string? attacking;
    private Point attackTarget, attackOrigin;
    private string weapon="";
    private double flight;
    private double attackTime;
    private OrcxCue? cue;
    private double cueStart, cueDuration;
    private UiCardView[] drawnCards = [];
    private readonly HashSet<string> presentedDraws = new();
    private readonly Dictionary<string,string> movedZones=new();
    private string? moving;
    private Point moveStart;
    private UiCardView PresentedZone(UiCardView card) =>
        movedZones.TryGetValue(card.Uid,out var zone) ? card with {Zone=zone} : card;
    private readonly HashSet<string> spentCards=new();
    private readonly HashSet<string> stagedDeath = new();
    private readonly Dictionary<string,UiCardView> stagedDeployments = new();
    private readonly Dictionary<string,int> stagedHealth = new();
    private readonly List<(Rectangle Bounds,string Id)> choiceBounds = new();
    private readonly HashSet<string> selected = new();
    private string? choiceId;
    public UiTargetRequest? Choice { get; set; }

    public IReadOnlyDictionary<string,IReadOnlyList<string>>? Pick(Point p)
    {
        Move(p);
        if (Choice?.Slots is not { Count: 1 } slots) return null;
        var slot=slots[0];
        var id=choiceBounds.LastOrDefault(c=>c.Bounds.Contains(Pointer)).Id;
        if (id==null) return null;
        if (!selected.Add(id)) selected.Remove(id);
        return selected.Count>=slot.Max
            ? new Dictionary<string,IReadOnlyList<string>> { [slot.Name]=selected.ToArray() } : null;
    }

    internal event Action<OrcxCue>? Presented;
    public double PlayCue(OrcxCue next, UiMatchView after)
    {
        cue=next;
        Remember(next,after);
        inspected=null;
        if(next.Kind is "countermeasure.triggered" or "order.played" or "order.countered" && next.Target!=null)
            spentCards.Add(next.Target);
        Presented?.Invoke(next);
        cueStart=Now;
        moving=null;
        cueResult=after;
        drawnCards=next.Kind=="draw"
            ? after.SelfHand.Where(c=>next.Target!.Split(',').Contains(c.Uid)).ToArray() : [];
        foreach (var drawn in drawnCards) presentedDraws.Add(drawn.Uid);
        var target=slots.FirstOrDefault(s=>s.Card.Uid==next.Target);
        cueDuration=next.Kind switch
        {
            "attack"=>.19, "deploy" or "move"=>.28, "damage"=>.19, "death"=>.25,
            "effect"=>.17, "draw"=>.31*drawnCards.Length, _=>.54
        };
        if (next.Kind is "attack" or "retaliation" or "ambush" && target.Card!=null)
        {
            attacking=next.Source;
            attackTarget=new(target.Bounds.X+56,target.Bounds.Y+75);
            var source=slots.FirstOrDefault(s=>s.Card.Uid==attacking);
            attackOrigin=new(source.Bounds.X+56,source.Bounds.Y+75);
            weapon=source.Card?.Definition.UnitType ?? "";
            flight=cueDuration=weapon switch { "fighter"=>.39,"bomber"=>.49,"artillery"=>.43,"tank"=>.32,_=>.28 };
            attackTime=Now;
        }
        if (next.Kind=="damage" && target.Card!=null && next.Amount>0)
        {
            var id=target.Card.Uid;
            StrikeRendered?.Invoke("hit "+id);
            int before=stagedHealth.GetValueOrDefault(id,target.Card.Health ?? 0);
            int remaining=next.Remaining ?? Math.Max(0,before-next.Amount);
            if (before>remaining) hits.Add((new(target.Bounds.X+56,target.Bounds.Y+46),before-remaining,Now));
            stagedHealth[id]=health[id]=remaining;
        }
        if (next.Kind=="death" && target.Card!=null && stagedDeath.Add(target.Card.Uid))
            fallen.Add((target.Card,target.Bounds.Location,Now));
        if (next.Kind=="move" && target.Card!=null)
        {
            var destination=after.EnemyLine.Concat(after.SelfLine).FirstOrDefault(c=>c.Uid==next.Target);
            if(destination!=null)
            {
                moving=destination.Uid;
                moveStart=target.Bounds.Location;
                movedZones[moving]=destination.Zone;
            }
        }
        if (next.Kind is "deploy" or "summon" && next.Card is { } deployed)
        {
            BeginLanding(deployed,target.Bounds);
            stagedDeployments[deployed.Uid]=deployed with { Zone=after.SelfLine.Concat(after.EnemyLine).FirstOrDefault(c=>c.Uid==deployed.Uid)?.Zone ?? "support" };
        }
        return cueDuration;
    }

    private void DrawCue()
    {
        if (cue==null || Now-cueStart>=cueDuration) return;
        float t=Smooth(Progress(Now-cueStart,cueDuration));
        var bounds=slots.FirstOrDefault(s=>s.Card.Uid==cue.Target).Bounds;
        if (cue.Kind is "blitz.action" or "fury.action" && !bounds.IsEmpty)
        {
            Corners(bounds,Gold);
            Text(cue.Kind=="blitz.action"?"闪击":"狂怒 · 再攻击",640,249,18,Gold);
        }
        if (cue.Kind=="clear" && !bounds.IsEmpty) Text("烟幕解除",bounds.X+56,bounds.Y+52,17,Gold);
        if (cue.Kind=="ambush") Text("伏击 · 先手",attackOrigin.X,attackOrigin.Y-52,19,Gold);
        if (cue.Kind=="armor" && !bounds.IsEmpty)
        {
            Corners(bounds,Gold);
            Text($"重甲  −{cue.Amount}",bounds.X+56,bounds.Y+48-(int)(t*20),19,Gold);
        }
        if (cue.Kind is "destruction" or "chain")
        {
            string name=cue.Card?.Definition.Name ?? lastView?.SelfLine.Concat(lastView.EnemyLine)
                .FirstOrDefault(c=>c.Uid==cue.Source)?.Definition.Name ?? "";
            Text((cue.Kind=="destruction"?"亡计  ":"连锁  ")+name,640,250,19,Gold);
            if (!bounds.IsEmpty) Corners(bounds,Gold);
        }
        if (cue.Kind=="retaliation")
            Text("反击",attackOrigin.X,attackOrigin.Y-64,19,Gold);
        if (cue.Kind is "order.played" or "order.countered" or "countermeasure.triggered" or "armed" or "disarmed" && cue.Card!=null)
        {
            Card(cue.Card,(int)float.Lerp(594,561,t),270,true,0,true,1.1f);
            Text(cue.Kind switch { "countermeasure.triggered"=>"反制触发", "order.countered"=>"指令被反制",
                "armed"=>"反制已武装", "disarmed"=>"解除反制", _=>"指令" },640,249,20,Gold);
        }
        if (cue.Kind=="summon" && !bounds.IsEmpty) Text("召集",bounds.X+56,bounds.Y+52,18,Gold);
        if (cue.Kind=="effect" && !bounds.IsEmpty)
            Text("效果触发",bounds.X+56,bounds.Y-15,18,Gold);
        if (drawnCards.Length>0)
        {
            double elapsed=Now-cueStart;
            int step=Math.Min(drawnCards.Length-1,(int)(elapsed/.31));
            float f=Smooth(Progress(elapsed-step*.31,.31));
            var hand=cueResult!.SelfHand;
            int index=hand.TakeWhile(c=>c.Uid!=drawnCards[step].Uid).Count();
            float d=index-(hand.Count-1)*.5f;
            float gap=Math.Min(98f,590f/Math.Max(1,hand.Count-1));
            Card(drawnCards[step],(int)float.Lerp(1133,568+gap*d,f),
                (int)(float.Lerp(600,628+Math.Abs(d)*7,f)-112*MathF.Sin(f*MathF.PI)),false,float.Lerp(.70f,d*.042f,f),true,1,-MathF.Cos(f*MathF.PI));
        }
    }

    private void DrawChoice()
    {
        choiceBounds.Clear();
        if (Choice?.RequestId!=choiceId) { selected.Clear(); choiceId=Choice?.RequestId; }
        if (Choice?.Slots is not { Count: 1 } slots) return;
        var slot=slots[0];
        Fill(new(355,226,570,45),Ink);
        Text(string.IsNullOrEmpty(Choice.Prompt) ? $"选择目标  {selected.Count}/{slot.Max} · Esc 取消" : Choice.Prompt,640,247,18,Paper);
        int i=0;
        foreach (var option in slot.Allowed)
        {
            var bounds=this.slots.FirstOrDefault(s=>s.Card.Uid==option.Id).Bounds;
            if (bounds.IsEmpty)
            {
                bounds=new Rectangle(340+(i%3)*202,280+(i/3)*38,198,35);
                i++;
                Fill(bounds,Ink);
                Text(option.Label,bounds.X+99,bounds.Y+17,14,Paper);
            }
            Fill(new(bounds.X,bounds.Bottom-4,bounds.Width,4),selected.Contains(option.Id) ? Paper : Gold);
            choiceBounds.Add((bounds,option.Id));
        }
    }
    private UiCardView? held;
    private bool fromHand;
    private double pickedUp;
    private Point pickupOrigin;
    private float pickupZoom;
    private float tilt;
    private Point grab;
    private double lastDrag;
    private Point DragCenter=>new(Pointer.X-(int)(grab.X*MathF.Cos(tilt)-grab.Y*MathF.Sin(tilt)),
                                  Pointer.Y-(int)(grab.Y*MathF.Cos(tilt)+grab.X*MathF.Sin(tilt)));
    private float desiredTilt;
    private UiMatchView? lastView;
    private UiMatchView? cueResult;
    private readonly Dictionary<string,double> arrivals = new();
    private readonly Dictionary<string,double> landings = new();
    private readonly HashSet<string> handIds = new();
    private readonly List<(UiCardView Card,Point Point,double Time)> fallen = new();
    private static float Progress(double elapsed,double duration) => (float)Math.Clamp(elapsed/duration,0,1);
    private static float Smooth(float t) => t*t*(3-2*t);
    private double Now => clock.Elapsed.TotalSeconds;
    private float scale = 1;
    private Point origin;
    private SpritePass? gpu;
    public int SpriteDraws => gpu?.Draws ?? 0;
    public int Uploads => gpu?.Uploads ?? 0;
    public Point Pointer { get; private set; }

    public Point ScreenPoint(int x, int y) => new(origin.X + (int)(x * scale), origin.Y + (int)(y * scale));
    public void Move(Point p)
    {
        var old = Pointer;
        Pointer = new Point((int)((p.X-origin.X)/scale), (int)((p.Y-origin.Y)/scale));
        if (held != null && fromHand && Pointer!=old)
        {
            desiredTilt=Math.Clamp((Pointer.X-old.X)/(float)Math.Clamp(Now-lastDrag,.002,.08)*.000065f,-.09f,.09f);
            lastDrag=Now;
        }
    }
    public void Cancel()
    {
        endPressed=false;
        panel=0;
        if (held != null && fromHand && Pointer.X>=0 && Pointer.Y>=0)
            positions[held.Uid] = new(DragCenter.X-72,DragCenter.Y-101);
        held = null;
    }

    internal Point HandPoint(string id)
    {
        var r=slots.Single(s=>s.Hand && s.Card.Uid==id).Bounds;
        return ScreenPoint(r.X+28,r.Y+32);
    }

    public void Leave()
    {
        if (held == null) Pointer = new(-500,-500);
    }

    internal event Action<int>? DecorationClicked;
    private (Rectangle Bounds, UiCardView Card, bool Hand) Hit()
    {
        var slot=slots.LastOrDefault(s=>s.Bounds.Contains(Pointer));
        if(slot.Card!=null || inspected==null || panel!=0) return slot;
        return slots.LastOrDefault(s=>s.Hand && s.Card.Uid==inspected &&
            new Rectangle(previewCenter.X-72,previewCenter.Y-101,144,202).Contains(Pointer));
    }

    public UiCommand? Press(Point p)
    {
        Move(p);
        if (attacking != null && Now-attackTime < flight+.18) return null;
        if (PanelPress(out var command)) return command;
        if(End.Contains(Pointer))
        {
            endPressed=actions.CanEndTurn && held==null;
            return null;
        }
        var slot = Hit();
        if(slot.Card==null)
        {
            if(new Rectangle(126,127,78,75).Contains(Pointer)) DecorationClicked?.Invoke(165);
            if(new Rectangle(90,452,150,85).Contains(Pointer)) DecorationClicked?.Invoke(495);
        }
        if (slot.Card is { OwnerSide: "self", IsHq: false } card && (!slot.Hand || card.CanPlayCard))
        {
            held = card;
            fromHand = slot.Hand;
            pickedUp = Now;
            pickupZoom = inspected == card.Uid ? previewZoom : 1;
            pickupOrigin = inspected == card.Uid ? previewCenter : new(slot.Bounds.X+72,slot.Bounds.Y+101);
            // Pull a grabbed card towards its centre so its fan overlap cannot
            // turn into a large cursor offset on a fast drag.
            grab=new(Math.Clamp((Pointer.X-pickupOrigin.X)/3,-20,20),
                Math.Clamp((Pointer.Y-pickupOrigin.Y)/3,-24,24));
            lastDrag=Now;
            tilt = desiredTilt = 0;
        }
        return null;
    }

    public UiCommand? Release(Point p)
    {
        Move(p);
        if(endPressed)
        {
            endPressed=false;
            return End.Contains(Pointer) && panel==0 && actions.CanEndTurn?new EndTurn():null;
        }
        var card = held;
        if (card == null) return null;
        Cancel();
        var target = slots.LastOrDefault(s => s.Bounds.Contains(Pointer)).Card;
        if (fromHand)
        {
            if (card.Definition.CardType=="unit")
            {
                if (!Support.Contains(Pointer)) return null;
                int index=slots.Count(s=>!s.Hand && !s.Card.IsHq && s.Card.OwnerSide=="self" &&
                    s.Card.Zone=="support" && s.Bounds.X+s.Bounds.Width/2<Pointer.X);
                releasePose=(card.Uid,DragCenter,tilt);
                return new PlayCard(card.Uid,index);
            }
            var candidates=actions.OrderTargets.FirstOrDefault(o=>o.Uid==card.Uid);
            if (target!=null && candidates?.TargetUids.Contains(target.Uid)==true)
                return new PlayCard(card.Uid,TargetUid:target.Uid);
            if (candidates!=null) return null;
            return Support.Contains(Pointer) || Front.Contains(Pointer) ? new PlayCard(card.Uid) : null;
        }
        if (target?.OwnerSide == "enemy")
        {
            return Forecast(card.Uid,target.Uid)!=null ? new AttackUnit(card.Uid,target.Uid) : null;
        }
        return Front.Contains(Pointer) && CanAdvance(card.Uid) ? new MoveUnit(card.Uid,"frontline") : null;
    }

    private void Fill(Rectangle r, Rgba color)
    {
        var p = ScreenPoint(r.X,r.Y);
        gpu?.Draw(null,p.X+r.Width*scale/2,p.Y+r.Height*scale/2,r.Width*scale,r.Height*scale,0,color);
    }

    private void Text(string value, int x, int y, int size, Rgba color,float squash=1)
    {
        int height = Math.Max(10,(int)(size * scale));
        var key = (value,height,color);
        if (!labels.TryGetValue(key,out var texture))
        {
            if (labels.Count >= 256) labels.Clear();
            labels[key] = texture = BattleFiles.Label(value,height,color);
        }
        var p = ScreenPoint(x,y);
        gpu?.Draw(texture,p.X,p.Y,texture.Width,texture.Height*squash);
    }

    private void PaperShadow(float cx,float cy,float w,float h,float angle,float height,float alpha=1)
    {
        float lift=height*scale;
        float blur=lift*1.32f+6*scale;
        gpu?.Draw(shadow,cx+lift*.72f,cy+lift*1.12f,w*1.11f+blur,h*1.11f+blur,angle,
            new Rgba(15,9,4,(byte)(156*alpha)));
        if(height<5)
            gpu?.Draw(null,cx+1.5f*scale,cy+2.4f*scale,w,h,angle,new Rgba(10,6,3,(byte)(175*alpha)));
    }

    private void Card(UiCardView card,int x,int y,bool active,float angle=0,bool full=false,float zoom=1,float flip=1,float opacity=1)
    {
        float w=(full ? 144 : 112)*zoom*scale;
        float h=(full ? 202 : 150)*zoom*scale;
        float cx=origin.X+x*scale+w/2, cy=origin.Y+y*scale+h/2;
        w*=Math.Max(.018f,Math.Abs(flip));
        bool raised=held?.Uid==card.Uid || zoom>1 || inspected==card.Uid && full;
        float lift=raised ? Math.Min(18,9*zoom) : 2.5f;
        PaperShadow(cx,cy,w,h,angle,lift,opacity);
        if(active)
        {
            var tone=full ? Gold : Mint;
            gpu?.Draw(shadow,cx,cy,w+24*scale,h+24*scale,angle,new Rgba(tone.R,tone.G,tone.B,(byte)(96*opacity)));
            gpu?.Draw(null,cx,cy,w+4*scale,h+4*scale,angle,new Rgba(tone.R,tone.G,tone.B,(byte)(255*opacity)));
        }
        if (flip<0)
        {
            gpu?.Draw(BattleArt.Back,cx,cy,w,h,angle);
        }
        else
        {
            bool ready=card.OwnerSide=="self" && !card.IsHq && (full ? card.CanPlayCard :
                CanAdvance(card.Uid) || actions.AttackPreviews.Any(a=>a.AttackerUid==card.Uid));
            gpu?.Draw(faces.Get(card,full,ready:ready),cx,cy,w,h,angle,new Rgba(255,255,255,(byte)(255*opacity)));
        }
    }

    // During a deploy cue the timeline is still showing the previous snapshot.
    // Use the resolved order only for positioning, never for stats or visibility.
    private IEnumerable<UiCardView> Formation(IEnumerable<UiCardView> source,bool self)
    {
        if((stagedDeployments.Count==0 && movedZones.Count==0) || cueResult==null) return source;
        var order=(self?cueResult.SelfLine:cueResult.EnemyLine).Select(c=>c.Uid).ToList();
        return source.OrderBy(c=>{int i=order.IndexOf(c.Uid);return i<0?int.MaxValue:i;});
    }

    private void Row(IEnumerable<UiCardView> source,int y,bool hand=false)
    {
        var cards=source.ToArray();
        float gap=Math.Min(hand ? 98f : 119f,(hand ? 590f : 790f)/Math.Max(1,cards.Length-1));
        for (int i=0;i<cards.Length;i++)
        {
            var card=cards[i];
            if (!hand && stagedDeath.Contains(card.Uid)) continue;
            if (stagedHealth.TryGetValue(card.Uid,out int shown)) card=card with { Health=shown };
            float relative=i-(cards.Length-1)*.5f;
            var rest=new PointF((hand ? 568 : 584)+relative*gap,y+(hand ? Math.Abs(relative)*7 : 0));
            var dest=rest;
            if(hand && inspected==card.Uid && held==null && panel==0)
                dest.Y-=90;
            if (hand && inspected != null && held == null)
            {
                int focus=Array.FindIndex(cards,c=>c.Uid==inspected);
                if (focus>=0) dest.X+=Math.Sign(i-focus)*12;
            }
            if (!hand && landing?.Card.Uid==card.Uid && Now-cueStart<cueDuration)
            {
                positions[card.Uid]=dest;
                landingTarget=new((int)dest.X+56,(int)dest.Y+75);
                slots.Add((new Rectangle((int)dest.X,(int)dest.Y,112,150),card,false));
                continue;
            }
            if (!positions.TryGetValue(card.Uid,out var pos))
            {
                pos=dest;
                if (hand && previousHand && !presentedDraws.Remove(card.Uid)) arrivals[card.Uid]=Now;
                if (!hand && previousHand && !card.IsHq)
                {
                    pos=new PointF(584,-130);
                    landings[card.Uid]=Now;
                }
            }
            if (!hand && handIds.Contains(card.Uid)) landings.TryAdd(card.Uid,Now);
            float flip=1, zoom=1;
            float rotation=hand ? relative*.042f : 0;
            if (!hand && moving==card.Uid && Now-cueStart<cueDuration)
            {
                float t=Smooth(Progress(Now-cueStart,cueDuration));
                float lift=MathF.Sin(t*MathF.PI);
                pos=new PointF(float.Lerp(moveStart.X,dest.X,t),float.Lerp(moveStart.Y,dest.Y,t));
                zoom=1+.085f*lift;
                rotation=.022f*lift*Math.Sign(dest.X-moveStart.X);
            }
            else if (hand && arrivals.TryGetValue(card.Uid,out double start))
            {
                float t=Progress(Now-start,.46);
                float f=Smooth(t);
                pos=new PointF(float.Lerp(1133,dest.X,f),float.Lerp(600,dest.Y,f)-72*MathF.Sin(t*MathF.PI));
                flip=-MathF.Cos(MathF.PI*Progress(t,.68));
                rotation+=.19f*(1-f);
                if (t>=1) arrivals.Remove(card.Uid);
            }
            else
            {
                pos=new PointF(pos.X+(dest.X-pos.X)*ease,pos.Y+(dest.Y-pos.Y)*ease);
            }
            if (landings.TryGetValue(card.Uid,out var landed))
            {
                float t=Progress(Now-landed,.32);
                zoom=1+.36f*(1-Smooth(Math.Min(1,t*1.5f)))-.055f*MathF.Sin(MathF.PI*Progress(t-.66,.34));
                if (t>=1) landings.Remove(card.Uid);
            }
            positions[card.Uid]=pos;
            int x=(int)pos.X-(int)((zoom-1)*56), top=(int)pos.Y-(int)((zoom-1)*75);
            if (card.Uid==attacking)
            {
                float t=Progress(Now-attackTime,flight);
                float settle=1-Smooth(Progress(Now-attackTime-flight,.18));
                float travel=weapon switch
                {
                    "infantry"=>t<.25f ? -.05f*Smooth(4*t) : float.Lerp(-.05f,.32f,Smooth((t-.25f)/.75f)),
                    "tank"=>.14f*Smooth(t)-.055f*MathF.Sin(MathF.PI*Progress(t-.4,.4)),
                    "artillery"=>-.055f*MathF.Sin(MathF.PI*t),
                    _=>.05f*MathF.Sin(MathF.PI*t)
                };
                x+=(int)((attackTarget.X-attackOrigin.X)*travel*settle);
                top+=(int)((attackTarget.Y-attackOrigin.Y)*travel*settle);
            }
            if (cue is { Kind:"damage" } && cue.Target==card.Uid)
                x+=(int)(6*MathF.Sin(Progress(Now-cueStart,.19)*MathF.Tau*2)*(1-Progress(Now-cueStart,.19)));
            if (card.Health is int hp)
            {
                if (health.TryGetValue(card.Uid,out int before) && before>hp)
                    hits.Add((new(x+48,top+35),before-hp,clock.Elapsed.TotalSeconds));
                health[card.Uid]=hp;
            }
            // Keep the resting hand hit area stable as adjacent cards move aside.
            var bounds=hand ? new Rectangle((int)rest.X,(int)rest.Y,144,202) : new Rectangle(x,top,112,150);
            if (!arrivals.ContainsKey(card.Uid)) slots.Add((bounds,card,hand));
            if (hand && held?.Uid==card.Uid) continue;
            if (hand && held == null && inspected==card.Uid && panel==0 && (bounds.Contains(Pointer) || new Rectangle(previewCenter.X-72,previewCenter.Y-101,144,202).Contains(Pointer))) continue;
            bool lit=hand ? card.CanPlayCard : held != null && (fromHand
                ? actions.OrderTargets.Any(o=>o.Uid==held.Uid && o.TargetUids.Contains(card.Uid))
                : actions.AttackPreviews.Any(a=>a.AttackerUid==held.Uid && a.DefenderUid==card.Uid));
            Card(card,x,top,lit,rotation,hand,zoom,flip);
            if (!hand && !card.IsHq && (moving!=card.Uid || Now-cueStart>=cueDuration)) Traits(card,x,top);
            if (card.IsCounterArmed) Text("已武装",x+72,top+43,16,Gold);
        }
    }

    private bool previousHand;
    private string? inspected;
    private float previewZoom;
    private Point previewCenter;
    private double hoverStart;
    public string? Inspected => inspected;
    private void Feedback()
    {
        foreach (var dead in fallen)
        {
            float t=Progress(Now-dead.Time,.34);
            Card(dead.Card,dead.Point.X,dead.Point.Y+(int)(35*t*t),false,.16f*t,false,1,1,1-t);
        }
        fallen.RemoveAll(d=>Now-d.Time>.34);
        foreach (var hit in hits)
        {
            var age=clock.Elapsed.TotalSeconds-hit.Start;
            Text($"−{hit.Damage}",hit.Position.X,hit.Position.Y-(int)(age*90),32,new(255,110,78));
        }
        hits.RemoveAll(hit=>clock.Elapsed.TotalSeconds-hit.Start>.85);
        if (panel!=0 || cue!=null && Now-cueStart<cueDuration) return;
        if (attacking != null && Now-attackTime < flight+.18) return;
        if (held == null)
        {
            var hover=Hit();
            var next = hover.Card is { IsHq:false } ? hover.Card.Uid : null;
            if (next != inspected)
            {
                inspected=next;
                hoverStart=clock.Elapsed.TotalSeconds;
            }
            if (hover.Card != null && next != null)
            {
                float progress=Progress(Now-hoverStart,.155);
                float t=1-MathF.Pow(1-progress,3);
                if(hover.Hand)
                {
                    int raisedY=hover.Bounds.Y-(int)(90*t);
                    float angle=(hover.Bounds.X-568f)/Math.Min(98f,590f/Math.Max(1,handIds.Count-1))*.042f;
                    Card(hover.Card,hover.Bounds.X,raisedY,hover.Card.CanPlayCard,angle*(1-t),true);
                    previewCenter=new(hover.Bounds.X+72,raisedY+101);
                    previewZoom=1;
                    float reveal=Smooth(Progress(Now-hoverStart-.095,.115));
                    if(reveal<=0) return;
                    int px=hover.Bounds.X<568?Math.Max(710,hover.Bounds.Right+18):Math.Min(210,hover.Bounds.Left-378);
                    float size=2.5f-.18f*(1-reveal);
                    Card(hover.Card,Math.Clamp(px,14,906)+(int)(72*(2.5f-size)),105+(int)(24*(1-reveal)),
                        hover.Card.CanPlayCard,0,true,size,1,reveal);
                    return;
                }
                float zoom=float.Lerp(.78f,2.5f,t);
                int tx=hover.Bounds.X<640 ? hover.Bounds.Right+20 : hover.Bounds.Left-380;
                int ty=hover.Bounds.Y-176;
                int x=(int)float.Lerp(hover.Bounds.X,Math.Clamp(tx,14,906),t);
                int y=(int)float.Lerp(hover.Bounds.Y,Math.Clamp(ty,12,202),t);
                previewZoom=zoom;
                previewCenter=new(x+(int)(72*zoom),y+(int)(101*zoom));
                Card(hover.Card,x,y,false,0,true,zoom);
            }
            return;
        }
        inspected=null;
        if (fromHand)
        {
            var order=actions.OrderTargets.FirstOrDefault(o=>o.Uid==held.Uid);
            if(order!=null && Pointer.Y<600)
            {
                var dest=slots.LastOrDefault(s=>!s.Hand && s.Bounds.Contains(Pointer));
                bool valid=dest.Card!=null && order.TargetUids.Contains(dest.Card.Uid);
                foreach(var s in slots.Where(s=>!s.Hand && order.TargetUids.Contains(s.Card.Uid))) Corners(s.Bounds,Mint);
                var start=slots.FirstOrDefault(s=>s.Card.Uid==held.Uid).Bounds;
                Card(held,start.X,start.Y,true,0,true);
                Vector(new(start.X+72,start.Y+25),valid?new(dest.Bounds.X+56,dest.Bounds.Y+75):Pointer,
                    valid?Mint:dest.Card==null?Gold:Danger,lockOn:valid);
                Text(valid?dest.Card!.Definition.Name:"选择一个单位",640,250,18,Gold);
                return;
            }
            if(held.Definition.CardType=="counter") Text(held.IsCounterArmed?"解除反制":"武装反制",640,250,18,Gold);
            float t=1-MathF.Pow(1-Progress(Now-pickedUp,.105),3);
            tilt=float.Lerp(tilt,desiredTilt,ease);
            desiredTilt*=MathF.Sqrt(1-ease);
            float zoom=float.Lerp(pickupZoom,1.05f,t);
            int x=(int)(float.Lerp(pickupOrigin.X,DragCenter.X,t)-72*zoom);
            int y=(int)(float.Lerp(pickupOrigin.Y,DragCenter.Y,t)-101*zoom);
            Card(held,x,y,true,tilt,true,zoom);
            return;
        }
        Aim();
    }

    public void Draw(int width,int height, UiMatchView? view, string? status, UiBattleActions? available = null, SpritePass? sprites=null)
    {
        if (available != null) actions=available;
        double now=clock.Elapsed.TotalSeconds;
        ease=1-MathF.Exp(-18*(float)(now-previousTime));
        previousTime=now;
        gpu = sprites;
        scale = Math.Min(width/1280f,height/720f);
        origin = new((int)((width-1280*scale)/2),(int)((height-720*scale)/2));

        if (attacking != null && Now-attackTime>=flight+.18) attacking=null;
        if (view!=null && lastView!=null && view!=lastView)
        {
            var alive=view.SelfLine.Concat(view.EnemyLine).Select(c=>c.Uid).ToHashSet();
            foreach (var old in slots.Where(s=>!s.Hand && !s.Card.IsHq && !alive.Contains(s.Card.Uid)))
            {
                if (!stagedDeath.Contains(old.Card.Uid)) fallen.Add((old.Card,old.Bounds.Location,Now));
                positions.Remove(old.Card.Uid);
                health.Remove(old.Card.Uid);
            }
        }
        if (view!=lastView) { spentCards.Clear(); stagedDeath.Clear(); stagedHealth.Clear(); stagedDeployments.Clear(); movedZones.Clear(); }
        lastView=view;
        slots.Clear();
        if (view == null)
        {
            Text(status ?? "正在加载对局…",640,360,24,Paper);
            return;
        }
        var self = view.ActivePlayerSide == "self";
        var finished = view.Phase == "over";
        var fixedOrigin=origin;
        var shake=ImpactOffset();
        origin.Offset((int)(shake.X*scale),(int)(shake.Y*scale));
        // Keep the previous snapshot's stats until their own cues, but move each
        // unit into its actual slot now so a following effect cannot snap it back.
        var units=view.EnemyLine.Concat(view.SelfLine).Concat(stagedDeployments.Values)
            .Where(c=>!stagedDeath.Contains(c.Uid)).Select(PresentedZone).ToArray();
        var front=units.Where(c=>c.Zone=="frontline").ToArray();
        Desk(view,front.FirstOrDefault()?.OwnerSide);
        Row(Formation(units.Where(c=>c.OwnerSide=="enemy" && c.Zone!="frontline"),false)
            .Concat(new[]{view.EnemyHq}.OfType<UiCardView>()),82);
        Row(front,273);
        Row(Formation(units.Where(c=>c.OwnerSide=="self" && c.Zone!="frontline"),true)
            .Concat(new[]{view.SelfHq}.OfType<UiCardView>()),443);
        Row(view.SelfHand.Where(c=>!spentCards.Contains(c.Uid) && !stagedDeployments.ContainsKey(c.Uid)),628,true);
        handIds.Clear();
        foreach (var c in view.SelfHand) handIds.Add(c.Uid);
        previousHand=true;
        Budget(view);
        TurnButton(self,finished);

        if (finished) status = view.ResultTitle ?? "对局结束";
        if (!string.IsNullOrEmpty(status))
        {
            Fill(new(220,224,840,40),Ink);
            Text(status,640,244,16,Paper);
        }
        RenderLanding();
        DrawStrike();
        Feedback();
        DrawCue();
        Intent();
        origin=fixedOrigin;
        DrawChoice();
        Panels();
    }
}









