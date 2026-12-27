using Kards.Ui.OrcxBridge;
using System.Text.Json;

internal static class EntryCheck
{
    public static void Capture(Form form,string name)
    {
        using var bitmap=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,form.Size));
        bitmap.Save(Path.Combine(AppContext.BaseDirectory,name+".png"));
    }

    public static int Run()
    {
        string root=Path.Combine(AppContext.BaseDirectory,"entry-"+Guid.NewGuid().ToString("N"));
        try
        {
            var service=new OrcxV5ContentService(OrcxV5ContentService.ResolveBasePackRoot(),root);
            const string id="zz_entry_test";
            Directory.CreateDirectory(service.UserCardsDir);
            File.WriteAllText(Path.Combine(service.UserCardsDir,id+".orcard"),"""
            {"format":"orcard/1","head":{"id":"zz_entry_test","name":"演习部队","nameEn":"DRILL","type":"unit","unitTypes":["infantry"],"cost":1,"opCost":0,"attack":2,"defense":2,"faction":"Soviet","rarity":"Standard","keywords":[],"text":"部署时对敌方总部造成20点伤害。","set":"Base"},
            "effect":{"on":"deploy","body":"造成伤害(对谁: $enemyHq, 多少: 20)"}}
            """);
            Directory.CreateDirectory(service.UserTexDir);
            File.Copy(Path.Combine(AppContext.BaseDirectory,"web","collection","flight.jpg"),Path.Combine(service.UserTexDir,id+".png"));

            if(!service.BuildArtMap().ContainsKey(id)) throw new Exception("DIY art missing");
            var fixture=Path.Combine(root,"trial.orcard");
            var source=File.ReadAllText(Path.Combine(service.UserCardsDir,id+".orcard"));
            File.WriteAllText(fixture,source.Replace("zz_entry_test","zz_trial_test").Replace("多少: 20","多少: 1"));
            var pack=service.BuildRuntimePack(new[]{fixture});
            var file=Path.Combine(root,"player.json");
            File.WriteAllText(file,JsonSerializer.Serialize(new[]{"zz_trial_test"}));
            var launch=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=false};
            foreach(var arg in new[]{"--trial","--runtime-pack",pack,"--player-deck-file",file,"--first-seat","1","--hand-size","5","--headless-verify"})
                launch.ArgumentList.Add(arg);
            using var child=System.Diagnostics.Process.Start(launch)!;
            if(!child.WaitForExit(120000)){child.Kill();throw new TimeoutException();}
            if(child.ExitCode!=0) throw new Exception("Trial process failed");
            var result=Program.Lobby(["--verify-entry"],null,service);
            if(result==0) Console.WriteLine("ENTRY OK DIY deploy lethal, settlement, rematch twice");
            return result;
        }
        finally
        {
            // WebView2 can keep its profile databases open briefly after the last form closes.
            for(int attempt=0;Directory.Exists(root);attempt++)
            {
                try { Directory.Delete(root,true); break; }
                catch(IOException) when(attempt<40) { Thread.Sleep(125); }
            }
        }
    }
}
