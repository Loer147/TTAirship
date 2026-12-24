using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

// Every leaf covers only occupied portions of the authored flight-blocking surface.
// Static cells share one tree. Cells on the same moving assembly share another.
internal sealed class R4FlightShape
{
    internal sealed class Branch
    {
        internal Bounds Box;
        internal Branch? Left, Right;
    }
    internal sealed class Part
    {
        internal readonly Branch Tree;
        internal readonly Transform? Owner;
        internal Vector3 Offset;
        internal Quaternion Rotation=Quaternion.identity;
        internal Vector3 BeforePosition;
        internal Quaternion BeforeRotation;
        internal Part(Branch tree,Transform? owner) => (Tree,Owner)=(tree,owner);
    }
    readonly Part[] parts;
    internal readonly Part[] LadderParts, DoorParts, TiltParts, RudderParts, ElevatorParts;
    readonly Transform root;
    internal readonly BoxData[] SpawnBounds;
    Bounds bounds;
    bool dirty=true;
    internal Bounds Bounds {get{Refresh();return bounds;}}
    internal float MaxRadius {
        get{
            var envelope=Bounds;
            var far=new Vector3(Mathf.Max(Mathf.Abs(envelope.min.x),Mathf.Abs(envelope.max.x)),
                                Mathf.Max(Mathf.Abs(envelope.min.y),Mathf.Abs(envelope.max.y)),
                                Mathf.Max(Mathf.Abs(envelope.min.z),Mathf.Abs(envelope.max.z)));
            return far.magnitude;
        }
    }

