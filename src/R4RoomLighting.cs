using Il2Cpp;
using UnityEngine;

namespace TTAirship;

internal static class R4RoomLighting
{
    // The sole unassigned layer in the 2.60 TagManager, used only by visual
    // children. Each public light excludes one bit on the deferred camera.
    internal const int Layer=3;
    internal static bool CanPartition {
        get {
            var camera=GameManager.GetCameraGlobalRT()?.m_WorldCamera;
            return string.IsNullOrEmpty(LayerMask.LayerToName(Layer)) &&
                (camera==null || (camera.cullingMask&(1<<Layer))!=0);
        }
    }

    internal static void MarkFixture(Transform fixture,string role)
    {
        if((role.EndsWith(".bedroom",StringComparison.Ordinal) ||
            role.EndsWith(".bathroom",StringComparison.Ordinal)) && CanPartition)
            fixture.gameObject.layer=Layer;
    }

    internal static bool PrivateFace(MeshData mesh,int triangle,float hallReach,bool furnished=false)
    {
        var v=mesh.Vertices;
        var n=mesh.Normals;
        int a=3*mesh.Triangles[triangle],b=3*mesh.Triangles[triangle+1],c=3*mesh.Triangles[triangle+2];
        if(Math.Max(v[a+2],Math.Max(v[b+2],v[c+2]))<hallReach)return false;
        // Sample the visible side of the bulkhead.
        float x=(v[a]+v[b]+v[c])*.33333334f+(n[a]+n[b]+n[c])*.019f;
        float y=(v[a+1]+v[b+1]+v[c+1])*.33333334f+(n[a+1]+n[b+1]+n[c+1])*.019f;
        float z=(v[a+2]+v[b+2]+v[c+2])*.33333334f+(n[a+2]+n[b+2]+n[c+2])*.019f;
        if(y<.44f || y>4.85f || x< -4.31f || x>5.57f || z< -12.73f)return false;
        if(furnished)return R4MachineMix.RoomDoorAt(x,z,true)!=null;
        return (z<=-3.554f && z>=-8.64f && x> -2.06f) ||
            z< -9.94f || (z< -8.72f && x> -2.30f);
    }
}
