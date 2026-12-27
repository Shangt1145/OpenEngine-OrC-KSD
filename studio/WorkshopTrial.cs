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
    static readonly string ClientExeMissingMessage =
        "找不到游戏 Client.exe。\n可设置环境变量 ORC_CLIENT_EXE 指向 Client.exe 的完整路径，" +
        "或把 Studio 放在含 Client.exe 的发布包 studio\\ 子目录下再试。";

    /// <summary>试打/组牌器统一取 Client.exe：交互模式找不到时弹友好提示并返回空串（调用方直接 return），验证模式直接抛异常避免弹窗阻塞自检。</summary>
    string LocateClientExeForStudio(bool interactive)
    {
        if(OrcxTrialLauncher.TryLocateClientExe(out var clientExe))return clientExe;
        if(!interactive)throw new FileNotFoundException(ClientExeMissingMessage,"Client.exe");
        WarnText(ClientExeMissingMessage);
        return "";
    }
    Process? OpenBuilder(bool verify)
    {
        EnsureSaved();
        var clientExe=LocateClientExeForStudio(interactive:!verify);
        if(clientExe.Length==0)return null;
        var start=new ProcessStartInfo(clientExe,verify?"--verify-studio-builder":"--collection-web"){UseShellExecute=false,CreateNoWindow=true};
        if(verify)start.Environment["WEBVIEW2_USER_DATA_FOLDER"]=Path.Combine(_service.WorkspaceRoot,"builder-webview");
        var p=Process.Start(start)??throw new IOException("无法打开组牌器");
        if(!verify){
            p.Exited+=(_,_)=>{if(!IsDisposed&&IsHandleCreated)BeginInvoke(()=>{ReloadDecks();Note("牌组已刷新");});p.Dispose();};
            p.EnableRaisingEvents=true;
        }
        return p;
    }
    void RunTrial()=>StartTrial(false);
    Process? StartTrial(bool verify,bool window=false)
    {
        EnsureSaved();
        var clientExe=LocateClientExeForStudio(interactive:!verify);
        if(clientExe.Length==0)return null;
        var id=_trials.SelectedIndex<=0?CurrentCardId():"";
        if(_trials.SelectedIndex<=0&&string.IsNullOrEmpty(id))throw new InvalidDataException("请先打开卡牌或选择牌组");
        var deck=_trials.SelectedIndex>0?_service.ListV5Decks().Single(d=>d.Name==_trials.Text).CardIds:Enumerable.Repeat(id,20).ToArray();
        var pack=_service.BuildRuntimePack();
        try{
            var psi=OrcxTrialLauncher.BuildTrialProcessStartInfo(clientExe,pack,deck,
                verify&&!window?Enumerable.Repeat("1_infantry_regiment",12).ToArray():null,
                firstSeat:verify&&!window?1:0,requestDir:Path.Combine(pack,"trial"),headlessVerify:verify&&!window);
            if(window)psi.ArgumentList.Add("--verify-entry");
            psi.CreateNoWindow=true;
            var p=Process.Start(psi)??throw new IOException("无法启动游戏");
            if(!verify){
                p.Exited+=(_,_)=>{
                    var proc=p;
                    _=Task.Run(async()=>{
                        await Task.Delay(TimeSpan.FromSeconds(60));
                        try{_service.CleanupRuntimePack(pack);}catch{}
                        proc.Dispose();
                    });
                };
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
            Console.SetError(new StreamWriter(Console.OpenStandardError(),System.Text.Encoding.UTF8){AutoFlush=true});
            using var f=new StudioMainForm();
            f.Shown+=async (_,_)=>{
                try{
                    await f.startup;
                    await f.Exercise();result=0;
                    Console.WriteLine("WORKSHOP OK tabs tree inspector diagnostics preview multi-effect conditions gestures undo redo paste folder reopen deck trial rematch");
                }catch(Exception ex){Console.Error.WriteLine(ex);}
                finally{f._dirty=false;f.drafts.Clear();f.Close();}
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
        async Task Wait(Process? p){
            if(p is null)throw new Exception("客户端未启动");
            using(p){
                try{await p.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3));}
                catch(TimeoutException){p.Kill(true);throw;}
                if(p.ExitCode!=0)throw new Exception("客户端验证失败 "+p.ExitCode);
            }
        }
        var path=_service.CreateCardInSource(_service.UserCardsDir,"zz_entry_test");
        RefreshFileList();
        OpenFile(path);
        if(!IsOrcMode)throw new Exception("新建卡牌应为新版 Orc 源码");
        VerifyIdeSmoke();
        FlowCanvas.VerifyCatalog();
        _editor.Text="""
        using Kards.Core;

        // 顶部注释应保留
        UnitCard.id = "zz_entry_test";
        UnitCard.name = "旧名字";
        UnitCard.faction = "Soviet";
        UnitCard.rarity = "Standard";
        UnitCard.cost = 2;
        UnitCard.operationCost = 1;
        UnitCard.attack = 2;
        UnitCard.defense = 3;
        UnitCard.unitTypes = ["infantry"];
        UnitCard.keywords = [ { guard } ];
        UnitCard.text = "旧文本";

        // 部署方法注释应保留
        void Deploy()
        {
            Std.Damage(target: enemyHq, amount: 2);
        }

        [OncePerTurn]
        void TurnStart()
        {
            Std.Draw(seat: ownerSeat, count: 1);
        }
        """;
        _centerTabs.SelectedIndex=1;
        SetFormValue("cost","1");SetFormValue("name","协同火力组");SetFormValue("keywords","guard, heavyArmor1");SetFormValue("text","部署：对敌方总部造成4点伤害，敌我不同席时追加16点。回合开始抽1张。亡计或友方单位被消灭时对敌方总部造成1点伤害。友方抽牌时对敌方总部造成等同抽牌数量的伤害。");
        await Task.Delay(300);Shot("form");
        var header=JsonNode.Parse(lastFace.Item2!);
        if(header?["type"]?.ToString()!="unit"||header["opCost"]?.ToString()!="1")throw new Exception("预览卡种或行动费错误");
        var timer=Stopwatch.StartNew();
        for(int i=0;i<10;i++)RefreshPreview();
        Console.WriteLine($"PREVIEW unchanged x10 {timer.ElapsedMilliseconds}ms");
        _centerTabs.SelectedIndex=2;
        if(eventNames.Count!=2)throw new Exception("多效果未载入");
        _canvas.CheckEventBrowser(Shot);
        await _canvas.CheckPalette(Shot);
        if(_canvas.Graph.Nodes.Count(n=>n.Kind=="action")!=2||!_canvas.Graph.Nodes.Any(n=>n.Condition!=null||n.RawCondition!=null))
            throw new Exception("条件未加载 "+_canvas.Graph.UnrepresentableReason);
        var picked=_canvas.Graph.Nodes.First(n=>n.Kind=="action");
        _canvas.Pick(picked);
        if(!inspector.Visible||inspector.Controls.Count<3)throw new Exception("节点检查器未加载");
        _canvas.Arrange();
        _canvas.Pick(picked);
        await Task.Delay(300);Shot("graph");
        var frameWatch=Stopwatch.StartNew();
        using(var frame=new Bitmap(_canvas.Width,_canvas.Height)){
            for(int i=0;i<20;i++)_canvas.DrawToBitmap(frame,_canvas.ClientRectangle);
        }
        Console.WriteLine($"CANVAS draw x20 {frameWatch.ElapsedMilliseconds}ms nodes={_canvas.Graph.Nodes.Count}");
        SwitchEvent(1);
        if(_effect!=1)throw new Exception(_statusLabel.Text);
        foreach(var on in new[]{"destruction","friendly_destroyed","friendly_drawn"})_canvas.CheckEvent(on);
        SwitchEvent(0);
        _centerTabs.SelectedIndex=0;
        if(_centerTabs.SelectedIndex!=0)throw new Exception(_statusLabel.Text);
        var source=_editor.Text;
        if(!source.Contains("// 顶部注释应保留",StringComparison.Ordinal)||!source.Contains("// 部署方法注释应保留",StringComparison.Ordinal)
            ||!source.Contains("UnitCard.name = \"协同火力组\";",StringComparison.Ordinal)||!source.Contains("{ heavyArmor: 1 }",StringComparison.Ordinal)
            ||!source.Contains("[OncePerTurn]",StringComparison.Ordinal)||_preview.Image==null)
            throw new Exception("Orc 局部写回/注释保留/预览验证失败");
        var orc=OrcxOrcDocument.Parse(source);
        if(orc.Methods.Count!=5||!orc.Methods[1].OncePerTurn)throw new Exception("效果方法或特性丢失");
        _centerTabs.SelectedIndex=2;
        if(_canvas.Graph.Edges.Count!=2||_canvas.Graph.Nodes.All(n=>n.Kind!="const"||n.Op!="4"))
            throw new Exception("数据接线丢失");
        _centerTabs.SelectedIndex=0;
        if(_editor.Text!=source)throw new Exception("切换破坏文档");
        var second=_service.CreateCardInSource(_service.UserCardsDir,"zz_other");
        RefreshFileList();
        OpenFile(second);
        var good=_editor.Text;
        _editor.Text=good+"\nUnitCard.cost = ;";
        ValidateCurrent();
        if(!_errorList.Visible||_editor.SelectionStart<good.Length)throw new Exception("错误定位失败 "+_statusLabel.Text);
        _editor.Text=good+"\n// draft";
        OpenFile(path);
        if(tree.Nodes.Count==0||projects.Count!=2||_editor.Text!=source||!_dirty)throw new Exception("多文档恢复失败");
        ToggleSide(0);ToggleSide(2);ToggleSide(0);ToggleSide(2);
        await Task.Delay(250);Shot("code");
        OpenFile(second);
        if(!_editor.Text.EndsWith("// draft"))throw new Exception("草稿丢失");
        _dirty=false;CloseTab(second);File.Delete(second);RefreshFileList();
        var validation=_service.CompileOrcSource(_editor.Text,activeProject?.RootPath);
        if(!validation.Ok)throw new Exception(_editor.Text+" "+string.Join(" / ",validation.Diagnostics.Select(d=>d.Message)));
        EnsureSaved();
        var savedGraph=OrcxEffectGraphSerializer.ToJson(_canvas.Graph);
        OpenFile(path);
        if(_editor.Text!=source)throw new Exception("保存重开内容改变");
        _centerTabs.SelectedIndex=2;
        if(!JsonNode.DeepEquals(savedGraph,OrcxEffectGraphSerializer.ToJson(_canvas.Graph)))
            throw new Exception("重开后拓扑或布局不一致");
        if(!_editor.Text.Contains("amount: 16")||!_editor.Text.Contains("amount: 4"))throw new Exception("条件伤害未写回");
        foreach(var (i,on) in new[]{(2,"destruction"),(3,"friendly_destroyed"),(4,"friendly_drawn")}){
            SwitchEvent(i);
            if(_canvas.Graph.On!=FlowCanvas.WireName(on)||_canvas.Graph.Nodes.Single().Op!="std.damage"||_canvas.EntryPosition.X==303)
                throw new Exception("监听事件重开失败 "+on);
        }
        SwitchEvent(0);
        Console.WriteLine("EVENTS OK deploy turn_start destruction friendly_destroyed friendly_drawn");
        if(!OrcxOrcDocument.Parse(_editor.Text).GetEffectBody(4).Contains("$event.count"))throw new Exception("抽牌数量引用丢失");
        _canvas.CheckWorld();
        _canvas.Fit();await Task.Delay(120);Shot("branch");
        SwitchEvent(4);await Task.Delay(120);Shot("payload");
        SwitchEvent(0);
        _canvas.Overview();
        await Task.Delay(300);Shot("reopen");
        _centerTabs.SelectedIndex=1;
        _centerTabs.SelectedIndex=0;
        if(_editor.Text!=source)throw new Exception("重开后三视图切换破坏源码");
        _centerTabs.SelectedIndex=2;
        await Wait(OpenBuilder(true));
        ReloadDecks();
        if(_trials.Items.Count<2||_service.ListV5Decks().Single().CardIds.Count!=12)
            throw new Exception("组牌器未完成 12 张牌保存，请检查组牌窗口是否提前关闭");
        _trials.SelectedIndex=1;
        await Wait(StartTrial(true));
        Console.WriteLine("WORKSHOP HEADLESS OK");
        await Wait(StartTrial(true,true));
    }
}