    internal R4FlightShape(AssetData data,Dictionary<string,NodeData> definitions,Dictionary<string,Transform> nodes)
    {
        root=nodes[""];
        var fixedCells=new List<Bounds>();
        var movable=new List<Part>();
        var ladder=new List<Part>();
        var door=new List<Part>();
        var tilt=new List<Part>();
        var rudder=new List<Part>();
        var elevator=new List<Part>();
        var ladderNodes=new HashSet<string>(data.ExtraMotions.Where(m=>m.Input=="boarding.ladder").Select(m=>m.Node),StringComparer.Ordinal);
        var movingNodes=new HashSet<string>(data.ExtraMotions.Select(m=>m.Node),StringComparer.Ordinal);
        foreach(var n in definitions.Values){
            if(n.RigDriven || n.Name.StartsWith("R4Tail.",StringComparison.Ordinal) ||
               Offset(n.DoorPush).sqrMagnitude+Offset(n.DoorSlide).sqrMagnitude>1e-12f)
                movingNodes.Add(n.Name);
        }
        var spawn=new List<BoxData>();
        foreach(var owner in data.Blockers.GroupBy(b=>b.Node)){
            var pos=V(definitions[owner.Key].Pivot);
            var member=owner.Key;
            while(member.Length!=0 && !movingNodes.Contains(member))member=definitions[member].Parent;
            bool dynamic=member.Length!=0;
            var piece=new List<Bounds>();
            Bounds? outer=null;
            foreach(var cell in owner){
                var local=new Bounds(V(cell.Center),V(cell.Size));
                if(dynamic)piece.Add(local);
                local.center+=pos;
                if(!dynamic)fixedCells.Add(local);
                var hull=outer??local;
                hull.Encapsulate(local);
                outer=hull;
            }
            if(dynamic){
                var part=new Part(Build(piece.ToArray(),0,piece.Count),nodes[owner.Key]);
                movable.Add(part);
                if(ladderNodes.Contains(member))ladder.Add(part);
                else if(Offset(definitions[member].DoorPush).sqrMagnitude+Offset(definitions[member].DoorSlide).sqrMagnitude>1e-12f)door.Add(part);
                else if(member is "ACT_左侧推进器_倾转Y" or "ACT_右侧推进器_倾转Y")tilt.Add(part);
                else if(member is "R4Tail.RudderUpper" or "R4Tail.RudderLower")rudder.Add(part);
                else if(member is "R4Tail.ElevatorPort" or "R4Tail.ElevatorStarboard")elevator.Add(part);
            }
            var box=outer!.Value;
            spawn.Add(new BoxData{Node=owner.Key,Center=A(box.center),Size=A(box.size)});
        }
        SpawnBounds=spawn.ToArray();
        if(fixedCells.Count==0)throw new InvalidDataException("R4 asset has no fixed flight surface");
        movable.Insert(0,new Part(Build(fixedCells.ToArray(),0,fixedCells.Count),null));
        parts=movable.ToArray();
        LadderParts=ladder.ToArray();
        DoorParts=door.ToArray();
        TiltParts=tilt.ToArray();
        RudderParts=rudder.ToArray();
        ElevatorParts=elevator.ToArray();
    }
    internal void Invalidate()=>dirty=true;
    internal void RecordLadderPose()=>RecordPose(LadderParts);
    internal bool ClearLadderSweep(Func<Vector3,Vector3,Quaternion,bool> clearBox)=>ClearSweep(LadderParts,clearBox);
    internal static void RecordPose(Part[] group)
    {
        foreach(var part in group){
            part.BeforePosition=part.Owner!.position;
            part.BeforeRotation=part.Owner.rotation;
        }
    }
    internal static bool ClearSweep(Part[] group,Func<Vector3,Vector3,Quaternion,bool> clearBox)
    {
        foreach(var part in group){
            var t=part.Owner!;
            var delta=t.position-part.BeforePosition;
            var rotation=t.rotation;
            var dq=Quaternion.Inverse(part.BeforeRotation)*rotation;
            float angle=2f*Mathf.Atan2(new Vector3(dq.x,dq.y,dq.z).magnitude,Mathf.Abs(dq.w));
            if(delta.sqrMagnitude<1e-12f && angle<1e-8f)continue;
            var along=Quaternion.Inverse(rotation)*delta;
            var box=part.Tree.Box;
            float radius=box.center.magnitude+box.extents.magnitude;
            // Cover the complete angular arc and both endpoints of translation,
            // using the same leaf cells that can block subsequent ship movement.
            var padding=new Vector3(Mathf.Abs(along.x),Mathf.Abs(along.y),Mathf.Abs(along.z))*.5f
                +Vector3.one*(angle*radius+.006f);
            if(!Clear(part.Tree,t.position-delta*.5f,rotation,padding,clearBox))return false;
        }
        return true;
    }
    void Refresh()
    {
        if(!dirty)return;
        bounds=parts[0].Tree.Box;
        var inv=Quaternion.Inverse(root.rotation);
        var origin=root.position;
        foreach(var part in parts){
            if(part.Owner==null)continue;
            part.Offset=inv*(part.Owner.position-origin);
            part.Rotation=inv*part.Owner.rotation;
            var hull=part.Tree.Box;
            var ext=hull.extents;
            var x=part.Rotation*new Vector3(ext.x,0,0);
            var y=part.Rotation*new Vector3(0,ext.y,0);
            var z=part.Rotation*new Vector3(0,0,ext.z);
            var spread=new Vector3(Mathf.Abs(x.x)+Mathf.Abs(y.x)+Mathf.Abs(z.x),
                                   Mathf.Abs(x.y)+Mathf.Abs(y.y)+Mathf.Abs(z.y),
                                   Mathf.Abs(x.z)+Mathf.Abs(y.z)+Mathf.Abs(z.z));
            var center=part.Offset+part.Rotation*hull.center;
            bounds.Encapsulate(center-spread);
            bounds.Encapsulate(center+spread);
        }
        dirty=false;
    }
    static readonly IComparer<Bounds>[] axes=Enumerable.Range(0,3)
        .Select(axis=>Comparer<Bounds>.Create((a,b)=>a.center[axis].CompareTo(b.center[axis]))).ToArray();
    static Branch Build(Bounds[] cells,int start,int length)
    {
        var bounds=cells[start];
        for(int i=start+1;i<start+length;i++) bounds.Encapsulate(cells[i]);
        var branch=new Branch{Box=bounds};
        if(length>1){
            var size=bounds.size;
            int axis=size.x>=size.y && size.x>=size.z ? 0 : size.y>=size.z ? 1 : 2;
            Array.Sort(cells,start,length,axes[axis]);
            int middle=length/2;
            branch.Left=Build(cells,start,middle);
            branch.Right=Build(cells,start+middle,length-middle);
        }
        return branch;
    }

