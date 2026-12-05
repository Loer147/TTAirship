using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

// Every leaf covers only occupied portions of the authored flight-blocking surface.
// Static cells share one tree. Cells on the same moving assembly share another.
internal sealed class R4FlightShape
{
    sealed class Branch
    {
        internal Bounds Box;
        internal Branch? Left, Right;
    }
    sealed class Part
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
    readonly Part[] ladderParts;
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
            }
            var box=outer!.Value;
            spawn.Add(new BoxData{Node=owner.Key,Center=A(box.center),Size=A(box.size)});
        }
        SpawnBounds=spawn.ToArray();
        if(fixedCells.Count==0)throw new InvalidDataException("R4 asset has no fixed flight surface");
        movable.Insert(0,new Part(Build(fixedCells.ToArray(),0,fixedCells.Count),null));
        parts=movable.ToArray();
        ladderParts=ladder.ToArray();
    }
    internal void Invalidate()=>dirty=true;
    internal void RecordLadderPose()
    {
        foreach(var part in ladderParts){
            part.BeforePosition=part.Owner!.position;
            part.BeforeRotation=part.Owner.rotation;
        }
    }
    internal bool ClearLadderSweep(Func<Vector3,Vector3,Quaternion,bool> clearBox)
    {
        foreach(var part in ladderParts){
            var t=part.Owner!;
            var delta=t.position-part.BeforePosition;
            var rotation=t.rotation;
            float angle=Quaternion.Angle(part.BeforeRotation,rotation)*Mathf.Deg2Rad;
            if(delta.sqrMagnitude<1e-12f && angle<1e-7f)continue;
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
        foreach(var part in parts){
            var origin=mid+rotation*part.Offset;
            var orientation=rotation*part.Rotation;
            var local=Quaternion.Inverse(orientation)*translation;
            var padding=new Vector3(Mathf.Abs(local.x),Mathf.Abs(local.y),Mathf.Abs(local.z))*.5f+Vector3.one*angularPad;
            if(!Clear(part.Tree,origin,orientation,padding,clearBox,checkLeaf))return false;
        }
        return true;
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
