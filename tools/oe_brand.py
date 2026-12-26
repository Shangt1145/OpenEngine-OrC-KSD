"""Build the editable intro from the author's icon.blend. Never save over the source."""
import bpy as b, math as m, os
from mathutils import Vector as V,Quaternion as Q
from pathlib import Path
s=b.context.scene
out=Path(b.data.filepath).parent/'OE-Pipe'
out.mkdir(exist_ok=True)
cam=s.camera
gear=s.objects['柱体']
blank=s.objects['立方体']
origin=gear.location.copy()
cq=cam.rotation_euler.to_quaternion()
gq=gear.rotation_euler.to_quaternion()
def z(a):return Q((0,0,1),m.radians(a))
base=gq@z(33)@Q((1,0,0),m.pi)
def key(o,k,t,v):
    setattr(o,k,v);o.keyframe_insert(data_path=k,frame=t)
def empty(name,pos,q):
    o=b.data.objects.new(name,None);s.collection.objects.link(o)
    o.empty_display_size=.16;o.location=pos;o.rotation_mode='QUATERNION';o.rotation_quaternion=q
    return o
axis=empty('01 • Drive axis',origin,base)
rotor=empty('02 • Drive   |   63 degrees',(0,0,0),Q())
rotor.parent=axis;rotor.rotation_mode='XYZ'
for t,a in [(1,63),(34,63),(61,-1.2),(65,0),(120,0)]:key(rotor,'rotation_euler',t,(0,0,m.radians(a)))
gear.name='03 • Original eight-tooth wheel'
gear.parent=rotor;gear.location=(0,0,0);gear.rotation_mode='QUATERNION';gear.rotation_quaternion=base.inverted()@gq
def shader(name,color,metal=.85,rough=.27,flat=True):
    mat=b.data.materials.new(name);mat.use_nodes=True;mat.diffuse_color=(*color,1)
    nodes=mat.node_tree.nodes;link=mat.node_tree.links.new
    p=nodes.get('Principled BSDF')
    p.inputs['Base Color'].default_value=(*color,1)
    p.inputs['Metallic'].default_value=metal;p.inputs['Roughness'].default_value=rough
    e=nodes.new('ShaderNodeEmission');e.location=(0,380)
    mix=nodes.new('ShaderNodeMixShader');mix.location=(370,240)
    link(p.outputs[0],mix.inputs[1]);link(e.outputs[0],mix.inputs[2]);link(mix.outputs[0],nodes.get('Material Output').inputs[0])
    for t,v in ([(1,0),(76,0),(89,1)] if flat else [(1,1)]):
        mix.inputs[0].default_value=v;mix.inputs[0].keyframe_insert('default_value',frame=t)
    for t,v in [(1,0),(79,0),(91,1),(109,1),(120,0)]:
        e.inputs['Strength'].default_value=v;e.inputs['Strength'].keyframe_insert('default_value',frame=t)
    return mat
steel=shader('Satin nickel',(.32,.38,.46))
bright=shader('Forged chrome',(.58,.65,.74),.76,.33)
ink=shader('Lettering',(1,1,1),flat=False)
def finish(o,mat,d):
    o.data.materials.clear();o.data.materials.append(mat)
    mod=o.modifiers.new('Machined edge','BEVEL');mod.width=d;mod.segments=4;mod.harden_normals=True;mod.angle_limit=.28
    o.modifiers.new('Face normals','WEIGHTED_NORMAL')
finish(gear,steel,.029)
def prism(name,pts,h,parent,mat,bevel):
    import bmesh
    mesh=b.data.meshes.new(name)
    n=len(pts)
    mesh.from_pydata([(x,y,k*h*.5) for k in [-1,1] for x,y in pts],[],[tuple(range(n)),tuple(range(n,2*n))]+[(i,(i+1)%n,(i+1)%n+n,i+n) for i in range(n)])
    bm=bmesh.new();bm.from_mesh(mesh);bmesh.ops.recalc_face_normals(bm,faces=list(bm.faces));bm.to_mesh(mesh);bm.free()
    o=b.data.objects.new(name,mesh);s.collection.objects.link(o);o.parent=parent;finish(o,mat,bevel);return o
