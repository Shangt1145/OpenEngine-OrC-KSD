using Kards.Ui.OrcxBridge;

internal sealed partial class FaceEditor
{
    // Stage only the chosen loose cards, never the entire local artwork library.
    internal static void PackLoose(OrcxV5ContentService service,OrcxCardSummary[] cards,
        string[] files,string output,string id,bool includeLooks)
    {
        if(!includeLooks && files.All(f=>!OrcxOrcDocument.IsOrcSource(File.ReadAllText(f)))){
            service.ExportOrcpackFile(files,output,id);
            return;
        }
        if(cards.Length!=files.Length || cards.Any(c=>c.Errors?.Count>0))
            throw new InvalidDataException("请先检查散卡的编译错误或重复 ID。");
        var temp=Path.Combine(service.RuntimePacksDir,".faces-"+Guid.NewGuid().ToString("N"));
        try{
            var staging=new OrcxV5ContentService(service.BasePackRoot,temp);
            var project=staging.CreateProject(id,id);
            foreach(var c in cards){
                var dest=Path.Combine(project.RootPath,"orc","cards",Path.GetFileName(c.SourcePath));
                File.Copy(c.SourcePath,dest);
                if(File.Exists(c.ArtFilePath)){
                    var art=Path.Combine(project.TexDir,Path.GetFileName(c.ArtFilePath));
                    if(!File.Exists(art))File.Copy(c.ArtFilePath,art);
                }
                if(includeLooks && FaceAlbum.Exists(c.CardId,null))
                    FaceAlbum.Read(c.CardId,FaceAlbum.Root).Save(c.CardId,new(),FaceAlbum.ProjectRoot(project.TexDir));
            }
            staging.PackProject(project.RootPath,output);
        }finally{
            if(Directory.Exists(temp))Directory.Delete(temp,true);
        }
    }
}
