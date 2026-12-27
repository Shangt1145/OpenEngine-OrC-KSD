internal sealed partial class FaceEditor
{
    internal static int Verify(string source)
    {
        var dir=Path.Combine(AppContext.BaseDirectory,"face-check-"+Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("ORC_WORKSPACE_ROOT",dir);
        var data=new FaceData("art_check","近卫装甲侦察连","unit","tank","12","2","12","10","守护 · 伏击","部署时，抽取一张牌。");
        try{
            using var start=new FaceEditor(data);
            int result=1;
            start.Shown+=async (_,_)=>{
                try{
                    using var src=new Bitmap(source);
                    var art=src.Clone(new Rectangle(src.Width/30,src.Height/6,src.Width*14/15,src.Height/2),src.PixelFormat);
                    start.Add(art,"雪线巡逻");
                    start.Add(new Bitmap(art),"前线纪念版");
                    start.shape.SelectedIndex=1;
                    start.zoom.Value=124;
                    start.name.Text="前线纪念版 · 切角";
                    await Task.Delay(290);
                    using(var shot=new Bitmap(start.Width,start.Height)){
                        start.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
                        shot.Save(Path.Combine(AppContext.BaseDirectory,"face-editor.png"),System.Drawing.Imaging.ImageFormat.Png);
                    }
                    var cut=start.Selected!;
                    using var photo=data.Render(cut,art);
                    if(photo.GetPixel(494,6).A!=0||photo.GetPixel(250,260).A==0)throw new Exception("Contour");
                    var clear=new Bitmap(500,701);
                    using(var g=Graphics.FromImage(clear))g.DrawImage(art,new Rectangle(85,125,330,335));
                    using(var artLayer=Graphics.FromImage(clear)){
                        artLayer.FillPolygon(Brushes.DarkSlateGray,new Point[]{new(22,81),new(460,81),new(495,130),new(45,130)});
                        artLayer.FillPolygon(Brushes.DarkSlateGray,new Point[]{new(85,448),new(415,448),new(465,542),new(249,630),new(35,542)});
                        using var font=new Font(FaceData.Title,26,GraphicsUnit.Pixel);
                        artLayer.DrawString("近卫装甲侦察连",font,Brushes.White,154,84);
                        artLayer.DrawString("守护   ·   伏击",font,Brushes.Wheat,165,496);
                    }
                    clear.Save(Path.Combine(AppContext.BaseDirectory,"whole-blank.png"),System.Drawing.Imaging.ImageFormat.Png);
                    start.Add(clear,"自制整卡",true);
                    Figure[] points=[new(60,106,36),new(104,106,23),new(103,508,43),new(392,508,43)];
                    for(int i=0;i<4;i++){start.figure.SelectedIndex=i;start.Place(points[i]);}
                    await Task.Delay(180);
                    using(var shot=new Bitmap(start.Width,start.Height)){
                        start.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
                        shot.Save(Path.Combine(AppContext.BaseDirectory,"whole-editor.png"),System.Drawing.Imaging.ImageFormat.Png);
                    }
                    using var alpha=data.Render(start.Selected,clear);
                    if(alpha.GetPixel(5,5).A!=0||alpha.GetPixel(250,680).A!=0||alpha.GetPixel(12,207).A!=0||alpha.GetPixel(260,265).A==0)throw new Exception("Alpha");
                    foreach(var type in new[]{"order","counter","unit"}){
                        using var pic=(data with{Type=type,Cost="3"}).Render(start.album.Items[0],art);
                        pic.Save(Path.Combine(AppContext.BaseDirectory,"face-"+type+".png"),System.Drawing.Imaging.ImageFormat.Png);
                    }

                    start.SaveAlbum();
                    File.Copy(Path.Combine(FaceAlbum.Folder(data.Id),"album.json"),Path.Combine(AppContext.BaseDirectory,"whole-check.json"),true);
                    using var reopened=new FaceEditor(data);
                    if(reopened.Selected?.Figures?.SequenceEqual(points)!=true||reopened.album.Items[1]!=cut||reopened.album.Items.Count!=3)throw new Exception("Album round trip");
                    reopened.list.SelectedIndex=0;
                    if(FaceAlbum.Find(data.Id)?.Shape!="whole")throw new Exception("Cancelled draft changed album");
                    reopened.SaveAlbum();
                    if(FaceAlbum.Find(data.Id)!=null||FaceAlbum.Read(data.Id).Items.Count!=3)throw new Exception("Restore original");
                    Console.WriteLine("FACE_OK 3 variants, trim, alpha, reopen, reset");result=0;
                }catch(Exception e){Console.Error.WriteLine(e);start.Close();}
            };
            Application.Run(start);
            return result;
        }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}