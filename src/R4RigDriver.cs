using System.Reflection;
using TTAirship.R4;
using UnityEngine;
using NMatrix = System.Numerics.Matrix4x4;
using NQuat = System.Numerics.Quaternion;
using NVec = System.Numerics.Vector3;

namespace TTAirship;

internal sealed class R4RigDriver
{
    private sealed class Joint
    {
        internal int Index, Parent;
        internal float Scale;
        internal Transform Target = null!;
        internal NVec Rest, ParentRest;
        internal Vector3 LastPosition;
        internal Quaternion LastRotation=Quaternion.identity;
    }
    private sealed class Auxiliary
    {
        internal string Input="";
        internal Transform Target=null!;
        internal float[] Times=Array.Empty<float>();
        internal Vector3[] Position=Array.Empty<Vector3>();
        internal Quaternion[] Rotation=Array.Empty<Quaternion>();
    }
    readonly AirshipRig rig;
    readonly Joint[] joints;
    readonly Joint[] pointers;
    readonly R4Presentation instrumentDisplay=new("仪表指针与液柱");
    bool repaintInstruments;
    readonly NMatrix[] reference;
    readonly NMatrix[] inverseReference;
    readonly Dictionary<string,string> hits = new(StringComparer.Ordinal);
    readonly IReadOnlyDictionary<string,Transform> nodes;
    readonly Dictionary<string,AirshipRig.Light> lampDefinitions;
    readonly List<R4LampDisplay> lamps=new();
    readonly R4LampDisplay.Finishes warningFinishes;
    readonly Dictionary<string,List<SkinnedMeshRenderer>> columns=new();
    readonly Dictionary<string,float> values=new(StringComparer.Ordinal);
    readonly Dictionary<string,List<Auxiliary>> auxiliary=new(StringComparer.Ordinal);
    readonly HashSet<string> changed=new(StringComparer.Ordinal);
    readonly Vector3 seatFront;
    readonly Transform horizon;
    readonly int horizonIndex;
    internal Vector3 SeatOffset => nodes["INT_座椅滑座"].localPosition-seatFront;

