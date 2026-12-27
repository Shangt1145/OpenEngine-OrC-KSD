using System.Text.Json;
using System.Numerics;
using OpenEngine.Render;
using OpenEngine.Render3D;
using V3=OpenEngine.Math3D.Vector3;

// Static glTF 2.0 binary scenes. Decode CPU resources off the render thread.
// Only embedded buffers/images are accepted, never external paths or network URIs.
internal sealed class SceneGlb
{
    public readonly List<(MeshData Mesh, Material Material)> Parts = [];
    public readonly Dictionary<string,Texture> Images = new();
    static int Num(JsonElement e,string key,int fallback=0) => e.TryGetProperty(key,out var v)?v.GetInt32():fallback;
    static float[] ArrayOf(JsonElement e,string key,params float[] defaults) =>
        e.TryGetProperty(key,out var v)?v.EnumerateArray().Select(x=>x.GetSingle()).ToArray():defaults;
    static void Require(bool ok,string reason) { if(!ok) throw new InvalidDataException("GLB: "+reason); }
    static V3 Vec(Vector3 p) => new(p.X,p.Y,p.Z);

    public static SceneGlb Load(string path,string prefix)
    {
        Require(new FileInfo(path).Length is > 28 and <= 67108864,"file size");
        var bytes=File.ReadAllBytes(path);
        int U(int i)=>BitConverter.ToInt32(bytes,i);
        Require(U(0)==0x46546c67 && U(4)==2 && U(8)==bytes.Length && U(16)==0x4e4f534a,"header");
        int length=U(12),bin=checked(28+length);
        Require(length>0 && bin<=bytes.Length && U(bin-4)==0x004e4942 && U(bin-8)==bytes.Length-bin,"BIN chunk");
        using var json=JsonDocument.Parse(bytes.AsMemory(20,length));
        var root=json.RootElement;
        JsonElement At(string key,int index)=>root.GetProperty(key)[index];
        Require(root.GetProperty("buffers").GetArrayLength()==1 && !At("buffers",0).TryGetProperty("uri",out _),"embedded buffer required");
        var model=new SceneGlb();
        (int Start,int Length,int Step) View(int id)
        {
            var view=At("bufferViews",id);
            int start=checked(bin+Num(view,"byteOffset")),size=Num(view,"byteLength");
            Require(Num(view,"buffer")==0 && start>=bin && size>0 && size<=bytes.Length-start,"buffer bounds");
            return (start,size,Num(view,"byteStride"));
        }
        (int Start,int Step,int Count,int Type) Access(int id,int dim)
        {
            var a=At("accessors",id);
            int count=Num(a,"count"),type=Num(a,"componentType"),off=Num(a,"byteOffset");
            Require(!a.TryGetProperty("sparse",out _) && count is >0 and <=3000000 &&
                a.GetProperty("type").GetString()==(dim==1?"SCALAR":"VEC"+dim),"accessor layout");
            Require(dim==1?type is 5121 or 5123 or 5125:type==5126,"component type");
            var v=View(Num(a,"bufferView",-1));
            int size=dim*(type==5121?1:type==5123?2:4),step=v.Step==0?size:v.Step;
            Require(off>=0 && step>=size && off+(long)(count-1)*step+size<=v.Length,"accessor bounds");
            return(v.Start+off,step,count,type);
        }
        float F(int p)
        {
            float f=BitConverter.ToSingle(bytes,p);
            Require(float.IsFinite(f),"non-finite vertex");
            return f;
        }
        Vector3 Read(int p)=>new(F(p),F(p+4),F(p+8));
        long imageBytes=0;
        string? Image(JsonElement e,string key)
        {
            if(!e.TryGetProperty(key,out var map))return null;
            Require(Num(map,"texCoord")==0,"only TEXCOORD_0");
            int index=Num(At("textures",Num(map,"index",-1)),"source",-1);
            string id=prefix+".tex."+index;
            if(model.Images.ContainsKey(id))return id;
            var source=At("images",index);
            Require(source.GetProperty("mimeType").GetString() is "image/png" or "image/jpeg","image type");
            var v=View(Num(source,"bufferView",-1));
            using var stream=new MemoryStream(bytes,v.Start,v.Length,false);
            using var img=System.Drawing.Image.FromStream(stream);
            Require(img.Width<=4096 && img.Height<=4096 && (imageBytes+=4L*img.Width*img.Height)<=67108864,"texture budget");
            using var bitmap=new Bitmap(img);
            model.Images[id]=BattleFiles.TextureOf(bitmap);
            return id;
        }
        Material Surface(int i)
        {
            string id=prefix+".mat."+i;
            if(i<0)return new Material(id,new(255,255,255));
            var m=At("materials",i);
            string? normal=Image(m,"normalTexture");
            if(!m.TryGetProperty("pbrMetallicRoughness",out var p))return new Material(id,new(255,255,255),NormalMapId:normal);
            var c=ArrayOf(p,"baseColorFactor",1,1,1,1);
            byte B(int k)=>(byte)Math.Clamp(c[k]*255,0,255);
            return new Material(id,new(B(0),B(1),B(2),B(3)),Image(p,"baseColorTexture"),normal,
                Roughness:p.TryGetProperty("roughnessFactor",out var r)?r.GetSingle():1,
                Metallic:p.TryGetProperty("metallicFactor",out var metal)?metal.GetSingle():1,
                Blend:m.TryGetProperty("alphaMode",out var a)&&a.GetString()=="BLEND"?SurfaceBlend.Transparent:SurfaceBlend.Opaque);
        }
        int vertices=0,indices=0;
        var seen=new HashSet<int>();
        void Visit(int id,Matrix4x4 parent,int depth)
        {
            Require(depth<64 && seen.Add(id) && seen.Count<=2048,"node hierarchy");
            var node=At("nodes",id);
            Require(!node.TryGetProperty("skin",out _),"skinned meshes not supported");
            var m=ArrayOf(node,"matrix");
            var s=ArrayOf(node,"scale",1,1,1);
            var q=ArrayOf(node,"rotation",0,0,0,1);
            var t=ArrayOf(node,"translation",0,0,0);
            var local=m.Length==16?new Matrix4x4(m[0],m[1],m[2],m[3],m[4],m[5],m[6],m[7],m[8],m[9],m[10],m[11],m[12],m[13],m[14],m[15]):
                Matrix4x4.CreateScale(s[0],s[1],s[2])*Matrix4x4.CreateFromQuaternion(new(q[0],q[1],q[2],q[3]))*Matrix4x4.CreateTranslation(t[0],t[1],t[2]);
            var transform=local*parent;
            if(node.TryGetProperty("children",out var children))
                foreach(var child in children.EnumerateArray())Visit(child.GetInt32(),transform,depth+1);
            if(!node.TryGetProperty("mesh",out var mesh))return;
            Require(Matrix4x4.Invert(transform,out var inverse),"singular scale");
            var norm=Matrix4x4.Transpose(inverse);
            foreach(var part in At("meshes",mesh.GetInt32()).GetProperty("primitives").EnumerateArray())
            {
                Require(Num(part,"mode",4)==4 && model.Parts.Count<256,"triangle primitive limit");
                var attr=part.GetProperty("attributes");
                var pos=Access(Num(attr,"POSITION",-1),3);
                var normal=Access(Num(attr,"NORMAL",-1),3);
                var uv=attr.TryGetProperty("TEXCOORD_0",out var tex)?Access(tex.GetInt32(),2):default;
                Require((vertices+=pos.Count)<=1000000 && normal.Count==pos.Count && (uv.Count==0 || uv.Count==pos.Count),"vertex count");
                var vs=new MeshVertex[pos.Count];
                for(int k=0;k<vs.Length;k++)
                {
                    var point=Vector3.Transform(Read(pos.Start+k*pos.Step),transform);
                    var n=Vector3.Normalize(Vector3.TransformNormal(Read(normal.Start+k*normal.Step),norm));
                    Require(float.IsFinite(point.LengthSquared()) && float.IsFinite(n.X),"transform");
                    int u=uv.Start+k*uv.Step;
                    vs[k]=new(Vec(point),Vec(n),uv.Count==0?default:new(F(u),F(u+4)));
                }
                var ix=part.TryGetProperty("indices",out var index)?Access(index.GetInt32(),1):default;
                int count=ix.Count==0?pos.Count:ix.Count;
                Require(count%3==0 && (indices+=count)<=3000000,"indices");
                var ids=new int[count];
                for(int k=0;k<count;k++)
                {
                    int j=ix.Start+k*ix.Step;
                    ids[k]=ix.Type switch{5121=>bytes[j],5123=>BitConverter.ToUInt16(bytes,j),5125=>U(j),_=>k};
                }
                if(transform.GetDeterminant()<0)for(int k=0;k<count;k+=3)(ids[k],ids[k+1])=(ids[k+1],ids[k]);
                model.Parts.Add((new MeshData(prefix+"."+model.Parts.Count,vs,ids),Surface(Num(part,"material",-1))));
            }
        }
        foreach(var node in At("scenes",Num(root,"scene")).GetProperty("nodes").EnumerateArray())Visit(node.GetInt32(),Matrix4x4.Identity,0);
        Require(model.Parts.Count>0,"empty scene");
        return model;
    }
}