def regular(n,r):return [(r*m.cos(i*m.tau/n),r*m.sin(i*m.tau/n)) for i in range(n)]
hub=prism('04 • Pipe collar',regular(64,.337),.535,rotor,bright,.026);hub.location.z=.58
spindle=prism('05 • Coupling',regular(8,.475),.93,rotor,steel,.018);spindle.location.z=-.04
for t,v in [(1,1),(75,1),(89,.045)]:key(gear,'scale',t,(1,1,.75*v))
for obj in (spindle,hub):
    for t,v in [(1,1),(70,1),(80,.001)]:key(obj,'scale',t,(v,v,v))
    key(obj,'hide_render',79,False);key(obj,'hide_render',80,True)
    key(obj,'location',70,obj.location.copy());key(obj,'location',80,(0,0,0))
# Hollow pipe, cut through the drive socket
b.ops.mesh.primitive_cylinder_add(vertices=64,radius=.225,depth=2.6)
cut=b.context.object;cut.name='Pipe bore';cut.parent=rotor;cut.location=(0,0,.18);cut.hide_render=True;cut.hide_set(True)
for part in (hub,spindle):
    mod=part.modifiers.new('Through bore','BOOLEAN');mod.operation='DIFFERENCE';mod.object=cut
    part.modifiers.move(2,0)
blank.name='REFERENCE • Original block';blank.hide_render=True;blank.display_type='WIRE';blank.hide_set(True)
w=empty('06 • Pipe wrench',(0,0,0),Q())
parts=[]
def piece(name,points,h,material=bright,d=.02):
    o=prism(name,points,h,w,material,d);parts.append(o);return o
def box(name,x1,x2,y1,y2,h,material=steel,d=.014):
    return piece(name,[(x1,y1),(x2,y1),(x2,y2),(x1,y2)],h,material,d)
handle=piece('I beam • forged handle',[(.38,-.34),(.71,-.34),(.88,-.235),(1.09,-.18),(2.15,-.174),(2.28,-.215),(2.39,-.16),(2.43,-.07),(2.43,.07),(2.39,.16),(2.28,.215),(2.15,.174),(1.08,.185),(.86,.24),(.67,.275),(.38,.24)],.25,steel,.035)
for side in [-1,1]:
    rib=box('Raised web',.88,2.26,-.104,.104,.041,bright,.016);rib.location.z=side*.124
b.ops.mesh.primitive_cylinder_add(vertices=40,radius=.085,depth=.62)
hole=b.context.object;hole.parent=w;hole.location=(2.28,0,0);hole.hide_render=True;hole.hide_set(True)
for part in parts:
    mod=part.modifiers.new('Hanging eye','BOOLEAN');mod.object=hole;mod.operation='DIFFERENCE';part.modifiers.move(2,0)
jaw=empty('Adjustable hook',(0,0,0),Q());jaw.parent=w
hook=piece('Sliding hook',[(-.61,-.265),(-.382,-.265),(-.382,.294),(-.308,.364),(.355,.364),(.355,.557),(-.36,.557),(-.49,.505),(-.585,.372),(-.61,.28)],.31)
hook.parent=jaw
box('Heel jaw',.381,.577,-.329,.285,.36,bright)
for side in [-1,1]:
    for i in range(9):
        y=(i-4)*.058
        tooth=piece('Biting edge',[(side*.39,y-.028),(side*.34,y),(side*.39,y+.028)],.30,steel,.003)
        if side<0:tooth.parent=jaw
box('Thread bar',.33,1.215,.36,.545,.19,steel).parent=jaw
for i in range(14):
    x=.35+.062*i
    box('Thread',x,x+.031,.334,.57,.22,bright,.005).parent=jaw
box('Guide',.42,.63,.18,.612,.37,steel)
box('Yoke',.92,1.07,.14,.61,.37,steel)
for i in range(7):
    b.ops.mesh.primitive_cylinder_add(vertices=24,radius=.242 if i%2==0 else .22,depth=.042,rotation=(0,m.pi/2,0))
    roll=b.context.object;roll.name='Knurled adjuster';roll.parent=w;roll.location=(.654+i*.04,.438,0);finish(roll,bright if i%2==0 else steel,.007);parts.append(roll)
