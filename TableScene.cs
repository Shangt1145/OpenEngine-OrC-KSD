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
        window.Camera = new Camera3D { Position = new Vector3(0, 14, 3), FieldOfViewDegrees = 42 }
            .LookingAt(Vector3.Zero);
        window.Settings = PipelineSettings.Neutral with { EnableBloom = false, Vignette = .32f };
        var world = engine.Context.Service<World>("world");
        var library = engine.Context.Service<MeshLibrary>("meshes");
        void MaterialColor(string id, Rgba color) => library.AddMaterial(new Material(id, color));
        MaterialColor("desk", new(93, 69, 51));
        MaterialColor("felt", new(43, 69, 65));
        MaterialColor("brass", new(185, 148, 87));
        MaterialColor("paper", new(202, 192, 163));
        MaterialColor("case", new(40, 46, 44));
        void Box(string material, float x, float y, float z, float width, float height, float depth)
        {
            int entity = world.CreateEntity();
            world.AddComponent(entity, new Transform3D(new Vector3(x, y, z), Quaternion.Identity,
                new Vector3(width, height, depth)));
            world.AddComponent(entity, new MeshRenderer("box", material));
        }

        for (int i = -5; i <= 5; i++)
            Box("desk", 0, -.25f, i * 1.4f, 34, .5f, 1.38f);
        Box("brass", 0, .04f, 0, 14.5f, .08f, 9.2f);
        Box("felt", 0, .09f, 0, 14.35f, .04f, 9.05f);
        foreach (int side in new[] { -1, 1 })
        {
            Box("brass", 0, .116f, side * 1.42f, 13.8f, .008f, .025f);
            for (int i = -16; i <= 16; i++)
                Box("brass", i * .4f, .116f, side * 1.53f, .022f, .008f, i % 4 == 0 ? .16f : .07f);
            Box("case", side * 8.65f, .23f, -side * 3.6f, 2.2f, .46f, 2.8f);
            Box("brass", side * 8.65f, .48f, -side * 3.6f, 1.4f, .04f, .32f);
            for (int i = 0; i < 4; i++)
                Box("paper", side * (8.9f + i * .08f), .04f + i * .085f, side * 3.9f, 2.3f, .08f, 3);
        }
        world.AddComponent(world.CreateEntity(), new DirectionalLight(new Vector3(.55f,-1,.45f),
            new Rgba(255,235,205), 1.1f));
        world.AddComponent(world.CreateEntity(), new AmbientLight(new Rgba(65,75,82)));
    }
}
