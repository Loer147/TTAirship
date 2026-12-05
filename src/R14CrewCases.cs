using Il2Cpp;
using Il2CppTLD.Placement;
using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

internal static partial class R14Furnishing
{
    static bool LegacyCrewCase(R4CargoKey key)=>key.Kind=="placeable" &&
        (key.InteriorId is 142 or 145 && key.Name=="CONTAINER_LockBoxB" ||
         key.InteriorId==153 && key.Name=="前舱 · 机务备件匣");

    static void RemoveCaseLock(R4CargoPayload payload,string containerPath)
    {
        foreach(var part in payload.Parts.Where(p=>p.Kind=="container" && p.Path=="")){
            // Vanilla also serializes the lock inside the inventory. Keep all gear,
            // nested decorations, and the unopened container's pending loot.
            var contents=System.Text.Json.Nodes.JsonNode.Parse(part.Data)!.AsObject();
            if(contents.Remove("m_LockSerialized"))part.Data=contents.ToJsonString();
            part.Path=containerPath;
        }
        payload.Parts.RemoveAll(p=>p.Kind=="lock" && p.Path=="");
    }

    static void UpgradeCrewCase(R4CargoPose pose,R4CargoPayload payload)
    {
        var key=pose.Key;
        var layout=R14Interior.Get(key.InteriorId);
        // Original fitted scale and replacement stock dimensions are in prefab axes.
        var (name,oldFit,newBounds,newFoot,containerPath)=key.InteriorId switch {
            142=>("CONTAINER_Rustic_Storage_Box",new Vector3(.87203646f,.70391375f,.6880214f),
                new Vector3(.61633819f,.19677158f,.47764113f),new Vector3(.00914766f,0,-.00042618f),"OBJ_Rustic_Storage_Box_Lid#0"),
            145=>("CONTAINER_BriefcaseA",new Vector3(.76303273f,.58659464f,.64363265f),
                new Vector3(.82037701f,.20378147f,.54609212f),new Vector3(0,0,-.00004272f),""),
            153=>("CONTAINER_PlasticBox",Vector3.one,
                new Vector3(2.12246966f,.73623297f,1.27348184f),Vector3.zero,""),
            _=>throw new InvalidDataException("Unknown forward-cabin container")
        };
        var oldScale=V(payload.Scale);
        var size=V(layout.Size);
        var scale=new Vector3(oldScale.x/oldFit.x*size.x/newBounds.x,oldScale.y/oldFit.y*size.y/newBounds.y,
            oldScale.z/oldFit.z*size.z/newBounds.z);
        var facing=new Quaternion(pose.Rotation[0],pose.Rotation[1],pose.Rotation[2],pose.Rotation[3]);
        var bottom=V(pose.Position);
        if(key.InteriorId!=153)bottom+=facing*Vector3.Scale(oldScale,new Vector3(0,0,.0010004f));
        var oldPosition=key.InteriorId==142?new Vector3(-4.03f,.09022f,11.52f):new Vector3(4.02f,.505f,11.04f);
        if(key.InteriorId!=153 && pose.OriginalMount && Vector3.Distance(bottom,oldPosition)<.025f){
            bottom=V(layout.Position);
            if(key.InteriorId==145 && Quaternion.Angle(facing,Quaternion.Euler(0,90,0))<1f)
                facing=Quaternion.Euler(0,layout.Yaw,0);
        }
        var pos=bottom-facing*Vector3.Scale(scale,newFoot);
        var body=Utils.DeserializeObject<PlaceableSaveData>(payload.Body);
        body.m_Name=name;body.m_Addressable=new(layout.Address);body.m_Scale=scale;
        var serialized=Utils.SerializeObject(body);
        RemoveCaseLock(payload,containerPath);
        key.Name=name;payload.Address=layout.Address;payload.Body=serialized;payload.Scale=new[]{scale.x,scale.y,scale.z};
        pose.Position=new[]{pos.x,pos.y,pos.z};pose.Rotation=new[]{facing.x,facing.y,facing.z,facing.w};
    }
}