for t,x in [(1,-.11),(29,-.11),(34,0),(65,0),(70,-.12),(82,-.19)]:key(jaw,'location',t,(x,0,0))
mount=empty('Jaw alignment',(0,0,0),z(-63));mount.parent=rotor
w.parent=mount
from mathutils import Matrix
# Center the final tool on the author's block in world coordinates.
corners=[blank.matrix_world@v.co for v in blank.data.vertices]
center=sum(corners,V())/8
edges=[corners[0]-corners[i] for i in (1,2,4)]
rest=Matrix([edge.normalized() for edge in edges]).transposed().to_quaternion()
scale=edges[0].length/(2.43+.80)
width=edges[1].length/1.02
depth=edges[2].length/.484
end=center-rest@V(((2.43-.80)*.5*scale,.17*width,0))
dest=(base@z(-63)).inverted()@(end-origin)
orient=(base@z(-63)).inverted()@rest
for t,p,q in [(1,(0,4.6,.692),Q()),(16,(0,3.2,.692),Q()),(31,(0,0,.692),Q()),(65,(0,0,.692),Q()),(71,(0,0,1.08),Q()),(78,(1.45,1.1,1.64),Q()),(87,dest,orient),(120,dest,orient)]:
    key(w,'location',t,p);key(w,'rotation_quaternion',t,q)
for t,v in [(1,1),(70,1),(87,scale)]:key(w,'scale',t,(v,v,v) if t<87 else (scale,width,depth))
# Original camera kept as endpoint; widen framing for the wordmark.
cl=cam.location.copy();cam.rotation_mode='QUATERNION'
for t,offset,aim,lens,shift in [(1,(-1.5,.7,-4.9),(-.95,.32,0),67,0),(24,(-.85,.53,-2.65),(-.1,.1,0),45,0),(56,(.5,-.42,-.8),(.1,-.65,0),37,0),(85,(0,0,0),None,35,-.079)]:
    loc=cl+cq@V(offset)
    q=(origin+cq@V(aim)-loc).to_track_quat('-Z','Y') if aim else cq
    key(cam,'location',t,loc);key(cam,'rotation_quaternion',t,q);key(cam.data,'lens',t,lens);key(cam.data,'shift_y',t,shift)
def text(txt,font,size,y,space):
    curve=b.data.curves.new(txt,'FONT');curve.body=txt;curve.font=b.data.fonts.load('C:/Windows/Fonts/'+font+'.ttf');curve.align_x='CENTER';curve.align_y='CENTER';curve.size=size;curve.space_character=space
    o=b.data.objects.new(txt,curve);s.collection.objects.link(o);o.parent=cam;o.location=(0,y,-9.3);curve.materials.append(ink);o.visible_shadow=False
    key(o,'hide_render',79,True);key(o,'hide_render',80,False)
    b.context.view_layer.objects.active=o;o.select_set(True);b.ops.object.convert(target='CURVE');o.select_set(False)
b.ops.object.select_all(action='DESELECT')
text('POWERED BY','segoeui',.192,-1.755,1.45)
text('OpenEngine','seguisb',.584,-2.202,1.015)
s.world=b.data.worlds.new('Black stage');s.world.use_nodes=True;s.world.node_tree.nodes.get("Background").inputs[1].default_value=0
def light(name,xyz,power,size,width,col):
    data=b.data.lights.new(name,'AREA');o=b.data.objects.new(name,data);s.collection.objects.link(o)
    o.location=origin+cq@V(xyz);o.rotation_euler=(origin-o.location).to_track_quat('-Z','Y').to_euler()
    data.shape='RECTANGLE';data.size=size;data.size_y=width;data.color=col
    for t,v in [(1,0),(14,1 if name=='Ice' else .34),(28,1),(75,1),(89,0)]:key(data,'energy',t,v*power*.175)
    return o
