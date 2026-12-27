internal sealed partial class FaceEditor : Form
{
    private readonly FaceData card;
    private readonly string? projectRoot;
    private bool fieldMode;
    private readonly FlowLayoutPanel sides=new(){Dock=DockStyle.Bottom,Height=46,WrapContents=false};
    private readonly Button handButton=new(){Text="手牌"};
    private readonly Button fieldButton=new(){Text="场上单位"};
    private readonly Button replaceButton=new(){Text="换图"};
    private readonly Button unlinkButton=new(){Text="沿用手牌"};
    private readonly FaceAlbum album;
    private readonly Dictionary<string,Bitmap> pending=new();
    private Bitmap? cachedArt;
    private string? cachedKey;
    private readonly PictureBox preview=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,Cursor=Cursors.SizeAll};
    private readonly ListBox list=new(){IntegralHeight=false,BorderStyle=BorderStyle.None,ItemHeight=25};
    private readonly TextBox name=new(){BorderStyle=BorderStyle.FixedSingle,MaxLength=48};
    private readonly ComboBox shape=new(){DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat};
    private readonly TrackBar zoom=new(){Minimum=100,Maximum=300,Value=100,TickStyle=TickStyle.None,AutoSize=false};
    private readonly Label hint=new(){ForeColor=Color.Wheat};
    private readonly Button remove,reset;
    private bool loading;
    private Point drag;
    private readonly ComboBox figure=new(){DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat};
    private readonly NumericUpDown[] fields=[new(){Maximum=500},new(){Maximum=701},new(){Minimum=10,Maximum=160}];
    private readonly List<Control> alignment=new();
    private Button tint=null!;
    private bool Whole=>Selected?.Shape=="whole";
    private int Active=>Math.Max(0,figure.SelectedIndex)+(fieldMode?1:0);
    private Point Canvas(Point point)
    {
        float scale=Math.Min(preview.ClientSize.Width/500f,preview.ClientSize.Height/701f);
        return new((int)Math.Round((point.X-preview.ClientSize.Width/2f)/scale+250),
                   (int)Math.Round((point.Y-preview.ClientSize.Height/2f)/scale+350.5));
    }
    private void Place(Figure f)
    {
        if(!Whole||loading)return;
        Change(i=>i.Place(Active,f with{X=Math.Clamp(f.X,0,500),Y=Math.Clamp(f.Y,0,701),Size=Math.Clamp(f.Size,10,160)}));
    }
    private void AlignFields()
    {
        foreach(var c in alignment)c.Visible=Whole;
        zoom.Visible=reset.Visible=!Whole;
        if(!Whole)return;
        var f=Selected!.At(Active);
        loading=true;fields[0].Value=f.X;fields[1].Value=f.Y;fields[2].Value=f.Size;
        tint.BackColor=Color.FromArgb(f.Color);
        tint.ForeColor=tint.BackColor.GetBrightness()>.55f?Color.Black:Color.White;
        loading=false;
    }
    private FaceLook? Hand=>list.SelectedIndex>0?album.Items[list.SelectedIndex-1]:null;
    private FaceLook? Selected=>fieldMode?Hand?.OnTable():Hand;
    private void Side(bool field)
    {
        if(field&&Hand?.FieldKey==null){ImportSide(true);return;}
        fieldMode=field;
        loading=true;
        figure.Items.Clear();
        if(!field)figure.Items.Add("打出费用");
        if(card.Type=="unit")figure.Items.AddRange(["行动费用","攻击力","防御力"]);
        figure.SelectedIndex=0;
        loading=false;
        Sync();
    }
    private void ImportSide(bool field)
    {
        using var picker=new OpenFileDialog{Title=field?"导入场上单位整卡":"替换手牌整卡",Filter="完整卡面|*.png;*.jpg;*.jpeg"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        ReplaceSide(field,FaceAlbum.ReadBitmap(picker.FileName));
    }
    private void ReplaceSide(bool field,Bitmap image)
    {
        var key=Guid.NewGuid().ToString("N");
        pending.Add(key,image);
        var i=list.SelectedIndex-1;
        album.Items[i]=field?album.Items[i] with{FieldKey=key}:album.Items[i] with{Key=key};
        Side(field);
    }
    private static readonly string[] modes=["standard","cut","whole"];
    public FaceEditor(FaceData data,string? projectRoot=null)
    {
        card=data;this.projectRoot=projectRoot;
        album=FaceAlbum.Read(data.Id,projectRoot);
        Text="卡面编辑   /   "+data.Name+(projectRoot==null?"   ·   本机":"   ·   随工程发布");
        BackColor=Color.FromArgb(21,26,30);ForeColor=Color.WhiteSmoke;
        Font=new Font("Microsoft YaHei UI",10);StartPosition=FormStartPosition.CenterParent;
        ClientSize=new Size(858,646);MinimumSize=new Size(740,620);
        MaximizeBox=false;MinimizeBox=false;ShowInTaskbar=false;
        var side=new Panel{Dock=DockStyle.Right,Width=350,BackColor=Color.FromArgb(30,36,41)};
        var stage=new Panel{Dock=DockStyle.Fill,Padding=new Padding(26)};
        stage.Controls.Add(preview);
        stage.Controls.Add(sides);
        sides.AutoScroll=true;
        void Tab(Button button,int width,Action action){
            button.Size=new Size(width,35);button.FlatStyle=FlatStyle.Flat;button.FlatAppearance.BorderSize=0;
            button.BackColor=Color.FromArgb(48,58,64);button.Cursor=Cursors.Hand;
            button.Click+=(_,_)=>{try{action();}catch(Exception e){MessageBox.Show(this,e.Message,"卡面编辑");}};
            sides.Controls.Add(button);
        }
        Tab(handButton,68,()=>Side(false));
        Tab(fieldButton,120,()=>Side(true));
        Tab(replaceButton,74,()=>ImportSide(fieldMode));
        Tab(unlinkButton,103,()=>{
            int i=list.SelectedIndex-1;
            album.Items[i]=album.Items[i] with{FieldKey=null,FieldFigures=null};
            Side(false);
        });
        Controls.Add(stage);Controls.Add(side);
        void Put(Control c,int x,int y,int w,int h){
            c.SetBounds(x,y,w,h);side.Controls.Add(c);
            if(c is ListBox or TextBox or ComboBox){c.BackColor=BackColor;c.ForeColor=ForeColor;}
        }
        void Caption(string s,int y)=>Put(new Label{Text=s,ForeColor=Color.FromArgb(132,216,197)},22,y,305,26);
        Button Btn(string s,int x,int y,int w,Action click){
            var b=new Button{Text=s,BackColor=Color.FromArgb(48,58,64),FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand};
            b.FlatAppearance.BorderSize=0;
            b.Click+=(_,_)=>{try{click();}catch(Exception e){MessageBox.Show(this,e.Message,"卡面编辑");}};
            Put(b,x,y,w,37);return b;
        }
        if(projectRoot!=null && FaceAlbum.Exists(card.Id,null)){
            var take=Btn("导入本机异画",200,9,128,ImportLocal);
            take.BringToFront();
            Put(new Label{Text="工程异画库",ForeColor=Color.FromArgb(132,216,197)},22,21,160,26);
        }else Caption("异画库   /   "+card.Id,21);
        Put(list,22,51,306,119);
        Btn("＋ 插画",22,181,94,()=>Import(false));
        Btn("＋ 整卡",121,181,94,()=>Import(true));
        remove=Btn("移除",223,181,105,()=>{int i=list.SelectedIndex-1;if(i>=0){album.Items.RemoveAt(i);Reload(0);}});
        Caption("异画名称",238);Put(name,22,265,306,29);
        Caption("卡框与轮廓",310);shape.Items.AddRange(["标准卡框","插画 · 切角卡框","异形异画 · 整张卡面"]);
        Put(shape,22,336,306,32);
        var caption=new Label{ForeColor=Color.FromArgb(132,216,197)};
        Put(caption,22,376,306,25);
        void Field(Control c,int x,int y,int w,int h){Put(c,x,y,w,h);alignment.Add(c);}

        Field(figure,22,402,137,30);
        tint=Btn("字色",166,398,74,()=>{
            using var picker=new ColorDialog{Color=tint.BackColor,FullOpen=true};
            if(picker.ShowDialog(this)==DialogResult.OK)Place(Selected!.At(Active) with{Color=picker.Color.ToArgb()});
        });
        alignment.Add(tint);
        alignment.Add(Btn("复位",248,398,80,()=>Place(FaceLook.Default(Active,fieldMode))));
        for(int j=0;j<3;j++){
            var n=fields[j];int x=22+104*j;
            Field(new Label{Text=new[]{"X","Y","大小"}[j],TextAlign=ContentAlignment.MiddleLeft},x,447,42,27);
            Field(n,x+41,447,59,27);
            n.ValueChanged+=(_,_)=>{
                if(loading||!Whole)return;
                Place(Selected!.At(Active) with{X=(int)fields[0].Value,Y=(int)fields[1].Value,Size=(int)fields[2].Value});
            };
        }
        figure.SelectedIndexChanged+=(_,_)=>{if(loading)return;AlignFields();preview.Invalidate();};
        preview.Paint+=(_,e)=>{
            if(!Whole)return;
            float k=Math.Min(preview.Width/500f,preview.Height/701f);
            var r=Selected!.At(Active).Bounds;
            using var pen=new Pen(Color.FromArgb(99,237,208),1){DashStyle=System.Drawing.Drawing2D.DashStyle.Dash};
            e.Graphics.DrawRectangle(pen,(preview.Width-500*k)/2+r.X*k,(preview.Height-701*k)/2+r.Y*k,r.Width*k,r.Height*k);
        };
        caption.Text="构图   /   拖动预览移动，滚轮缩放";
        shape.SelectedIndexChanged+=(_,_)=>caption.Text=shape.SelectedIndex==2?"拖动数字定位  ·  滚轮调大小":"构图   /   拖动预览移动，滚轮缩放";
        Put(zoom,18,413,216,34);reset=Btn("复位",240,408,88,()=>Change(i=>i with{X=0,Y=0,Zoom=100},true));
        Put(hint,22,484,306,62);
        var cancel=Btn("取消",22,548,110,Close);CancelButton=cancel;
        var apply=Btn("保存并使用",143,548,185,SaveAlbum);
        apply.BackColor=Color.FromArgb(95,213,192);apply.ForeColor=BackColor;
        list.SelectedIndexChanged+=(_,_)=>{if(!loading)Side(false);};
        name.TextChanged+=(_,_)=>Change(i=>i with{Name=name.Text},redraw:false);
        shape.SelectedIndexChanged+=(_,_)=>{
            if(loading)return;
            Change(i=>i with{Shape=modes[shape.SelectedIndex]});
        };
        zoom.ValueChanged+=(_,_)=>Change(i=>i with{Zoom=zoom.Value});
        preview.MouseDown+=(_,e)=>{
            if(e.Button!=MouseButtons.Left)return;
            drag=Canvas(e.Location);
            if(Whole){
                var look=Selected!;
                int hit=Enumerable.Range(fieldMode?1:0,figure.Items.Count).OrderBy(i=>look.At(i).Size)
                    .FirstOrDefault(i=>RectangleF.Inflate(look.At(i).Bounds,5,5).Contains(drag),-1);
                if(hit>=0)figure.SelectedIndex=hit-(fieldMode?1:0);
                else Place(look.At(Active) with{X=drag.X,Y=drag.Y});
            }
            preview.Capture=true;
        };
        preview.MouseUp+=(_,_)=>preview.Capture=false;
        preview.MouseMove+=(_,e)=>{
            if(!preview.Capture||e.Button!=MouseButtons.Left)return;
            var point=Canvas(e.Location);
            int dx=point.X-drag.X,dy=point.Y-drag.Y;
            if(Whole){
                var f=Selected!.At(Active);
                Place(f with{X=f.X+dx,Y=f.Y+dy});
            }else Change(i=>i with{X=Math.Clamp(i.X+dx,-100,100),Y=Math.Clamp(i.Y+dy,-100,100)});
            drag=point;
        };
        preview.MouseWheel+=(_,e)=>{
            if(Whole){var f=Selected!.At(Active);Place(f with{Size=f.Size+Math.Sign(e.Delta)*2});}
            else zoom.Value=Math.Clamp(zoom.Value+Math.Sign(e.Delta)*5,100,300);
        };
        Reload(album.Items.FindIndex(i=>i.Key==album.Selected)+1);
    }
    void Reload(int index)
    {
        loading=true;list.Items.Clear();list.Items.Add("原画  ·  默认卡框");
        foreach(var i in album.Items)list.Items.Add(i.Name);
        list.SelectedIndex=index;loading=false;Side(false);
    }
    void Sync()
    {
        loading=true;var item=Selected;
        name.Enabled=shape.Enabled=zoom.Enabled=remove.Enabled=reset.Enabled=item!=null;
        shape.Enabled=item!=null&&!fieldMode;
        name.Text=item?.Name??"原画";shape.SelectedIndex=Array.IndexOf(modes,item?.Shape??"standard");
        zoom.Value=item?.Zoom??100;loading=false;PaintFace();
    }
    void Change(Func<FaceLook,FaceLook> edit,bool sync=false,bool redraw=true)
    {
        if(loading||Selected is not {} i)return;
        int index=list.SelectedIndex;var updated=edit(i);
        album.Items[index-1]=fieldMode?Hand! with{Name=updated.Name,FieldFigures=updated.Figures}:updated;
        if(i.Name!=updated.Name){loading=true;list.Items[index]=updated.Name;loading=false;}
        if(sync)Sync();else if(redraw)PaintFace();
    }
    void PaintFace()
    {
        var item=Selected;
        sides.Visible=Whole&&card.Type=="unit";
        handButton.BackColor=fieldMode?BackColor:Color.Teal;
        fieldButton.BackColor=fieldMode?Color.Teal:BackColor;
        fieldButton.Text=Hand?.FieldKey==null?"＋ 场上整卡":"场上单位";
        unlinkButton.Enabled=Hand?.FieldKey!=null;
        AlignFields();
        Bitmap? art=null;
        if(item!=null&&!pending.TryGetValue(item.Key,out art)){
            if(cachedKey!=item.Key){
                var file=FaceAlbum.LoadImage(card.Id,item);
                cachedArt?.Dispose();cachedArt=file;cachedKey=item.Key;
            }
            art=cachedArt;
        }
        var next=card.Render(item,art);
        var old=preview.Image;preview.Image=next;old?.Dispose();
        hint.Text=item==null?"选择原画可恢复默认外观。工程卡面随卡包发布，本机卡面仅自己可见。":
            Whole?"整卡仅叠加动态数字。点空白处放置所选数字，坐标以 500 × 701 画布为准。":"仅改变当前卡牌的插画与卡框。"+"\n缩放 "+item.Zoom+"%   ·   偏移 "+item.X+" / "+item.Y;
    }
    void ImportLocal()
    {
        var local=FaceAlbum.Read(card.Id,FaceAlbum.Root);
        var added=local.Items.Where(a=>album.Items.All(b=>b.Key!=a.Key)).ToList();
        if(added.Count==0){hint.Text="没有新的本机异画可导入。";return;}
        album.Items.AddRange(added);
        int selected=album.Items.FindIndex(i=>i.Key==local.Selected);
        Reload(selected<0?album.Items.Count:selected+1);
        hint.Text=$"已加入 {added.Count} 套本机异画，保存后写入工程。";
    }
    void Import(bool whole)
    {
        using var open=new OpenFileDialog{Title=whole?"导入整张卡面 · 请留空数值区域，透明轮廓使用 PNG":"导入插画",Filter="卡图|*.png;*.jpg;*.jpeg",Multiselect=true};
        if(open.ShowDialog(this)!=DialogResult.OK)return;
        foreach(var file in open.FileNames){
            Add(FaceAlbum.ReadBitmap(file),Path.GetFileNameWithoutExtension(file),whole);
        }
    }
    internal void Add(Bitmap image,string title,bool whole=false)
    {
        var item=new FaceLook(Guid.NewGuid().ToString("N"),title,whole?"whole":"standard");
        pending.Add(item.Key,image);album.Items.Add(item);Reload(album.Items.Count);
    }
    private void SaveAlbum()
    {
        if(album.Items.Any(i=>string.IsNullOrWhiteSpace(i.Name)))throw new InvalidDataException("请填写异画名称。");
        (album with{Selected=Hand?.Key}).Save(card.Id,pending,projectRoot);
        DialogResult=DialogResult.OK;Close();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){
            cachedArt?.Dispose();cachedArt=null;
            foreach(var bmp in pending.Values)bmp.Dispose();pending.Clear();
            preview.Image?.Dispose();preview.Image=null;
        }
        base.Dispose(disposing);
    }
}
