using System.Text.Json;
using OpenEngine.Render;

internal sealed record BattleAppearance(string Back="default",string Desk="default",bool Helmet=true,bool Knife=true,
    string Hq="default",string Left="BritishBroadieHelmetMK1",string Right="USA_Kabar_Knife")
{
    internal static readonly string ProbePath=Path.Combine(AppContext.BaseDirectory,"appearance-test-"+Guid.NewGuid().ToString("N")+".json");
    internal static string ProfilePath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OrC-KSD","v5","appearance-oe.json");
    internal static string WebFile(string asset)=>Path.Combine(AppContext.BaseDirectory,"web","collection",asset);
    // The desktop host runs one match at a time. Snapshot the selected deck before entering OE.
    internal static BattleAppearance? Active;
    internal static string DeckFile(string profile,string key)
    {
        if(key=="") return profile;
        var hash=System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return profile+"."+Convert.ToHexString(hash)+".json";
    }
    private static readonly Lazy<Dictionary<string,string[]>> Library=new(()=>
    {
        using var json=JsonDocument.Parse(File.ReadAllBytes(WebFile("looks.json")));
        return json.RootElement.GetProperty("images").Deserialize<Dictionary<string,string[]>>()!;
    });
    private static string Asset(string key,string kind)
    {
        if(!Library.Value.TryGetValue(key,out var item)||item[0]!=kind) throw new InvalidDataException("未知装扮");
        return BattleFiles.PathOf(item[2]);
    }
    internal string BackPath=>Back switch {
        "default"=>BattleFiles.PathOf("card-back-v2.png"),
        "star" or "stripe" or "red" or "crown"=>WebFile($"desk-{Back}.jpg"),
        _=>Asset(Back,"Back")};
    internal string DeskPath=>Desk switch {
        "default"=>BattleFiles.PathOf("tabletop-v2.png"),
        "felt" or "wood"=>WebFile(Desk+".jpg"),_=>Asset(Desk,"Desk")};
    internal string? HqPath=>Hq=="default"?null:Asset(Hq,"Hq");
    private BattleAppearance Checked()
    {
        static bool Model(string id)=>id is "BritishBroadieHelmetMK1" or "USA_Kabar_Knife" or
            "JapaneseBugleHorn" or "German_m39Einhandgranate" or "soviet_NR-40_Knife";
        if(!Model(Left)||!Model(Right)||Back==null||Desk==null||Hq==null) throw new InvalidDataException();
        if(!File.Exists(BackPath)||!File.Exists(DeskPath)||HqPath is {} path&&!File.Exists(path))
            throw new FileNotFoundException("缺少装扮资源");
        return this;
    }
    internal static BattleAppearance Load(string file)
    {
        try { if(File.Exists(file)) return Parse(File.ReadAllText(file)); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { System.Diagnostics.Trace.TraceWarning("Appearance fallback: "+e.Message); }
        return new();
    }
    internal static BattleAppearance Parse(string value)=>
        (JsonSerializer.Deserialize<BattleAppearance>(value)??throw new InvalidDataException()).Checked();
    internal void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(Checked())); File.Move(temp,file,true); }
        finally { File.Delete(temp); }
    }
    internal Texture DeckTexture()
    {
        if(Back=="default") return BattleArt.Back;
        using var image=new Bitmap(BackPath);
        return BattleFiles.TextureOf(image);
    }
}

internal sealed partial class DeploymentBoard
{
    internal BattleAppearance Appearance {get;private set;}=new();
    private Texture? deck;
    private Texture OwnBack=>deck??=Appearance.DeckTexture();
    internal void LoadAppearance()
    {
        if(BattleAppearance.Active is {} selected) Appearance=selected;
        else if(Environment.GetCommandLineArgs().Contains("--verify-launcher"))
            Appearance=BattleAppearance.Load(BattleAppearance.ProbePath);
        else if(!Environment.GetCommandLineArgs().Any(a=>a.StartsWith("--verify",StringComparison.Ordinal)))
            Appearance=BattleAppearance.Load(BattleAppearance.ProfilePath);
    }
    private void LoadingTable(string? error)
    {
        if(!string.IsNullOrEmpty(error)) {Text(error,640,360,21,Paper);return;}
        Fill(new(0,0,1280,720),new(15,13,12,147));
        double time=Now;
        for(int i=-1;i<=1;i++)
        {
            float a=i*.17f;
            float x=origin.X+(640+52*i)*scale;
            float y=origin.Y+(319+Math.Abs(i)*8-8*MathF.Sin((float)time*4-i*.82f))*scale;
            PaperShadow(x,y,90*scale,126*scale,a,9);
            gpu?.Draw(OwnBack,x,y,90*scale,126*scale,a);
        }
        Text("正在布置战场",640,444,21,Paper);
        Fill(new(505,475,270,2),new(110,97,72));
        Fill(new(505+(int)(100-100*Math.Cos(time*3)),475,70,2),Gold);
    }
}
