using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenEngine.Math3D;
using OpenEngine.Render;
using OpenEngine.Render3D;

internal static class BattleFiles
{
    internal static string PathOf(string name)=>Path.Combine(AppContext.BaseDirectory,"Battle",name);
    private static readonly List<PrivateFontCollection> fonts=new();
    private static FontFamily Family(string name)
    {
        var collection=new PrivateFontCollection();
        collection.AddFontFile(PathOf(name));
        fonts.Add(collection);
        return collection.Families[0];
    }
    internal static readonly FontFamily Bold=Family("SourceHanSansCN-Bold.otf");
    internal static readonly FontFamily Body=Family("SourceHanSansCN-Normal.otf");
    internal static readonly FontFamily Numbers=Family("Roboto-Black.ttf");

    internal static Texture Label(string text,int size,Rgba color)
    {
        using var font=new Font(text.All(char.IsAsciiDigit)?Numbers:size>=17?Bold:Body,size,GraphicsUnit.Pixel);
        using var measure=Graphics.FromHwnd(IntPtr.Zero);
        var extent=Size.Ceiling(measure.MeasureString(text,font));
        using var bmp=new Bitmap(extent.Width+4,extent.Height+4);
        using(var g=Graphics.FromImage(bmp))
        using(var brush=new SolidBrush(Color.FromArgb(color.R,color.G,color.B)))
        {
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            g.DrawString(text,font,brush,2,2);
        }
        // Centre the actual ink, excluding the font's asymmetric line padding.
        // Even dimensions keep texel centres aligned at integer HUD positions.
        var label=TextureOf(bmp);
        int left=bmp.Width,right=-1,top=bmp.Height,bottom=-1;
        for(int y=0;y<bmp.Height;y++)
        for(int x=0;x<bmp.Width;x++)
        {
            if(label.Pixels[4*(y*bmp.Width+x)+3]==0)continue;
            left=Math.Min(left,x); right=Math.Max(right,x);
            top=Math.Min(top,y); bottom=Math.Max(bottom,y);
        }
        if(right<0)return label;
        int width=(right-left+6)&~1,height=(bottom-top+6)&~1;
        var pixels=new byte[4*width*height];
        for(int y=top;y<=bottom;y++)
            Buffer.BlockCopy(label.Pixels,4*(y*bmp.Width+left),pixels,4*((y-top+2)*width+2),4*(right-left+1));
        return new Texture(width,height,pixels);
    }

    internal static Texture TextureOf(Bitmap bitmap)
    {
        var data=bitmap.LockBits(new Rectangle(0,0,bitmap.Width,bitmap.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        var pixels=new byte[bitmap.Width*bitmap.Height*4];
        try { Marshal.Copy(data.Scan0,pixels,0,pixels.Length); }
        finally { bitmap.UnlockBits(data); }
        for(int i=0;i<pixels.Length;i+=4) (pixels[i],pixels[i+2])=(pixels[i+2],pixels[i]);
        return new Texture(bitmap.Width,bitmap.Height,pixels);
    }

    // Static RC3 GLBs: one interleaved primitive, identity node and embedded PNGs.
    internal static void LoadProp(string id,MeshLibrary meshes,TextureLibrary textures)
    {
        var bytes=File.ReadAllBytes(Directory.GetFiles(PathOf(""),id+"-*.model.bin").OrderBy(f=>f.Length).First());
        int jsonSize=BitConverter.ToInt32(bytes,12), start=28+jsonSize;
        using var doc=JsonDocument.Parse(bytes.AsMemory(20,jsonSize));
        var root=doc.RootElement;
        var prim=root.GetProperty("meshes")[0].GetProperty("primitives")[0];
        var attr=prim.GetProperty("attributes");
        JsonElement Access(JsonElement index)=>root.GetProperty("accessors")[index.GetInt32()];
        JsonElement View(JsonElement item)=>root.GetProperty("bufferViews")[item.GetProperty("bufferView").GetInt32()];
        int Offset(JsonElement item)=>item.TryGetProperty("byteOffset",out var n)?n.GetInt32():0;
        int Location(JsonElement item)=>start+Offset(View(item))+Offset(item);
        var pos=Access(attr.GetProperty("POSITION"));
        var norm=Access(attr.GetProperty("NORMAL"));
        var uv=Access(attr.GetProperty("TEXCOORD_0"));
        var index=Access(prim.GetProperty("indices"));
        int stride=View(pos).GetProperty("byteStride").GetInt32();
        var vertices=new MeshVertex[pos.GetProperty("count").GetInt32()];
        var indices=new int[index.GetProperty("count").GetInt32()];
        float F(int offset)=>BitConverter.ToSingle(bytes,offset);
        Vector3 V(int offset)=>new(F(offset),F(offset+4),F(offset+8));
        Vector3 Limit(string key)
        {
            var a=pos.GetProperty(key);
            return new(a[0].GetSingle(),a[1].GetSingle(),a[2].GetSingle());
        }
        var min=Limit("min");var max=Limit("max");
        var pivot=new Vector3((max.X+min.X)/2,min.Y,(max.Z+min.Z)/2);
        float scale=2.3f/(max-min).Length;
        int p=Location(pos),n=Location(norm),u=Location(uv),j=Location(index);
        for(int i=0;i<vertices.Length;i++,p+=stride,n+=stride,u+=stride)
            vertices[i]=new((V(p)-pivot)*scale,V(n),new(F(u),F(u+4)));
        if(index.GetProperty("componentType").GetInt32()!=5123) throw new InvalidDataException(id);
        for(int i=0;i<indices.Length;i++) indices[i]=BitConverter.ToUInt16(bytes,j+2*i);
        meshes.AddMesh(new MeshData(id,vertices,indices));
        var image=View(root.GetProperty("images")[0]);
        using var stream=new MemoryStream(bytes,start+Offset(image),image.GetProperty("byteLength").GetInt32());
        using var original=new Bitmap(stream);
        using var diffuse=new Bitmap(original,512,512);
        var color=TextureOf(diffuse);
        // The helmet albedo is very dark under the linear D3D scene pass.
        if(id.StartsWith("British"))
            for(int i=0;i<color.Pixels.Length;i++)
                if(i%4!=3) color.Pixels[i]=(byte)Math.Min(255,color.Pixels[i]*2+19);
        textures.Add(id,color);
        meshes.AddMaterial(new Material(id,new(255,255,255),TextureId:id,Roughness:.65f,Metallic:.22f));
    }
}