    internal bool ClearPose(Vector3 position,Quaternion rotation,Vector3 translation,float angularPad,Func<Vector3,Vector3,Quaternion,bool> clearBox,
        Func<Vector3,Vector3,Quaternion,bool>? checkLeaf=null)
    {
        Refresh();
        var mid=position-translation*.5f;
        if(angularPad>1e-7f && FlightKinematics.TryGetStepStartRotation(new System.Numerics.Quaternion(rotation.x,rotation.y,rotation.z,rotation.w),out var sysPrev)){
            var prevQ=new Quaternion(sysPrev.X,sysPrev.Y,sysPrev.Z,sysPrev.W);
            var stepRot=prevQ*Quaternion.Inverse(rotation);
            var stepAxis=new Vector3(stepRot.x,stepRot.y,stepRot.z);
            float axisLen=stepAxis.magnitude;
            float theta=2f*Mathf.Atan2(axisLen,Mathf.Abs(stepRot.w));
            Vector3 worldAxis=axisLen>1e-6f ? stepAxis/axisLen : Vector3.up;
            foreach(var part in parts){
                var origin=mid+rotation*part.Offset;
                var orientation=rotation*part.Rotation;
                var invOri=Quaternion.Inverse(orientation);
                var localHalfTrans=invOri*(translation*.5f);
                var dq=invOri*(prevQ*part.Rotation);
                var leverDelta=invOri*(prevQ*part.Offset-rotation*part.Offset);
                var localAxis=invOri*worldAxis;
                var perpScale=new Vector3(
                    Mathf.Sqrt(Mathf.Max(0f,1f-localAxis.x*localAxis.x)),
                    Mathf.Sqrt(Mathf.Max(0f,1f-localAxis.y*localAxis.y)),
                    Mathf.Sqrt(Mathf.Max(0f,1f-localAxis.z*localAxis.z)));
                if(!ClearArc(part.Tree,origin,orientation,localHalfTrans,dq,leverDelta,theta,part.Offset.magnitude,perpScale,clearBox,checkLeaf))return false;
            }
            return true;
        }
        foreach(var part in parts){
            var origin=mid+rotation*part.Offset;
            var orientation=rotation*part.Rotation;
            var local=Quaternion.Inverse(orientation)*translation;
            var padding=new Vector3(Mathf.Abs(local.x),Mathf.Abs(local.y),Mathf.Abs(local.z))*.5f+Vector3.one*angularPad;
            if(!Clear(part.Tree,origin,orientation,padding,clearBox,checkLeaf))return false;
        }
        return true;
    }
    static bool ClearArc(Branch branch,Vector3 origin,Quaternion orientation,Vector3 localHalfTrans,Quaternion dq,Vector3 leverDelta,
        float theta,float partOffsetMag,Vector3 perpScale,Func<Vector3,Vector3,Quaternion,bool> clearBox,
        Func<Vector3,Vector3,Quaternion,bool>? checkLeaf)
    {
        var c=branch.Box.center;
        var e=branch.Box.extents;
        var startShift=leverDelta+(dq*c-c);
        var ax=dq*new Vector3(e.x,0f,0f);
        var ay=dq*new Vector3(0f,e.y,0f);
        var az=dq*new Vector3(0f,0f,e.z);
        var rotExt=new Vector3(Mathf.Abs(ax.x)+Mathf.Abs(ay.x)+Mathf.Abs(az.x),
                               Mathf.Abs(ax.y)+Mathf.Abs(ay.y)+Mathf.Abs(az.y),
                               Mathf.Abs(ax.z)+Mathf.Abs(ay.z)+Mathf.Abs(az.z));
        float sag=.25f*theta*theta*(partOffsetMag+c.magnitude+e.magnitude);
        var sagVec=perpScale*sag+Vector3.one*.0002f;
        var lo=Vector3.Min(-localHalfTrans+startShift-rotExt,localHalfTrans-e)-sagVec;
        var hi=Vector3.Max(-localHalfTrans+startShift+rotExt,localHalfTrans+e)+sagVec;
        var centre=origin+orientation*c;
        var queryCentre=centre+orientation*((lo+hi)*.5f);
        var queryExtents=(hi-lo)*.5f;
        if(clearBox(queryCentre,queryExtents,orientation))return true;
        if(branch.Left==null)return checkLeaf!=null && checkLeaf(centre,e,orientation);
        return ClearArc(branch.Left,origin,orientation,localHalfTrans,dq,leverDelta,theta,partOffsetMag,perpScale,clearBox,checkLeaf) &&
            ClearArc(branch.Right!,origin,orientation,localHalfTrans,dq,leverDelta,theta,partOffsetMag,perpScale,clearBox,checkLeaf);
    }
    static bool Clear(Branch branch,Vector3 origin,Quaternion rotation,Vector3 padding,Func<Vector3,Vector3,Quaternion,bool> clearBox,
        Func<Vector3,Vector3,Quaternion,bool>? checkLeaf=null)
    {
        var centre=origin+rotation*branch.Box.center;
        if(clearBox(centre,branch.Box.extents+padding,rotation))return true;
        if(branch.Left==null)return checkLeaf!=null && checkLeaf(centre,branch.Box.extents,rotation);
        return Clear(branch.Left,origin,rotation,padding,clearBox,checkLeaf) &&
            Clear(branch.Right!,origin,rotation,padding,clearBox,checkLeaf);
    }
}
