using System.Text.Json.Nodes;
using Kards.Ui.OrcxBridge;
namespace OrC.Studio;
public sealed partial class StudioMainForm
{
    string GraphPath(string path)
    {
        var key=System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()));
        return Path.Combine(_service.WorkspaceRoot,"studio-layout",Convert.ToHexString(key)+".json");
    }
    void SaveLayout(string path)
    {
        if(!path.EndsWith(".orcard",StringComparison.OrdinalIgnoreCase))return;
        if(!TryGetDiyDocument(out var doc,out _)||doc is null)return;
        if(_centerTabs.SelectedIndex==2&&_canvas.Graph.IsRepresentable)RememberGraph(doc);
        var items=new JsonArray();
        foreach(var (index,item) in _graphs){
            if(!JsonNode.DeepEquals(item.Effect,doc.GetEffectAt(index)))continue;
            items.Add(new JsonObject{["branches"]=System.Text.Json.JsonSerializer.SerializeToNode(item.Gates.ToDictionary(x=>x.Key,x=>new[]{x.Value.X,x.Value.Y})),["entryX"]=item.Entry.X,["entryY"]=item.Entry.Y,["index"]=index,["effect"]=item.Effect.DeepClone(),["graph"]=OrcxEffectGraphSerializer.ToJson(item.Graph)});
        }
        if(items.Count==0)return;
        var file=GraphPath(path);Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp=file+"."+Guid.NewGuid().ToString("N");
        File.WriteAllText(temp,items.ToJsonString());File.Move(temp,file,true);
    }
    void RestoreLayout(string path)
    {
        var file=GraphPath(path);
        if(!File.Exists(file))return;
        try{
            if(!TryGetDiyDocument(out var doc,out _)||doc is null)return;
            foreach(var row in JsonNode.Parse(File.ReadAllText(file))!.AsArray().OfType<JsonObject>()){
                var index=row["index"]!.GetValue<int>();
                if(doc.GetEffectJson(index) is not {} token||!JsonNode.DeepEquals(token,row["effect"]))continue;
                var graph=OrcxEffectGraphSerializer.FromJson(row["graph"]!.AsObject());
                if(OrcxEffectGraphGroups.ValidateGroups(graph).Count!=0)continue;
                var expected=ReadGraph(doc,index);
                if(!expected.IsRepresentable||!JsonNode.DeepEquals(OrcxEffectGraphCompiler.CompileToEffect(graph,_actions),
                    OrcxEffectGraphCompiler.CompileToEffect(expected,_actions)))continue;
                var entry=new Point(row["entryX"]?.GetValue<int>()??303,row["entryY"]?.GetValue<int>()??-12);
                // Pre-socket layouts had a 68px entrance. Preserve its output anchor.
                if(row["branches"]==null)entry.Y-=FlowCanvas.ExtraHeight(graph);
                _graphs[index]=(token,graph,entry,
                    row["branches"] is JsonObject gates?gates.ToDictionary(x=>x.Key,x=>new Point((int)x.Value![0]!, (int)x.Value![1]!)):new());
            }
        }catch(Exception ex){_graphs.Clear();Note("布局不可用，按源码重建 · "+ex.Message);}
    }
}
