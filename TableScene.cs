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
        window.Settings = PipelineSettings.Neutral with { EnableBloom = false, Vignette = .27f, EnableShadows=true, ShadowStrength=.8f };
        var world = engine.Context.Service<World>("world");
        var library = engine.Context.Service<MeshLibrary>("meshes");
        var textures=engine.Context.Service<TextureLibrary>("textures");
        using var desk=new Bitmap(BattleFiles.PathOf("T_nui-board-render-default-2048.png"));
        using var wood=desk.Clone(new Rectangle((int)(desk.Width*.25),(int)(desk.Height*.16),
            (int)(desk.Width*.56),(int)(desk.Height*.66)),System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        textures.Add("grain",BattleFiles.TextureOf(wood));
        library.AddMaterial(new Material("desk",new(184,197,207),TextureId:"grain",Roughness:.88f));
        // Mirror the two repeats so neither crop edge creates a hard seam at midfield.
        var vertices=new List<MeshVertex>();
        var indices=new List<int>();
        for(int row=0;row<3;row++)
        for(int col=0;col<3;col++)
        {
            vertices.Add(new(new((col-1)*17.5f,0,(row-1)*12.5f),new(0,1,0),new(col%2,row%2)));
            if(row*col==0) continue;
            int i=row*3+col;
            indices.AddRange([i-4,i,i-3,i-4,i-1,i]);
        }
        library.AddMesh(new MeshData("tabletop",vertices.ToArray(),indices.ToArray()));
        int deskId=world.CreateEntity();
        world.AddComponent(deskId,new Transform3D(Vector3.Zero,Quaternion.Identity,new Vector3(1,1,1)));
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
            float k=MathF.Tan(43*MathF.PI/360)/360;
            float dy=(360-y)*k;
            float len=MathF.Sqrt(13.5f*13.5f+8.8f*8.8f);
            float t=13.48f*len/(13.5f-8.8f*dy);
            var position=new Vector3(-475*k*t,.02f,8.8f+t*(-8.8f-13.5f*dy)/len);
            BattleFiles.LoadProp(id,library,textures);
            int entity=world.CreateEntity();
            var yaw=Quaternion.FromYaw(y==495?.55f:-.18f);
            void Pose(float roll)=>world.AddComponent(entity,new Transform3D(position,
                Quaternion.Multiply(yaw,Quaternion.FromRoll(roll)),new Vector3(1,1,1)));
            Pose(0);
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
        world.AddComponent(world.CreateEntity(), new DirectionalLight(new Vector3(.249f,-.848f,-.468f),
            new Rgba(255,240,212), 1.25f));
        world.AddComponent(world.CreateEntity(), new AmbientLight(new Rgba(149,144,130)));
        return animate;
    }
}
