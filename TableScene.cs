using OpenEngine;
using OpenEngine.Camera;
using OpenEngine.ECS;
using OpenEngine.Gpu;
using OpenEngine.Math3D;
using OpenEngine.Render;
using OpenEngine.Render3D;
using OpenEngine.Windows;

internal readonly record struct TableProp(string Model,int X,int Y,float Size,float Yaw,float RadiusX,float RadiusY,float Angle,float HitOffsetX=0)
{
    internal bool Hit(Point point)
    {
        float dx=point.X-X-HitOffsetX,dy=point.Y-Y;
        float c=MathF.Cos(Angle),s=MathF.Sin(Angle);
        float u=(dx*c+dy*s)/RadiusX,v=(dy*c-dx*s)/RadiusY;
        return u*u+v*v<=1;
    }
}

internal static class TableScene
{
    // Positions in the same logical canvas as the hand, including letterboxing.
    internal static readonly TableProp Helmet=new("BritishBroadieHelmetMK1",158,519,1.96f,-.18f,118,78,-.83f);
    internal static readonly TableProp Knife=new("USA_Kabar_Knife",1122,156,5.78f,1.73f,314,40,1.05f,29);

    public static Action Build(Engine engine, GameWindow3D window, DeploymentBoard board)
    {
        board.LoadAppearance();
        if(Environment.GetCommandLineArgs().Contains("--verify-launcher"))
            window.Shown+=async (_,_)=>{
                await Task.Delay(650);
                if(!window.IsDisposed) window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"wardrobe-battle.png"));
                bool captured=false;
                board.MotionShown+=kind=>{
                    if(kind!="draw-flight"||captured||window.IsDisposed)return;
                    captured=true;
                    window.BeginInvoke(async ()=>{
                        if(window.IsDisposed)return;
                        window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,"deal-flight.png"));
                        await Task.Delay(1250);
                        if(!window.IsDisposed)window.CaptureFrame(Path.Combine(AppContext.BaseDirectory,board.Appearance.Back=="star"?"global-table.png":"deck-table.png"));
                    });
                };
            };
        var sound=board.Sound=new BattleSound();
        window.Disposed+=(_,_)=>sound.Dispose();
        window.Camera = new Camera3D { Position = new Vector3(0, 13.5f, 8.8f), FieldOfViewDegrees = 43 }
            .LookingAt(Vector3.Zero);
        window.Settings = PipelineSettings.Neutral with { EnableBloom = false, Exposure=1.06f, Saturation=.68f, EnableVignette=true, Vignette=.37f, EnableShadows=true, ShadowStrength=.92f };
        var world = engine.Context.Service<World>("world");
        var library = engine.Context.Service<MeshLibrary>("meshes");
        var textures=engine.Context.Service<TextureLibrary>("textures");
        // Use the clear wood area so painted props do not duplicate the 3D ones. Subdividing along
        // view depth keeps plank seams straight without repeating the baked corners.
        using var desk=new Bitmap(board.Appearance.DeskPath);
        textures.Add("grain",BattleFiles.TextureOf(desk));
        library.AddMaterial(new Material("desk",new(184,201,214),TextureId:"grain",Roughness:.82f));
        const int strips=48;
        float distance=window.Camera.Position.Length;
        float half=MathF.Tan(43*MathF.PI/360);
        var vertices=new List<MeshVertex>();
        var indices=new List<int>();
        for(int r=0;r<=strips;r++)
        {
            float v=r/(float)strips,dy=(1-2*v)*half*1.05f;
            float t=13.5f*distance/(13.5f-8.8f*dy);
            float z=8.8f+t*(-8.8f-13.5f*dy)/distance;
            float x=t*half*(16f/9)*1.05f;
            vertices.Add(new(new(-x,0,z),Vector3.UnitY,new(.018f,.14f+.70f*v)));
            vertices.Add(new(new(x,0,z),Vector3.UnitY,new(.825f,.14f+.70f*v)));
            if(r==0)continue;
            int i=2*r;
            indices.AddRange([i-2,i,i+1,i-2,i+1,i-1]);
        }
        library.AddMesh(new MeshData("tabletop",vertices.ToArray(),indices.ToArray()));
        int deskId=world.CreateEntity();
        void FitDesk()
        {
            float aspect=window.ClientSize.Width/(float)Math.Max(1,window.ClientSize.Height);
            world.Add(deskId,new Transform3D(Vector3.Zero,Quaternion.Identity,new Vector3(Math.Max(1,aspect*9/16),1,1)));
        }
        FitDesk();
        window.ClientSizeChanged+=(_,_)=>FitDesk();
        world.AddComponent(deskId,new MeshRenderer("tabletop","desk",CastShadow:false));
        var restCamera=window.Camera;
        Action animate=()=>{
            var offset=board.ImpactOffset();
            if(offset.IsEmpty) { window.Camera=restCamera; return; }
            float units=restCamera.Position.Length*MathF.Tan(43*MathF.PI/360)/360;
            window.Camera=restCamera with { Position=restCamera.Position+
                (restCamera.Up*offset.Y-restCamera.Right*offset.X)*units };
        };
        var loaded=new HashSet<string>();
        void Prop(TableProp prop)
        {
            var id=prop.Model;
            if(loaded.Add(id)) BattleFiles.LoadProp(id,library,textures);
            int entity=world.CreateEntity();
            var yaw=Quaternion.FromYaw(prop.Yaw);
            void Pose(float roll)
            {
                if(window.ClientSize.Width<=0 || window.ClientSize.Height<=0)return;
                float fit=Math.Min(1,window.ClientSize.Width*9f/(16*window.ClientSize.Height));
                float k=half/360*fit;
                float dy=(360-prop.Y)*k;
                float t=13.48f*distance/(13.5f-8.8f*dy);
                var position=new Vector3((prop.X-640)*k*t,.02f,8.8f+t*(-8.8f-13.5f*dy)/distance);
                float size=prop.Size*fit*t/(13.48f*distance/(13.5f-8.8f*(360-prop.Y)*half/360));
                world.AddComponent(entity,new Transform3D(position,
                    Quaternion.Multiply(yaw,Quaternion.FromRoll(roll)),new Vector3(size,size,size)));
            }
            Pose(0);
            window.ClientSizeChanged+=(_,_)=>Pose(0);
            var clock=new System.Diagnostics.Stopwatch();
            board.DecorationClicked+=anchor=>{if(anchor.X==prop.X) clock.Restart();};
            animate+=()=>{
                if(!clock.IsRunning) return;
                float t=(float)clock.Elapsed.TotalSeconds/.65f;
                if(t>=1) { clock.Reset(); Pose(0); }
                else Pose(.14f*MathF.Sin(t*MathF.Tau*2)*MathF.Sin(t*MathF.PI));
            };
            world.AddComponent(entity,new MeshRenderer(id,id));
        }
        TableProp Fit(TableProp slot,string model)=>slot with {Model=model,Size=model switch {
            "BritishBroadieHelmetMK1"=>1.96f,"JapaneseBugleHorn"=>2.6f,"German_m39Einhandgranate"=>1.4f,
            _=>slot==Knife?5.78f:3.6f }};
        if(board.Appearance.Helmet) Prop(Fit(Helmet,board.Appearance.Left));
        if(board.Appearance.Knife) Prop(Fit(Knife,board.Appearance.Right));
        world.AddComponent(world.CreateEntity(), new DirectionalLight(new Vector3(.36f,-.84f,.405f),
            new Rgba(255,236,206), 1.28f));
        world.AddComponent(world.CreateEntity(), new AmbientLight(new Rgba(133,139,146)));
        return animate;
    }
}
