using OpenEngine.Gpu;
using Vortice.Direct3D11;
using Vortice.Direct3D;
using Vortice.DXGI;

// Both images stay on the GPU. Only the incoming scene is rendered during
// the zoom. The paused table is an immutable frame including its 2D cards.
internal sealed class ScenePortal : IDisposable
{
    private const string Source = """
        Texture2D desk:register(t0);
        Texture2D scene:register(t1);
        SamplerState linearClamp:register(s0);
        cbuffer Phase:register(b0){float t;float aspect;float height;float unused;}
        struct V {float4 p:SV_POSITION; float2 uv:TEXCOORD;};
        V VS(uint id:SV_VertexID){
            V v; v.uv=float2((id<<1)&2,id&2);v.p=float4(v.uv*float2(2,-2)+float2(-1,1),0,1);return v;
        }
        float4 PS(V v):SV_TARGET{
            float a=smoothstep(0,.34,t), z=smoothstep(.27,1,t);
            float2 center=float2(.5,.5+.24*(1-a));
            float2 p=(v.uv-center)*float2(aspect,1);
            float angle=-.12*(1-a);
            p=mul(float2x2(cos(angle),-sin(angle),sin(angle),cos(angle)),p);
            float2 size=lerp(float2(.18,.256)*lerp(.14,1,a),float2(aspect*.51,.51),z);
            float2 q=abs(p)-size+.018;
            float d=length(max(q,0))+min(max(q.x,q.y),0)-.018;
            float3 back=desk.Sample(linearClamp,(v.uv-.5)*(1-.09*z)+.5).rgb;
            float reveal=smoothstep(0,.12,t);
            back*=1-reveal*(.42+.32*exp(-abs(d)*24));
            float2 uv=.5+p/(2*size.y*float2(aspect,1));
            uv=lerp(uv,v.uv,smoothstep(.88,1,t));
            float3 live=scene.Sample(linearClamp,uv).rgb;
            float border=(1-smoothstep(.68,1,t));
            float3 rim=lerp(float3(.91,.83,.63),float3(1,.38,.12),step(.0,p.y));
            float3 card=lerp(live,rim,smoothstep(-.009*border,-.007*border+.0001,d)*border);
            return float4(lerp(back,card,reveal*(1-smoothstep(-1/height,1/height,d))),1);
        }
        """;
    private readonly ID3D11VertexShader vs;
    private readonly ID3D11PixelShader ps;
    private readonly ID3D11SamplerState sampler;
    private readonly ID3D11Buffer constants;
    private readonly GpuContext gpu;
    private ID3D11Texture2D? desk,live;
    private ID3D11ShaderResourceView? deskView,liveView;
    private readonly float[] parameters=new float[4];
    private int width,height;
    public bool Allocated=>desk!=null;
    public static (byte[] Vertex,byte[] Pixel) Compile() =>
        (GpuContext.CompileShader(Source,"VS","vs_5_0"),GpuContext.CompileShader(Source,"PS","ps_5_0"));

    public ScenePortal(GpuContext gpu,(byte[] Vertex,byte[] Pixel) code)
    {
        this.gpu=gpu;
        vs=gpu.Device.CreateVertexShader(code.Vertex);
        ps=gpu.Device.CreatePixelShader(code.Pixel);
        sampler=gpu.CreateSampler(Filter.MinMagMipLinear,TextureAddressMode.Clamp);
        constants=gpu.CreateConstantBuffer(4);
    }
    private ID3D11Texture2D Target()=>gpu.Device.CreateTexture2D(new Texture2DDescription{
        Width=(uint)gpu.Width, Height=(uint)gpu.Height, MipLevels=1, ArraySize=1,
        Format=Format.B8G8R8A8_UNorm,SampleDescription=new SampleDescription(1,0),
        BindFlags=BindFlags.ShaderResource});
    private void Snapshot(ID3D11Texture2D destination)
    {
        using var source=gpu.BackBufferView.Resource;
        gpu.Context.CopyResource(destination,source);
    }
    public void SaveTable()
    {
        Clear();
        desk=Target();
        deskView=gpu.Device.CreateShaderResourceView(desk);
        Snapshot(desk);
    }
    public void Draw(float progress)
    {
        if(live==null || width!=gpu.Width || height!=gpu.Height)
        {
            liveView?.Dispose(); live?.Dispose();
            live=Target();liveView=gpu.Device.CreateShaderResourceView(live);
            width=gpu.Width;height=gpu.Height;
        }
        Snapshot(live);
        var ctx=gpu.Context;
        parameters[0]=progress;parameters[1]=(float)width/height;parameters[2]=height;
        ctx.UpdateSubresource(parameters,constants,0,0,0);
        ctx.OMSetBlendState(null);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(vs);ctx.PSSetShader(ps);
        ctx.PSSetConstantBuffers(0,1,new[]{constants});
        ctx.PSSetSampler(0,sampler);
        ctx.PSSetShaderResource(0,deskView!);ctx.PSSetShaderResource(1,liveView!);
        ctx.Draw(3,0);
        ctx.PSSetShaderResource(0,null!);ctx.PSSetShaderResource(1,null!);
    }
    public void Clear()
    {
        liveView?.Dispose();liveView=null;live?.Dispose();live=null;
        deskView?.Dispose();deskView=null;desk?.Dispose();desk=null;
    }
    public void Dispose(){Clear();vs.Dispose();ps.Dispose();sampler.Dispose();constants.Dispose();}
}
