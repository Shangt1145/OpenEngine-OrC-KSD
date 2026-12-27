using OpenEngine.Audio;
using OpenEngine.Windows;

// Original dry foley. Build mono clips once, let OE mix concurrent tails and pan.
internal sealed class BattleSound : IDisposable
{
    private const int Rate=44100;
    private readonly WinMMAudioBackend output=new();
    private static readonly Dictionary<string,AudioClip> clips=CreateBank();
    static BattleSound() { } // Warm the bank before the first input.
    internal bool Available=>output.IsAvailable;
    internal long Frames=>output.PlayedSamples;
    internal readonly Dictionary<string,int> Counts=new();
    public void Dispose()=>output.Dispose();

    internal event Action<AudioClip,float,float>? Preview;
    internal void Play(string key,float x,double gain=1)
    {
        if(!clips.TryGetValue(key,out var clip)) return;
        Counts[key]=Counts.GetValueOrDefault(key)+1;
        float pan=Math.Clamp((x-640)/910,-.65f,.65f);
        output.Play(clip,gain*.68,pan);
        Preview?.Invoke(clip,(float)gain*.68f,pan);
    }

    private delegate void LayerWriter(double start,double decay,double hz,double bandwidth,double gain);
    private static Dictionary<string,AudioClip> CreateBank()
    {
        var bank=new Dictionary<string,AudioClip>();
        var rng=new Random(571);
        void Clip(string id,double duration,Action<LayerWriter> compose)
        {
            var samples=new float[(int)(Rate*duration)];
            // time, decay, resonance, noise bandwidth, amplitude
            void Layer(double start,double decay,double hz,double bandwidth,double gain)
            {
                double low=0,baseNoise=0,phase=0;
                double c=1-Math.Exp(-Math.Tau*bandwidth/Rate);
                int first=(int)(Rate*start);
                for(int i=first;i<samples.Length;i++)
                {
                    double t=(i-first)/(double)Rate;
                    double env=Math.Min(1,t/.002)*Math.Exp(-t/decay);
                    low+=(rng.NextDouble()*2-1-low)*c;
                    baseNoise+=(low-baseNoise)*c*.16;
                    phase+=Math.Tau*hz*(1+.37*Math.Exp(-t/.028))/Rate;
                    double grain=(low-baseNoise)*Math.Min(8,1/Math.Sqrt(c));
                    samples[i]+=(float)(gain*env*(grain+(hz>0?.62*Math.Sin(phase):0)));
                }
            }
            compose(Layer);
            for(int i=0;i<samples.Length;i++)
                samples[i]=(float)(Math.Tanh(samples[i])*Math.Min(1,(samples.Length-i)/550d));
            bank.Add(id,new AudioClip(id,samples,Rate));
        }
        Clip("draw",.48,l=>{l(0,.063,0,3400,.32);l(.09,.091,0,1450,.23);l(.195,.032,330,3800,.21);});
        Clip("grip",.16,l=>{l(0,.024,245,4600,.29);l(.027,.029,0,1700,.25);});
        Clip("slide",.21,l=>{for(int i=0;i<6;i++) l(i*.018,.026,0,1100+i*340,.085);});
        Clip("place",.47,l=>{l(0,.028,290,4900,.33);l(.007,.079,103,385,.6);l(.022,.048,178,1120,.22);});
        Clip("move",.34,l=>{l(0,.11,0,760,.27);l(.20,.036,170,1200,.32);});
        foreach(string type in new[]{"infantry","tank","artillery","fighter","bomber"})
        {
            if(type is "fighter" or "bomber")
                Clip("engine-"+type,1.35,l=>{
                    for(int i=0;i<11;i++) l(i*.084,.105,(type=="fighter"?165:111)-i*5,490,.11+.024*Math.Min(i,10-i));
                });
            Clip("fire-"+type,type is "fighter" or "infantry"?.24:.85,l=>{
                switch(type)
                {
                    case "infantry":
                        l(0,.025,0,7100,.49);l(0,.053,158,730,.45);
                        break;
                    case "tank":
                        l(0,.045,180,930,.43);l(.01,.026,0,4900,.89);l(.012,.169,64,260,1.06);break;
                    case "artillery":
                        l(0,.135,73,270,.96);l(.013,.05,0,3700,.69);l(.23,.18,0,1100,.25);break;
                    case "fighter": l(0,.03,190,4200,.43); break;
                    case "bomber": l(0,.033,245,1900,.32);l(.03,.12,0,1300,.19);
                        break;
                }
            });
            Clip("hit-"+type,.85,l=>{
                int n=type switch{"bomber"=>1,"fighter"=>4,"infantry"=>2,_=>1};
                bool light=type is "fighter" or "infantry";
                for(int j=0;j<n;j++)
                {
                    double at=j*(light?.042:.084);
                    l(at,.022,0,light?4800:1900,.46);
                    l(at,light?.052:.14,type switch{"tank"=>85,"artillery"=>65,"fighter"=>212,"bomber"=>52,_=>153},light?1200:260,light?.34:.66);
                }
            });
        }
        return bank;
    }
}

internal sealed partial class DeploymentBoard
{
    internal BattleSound? Sound;
    private double lastSlide;
    private Point slideAnchor;
    private int drawsPlayed;
    private void Slide()
    {
        if(Now-lastSlide<.135 || Math.Abs(Pointer.X-slideAnchor.X)+Math.Abs(Pointer.Y-slideAnchor.Y)<46) return;
        lastSlide=Now;
        slideAnchor=Pointer;
        Sound?.Play("slide",Pointer.X);
    }
}
