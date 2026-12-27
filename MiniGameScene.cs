using OpenEngine;
using OpenEngine.Camera;
using OpenEngine.ECS;
using OpenEngine.Math3D;
using OpenEngine.Render;
using OpenEngine.Render3D;
using OpenEngine.Windows;
using Orc.Orcx;

// Retained primitives. The script owns the scene graph, camera pose and HUD.
// Coordinates are in metres, Y up, camera forward -Z, angles in radians.
internal sealed class MiniGameScene
{
    private readonly GameWindow3D window;
    private readonly World world;
    private readonly MeshLibrary library;
    private readonly Dictionary<int,int> nodes = new();
    private (int Entity,MeshRenderer Component)[] hidden = [];
    private Camera3D? original;

    public MiniGameScene(Engine engine,GameWindow3D window)
    {
        this.window=window;
        world=engine.Context.Service<World>("world");
        library=engine.Context.Service<MeshLibrary>("meshes");
    }

    private readonly List<int> frozen = new();
    private readonly List<((string Mesh,Transform3D Pose)[] Parts,string Id)> batches = new();
    public int Count => nodes.Count+frozen.Count;

    public void Bind(OrcxMiniGameContext ctx)
    {
        ctx.Set("oe.camera",(Action<float,float,float,float,float,float>)Camera);
        ctx.Set("oe.mesh",(Action<int,int,int,float,float,float,float,float,float,float,float,float>)Mesh);
        ctx.Set("oe.freeze",(Action)Freeze);
        ctx.Set("oe.remove",(Action<int>)Remove);
    }

    private void Enter()
    {
        if(original!=null) return;
        original=window.Camera;
        hidden=world.Query<MeshRenderer>().ToArray();
        foreach(var item in hidden) world.RemoveComponent(item.Entity,typeof(MeshRenderer));
        if(library.Mesh("mini.box")==null)
        {
            library.AddMesh(ProceduralMeshes.Box("mini.box"));
            library.AddMesh(ProceduralMeshes.Sphere("mini.ball"));
        }
    }

    private void Camera(float x,float y,float z,float yaw,float pitch,float fov)
    {
        Enter();
        window.Camera=new Camera3D
        {
            Position=new(x,y,z), Near=.025f, Far=120,
            Rotation=Quaternion.Multiply(Quaternion.FromYaw(yaw),Quaternion.FromPitch(pitch)),
            FieldOfViewDegrees=Math.Clamp(fov,20,120)
        };
    }

    private void Mesh(int key,int shape,int rgb,float x,float y,float z,
        float width,float height,float depth,float yaw,float pitch,float roll)
    {
        Enter();
        if(width<=0 || height<=0 || depth<=0){Remove(key);return;}
        if(!nodes.TryGetValue(key,out int entity))
        {
            if(nodes.Count>=2048) throw new InvalidOperationException("Scene mesh limit exceeded");
            nodes[key]=entity=world.CreateEntity();
        }
        string material="mini."+rgb;
        string mesh=(shape&1)==0?"mini.box":"mini.ball";
        if(library.MaterialById(material)==null)
        {
            if(library.MaterialIds.Count>1024) throw new InvalidOperationException("Scene palette limit exceeded");
            var color=new Rgba((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
            library.AddMaterial(new Material(material,color,Unlit:(rgb&0x1000000)!=0));
        }
        var q=Quaternion.Multiply(Quaternion.FromYaw(yaw),
            Quaternion.Multiply(Quaternion.FromPitch(pitch),Quaternion.FromRoll(roll)));
        var pose=new Transform3D(new(x,y,z),q,new(width,height,depth));
        if(world.Get<Transform3D>(entity)==null) world.Add(entity,pose);
        else world.Replace(entity,pose);
        var current=world.Get<MeshRenderer>(entity);
        if(current==null || current.MeshId!=mesh || current.MaterialId!=material || current.CastShadow!=((shape&2)==0))
        {
            var renderer=new MeshRenderer(mesh,material,CastShadow:(shape&2)==0);
            if(current==null) world.Add(entity,renderer);
            else world.Replace(entity,renderer);
        }
    }

    // Bake stationary primitives by material once, retaining individual actors.
    private void Freeze()
    {
        if(frozen.Count!=0 || nodes.Count==0)return;
        foreach(var group in nodes.Values.GroupBy(e=>world.Get<MeshRenderer>(e)!))
        {
            var parts=group.Select(e=>(Mesh:group.Key.MeshId,Pose:world.Get<Transform3D>(e)!)).ToArray();
            string? name=batches.FirstOrDefault(b=>b.Parts.SequenceEqual(parts)).Id;
            if(name==null)
            {
                if(batches.Count>=256)throw new InvalidOperationException("Static batch limit exceeded");
                name="mini.batch."+batches.Count;
                List<MeshVertex> vertices=[];
                List<int> indices=[];
                foreach(var (meshId,pose) in parts)
                {
                    int start=vertices.Count;
                    var source=library.RequireMesh(meshId);
                    var scale=pose.Scale;
                    foreach(var v in source.Vertices)
                    {
                        var p=v.Position;
                        var n=v.Normal;
                        var position=pose.Rotation.Rotate(new(p.X*scale.X,p.Y*scale.Y,p.Z*scale.Z));
                        var normal=pose.Rotation.Rotate(new(n.X/scale.X,n.Y/scale.Y,n.Z/scale.Z)).Normalized();
                        vertices.Add(new(position+pose.Position,normal,v.Uv));
                    }
                    foreach(int index in source.Indices)indices.Add(start+index);
                }
                library.AddMesh(new MeshData(name,vertices.ToArray(),indices.ToArray()));
                batches.Add((parts,name));
            }
            int entity=world.CreateEntity();
            frozen.Add(entity);
            world.Add(entity,Transform3D.At(Vector3.Zero));
            world.Add(entity,group.Key with { MeshId=name });
        }
        foreach(var entity in nodes.Values)world.DestroyEntity(entity);
        nodes.Clear();
    }

    private void Remove(int key)
    {
        if(nodes.Remove(key,out int entity)) world.DestroyEntity(entity);
    }

    public void Restore()
    {
        if(original==null)return;
        foreach(var entity in nodes.Values)world.DestroyEntity(entity);
        nodes.Clear();
        foreach(var entity in frozen)world.DestroyEntity(entity);
        frozen.Clear();
        foreach(var item in hidden)world.Add(item.Entity,item.Component);
        hidden=[];
        window.Camera=original;
        original=null;
    }
}
