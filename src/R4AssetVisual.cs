using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

internal static class R4VisualBatches
{
    internal static List<MeshData> Build(MeshData[] source,Dictionary<string,NodeData> nodes,R4Materials materials,bool furnished=false)
    {
        var visuals = new List<MeshData>();
        var batches = new Dictionary<(string Node,string Material,bool Private),List<MeshData>>();
        bool partition=R4RoomLighting.CanPartition;
        float hallReach=partition ? R4CabinFixtures.HallReachAft() : 0;
        var leatherGrip=source.Single(m=>m.Node=="INT_R5_气囊保持档低矮握块");
        foreach(var original in source){
            if(original.Node=="INT_R4_投煤门上贴字")continue;
            var fixedSurface=R4CabinFixtures.WithoutCockpitLamp(original);
            if(fixedSurface==null)continue;
            var mesh = R4CockpitHardware.FitWheelFace(R4Markings.FitPrintedSurface(fixedSurface));
            if(mesh.Node is "INT_R5_左换向低矮握块" or "INT_R5_右换向低矮握块"){
                // The three rounded caps share the same bevel topology. Transfer
                // the actual painted UV islands; keep both gear caps' dimensions.
                mesh=new MeshData{Name=mesh.Name,Node=mesh.Node,Material=leatherGrip.Material,
                    Vertices=mesh.Vertices,Normals=mesh.Normals,Triangles=mesh.Triangles,UV=leatherGrip.UV};
            }
            if(!materials.IsVisible(mesh.Material)) continue;
            // Separate transparent objects retain renderer-based depth sorting and per-dial alpha.
            if(materials.IsTransparent(mesh.Material) || mesh.MorphInput.Length!=0){
                visuals.Add(materials.WindowVisual(mesh));
                continue;
            }
            var node = mesh.Node;
            while(node.Length!=0 && !nodes[node].IndependentVisual) node=nodes[node].Parent;
            if(!partition || mesh.Node.Length!=0 || mesh.Material.StartsWith("外蒙皮 /",StringComparison.Ordinal)){
                Add(mesh,node);
                continue;
            }
            var privateFaces=new List<int>();
            var mainFaces=new List<int>();
            for(int i=0;i<mesh.Triangles.Length;i+=3){
                var room=R4RoomLighting.PrivateFace(mesh,i,hallReach,furnished) ? privateFaces : mainFaces;
                room.Add(mesh.Triangles[i]);
                room.Add(mesh.Triangles[i+1]);
                room.Add(mesh.Triangles[i+2]);
            }
            if(privateFaces.Count==0)Add(mesh,node);
            else {
                if(mainFaces.Count>0)Add(Section(mesh,mainFaces,false),node);
                Add(Section(mesh,privateFaces,true),node);
            }
        }
        foreach(var pair in batches){
            var node=pair.Key.Node;
            var parts=pair.Value;
            if(parts.Count==1 && parts[0].Node==node){visuals.Add(parts[0]);continue;}
            var pivot=node.Length==0 ? Vector3.zero : V(nodes[node].Pivot);
            int coordinates=parts.Sum(p=>p.Vertices.Length);
            var combined=new MeshData{
                Name=(node.Length==0?"Static":node)+" / "+parts[0].Material,
                Node=node, Material=parts[0].Material, Vertices=new float[coordinates],
                Normals=new float[coordinates], UV=new float[coordinates/3*2],
                Triangles=new int[parts.Sum(p=>p.Triangles.Length)],PrivateLighting=pair.Key.Private
            };
            int write=0,index=0;
            foreach(var part in parts){
                var origin=(part.Node.Length==0 ? Vector3.zero : V(nodes[part.Node].Pivot))-pivot;
                for(int i=0;i<part.Vertices.Length;i+=3){
                    combined.Vertices[write+i]=part.Vertices[i]+origin.x;
                    combined.Vertices[write+i+1]=part.Vertices[i+1]+origin.y;
                    combined.Vertices[write+i+2]=part.Vertices[i+2]+origin.z;
                }
                Array.Copy(part.Normals,0,combined.Normals,write,part.Normals.Length);
                Array.Copy(part.UV,0,combined.UV,write/3*2,part.UV.Length);
                foreach(var ix in part.Triangles) combined.Triangles[index++]=ix+write/3;
                write+=part.Vertices.Length;
            }
            visuals.Add(combined);
        }
        return visuals;

        void Add(MeshData mesh,string node){
            var key=(node,materials.CanonicalKey(mesh.Material),mesh.PrivateLighting);
            if(!batches.TryGetValue(key,out var parts))batches.Add(key,parts=new List<MeshData>());
            parts.Add(mesh);
        }
    }

    static MeshData Section(MeshData mesh,List<int> faces,bool privateRoom)
    {
        var map=new Dictionary<int,int>();
        var vertices=new List<float>();
        var normals=new List<float>();
        var uv=new List<float>();
        var triangles=new int[faces.Count];
        for(int i=0;i<faces.Count;i++){
            int original=faces[i];
            if(!map.TryGetValue(original,out int index)){
                map.Add(original,index=map.Count);
                for(int a=0;a<3;a++){
                    vertices.Add(mesh.Vertices[original*3+a]);
                    normals.Add(mesh.Normals[original*3+a]);
                }
                uv.Add(mesh.UV[original*2]);uv.Add(mesh.UV[original*2+1]);
            }
            triangles[i]=index;
        }
        return new MeshData{Name=privateRoom ? mesh.Name+" / private cabin" : mesh.Name,
            Node=mesh.Node,Material=mesh.Material,PrivateLighting=privateRoom,Triangles=triangles,
            Vertices=vertices.ToArray(),Normals=normals.ToArray(),UV=uv.ToArray()};
    }
}
