using System.Diagnostics;
using System.Text.Json.Nodes;
using Kards.Ui.OrcxBridge;
namespace OrC.Studio;

public sealed partial class StudioMainForm
{
    void EnsureSaved()
    {
        if(!Flush())throw new InvalidDataException(_statusLabel.Text);
        if(_dirty)SaveCurrent();
        if(_dirty)throw new InvalidDataException("请先修复卡牌并保存");
    }
    Process OpenBuilder(bool verify)
    {
        EnsureSaved();
        var start=new ProcessStartInfo(OrcxTrialLauncher.LocateClientExe(),verify?"--verify-studio-builder":"--collection-web"){UseShellExecute=false};
        var p=Process.Start(start)??throw new IOException("无法打开组牌器");
        if(!verify){
            p.Exited+=(_,_)=>{if(!IsDisposed&&IsHandleCreated)BeginInvoke(()=>{ReloadDecks();Note("牌组已刷新");});p.Dispose();};
            p.EnableRaisingEvents=true;
        }
        return p;
    }
    void RunTrial()=>StartTrial(false);
    Process StartTrial(bool verify)
    {
        EnsureSaved();
        var id=_trials.SelectedIndex<=0?OrcxDiyDocument.Parse(_editor.Text).GetHeadText("id"):"";
        if(_trials.SelectedIndex<=0&&string.IsNullOrEmpty(id))throw new InvalidDataException("请先打开卡牌或选择牌组");
        var deck=_trials.SelectedIndex>0?_service.ListV5Decks().Single(d=>d.Name==_trials.Text).CardIds:Enumerable.Repeat(id,20).ToArray();
        var pack=_service.BuildRuntimePack();
        try{
            var psi=OrcxTrialLauncher.BuildTrialProcessStartInfo(OrcxTrialLauncher.LocateClientExe(),pack,deck,null,firstSeat:0,requestDir:Path.Combine(pack,"trial"));
            if(verify)psi.ArgumentList.Add("--verify-entry");
            var p=Process.Start(psi)??throw new IOException("无法启动游戏");
            if(!verify){
                p.Exited+=(_,_)=>{_service.CleanupRuntimePack(pack);p.Dispose();};
                p.EnableRaisingEvents=true;
            }
            Note("试打已启动 · "+_trials.Text);return p;
        }catch{_service.CleanupRuntimePack(pack);throw;}
    }
    public static int VerifyWorkshop()
    {
        var root=Path.Combine(AppContext.BaseDirectory,"workshop-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);File.WriteAllText(Path.Combine(root,".studio-smoke"),"");
        Environment.SetEnvironmentVariable("ORC_WORKSPACE_ROOT",root);
        int result=1;
        try{
            using var f=new StudioMainForm();
            f.Shown+=async (_,_)=>{
                try{
                    await Task.Delay(250);
                    await f.Exercise();result=0;
                    Console.WriteLine("WORKSHOP OK form code graph preview deck trial rematch");
                }catch(Exception ex){Console.Error.WriteLine(ex);}
                finally{f._dirty=false;f.Close();}
            };
            Application.Run(f);
        }finally{Directory.Delete(root,true);}
        return result;
    }
    async Task Exercise()
    {
        void Shot(string tag){
            using var bmp=new Bitmap(Width,Height);DrawToBitmap(bmp,new Rectangle(Point.Empty,Size));
            bmp.Save(Path.Combine(AppContext.BaseDirectory,"workshop-"+tag+".png"));
        }
        async Task Wait(Process p){
            using(p){
                try{await p.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3));}
                catch(TimeoutException){p.Kill(true);throw;}
                if(p.ExitCode!=0)throw new Exception("客户端验证失败 "+p.ExitCode);
            }
        }
        var path=_service.CreateCardInSource(_service.UserCardsDir,"zz_entry_test");
        OpenFile(path);
        var original=OrcxDiyDocument.Parse(_editor.Text);
        original.Root["future"]=new JsonObject{["flag"]=42};
        _editor.Text=original.ToJson();
        _centerTabs.SelectedIndex=1;
        SetFormValue("cost","1");SetFormValue("name","演习部队");SetFormValue("text","部署时对敌方总部造成 20 点伤害。");
        await Task.Delay(300);Shot("form");
        _centerTabs.SelectedIndex=2;
        var action=_canvas.Graph.Nodes.First(n=>n.Kind=="action");
        var key=action.Args.Single(x=>x.Value=="2").Key;
        _canvas.Add("const","20");_canvas.Connect(_canvas.Selected!,action,key);
        await Task.Delay(300);Shot("graph");
        _centerTabs.SelectedIndex=0;
        if(_centerTabs.SelectedIndex!=0)throw new Exception(_statusLabel.Text);
        var before=JsonNode.Parse(_editor.Text);
        if(before?["future"]?["flag"]?.ToString()!="42"||_preview.Image==null)throw new Exception("无损或预览验证失败");
        _centerTabs.SelectedIndex=1;_centerTabs.SelectedIndex=2;
        if(_canvas.Graph.Edges.Count!=1||_canvas.Graph.Nodes.All(n=>n.Kind!="const"||n.Op!="20"))
            throw new Exception("数据接线丢失");
        _centerTabs.SelectedIndex=0;
        if(!JsonNode.DeepEquals(before,JsonNode.Parse(_editor.Text)))throw new Exception("切换破坏文档");
        await Task.Delay(250);Shot("code");
        EnsureSaved();
        await Wait(OpenBuilder(true));
        ReloadDecks();_trials.SelectedIndex=1;
        if(_service.ListV5Decks().Single().CardIds.Count!=12)throw new Exception("组牌失败");
        await Wait(StartTrial(true));
    }
}