light('Ice',(-3,1,-2),440,4,.45,(.29,.64,1))
light('Softbox',(-2,4,3),510,5,2,(.94,.97,1))
light('Key',(4,0,3),330,1.6,4,(1,1,1))
light('Fill',(-1,-4,2),155,4,.6,(.72,.87,1))
light('Top rim',(1,4,-3),380,5,.36,(1,1,1))
s.render.engine='CYCLES';s.cycles.denoiser='OPTIX';s.cycles.samples=12;s.cycles.use_denoising=True;s.cycles.max_bounces=2
pref=b.context.preferences.addons['cycles'].preferences;pref.compute_device_type='OPTIX'
for d in pref.get_devices_for_type('OPTIX'):d.use=d.type=='OPTIX'
s.cycles.device='GPU';s.render.use_persistent_data=True
s.render.resolution_percentage=100;s.render.fps=30;s.frame_start=1;s.frame_end=120
s.render.image_settings.file_format='PNG';s.render.image_settings.color_mode='RGB';s.render.film_transparent=False
s.view_settings.view_transform='Standard';s.view_settings.look='None'
for t,txt in [(1,'01 LIGHT'),(33,'02 GRIP'),(61,'03 LOCK'),(71,'04 LIFT'),(89,'05 SIGNATURE'),(109,'06 OUT')]:s.timeline_markers.new(txt,frame=t)
s.view_layers[0].use_pass_object_index=True
for obj in parts:obj.pass_index=1
g=b.data.node_groups.new('Signature • clear space','CompositorNodeTree')
s.compositing_node_group=g
g.interface.new_socket(name='Image',in_out='OUTPUT',socket_type='NodeSocketColor')
def node(t,x,y):
    n=g.nodes.new(t);n.location=(x,y);return n
wire=g.links.new
rl=node('CompositorNodeRLayers',0,0);rl.scene=s;rl.layer=s.view_layers[0].name
mask=node('CompositorNodeIDMask',220,-200)
mask.inputs[1].default_value=1;mask.inputs[2].default_value=True
wire(rl.outputs['Object Index'],mask.inputs[0])
dil=node('CompositorNodeDilateErode',430,-150)
wire(mask.outputs[0],dil.inputs[0])
for t,val in [(1,0),(78,0),(86,9)]:
    dil.inputs[1].default_value=val;dil.inputs[1].keyframe_insert('default_value',frame=t)
sub=node('ShaderNodeMath',630,-150);sub.operation='SUBTRACT'
wire(dil.outputs[0],sub.inputs[0]);wire(mask.outputs[0],sub.inputs[1])
mix=node('ShaderNodeMix',850,100);mix.data_type='RGBA'
wire(sub.outputs[0],mix.inputs[0]);wire(rl.outputs[0],mix.inputs[6]);mix.inputs[7].default_value=(0,0,0,1)
wire(mix.outputs[2],node('NodeGroupOutput',1080,100).inputs[0])
from mathutils.bvhtree import BVHTree
def tree(o):
    e=o.evaluated_get(b.context.evaluated_depsgraph_get())
    return BVHTree.FromPolygons([e.matrix_world@v.co for v in e.data.vertices],[p.vertices[:] for p in e.data.polygons])
for t in range(1,91):
    s.frame_set(t)
    wt=[tree(o) for o in parts]
    for obj in (gear,hub,spindle):
        target=tree(obj)
        if any(x.overlap(target) for x in wt):print('CONTACT',t,obj.name)
for screen in b.data.screens:
    for area in screen.areas:
        if area.type=='VIEW_3D':
            space=area.spaces.active
            space.region_3d.view_perspective='CAMERA'
            space.overlay.show_overlays=False
s.frame_set(96)
def bounds(objs):
    pts=[o.matrix_world@v.co for o in objs for v in o.data.vertices]
    return [(round(min(p[i] for p in pts),4),round(max(p[i] for p in pts),4)) for i in range(3)]
for edge in edges:
    vals=[(o.matrix_world@v.co-center).dot(edge.normalized()) for o in parts for v in o.data.vertices]
    print('LIMIT',min(vals),max(vals),edge.length/2)
print('TOOL',bounds(parts),'BLOCK',bounds([blank]))
s.frame_set(45);s.render.filepath='//frames/'
b.context.preferences.filepaths.save_version=0
b.ops.wm.save_as_mainfile(filepath=str(out/'OpenEngine-Pipe.blend'))
s.render.resolution_percentage=50
for t in [76,84,96]:
    s.frame_set(t);s.render.filepath=str(out/f'check{t}.png');b.ops.render.render(write_still=True)

