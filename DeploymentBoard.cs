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
    private static readonly Rgba Gold = new(228, 183, 107);
    private static readonly Rectangle End = new(1120, 445, 135, 37);
    private static readonly Rectangle Support = new(188, 439, 904, 160);
    private static readonly Rectangle Front = new(188, 270, 904, 169);
    private readonly CardFaces faces = new();
    private readonly Dictionary<string,PointF> positions = new();
    private readonly Dictionary<string,int> health = new();
    private readonly List<(string Id,Point Position,int Damage,double Start)> hits = new();
    private readonly Dictionary<string,double> hitRings = new();
    private int orderStage;
    private const double OrderCueSeconds = 1.36;
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private UiBattleActions actions = new();
    private double previousTime;
    private float ease;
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
        if(next.Kind is "deploy" or "summon" && next.Card is {} unit &&
           stagedDeployments.ContainsKey(unit.Uid) && !stagedDeath.Contains(unit.Uid)) return 0;
        cue=next;
        drawsPlayed=0;
        Remember(next,after);
        inspected=null;
        if(next.Kind is "countermeasure.triggered" or "order.played" or "order.countered" && next.Target!=null)
            spentCards.Add(next.Target);
        Presented?.Invoke(next);
        cueStart=Now;
        orderStage = 0;
        moving=null;
        cueResult=after;
        drawnCards=next.Kind=="draw"
            ? after.SelfHand.Where(c=>next.Target!.Split(',').Contains(c.Uid)).ToArray() : [];
        foreach (var drawn in drawnCards) presentedDraws.Add(drawn.Uid);
        var target=slots.FirstOrDefault(s=>s.Card.Uid==next.Target);
        cueDuration=next.Kind switch
        {
            "attack"=>.19, "deploy" or "move"=>.46, "damage"=>.45, "death"=>.52,
            "order.played" or "order.countered"=>OrderCueSeconds,
            "removed"=>.46,
            "effect"=>.32, "intent.attack" or "intent.move" or "intent.deploy"=>.86, "draw"=>drawnCards.Length==0?0:DrawSeconds+DrawDelay*(drawnCards.Length-1), _=>.54
        };
        if (next.Kind is "attack" or "retaliation" or "ambush" && target.Card!=null)
        {
            var source=slots.FirstOrDefault(s=>s.Card.Uid==next.Source);
            if(source.Card!=null)
            {
                primary=MakeShot(source.Card,target.Card.Uid,new(source.Bounds.X+56,source.Bounds.Y+75),
                    new(target.Bounds.X+56,target.Bounds.Y+75),cueStart);
                reply=null;
                cueDuration=primary.Pattern.Duration;
            }
        }
        if (next.Kind=="damage" && target.Card!=null && next.Amount>0)
        {
            var id=target.Card.Uid;
            StrikeRendered?.Invoke("hit "+id);
            int before=stagedHealth.GetValueOrDefault(id,target.Card.Health ?? 0);
            int remaining=next.Remaining ?? Math.Max(0,before-next.Amount);
            // Badge shows the cue's actual damage amount (e.g. the random share from Maginot) and sits above the unit,
            // instead of being capped by remaining health and buried in the card title.
            hits.Add((id,new(target.Bounds.X+56,target.Bounds.Y-6),Math.Max(1,next.Amount),Now));
            hitRings[id]=Now;
            stagedHealth[id]=health[id]=remaining;
        }
        if (next.Kind=="death" && target.Card!=null && stagedDeath.Add(target.Card.Uid))
            fallen.Add((target.Card,target.Bounds.Location,Now));
        if (next.Kind=="removed" && target.Card!=null && stagedDeath.Add(target.Card.Uid))
        {
            // 被“移除”的单位（如马奇诺惊梦对指向单位的移除）：立即给出退场动画，而不是等到整段演出结束才消失
            fallen.Add((target.Card,target.Bounds.Location,Now));
        }
        if (next.Kind=="move" && target.Card!=null)
        {
            var destination=after.EnemyLine.Concat(after.SelfLine).FirstOrDefault(c=>c.Uid==next.Target);
            if(destination!=null)
            {
                moving=destination.Uid;
                Sound?.Play("move",target.Bounds.X+56);
                moveStart=target.Bounds.Location;
                movedZones[moving]=destination.Zone;
            }
        }
        if (next.Kind is "deploy" or "summon" && next.Card is { } deployed)
        {
            var placed=after.SelfLine.Concat(after.EnemyLine).FirstOrDefault(c=>c.Uid==deployed.Uid);
            if(placed!=null) deployed=deployed with { SlotIndex=placed.SlotIndex };
            BeginLanding(deployed,target.Bounds);
            stagedDeployments[deployed.Uid]=deployed with { Zone=placed?.Zone ?? "support" };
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
        if (cue.Kind is "order.played" or "order.countered" && cue.Card!=null)
        {
            DrawOrderCard(cue);
        }
        else if (cue.Kind is "countermeasure.triggered" or "armed" or "disarmed" && cue.Card!=null)
        {
            Card(cue.Card,(int)float.Lerp(594,561,t),270,true,0,true,1.1f);
            Text(cue.Kind switch { "countermeasure.triggered"=>"反制触发", "armed"=>"反制已武装", "disarmed"=>"解除反制", _=>"指令" },640,249,20,Gold);
        }
        if (cue.Kind=="summon" && !bounds.IsEmpty) Text("召集",bounds.X+56,bounds.Y+52,18,Gold);
        if (cue.Kind=="effect" && !bounds.IsEmpty)
            Text("效果触发",bounds.X+56,bounds.Y-15,18,Gold);
        for(int i=0;i<drawnCards.Length;i++)
        {
            double age=Now-cueStart-i*DrawDelay;
            if(age<0) break;
            if(i>=drawsPlayed) { Sound?.Play("draw",1120); drawsPlayed=i+1; }
            var hand=cueResult!.SelfHand;
            int index=hand.TakeWhile(c=>c.Uid!=drawnCards[i].Uid).Count();
            FlyIn(drawnCards[i],Fan(index,hand.Count),age);
        }
    }

    // 指令卡中央演出（1.36s）：起手飞入（0–0.34s）→ 中央停驻供阅读（0.34–1.06s）→ 收牌消散（1.06–1.36s）。
    private void DrawOrderCard(OrcxCue c)
    {
        double age=Now-cueStart;
        const double enterEnd=.34, holdEnd=1.06;
        bool counter=c.Kind=="order.countered";
        var accent=counter?new Rgba(219,157,119):Gold;
        string label=counter?"指令被反制":"指令";
        float zoom, cy, angle=0f, opacity=1f;
        if(age<enterEnd)
        {
            float u=1-MathF.Pow(1-(float)(age/enterEnd),3);
            zoom=float.Lerp(.62f,1.30f,u);
            cy=float.Lerp(566f,344f,u);
            angle=float.Lerp(-.2f,0f,u);
            opacity=Math.Clamp(.4f+1.2f*u,0f,1f);
            if(orderStage<1){orderStage=1;Sound?.Play("draw",640);MotionShown?.Invoke("order-card");}
        }
        else if(age<holdEnd)
        {
            float u=(float)((age-enterEnd)/(holdEnd-enterEnd));
            zoom=1.30f+.05f*(float)Math.Sin(u*Math.PI);
            cy=344f-6f*u;
            if(orderStage<2){orderStage=2;Sound?.Play("place",640,.85);MotionShown?.Invoke("order-hold");}
        }
        else
        {
            double span=Math.Max(.05,cueDuration-holdEnd);
            float u=Progress(age-holdEnd,span);
            float e2=u*u;
            zoom=float.Lerp(1.32f,1.5f,e2);
            cy=float.Lerp(338f,290f,e2);
            angle=float.Lerp(0f,.05f,u);
            opacity=1-Progress(age-holdEnd,span*.85);
        }
        float clamped=Math.Clamp(opacity,0,1);
        int scrim=(int)(170*clamped);
        if(scrim>4) Fill(new(290,162,700,366),new Rgba(12,10,8,(byte)scrim));
        float w=144*zoom,h=202*zoom,x=640-w/2,y=cy-h/2;
        int glowAlpha=(int)(88*clamped);
        if(glowAlpha>4) Fill(new Rectangle((int)(x-22),(int)(y-22),(int)(w+44),(int)(h+44)),new Rgba(accent.R,accent.G,accent.B,(byte)glowAlpha));
        Card(c.Card!,(int)x,(int)y,true,angle,true,zoom,1,opacity,18);
        Corners(new Rectangle((int)x,(int)y,(int)w,(int)h),new Rgba(accent.R,accent.G,accent.B,(byte)(255*clamped)),26,5);
        if(opacity>.3)
        {
            int by=(int)(y-40);
            Fill(new(410,by,460,32),new Rgba(18,22,22,242));
            Text($"{label}  ·  {c.Card!.Definition.Name}",640,by+16,20,accent);
        }
    }

    // 伤害徽记与落点提示环：画在所有卡牌与指令动画之后，带暗底高对比数字，随机分配伤害不再被卡面吞掉。
    private void DrawHits()
    {
        foreach (var pair in hitRings.ToArray())
        {
            double age=Now-pair.Value;
            if(age>.62){hitRings.Remove(pair.Key);continue;}
            var s=slots.FirstOrDefault(s=>s.Card.Uid==pair.Key);
            if(s.Card==null)continue;
            float u=(float)(age/.62);
            int pad=(int)(3+u*15);
            Corners(new Rectangle(s.Bounds.X-pad,s.Bounds.Y-pad,s.Bounds.Width+pad*2,s.Bounds.Height+pad*2),
                new Rgba(255,132,74,(byte)(255*(1-u))),26,5);
        }
        foreach (var hit in hits)
        {
            double age=clock.Elapsed.TotalSeconds-hit.Start;
            var s=slots.FirstOrDefault(s=>s.Card.Uid==hit.Id);
            float cx=s.Card!=null?s.Bounds.X+56:hit.Position.X;
            float top=s.Card!=null?s.Bounds.Y-12:hit.Position.Y-12;
            float rise=(float)Math.Min(age*38,44);
            int x=(int)MathF.Round(cx),y=(int)MathF.Round(top-rise);
            float fade=(float)Math.Clamp(1-(age-.62)/.34,0,1);
            if(fade<=0)continue;
            Fill(new(x-34,y-16,68,32),new Rgba(14,10,7,(byte)(240*fade)));
            Corners(new Rectangle(x-34,y-16,68,32),new Rgba(235,196,120,(byte)(210*fade)),12,2);
            Text($"−{hit.Damage}",x,y,26,new Rgba(255,214,150,(byte)(255*fade)));
        }
        hits.RemoveAll(hit=>clock.Elapsed.TotalSeconds-hit.Start>1.0);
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
            Slide();
        }
    }
    public void Cancel()
    {
        endPressed=false;
        panel=0;
        if (held != null && fromHand && Pointer.X>=0 && Pointer.Y>=0)
            positions[held.Uid] = new(dragVisual.X-72,dragVisual.Y-101);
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

    private bool InFan(Rectangle r)
    {
        float dx=Pointer.X-r.X-72,dy=Pointer.Y-r.Y-101;
        var (sin,cos)=MathF.SinCos(FanAngle(r.X));
        return Math.Abs(dx*cos+dy*sin)<=72 && Math.Abs(dy*cos-dx*sin)<=101;
    }

    internal event Action<TableProp>? DecorationClicked;
    private (Rectangle Bounds, UiCardView Card, bool Hand) Hit()
    {
        if(inspected!=null && panel==0 && held==null &&
            new Rectangle(previewCenter.X-72,previewCenter.Y-101,144,202).Contains(Pointer))
        {
            var raised=slots.LastOrDefault(s=>s.Hand && s.Card.Uid==inspected);
            if(raised.Card!=null && Pointer.Y<raised.Bounds.Top) return raised;
        }
        return slots.LastOrDefault(s=>s.Hand ? InFan(s.Bounds) : s.Bounds.Contains(Pointer));
    }

    public UiCommand? Press(Point p)
    {
        Move(p);
        if (Firing) return null;
        if (PanelPress(out var command)) return command;
        if(DrawingHand) return null;
        if(End.Contains(Pointer))
        {
            endPressed=actions.CanEndTurn && held==null;
            return null;
        }
        var slot = Hit();
        if(slot.Card==null)
        {
            if(Appearance.Helmet && TableScene.Helmet.Hit(Pointer)) DecorationClicked?.Invoke(TableScene.Helmet);
            if(Appearance.Knife && TableScene.Knife.Hit(Pointer)) DecorationClicked?.Invoke(TableScene.Knife);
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
            dragVisual=pickupOrigin;
            slideAnchor=Pointer;
            lastSlide=Now-.15;
            if(fromHand) Sound?.Play("grip",Pointer.X);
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
                releasePose=(card.Uid,Point.Round(dragVisual),tilt);
                return new PlayCard(card.Uid,SupportSlotAt(Pointer));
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
        return Front.Contains(Pointer) && CanAdvance(card.Uid) ? new MoveUnit(card.Uid,"frontline",FrontGapAt(Pointer)) : null;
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
        float contact=1-Smooth(Progress(height-1,10));
        for(int i=1;i<=3;i++)
        {
            float blur=scale*(3+height*(.46f+i*.64f));
            gpu?.Draw(shadow,cx+lift*.58f,cy+lift*.96f,w*1.08f+blur,h*1.08f+blur,angle,
                new Rgba(18,11,6,(byte)((38+24*contact)*alpha)));
        }
        if(contact>0)
            gpu?.Draw(shadow,cx+scale,cy+2*scale,w*1.13f,h*1.13f,angle,new Rgba(10,6,3,(byte)(198*alpha*contact)));
    }

    private void Card(UiCardView card,int x,int y,bool active,float angle=0,bool full=false,float zoom=1,float flip=1,float opacity=1,float? elevation=null)
    {
        float w=(full ? 144 : 112)*zoom*scale;
        float h=(full ? 202 : 150)*zoom*scale;
        float cx=origin.X+x*scale+w/2, cy=origin.Y+y*scale+h/2;
        w*=Math.Max(.018f,Math.Abs(flip));
        bool raised=held?.Uid==card.Uid || zoom>1 || inspected==card.Uid && full;
        float lift=elevation ?? (raised ? Math.Min(18,10*zoom) : 2.5f);
        bool irregular=flip>=0 && faces.Irregular(card);
        if(irregular)
        {
            var silhouette=faces.Get(card,full);
            gpu?.Draw(silhouette,cx+2*scale,cy+lift*scale,w,h,angle,new Rgba(0,0,0,(byte)(115*opacity)));
            if(active)gpu?.Draw(silhouette,cx,cy,w+5*scale,h+5*scale,angle,new Rgba(255,215,125,(byte)(225*opacity)));
        }
        else PaperShadow(cx,cy,w,h,angle,lift,opacity);
        if(active&&!irregular)
        {
            var tone=Gold;
            gpu?.Draw(shadow,cx,cy,w+24*scale,h+24*scale,angle,new Rgba(tone.R,tone.G,tone.B,(byte)(65*opacity)));
            gpu?.Draw(null,cx,cy,w+2*scale,h+2*scale,angle,new Rgba(tone.R,tone.G,tone.B,(byte)(255*opacity)));
        }
        if (flip<0)
        {
            gpu?.Draw(card.OwnerSide=="self"?OwnBack:BattleArt.Back,cx,cy,w,h,angle);
        }
        else
        {
            bool ready=card.OwnerSide=="self" && !card.IsHq && (full ? card.CanPlayCard :
                CanAdvance(card.Uid) || actions.AttackPreviews.Any(a=>a.AttackerUid==card.Uid));
            gpu?.Draw(faces.Get(card,full,ready:ready),cx,cy,w,h,angle,new Rgba(255,255,255,(byte)(255*opacity)));
        }
    }

    private Point? advancePoint;
    private static float RowGap(int count)=>Math.Min(119f,790f/Math.Max(1,count-1));
    private static float RowCenter(int i,int count)=>640+(i-(count-1)*.5f)*RowGap(count);

    // Hit the unexpanded row. A preview must never move its own hit thresholds.
    private int SupportSlotAt(Point point)=>GapAt(point,lastView!.SelfLine.Count(c=>c.Zone=="support")+1);
    private int FrontGapAt(Point point)=>GapAt(point,lastView!.SelfLine.Count(c=>c.Zone=="frontline"));
    private static int GapAt(Point point,int count)
    {
        int gap=0;
        while(gap<count && point.X>=RowCenter(gap,count)) gap++;
        return gap;
    }

    private void Row(IEnumerable<UiCardView> source,int y,bool hand=false,bool support=false)
    {
        var cards=source.ToArray();
        if(support)
        {
            // The timeline still owns health and visibility. Use the resolved order
            // only for positions, including the HQ while the other cards make room.
            var projected=cueResult!=null && (stagedDeployments.Count>0 || movedZones.Count>0)
                ? cueResult : null;
            int Rank(UiCardView c)
            {
                if(projected==null) return c.SlotIndex;
                bool self=c.OwnerSide=="self";
                var result=c.IsHq ? self?projected.SelfHq:projected.EnemyHq :
                    (self?projected.SelfLine:projected.EnemyLine).FirstOrDefault(u=>u.Uid==c.Uid);
                return result?.SlotIndex??c.SlotIndex;
            }
            cards=cards.OrderBy(Rank).ToArray();
        }
        // Frontline SlotIndex is the line number. The snapshot list carries the
        // actual order, including the newly advanced unit during its move cue.
        bool isFront=!support && !hand;
        if(isFront && cueResult!=null && (movedZones.Count>0 || stagedDeployments.Count>0)){
            int FrontRank(UiCardView c){
                var line=c.OwnerSide=="self"?cueResult.SelfLine:cueResult.EnemyLine;
                for(int j=0;j<line.Count;j++)if(line[j].Uid==c.Uid)return j;
                return int.MaxValue;
            }
            cards=cards.OrderBy(FrontRank).ToArray();
        }
        bool advancing=isFront && !fromHand && held!=null && Front.Contains(Pointer) && CanAdvance(held.Uid);
        bool preview=advancing || support && y==443 && fromHand && held?.Definition.CardType=="unit" &&
            Support.Contains(Pointer) && cards.Length<lastView!.SupportLineSlotCount;
        int insert=advancing?FrontGapAt(Pointer):preview?SupportSlotAt(Pointer):cards.Length;
        int count=cards.Length+(preview?1:0);
        if(isFront)advancePoint=advancing?new Point((int)RowCenter(insert,count),y+75):null;
        if(preview) Corners(new((int)RowCenter(insert,count)-56,y,112,150),Sand,16,2);
        for (int i=0;i<cards.Length;i++)
        {
            var card=cards[i];
            if (!hand && stagedDeath.Contains(card.Uid)) continue;
            if (stagedHealth.TryGetValue(card.Uid,out int shown)) card=card with { Health=shown };
            var rest=hand ? Fan(i,cards.Length) : new PointF(RowCenter(i>=insert?i+1:i,count)-56,y);
            // Make room before the new card reaches the fan.
            if(hand && DrawingHand && cueResult!=null)
            {
                var final=cueResult.SelfHand;
                for(int j=0;j<final.Count;j++)
                    if(final[j].Uid==card.Uid) { rest=Fan(j,final.Count); break; }
            }
            var dest=rest;
            if (hand && inspected != null && held == null)
            {
                int focus=Array.FindIndex(cards,c=>c.Uid==inspected);
                if (focus>=0) dest.X+=Math.Sign(i-focus)*Math.Max(0,22-5*Math.Abs(i-focus));
            }
            if (!hand && landing?.Card.Uid==card.Uid && cue?.Kind is ("deploy" or "summon") && Now-cueStart<cueDuration)
            {
                positions[card.Uid]=dest;
                landingTarget=new((int)dest.X+56,(int)dest.Y+75);
                slots.Add((new Rectangle((int)dest.X,(int)dest.Y,112,150),card,false));
                continue;
            }
            if (!positions.TryGetValue(card.Uid,out var pos))
            {
                pos=dest;
                if (hand && previousHand && !presentedDraws.Remove(card.Uid))
                {
                    arrivals[card.Uid]=Now;
                    Sound?.Play("draw",1120);
                }
                if (!hand && previousHand && !card.IsHq)
                {
                    pos=new PointF(584,-130);
                    landings[card.Uid]=Now;
                }
            }
            float flip=1, zoom=1;
            float rotation=hand ? FanAngle(rest.X) : 0;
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
                if(Now<start){positions[card.Uid]=rest;continue;}
                if(start>=dealStart && start<dealEnd && i>=dealt){Sound?.Play("draw",1120);dealt=i+1;}
                if(Now-start<DrawSeconds) { positions[card.Uid]=rest; FlyIn(card,rest,Now-start); continue; }
                arrivals.Remove(card.Uid);
                pos=rest;
            }
            else
            {
                pos=new PointF(pos.X+(dest.X-pos.X)*ease,pos.Y+(dest.Y-pos.Y)*ease);
            }
            if (landings.TryGetValue(card.Uid,out var landed))
            {
                MotionShown?.Invoke("fallback-landing");
                float t=Progress(Now-landed,.32);
                zoom=1+.36f*(1-Smooth(Math.Min(1,t*1.5f)))-.055f*MathF.Sin(MathF.PI*Progress(t-.66,.34));
                if (t>=1) landings.Remove(card.Uid);
            }
            positions[card.Uid]=pos;
            int x=(int)pos.X-(int)((zoom-1)*56), top=(int)pos.Y-(int)((zoom-1)*75);
            var shot=primary?.Card.Uid==card.Uid?primary:reply?.Card.Uid==card.Uid?reply:null;
            if(shot!=null && !shot.Air) AttackPose(shot,ref x,ref top);
            var incoming=primary?.Victim==card.Uid?primary:reply?.Victim==card.Uid?reply:null;
            if(incoming!=null && Now>=incoming.End || cue is { Kind:"damage" } && cue.Target==card.Uid && incoming==null)
            {
                float t=Progress(Now-(incoming?.End??cueStart),.29);
                float angle=incoming!=null?MathF.Atan2(incoming.Target.Y-incoming.Origin.Y,incoming.Target.X-incoming.Origin.X):0;
                float push=incoming?.Weapon switch { "bomber"=>14,"artillery"=>12,"tank"=>11,"fighter"=>7,_=>5 };
                float kick=push*MathF.Sin(t*MathF.Tau)*(1-t)*(1-t)*1.8f;
                x+=(int)(MathF.Cos(angle)*kick);
                top+=(int)(MathF.Sin(angle)*kick);
                rotation+=kick*.004f;
            }
            if (card.Health is int hp)
            {
                if (health.TryGetValue(card.Uid,out int before) && before>hp)
                    hits.Add((card.Uid,new(x+48,top+35),before-hp,clock.Elapsed.TotalSeconds));
                health[card.Uid]=hp;
            }
            // Keep the resting hand hit area stable as adjacent cards move aside.
            var bounds=hand ? new Rectangle((int)rest.X,(int)rest.Y,144,202) : new Rectangle(x,top,112,150);
            if (!arrivals.ContainsKey(card.Uid)) slots.Add((bounds,card,hand));
            if (hand && held?.Uid==card.Uid || shot is {Air:true} && Now>=shot.Start) continue;
            if (hand && held == null && inspected==card.Uid && panel==0 && (InFan(bounds) || new Rectangle(previewCenter.X-72,previewCenter.Y-101,144,202).Contains(Pointer))) continue;
            bool lit=hand ? card.CanPlayCard : held != null && (fromHand
                ? actions.OrderTargets.Any(o=>o.Uid==held.Uid && o.TargetUids.Contains(card.Uid))
                : actions.AttackPreviews.Any(a=>a.AttackerUid==held.Uid && a.DefenderUid==card.Uid));
            Card(card,x,top,hand && lit,rotation,hand,zoom,flip);
            if(!hand && lit && !fromHand) Corners(bounds,Sand,11,2);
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
        if (panel!=0 || cue!=null && Now-cueStart<cueDuration) return;
        if (Firing) return;
        if (held == null)
        {
            var hover=Hit();
            if(actions.Fogged && !hover.Hand && hover.Bounds.Y<440)hover=default;
            var next = hover.Card is { IsHq:false } ? hover.Card.Uid : null;
            if (next != inspected)
            {
                inspected=next;
                hoverStart=clock.Elapsed.TotalSeconds;
            }
            if (hover.Card != null && next != null)
            {
                float progress=Progress(Now-hoverStart,.19);
                float t=1-MathF.Pow(1-progress,3);
                if(hover.Hand)
                {
                    int raisedY=hover.Bounds.Y-(int)(94*t+5*MathF.Sin(progress*MathF.PI));
                    float angle=FanAngle(hover.Bounds.X);
                    Card(hover.Card,hover.Bounds.X,raisedY,hover.Card.CanPlayCard,angle*(1-t),true,elevation:2.5f+11*t);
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
                bool right=hover.Bounds.X<640;
                bool showTraits=HasInsignia(hover.Card);
                int room=(right?1280-hover.Bounds.Right:hover.Bounds.Left)-34-(showTraits?244:0);
                float targetZoom=Math.Min(2.5f,room/144f);
                float zoom=float.Lerp(.78f,targetZoom,t);
                int tx=right?hover.Bounds.Right+20:hover.Bounds.Left-20-(int)(144*targetZoom);
                int ty=hover.Bounds.Y-176;
                int x=(int)float.Lerp(hover.Bounds.X,tx,t);
                int y=(int)float.Lerp(hover.Bounds.Y,Math.Clamp(ty,12,202),t);
                previewZoom=zoom;
                previewCenter=new(x+(int)(72*zoom),y+(int)(101*zoom));
                Card(hover.Card,x,y,false,0,true,zoom);
                if(showTraits && progress>=1) TraitDetails(hover.Card,right?x+(int)(144*zoom)+8:x-244,y);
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
                foreach(var s in slots.Where(s=>!s.Hand && order.TargetUids.Contains(s.Card.Uid))) Corners(s.Bounds,Sand,11,2);
                var start=slots.FirstOrDefault(s=>s.Card.Uid==held.Uid).Bounds;
                Card(held,start.X,start.Y,true,0,true);
                Vector(new(start.X+72,start.Y+25),valid?new(dest.Bounds.X+56,dest.Bounds.Y+75):Pointer,
                    valid?Sand:dest.Card==null?Gold:Danger,lockOn:valid);
                Text(valid?(actions.Fogged && dest.Bounds.Y<440?"已选中目标":dest.Card!.Definition.Name):"选择一个单位",640,250,18,Gold);
                return;
            }
            if(held.Definition.CardType=="counter") Text(held.IsCounterArmed?"解除反制":"武装反制",640,250,18,Gold);
            float t=Progress(Now-pickedUp,.16);
            tilt=float.Lerp(tilt,desiredTilt,ease);
            desiredTilt*=1-ease;
            FollowGrab();
            float zoom=float.Lerp(pickupZoom,1.06f,Smooth(t))+.025f*MathF.Sin(MathF.PI*t);
            int x=(int)(dragVisual.X-72*zoom);
            int y=(int)(dragVisual.Y-101*zoom);
            Card(held,x,y,true,tilt,true,zoom,elevation:float.Lerp(8,18,Smooth(t)));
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

        if(primary!=null && Now>=primary.End+.31) primary=null;
        if(reply!=null && Now>=reply.End+.31) reply=null;
        if (view!=null && lastView!=null && view!=lastView)
        {
            // Only synthesize a landing on a snapshot transition with no deploy cue.
            // The old hand is still current during the entire cue, including its last frame.
            foreach(var unit in view.SelfLine)
                if(!stagedDeployments.ContainsKey(unit.Uid) && lastView.SelfHand.Any(c=>c.Uid==unit.Uid))
                    landings.TryAdd(unit.Uid,Now);
            var alive=view.SelfLine.Concat(view.EnemyLine).Select(c=>c.Uid).ToHashSet();
            foreach (var old in slots.Where(s=>!s.Hand && !s.Card.IsHq && !alive.Contains(s.Card.Uid)))
            {
                if (!stagedDeath.Contains(old.Card.Uid)) fallen.Add((old.Card,old.Bounds.Location,Now));
                positions.Remove(old.Card.Uid);
                health.Remove(old.Card.Uid);
            }
        }
        if (view!=lastView) { spentCards.Clear(); stagedDeath.Clear(); stagedHealth.Clear(); stagedDeployments.Clear(); movedZones.Clear(); }
        if(view!=null && lastView!=null && view.ActivePlayerSide!=lastView.ActivePlayerSide)
            turnStart=now;
        lastView=view;
        slots.Clear();
        if (view == null)
        {
            LoadingTable(status);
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
        Row(units.Where(c=>c.OwnerSide=="enemy" && c.Zone!="frontline")
            .Concat(new[]{view.EnemyHq}.OfType<UiCardView>()),82,false,true);
        Row(front,273);
        Row(units.Where(c=>c.OwnerSide=="self" && c.Zone!="frontline")
            .Concat(new[]{view.SelfHq}.OfType<UiCardView>()),443,false,true);
        Row(view.SelfHand.Where(c=>!spentCards.Contains(c.Uid) && !stagedDeployments.ContainsKey(c.Uid)),628,true);
        GatherDeck();
        previousHand=true;
        Budget(view);
        TurnButton(self,finished);

        if (finished) status=null;
        if (!string.IsNullOrEmpty(status))
        {
            Fill(new(220,224,840,40),Ink);
            Text(status,640,244,16,Paper);
        }
        if(!finished && string.IsNullOrEmpty(status)) TurnRibbon(self,front.Length>0);
        RenderLanding();
        DrawStrikes();
        if(!actions.Fogged)DrawRecent();
        if(!actions.Fogged || held!=null && !fromHand)Feedback();
        DrawCue();
        if(!actions.Fogged) DrawHits();
        Intent();
        if(actions.Fogged && !finished){
            DrawFog();
            if(held==null || fromHand) Feedback();
        }
        origin=fixedOrigin;
        DrawChoice();
        Panels();
        if(finished) EndScene(view);
    }
}