    internal R4RigDriver(AssetData data,Dictionary<string,NodeData> definitions,
                         IReadOnlyDictionary<string,Transform> transforms,R4LampDisplay.Finishes warningFinishes)
    {
        this.warningFinishes=warningFinishes;
        nodes=transforms;
        using var json=Assembly.GetExecutingAssembly().GetManifestResourceStream("TTAirship.R4Rig.json")
            ??throw new InvalidDataException("Missing R4 motion binding");
        rig=new AirshipRig(json);
        if(!string.Equals(data.SourceSHA256,rig.SourceSha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("R4 geometry and motion references differ");
        reference=(NMatrix[])rig.WorldMatrices.Clone();
        inverseReference=new NMatrix[reference.Length];
        var driven=new List<Joint>();
        var instruments=new List<Joint>();
        for(int i=0;i<reference.Length;i++){
            var n=rig.Nodes[i];
            if(!NMatrix.Invert(reference[i],out inverseReference[i]))
                throw new InvalidDataException("Invalid rest transform: "+n.Id);
            var def=definitions[n.Id];
            if(!def.RigDriven) continue;
            var parent=n.Parent<0?Vector3.zero:AirshipAsset.V(definitions[rig.Nodes[n.Parent].Id].Pivot);
            var t=transforms[n.Id];
            if(n.Id==R4RigSpace.ProjectedHorizon){
                horizonIndex=i;
                continue;
            }
            // The dial spindles have no interaction or collision. Keep every other
            // mechanical channel, especially external actuators, in the physical rig.
            var group=n.Id.EndsWith("指针轴",StringComparison.Ordinal) || n.Id=="R4_姿态表转向游针" ? instruments : driven;
            group.Add(new Joint{Index=i,Parent=n.Parent,Target=t,Rest=new NVec(def.Pivot[0],def.Pivot[1],def.Pivot[2]),
                                ParentRest=new NVec(parent.x,parent.y,parent.z),Scale=def.RigScale,LastPosition=t.localPosition});
        }
        joints=driven.ToArray();
        pointers=instruments.ToArray();
        // The rotating globe is projected into a shallow dial. A single rigid
        // rotation cannot represent rotation inside its nonuniform parent.
        var ball=transforms[R4RigSpace.ProjectedHorizon];
        var (scale,orientation)=R4RigSpace.Projection(reference[rig.Nodes[horizonIndex].Parent]);
        var frame=Layer(ball.parent,"R4_HorizonProjection");
        frame.localPosition=ball.localPosition;
        frame.localRotation=new Quaternion(orientation.X,orientation.Y,orientation.Z,orientation.W);
        frame.localScale=new Vector3(scale.X,scale.Y,scale.Z);
        horizon=Layer(frame,"R4_HorizonPitch");
        var unscale=Layer(horizon,"R4_HorizonUnscale");
        unscale.localScale=new Vector3(1/scale.X,1/scale.Y,1/scale.Z);
        var unrotate=Layer(unscale,"R4_HorizonRestAxes");
        unrotate.localRotation=Quaternion.Inverse(frame.localRotation);
        ball.SetParent(unrotate,false);
        ball.localPosition=Vector3.zero;
        if(joints.Length==0 || data.ExtraMotions.Length==0) throw new InvalidDataException("No R4 mechanical channels");
        foreach(var hit in rig.Interactions) hits.Add(rig.Nodes[hit.Node].Id,hit.Inputs[0]);
        lampDefinitions=rig.Lights.ToDictionary(light=>rig.Nodes[light.Node].Id);
        foreach(var m in data.ExtraMotions){
            var a=new Auxiliary{Input=m.Input,Target=nodes[m.Node],Times=m.Times,
                Position=m.Keys.Select(AirshipAsset.V).ToArray(),
                Rotation=m.Keys.Select(k=>new Quaternion(k[3],k[4],k[5],k[6])).ToArray()};
            if(!auxiliary.TryGetValue(m.Input,out var group)) auxiliary.Add(m.Input,group=new());
            group.Add(a);
        }
        foreach(var item in rig.Inputs) values.Add(item.Key,(float)item.Value.Default);
        values.Add("tail.rudder",0f);
        values.Add("tail.elevator",0f);
        foreach(var id in new[]{"boiler.supply","boiler.relief","boiler.feed","boiler.air"})
            rig.Set(id,WheelRigFraction(id,values[id]));
        foreach(var key in new[]{"throttle.l","throttle.r"})values[key]=(values[key]-10)/.9f;
        foreach(var key in auxiliary.Keys) values.Add(key,key is "bedroom.door" or "bathroom.door" ? 1f : 0f);
        seatFront=nodes["INT_座椅滑座"].localPosition;
        foreach(var key in values.Keys) changed.Add(key);
    }
    internal string? ActionFor(string collider) => hits.TryGetValue(collider,out var key)?key:null;
    static Transform Layer(Transform parent,string name)
    {
        var t=new GameObject(name).transform;
        t.SetParent(parent,false);
        return t;
    }
    internal float Value(string input)=>values[input];
    internal const float AltimeterRange=R4Altimeter.Range;
    internal static float AltitudeFraction(float metres)=>
        metres>=0 && metres<=AltimeterRange ? metres/AltimeterRange : -1f;
    // The original 540-degree curves open counterclockwise as seen by the
    // operator. Travel backwards around those curves from the same closed pose.
    // Wrapping complete turns keeps the rig input within its authored range.
    internal static float WheelRigFraction(string id,float value)
    {
        float degrees=value*(id=="boiler.supply"?180f:540f);
        return (360f-degrees%360f)/540f;
    }
    internal void Set(string input,float value)
    {
        if(!values.TryGetValue(input,out var old)) throw new ArgumentException("Unknown R4 axis "+input);
        if(input=="airspeed"){
            value=Mathf.Clamp01(value/R4GaugeReadings.AirspeedRange)*(float)rig.Inputs[input].Max;
        }else if(input=="altitude"){
            // The R4 art binding uses a 0–1000 scale. Keep its authored stroke
            // and reserve -1 for a blank column when the ground is out of range.
            float fraction=AltitudeFraction(value);
            value=fraction<0 ? -1 : fraction*(float)rig.Inputs[input].Max;
        }
        if(!float.IsFinite(value)||old==value)return;
        values[input]=value;
        changed.Add(input);
        if(rig.Inputs.ContainsKey(input)){
            // The red brake section occupies the aft tenth of the existing lever travel.
            var visual=input switch {
                "throttle.l" or "throttle.r" => value<0 ? 10+value : 10+.9f*value,
                "boiler.supply" or "boiler.relief" or "boiler.feed" or "boiler.air" => WheelRigFraction(input,value),
                _ => value
            };
            rig.Set(input,visual);
        }
    }
    internal void BindVisual(MeshData mesh,Renderer renderer)
    {
        if(mesh.MorphInput.Length!=0){
            var skin=renderer.Cast<SkinnedMeshRenderer>();
            if(!columns.TryGetValue(mesh.MorphInput,out var list))columns.Add(mesh.MorphInput,list=new());
            list.Add(skin);
        }
        if(lampDefinitions.TryGetValue(mesh.Node,out var l) && mesh.Material==l.Material){
            if(values.ContainsKey(l.Input))lamps.Add(new R4LampDisplay(renderer,l.Input,warningFinishes));
            else MelonLoader.MelonLogger.Warning($"Airship warning lens has no input: {l.Input}");
        }
    }
    internal bool Update()
    {
        float now=Time.time;
        foreach(var lamp in lamps)lamp.Update(values[lamp.Input],now);
        if(changed.Count==0){
            if(repaintInstruments && instrumentDisplay.Ready)UpdateInstruments();
            return false;
        }
        bool external=changed.Contains("thrust.tilt") || changed.Contains("boarding.ladder")
                   || changed.Contains("tail.rudder") || changed.Contains("tail.elevator");
        rig.Evaluate();
        foreach(var joint in joints)PoseJoint(joint);
        foreach(var key in changed)
            if(auxiliary.TryGetValue(key,out var group))PoseAuxiliary(group,values[key]);
        if(changed.Contains("tail.rudder") || changed.Contains("tail.elevator"))
            R4Tail.Apply(nodes,values["tail.rudder"],values["tail.elevator"]);
        if(instrumentDisplay.Ready)UpdateInstruments();
        changed.Clear();
        return external;
    }

    void PoseJoint(Joint j)
    {
            int i=j.Index,p=j.Parent;
            var (v,r)=R4RigSpace.World(rig.WorldMatrices[i],reference[i],inverseReference[i],j.Rest,j.Scale);
            if(p>=0){
                var (pv,pr)=R4RigSpace.World(rig.WorldMatrices[p],reference[p],inverseReference[p],j.ParentRest,j.Scale);
                var inverse=NQuat.Conjugate(pr);
                v=NVec.Transform(v-pv,inverse);
                r=inverse*r;
            }
            var position=new Vector3(v.X,v.Y,v.Z);
            var rotation=new Quaternion(r.X,r.Y,r.Z,r.W);
            if((position-j.LastPosition).sqrMagnitude>1e-12f){j.Target.localPosition=position;j.LastPosition=position;}
            // Comparing quaternion components also retains small rotations near rest.
            if(Math.Abs(rotation.x-j.LastRotation.x)+Math.Abs(rotation.y-j.LastRotation.y)+
               Math.Abs(rotation.z-j.LastRotation.z)+Math.Abs(rotation.w-j.LastRotation.w)>1e-6f){
                j.Target.localRotation=rotation;j.LastRotation=rotation;
            }
    }

    void UpdateInstruments()
    {
        try{
            if(repaintInstruments || changed.Contains("pitch")){
                var angle=R4RigSpace.ProjectedAngle(rig.LocalMatrices[horizonIndex]);
                horizon.localRotation=new Quaternion(angle.X,angle.Y,angle.Z,angle.W);
            }
            foreach(var pointer in pointers)PoseJoint(pointer);
            foreach(var (key,liquids) in columns){
                if(!repaintInstruments && !changed.Contains(key))continue;
                var spec=rig.Inputs[key];
                float weight=100*Mathf.Clamp01((float)((values[key]-spec.Min)/(spec.Max-spec.Min)));
                foreach(var mesh in liquids){
                    if(key=="altitude"){
                        bool visible=values[key]>=0;
                        if(mesh.enabled!=visible)mesh.enabled=visible;
                        if(!visible)continue;
                    }
                    mesh.SetBlendShapeWeight(0,weight);
                }
            }
            repaintInstruments=false;
        }catch(Exception error){repaintInstruments=true;instrumentDisplay.Failed(error);}
    }
    internal void PoseLadder(float value)=>PoseAuxiliary(auxiliary["boarding.ladder"],value);
    static void PoseAuxiliary(List<Auxiliary> group,float value)
    {
        float time=Mathf.Clamp01(value);
        foreach(var a in group){
            int found=Array.BinarySearch(a.Times,time);
            int next=found>=0?found:~found;
            int index=Math.Max(0,next-1);
            float mix=Mathf.InverseLerp(a.Times[index],a.Times[next],time);
            a.Target.localPosition=Vector3.Lerp(a.Position[index],a.Position[next],mix);
            a.Target.localRotation=Quaternion.Slerp(a.Rotation[index],a.Rotation[next],mix);
        }
    }
}
