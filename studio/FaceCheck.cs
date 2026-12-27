using Kards.Ui.OrcxBridge;
internal sealed partial class FaceEditor
{
    internal static int Verify(string source)
    {
        var dir=Path.Combine(AppContext.BaseDirectory,"face-check-"+Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("ORC_WORKSPACE_ROOT",dir);
        var data=new FaceData("art_check","近卫装甲侦察连","unit","tank","1","1","24","10","闪击","");
        try{
            var core=OrcxV5ContentService.ResolveBasePackRoot();
            var author=new OrcxV5ContentService(core,Path.Combine(dir,"author"));
            var project=author.CreateProject("artwork_test","双面测试");
            var root=FaceAlbum.ProjectRoot(project.TexDir);
            var cardFile=author.CreateCardInSource(project.RootPath,data.Id,"""
                using Kards.Core;
                UnitCard.id = "art_check";
                UnitCard.name = "近卫装甲侦察连";
                UnitCard.faction = "Soviet";
                UnitCard.rarity = "Standard";
                UnitCard.cost = 1;
                UnitCard.operationCost = 1;
                UnitCard.attack = 24;
                UnitCard.defense = 10;
                UnitCard.unitTypes = ["tank"];
                UnitCard.keywords = [ { blitz } ];
                UnitCard.text = "闪击";
                """);
            using var start=new FaceEditor(data,root);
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
                    using var clear=new Bitmap(500,701);
                    using(var g=Graphics.FromImage(clear))g.DrawImage(art,new Rectangle(85,125,330,335));
                    using(var artLayer=Graphics.FromImage(clear)){
                        artLayer.FillPolygon(Brushes.DarkSlateGray,new Point[]{new(22,81),new(460,81),new(495,130),new(45,130)});
                        artLayer.FillPolygon(Brushes.DarkSlateGray,new Point[]{new(85,448),new(415,448),new(465,542),new(249,630),new(35,542)});
                        FaceData.Label(artLayer,data.Name,new(125,81,300,49),27,Brushes.White);
                        FaceData.Label(artLayer,data.Keywords,new(155,480,190,56),26,Brushes.Wheat);
                    }
                    clear.Save(Path.Combine(AppContext.BaseDirectory,"whole-blank.png"),System.Drawing.Imaging.ImageFormat.Png);
                    start.Add(FaceAlbum.ReadBitmap(Path.Combine(AppContext.BaseDirectory,"whole-blank.png")),"自制整卡",true);
                    Figure[] points=[new(60,106,36),new(104,106,23),new(103,508,43,Color.Wheat.ToArgb()),new(392,508,43)];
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

                    using var field=new Bitmap(500,701);
                    using(var g=Graphics.FromImage(field)){
                        g.FillPolygon(Brushes.DarkSlateGray,new Point[]{new Point(14,62),new Point(486,62),new Point(486,524),new Point(250,665),new Point(14,524)});
                        g.DrawImage(art,new Rectangle(27,82,446,391));
                        g.FillEllipse(Brushes.Black,16,30,110,110);
                    }
                    var fieldFile=Path.Combine(AppContext.BaseDirectory,"field-blank.png");
                    field.Save(fieldFile,System.Drawing.Imaging.ImageFormat.Png);
                    start.ReplaceSide(true,FaceAlbum.ReadBitmap(fieldFile));
                    Figure[] layout=[FaceLook.Default(0,true),new(71,85,61,Color.LightCyan.ToArgb()),new(117,514,59,Color.Gold.ToArgb()),new(383,514,55,Color.LightGreen.ToArgb())];
                    for(int i=1;i<=3;i++){start.figure.SelectedIndex=i-1;start.Place(layout[i]);}
                    await Task.Delay(160);
                    using(var shot=new Bitmap(start.Width,start.Height)){
                        start.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
                        shot.Save(Path.Combine(AppContext.BaseDirectory,"whole-field-editor.png"),System.Drawing.Imaging.ImageFormat.Png);
                    }
                    start.Side(false);
                    if(!start.Selected!.Figures!.SequenceEqual(points))throw new Exception("Field editing changed hand");
                    start.Side(true);
                    start.SaveAlbum();
                    File.Copy(Path.Combine(FaceAlbum.Folder(data.Id,root),"album.json"),Path.Combine(AppContext.BaseDirectory,"whole-check.json"),true);
                    using var reopened=new FaceEditor(data,root);
                    if(reopened.Selected?.Figures?.SequenceEqual(points)!=true||reopened.album.Items[1].Key!=cut.Key||reopened.album.Items.Count!=3)throw new Exception("Album round trip");
                    reopened.Side(true);
                    if(!reopened.fieldMode||reopened.Selected?.Figures?.SequenceEqual(layout)!=true)throw new Exception("Field round trip");
                    var receiver=Environment.GetEnvironmentVariable("ORC_FACE_TEST_RECEIVER")??Path.Combine(dir,"receiver");
                    if(Directory.Exists(receiver))throw new IOException("Use an empty new test path");
                    var client=new OrcxV5ContentService(core,receiver);
                    Directory.CreateDirectory(receiver);
                    var package=Path.Combine(receiver,"art-check.orcpak");
                    author.PackProject(project.RootPath,package);
                    client.ImportOrcpack(package);
                    FaceAlbum.Bind(client);
                    var installed=FaceAlbum.Find(data.Id);
                    if(installed?.DirectoryPath?.StartsWith(client.InstalledPacksDir)!=true ||
                        installed.Figures?.SequenceEqual(points)!=true || installed.OnTable().Figures?.SequenceEqual(layout)!=true)
                        throw new Exception("Installed artwork differs or references author workspace");
                    foreach(var side in new[]{installed,installed.OnTable()}){
                        using var image=data.Render(side);
                        if(image.GetPixel(250,250).A!=255)throw new Exception("Missing installed texture");
                    }
                    FaceAlbum.Read(data.Id,root).Save(data.Id,new());
                    var loose=new OrcxV5ContentService(core,Path.Combine(dir,"loose"));
                    Directory.CreateDirectory(loose.UserCardsDir);
                    var srcFile=Path.Combine(loose.UserCardsDir,"art_check.orcard");
                    File.Copy(cardFile,srcFile);
                    var bundle=Path.Combine(dir,"loose.orcpak");
                    PackLoose(loose,loose.ListCards().ToArray(),[srcFile],bundle,"loose_test",true);
                    var unpacked=loose.UnpackOrcpackToProject(bundle,Path.Combine(dir,"again"));
                    var restored=FaceAlbum.Find(data.Id,FaceAlbum.ProjectRoot(unpacked.TexDir));
                    if(restored?.OnTable().Figures?.SequenceEqual(layout)!=true)throw new Exception("Loose pack");
                    var importedRoot=Path.Combine(dir,"migrated");
                    using(var migrated=new FaceEditor(data,importedRoot)){
                        migrated.ImportLocal();
                        migrated.SaveAlbum();
                        if(FaceAlbum.Find(data.Id,importedRoot)?.FieldKey!=installed.FieldKey)throw new Exception("Local migration");
                    }
                    reopened.list.SelectedIndex=0;
                    if(FaceAlbum.Find(data.Id,root)?.Shape!="whole")throw new Exception("Cancelled draft changed album");
                    reopened.SaveAlbum();
                    if(FaceAlbum.Find(data.Id,root)!=null||FaceAlbum.Read(data.Id,root).Items.Count!=3)throw new Exception("Restore original");
                    Console.WriteLine("FACE_OK 3 variants, hand + field, alpha, reopen, pack, install, loose, unpack, migration, reset");result=0;
                }catch(Exception e){Console.Error.WriteLine(e);start.Close();}
            };
            Application.Run(start);
            return result;
        }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}