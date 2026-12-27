// Same embedded GLB primitives as BattleFiles. Draw only when input, assets or size change.
export function scene(canvas,models,url){
  const gl=canvas.getContext('webgl2',{antialias:true});
  if(!gl) return null;
  const program=gl.createProgram();
  function shader(type,source){
    const s=gl.createShader(type);gl.shaderSource(s,source);gl.compileShader(s);
    if(!gl.getShaderParameter(s,gl.COMPILE_STATUS))throw Error(gl.getShaderInfoLog(s));
    gl.attachShader(program,s);gl.deleteShader(s);
  }
  shader(gl.VERTEX_SHADER,`#version 300 es
    layout(location=0) in vec3 position;
    layout(location=1) in vec3 normal;
    layout(location=2) in vec2 uv;
    uniform vec3 center;
    uniform vec2 anchor,scale,angles;
    out vec2 tex;
    out float light;
    mat2 rot(float a){return mat2(cos(a),sin(a),-sin(a),cos(a));}
    vec3 pose(vec3 p){p.xz=rot(angles.x)*p.xz;p.yz=rot(angles.y)*p.yz;return p;}
    void main(){
      vec3 p=pose(position-center);
      gl_Position=vec4(anchor+p.xy*scale,-p.z*scale.y*.4,1.);
      light=.64+.8*max(0.,dot(normalize(pose(normal)),normalize(vec3(-.4,.7,.6))));
      tex=uv;
    }`);
  shader(gl.FRAGMENT_SHADER,`#version 300 es
    precision highp float;
    in vec2 tex;in float light;uniform sampler2D albedo;out vec4 color;
    void main(){color=vec4(texture(albedo,tex).rgb*light,1.);}`);
  gl.linkProgram(program);
  if(!gl.getProgramParameter(program,gl.LINK_STATUS))throw Error(gl.getProgramInfoLog(program));
  gl.useProgram(program);gl.enable(gl.DEPTH_TEST);
  const loc=n=>gl.getUniformLocation(program,n),cache=new Map(),abort=new AbortController();
  let pair=[],yaw=0,tilt=1.04,zoom=1,disposed=false;
  async function load(model){
    const raw=await (await fetch(url(models[model]),{signal:abort.signal})).arrayBuffer();
    const size=new DataView(raw).getUint32(12,true);
    const doc=JSON.parse(new TextDecoder().decode(new Uint8Array(raw,20,size)));
    const prim=doc.meshes[0].primitives[0],bytes=i=>{
      const v=doc.bufferViews[i];return new Uint8Array(raw,28+size+(v.byteOffset||0),v.byteLength);
    };
    const img=await createImageBitmap(new Blob([bytes(doc.images[0].bufferView)]),{resizeWidth:512});
    if(disposed){img.close();return;}
    const vao=gl.createVertexArray();gl.bindVertexArray(vao);
    for(const [i,name] of ['POSITION','NORMAL','TEXCOORD_0'].entries()){
      const a=doc.accessors[prim.attributes[name]];
      gl.bindBuffer(gl.ARRAY_BUFFER,gl.createBuffer());
      gl.bufferData(gl.ARRAY_BUFFER,bytes(a.bufferView),gl.STATIC_DRAW);
      gl.enableVertexAttribArray(i);
      gl.vertexAttribPointer(i,i===2?2:3,a.componentType,false,doc.bufferViews[a.bufferView].byteStride||0,a.byteOffset||0);
    }
    const idx=doc.accessors[prim.indices],p=doc.accessors[prim.attributes.POSITION];
    gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER,gl.createBuffer());
    gl.bufferData(gl.ELEMENT_ARRAY_BUFFER,bytes(idx.bufferView),gl.STATIC_DRAW);
    const texture=gl.createTexture();gl.bindTexture(gl.TEXTURE_2D,texture);
    gl.texImage2D(gl.TEXTURE_2D,0,gl.RGBA,gl.RGBA,gl.UNSIGNED_BYTE,img);img.close();gl.generateMipmap(gl.TEXTURE_2D);
    cache.set(model,{vao,texture,idx,center:p.min.map((v,i)=>(v+p.max[i])/2),length:Math.hypot(...p.max.map((v,i)=>v-p.min[i]))});
    draw();
  }
  function draw(){
    if(disposed)return;
    const w=canvas.width=Math.max(1,canvas.clientWidth*devicePixelRatio),h=canvas.height=Math.max(1,canvas.clientHeight*devicePixelRatio);
    gl.viewport(0,0,w,h);gl.clear(gl.COLOR_BUFFER_BIT|gl.DEPTH_BUFFER_BIT);
    pair.forEach((id,i)=>{
      const mesh=cache.get(id);if(!mesh)return;
      const s=zoom*(id.includes('Knife')?.88:.64)/mesh.length;
      gl.uniform2f(loc('angles'),yaw+(i?-.86:.3),tilt);
      gl.uniform2f(loc('anchor'),i?.64:-.63,i?.43:-.49);
      gl.uniform2f(loc('scale'),s*h/w,s);
      gl.uniform3fv(loc('center'),mesh.center);
      gl.bindTexture(gl.TEXTURE_2D,mesh.texture);gl.bindVertexArray(mesh.vao);
      gl.drawElements(gl.TRIANGLES,mesh.idx.count,mesh.idx.componentType,mesh.idx.byteOffset||0);
    });
  }
  const observer=new ResizeObserver(draw);observer.observe(canvas);
  canvas.onpointerdown=e=>canvas.setPointerCapture(e.pointerId);
  canvas.onpointermove=e=>{if(canvas.hasPointerCapture(e.pointerId)){yaw+=e.movementX*.012;tilt+=e.movementY*.012;draw();}};
  canvas.onwheel=e=>{e.preventDefault();zoom=Math.max(.45,Math.min(2,zoom-e.deltaY*.001));draw();};
  return {set(...ids){
    pair=ids;
    for(const id of ids)if(id&&!cache.has(id)){
      cache.set(id,null);load(id).catch(e=>{if(!disposed){console.error(e);canvas.parentElement.querySelector('small').textContent='桌饰模型加载失败';}});
    }
    draw();
  },dispose(){disposed=true;observer.disconnect();abort.abort();gl.getExtension('WEBGL_lose_context')?.loseContext();}};
}
