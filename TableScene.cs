using OpenEngine;
using OpenEngine.Camera;
using OpenEngine.ECS;
using OpenEngine.Gpu;
using OpenEngine.Math3D;
using OpenEngine.Render;
using OpenEngine.Render3D;
using OpenEngine.Windows;

internal static class TableScene
{
    public static Action Build(Engine engine, GameWindow3D window, DeploymentBoard board)
    {
        window.Camera = new Camera3D { Position = new Vector3(0, 13.5f, 8.8f), FieldOfViewDegrees = 43 }
            .LookingAt(Vector3.Zero);
        window.Settings = PipelineSettings.Neutral with { EnableBloom = false, Exposure=1.12f, Saturation=.83f, EnableVignette=true, Vignette=.18f, EnableShadows=true, ShadowStrength=.92f };
        var world = engine.Context.Service<World>("world");
        var library = engine.Context.Service<MeshLibrary>("meshes");
        var textures=engine.Context.Service<TextureLibrary>("textures");
        // Project the full 2.ver table onto a horizontal plane. Subdividing along
        // view depth keeps plank seams straight without repeating the baked corners.
        using var desk=new Bitmap(BattleFiles.PathOf("tabletop-v2.png"));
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
            vertices.Add(new(new(-x,0,z),Vector3.UnitY,new(0,v)));
            vertices.Add(new(new(x,0,z),Vector3.UnitY,new(1,v)));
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
        void Prop(string id,int y)
        {
            // Intersect the camera ray at the RC3 1280x720 decoration anchors with y=.02.
            BattleFiles.LoadProp(id,library,textures);
            int entity=world.CreateEntity();
            var yaw=Quaternion.FromYaw(y==495?.55f:-.18f);
            void Pose(float roll)
            {
                if(window.ClientSize.Width<=0 || window.ClientSize.Height<=0)return;
                float fit=Math.Min(1,window.ClientSize.Width*9f/(16*window.ClientSize.Height));
                float k=half/360*fit;
                float dy=(360-y)*k;
                float t=13.48f*distance/(13.5f-8.8f*dy);
                var position=new Vector3(-475*k*t,.02f,8.8f+t*(-8.8f-13.5f*dy)/distance);
                world.AddComponent(entity,new Transform3D(position,
                    Quaternion.Multiply(yaw,Quaternion.FromRoll(roll)),new Vector3(fit,fit,fit)));
            }
            Pose(0);
            window.ClientSizeChanged+=(_,_)=>Pose(0);
            var clock=new System.Diagnostics.Stopwatch();
            board.DecorationClicked+=anchor=>{if(anchor==y) clock.Restart();};
            animate+=()=>{
                if(!clock.IsRunning) return;
                float t=(float)clock.Elapsed.TotalSeconds/.65f;
                if(t>=1) { clock.Reset(); Pose(0); }
                else Pose(.14f*MathF.Sin(t*MathF.Tau*2)*MathF.Sin(t*MathF.PI));
            };
            world.AddComponent(entity,new MeshRenderer(id,id));
        }
        Prop("BritishBroadieHelmetMK1",165);
        Prop("USA_Kabar_Knife",495);
        world.AddComponent(world.CreateEntity(), new DirectionalLight(new Vector3(.36f,-.84f,.405f),
            new Rgba(255,236,206), 1.28f));
        world.AddComponent(world.CreateEntity(), new AmbientLight(new Rgba(133,139,146)));
        return animate;
    }
}
