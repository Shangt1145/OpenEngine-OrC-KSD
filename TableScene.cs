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
    public static void Build(Engine engine, GameWindow3D window)
    {
        window.Camera = new Camera3D { Position = new Vector3(0, 13.5f, 8.8f), FieldOfViewDegrees = 43 }
            .LookingAt(Vector3.Zero);
        window.Settings = PipelineSettings.Neutral with { EnableBloom = false, Vignette = .32f };
        var world = engine.Context.Service<World>("world");
        var library = engine.Context.Service<MeshLibrary>("meshes");
        // RC3 fallback desk material, with continuous grain in table space.
        const int n=1024;
        var pixels=new byte[n*n*4];
        var noise=new Random(23);
        for(int y=0;y<n;y++)
        for(int x=0;x<n;x++)
        {
            double v=y+3*Math.Sin(x*.015+y*.013)+1.4*Math.Cos(x*.028-y*.04);
            int grain=(int)(5*Math.Sin(v*2)+4*Math.Sin(v*.5)+6*Math.Sin(v*.071)+noise.Next(-6,7));
            int i=(y*n+x)*4;
            pixels[i]=(byte)(93+grain);
            pixels[i+1]=(byte)(93+grain);
            pixels[i+2]=(byte)(80+grain);
            pixels[i+3]=255;
        }
        engine.Context.Service<TextureLibrary>("textures").Add("grain",new Texture(n,n,pixels));
        library.AddMaterial(new Material("desk",new(255,255,255),TextureId:"grain"));
        void Box(string material, float x, float y, float z, float width, float height, float depth)
        {
            int entity = world.CreateEntity();
            world.AddComponent(entity, new Transform3D(new Vector3(x, y, z), Quaternion.Identity,
                new Vector3(width, height, depth)));
            world.AddComponent(entity, new MeshRenderer("box", material));
        }

        Box("desk",0,-.16f,0,35,.3f,25);
        world.AddComponent(world.CreateEntity(), new DirectionalLight(new Vector3(.55f,-1,.45f),
            new Rgba(255,235,205), 1.1f));
        world.AddComponent(world.CreateEntity(), new AmbientLight(new Rgba(65,75,82)));
    }
}
