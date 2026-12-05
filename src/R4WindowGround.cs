using System.IO.Compression;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace TTAirship;

internal sealed class R4WindowGround : IDisposable
{
    const CameraEvent Stage=CameraEvent.BeforeForwardAlpha;
    static readonly int Albedo=Shader.PropertyToID("_R4GroundSurface");
    readonly Transform root;
    readonly Mesh volumes;
    readonly Material material,bowMaterial;
    readonly List<(Mesh Volume,Material Light,int Circuit,float Height)> entrance=new();
    Camera? camera;
    CommandBuffer? draw;
    Matrix4x4 lastPose;
    int lastPower=-1;
    bool lastDeferred;
    float lastSlide,lastPlatform;
    float lastSignedStrength;

    internal R4WindowGround(Transform root,Shader shader,Action<Object> own)
    {
        this.root=root;
        Material Projector(string resourceName,int width,int height,TextureFormat format){
            using var resource=typeof(R4WindowGround).Assembly.GetManifestResourceStream("TTAirship."+resourceName+".bin")
                ?? throw new InvalidDataException(resourceName);
            using var unpack=new GZipStream(resource,CompressionMode.Decompress);
            using var raw=new MemoryStream();
            unpack.CopyTo(raw);
            var atlas=new Texture2D(width,height,format,false,true){
                name=resourceName,wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear};
            own(atlas);
            atlas.LoadRawTextureData(new Il2CppStructArray<byte>(raw.ToArray()));
            atlas.Apply(false,true);
            var result=new Material(shader){mainTexture=atlas,hideFlags=HideFlags.DontUnloadUnusedAsset};
            own(result);
            return result;
        }
        material=Projector("R4WindowTransmission",1024,288,TextureFormat.RG16);
        bowMaterial=Projector("R4WindscreenTransmission",512,512,TextureFormat.RGBA32);
        var points=new List<Vector3>();
        var uv=new List<Vector2>();
        var triangles=new List<int>();
        int[] cube={0,2,1,1,2,3,4,5,6,5,7,6,0,4,2,2,4,6,1,3,5,5,3,7,0,1,4,1,5,4,2,6,3,3,6,7};
        foreach(int side in new[]{-1,1}){
            int start=points.Count;
            for(int i=0;i<8;i++){
                bool near=((i&1)==0)==(side>0);
                float travel=near?0:14;
                points.Add(new Vector3(side*(4.37334f+travel),((i&2)==0?.05f:3.15f)-.72f*travel,(i&4)==0?-9:13));
                uv.Add(new Vector2(side,0));
            }
            foreach(int index in cube)triangles.Add(start+index);
        }
        int bowStart=points.Count;
        for(int i=0;i<8;i++){
            float d=(i&2)==0?26f:8f;
            points.Add(new Vector3(((i&1)==0?-5.6f:5.6f)*d/10f,12f-d,16f+((i&4)==0?0:11.2f)*d/10f));
            uv.Add(Vector2.zero);
        }
        volumes=new Mesh{name="R4 window light volumes",hideFlags=HideFlags.DontUnloadUnusedAsset};
        own(volumes);
        volumes.vertices=points.ToArray();
        volumes.uv=uv.ToArray();
        volumes.subMeshCount=2;
        volumes.SetTriangles(triangles.ToArray(),0);
        volumes.SetTriangles(cube.Select(index=>bowStart+index).ToArray(),1);
        volumes.UploadMeshData(true);

        foreach(var (circuit,lamp) in R4CabinFixtures.EntranceLights()){
            var vertices=new Vector3[8];
            var lampXZ=new Vector2[8];
            for(int i=0;i<8;i++){
                // Bound the outgoing rays from this lamp through the port doorway.
                float x=-4.40f-((i&1)==0?9f:0f);
                var rim=new Vector3(-4.40f,(i&2)==0?0f:2.5f,(i&4)==0?13.27f:15.22f);
                vertices[i]=lamp+(rim-lamp)*((x-lamp.x)/(rim.x-lamp.x));
                lampXZ[i]=new Vector2(lamp.x,lamp.z);
            }
            var volume=new Mesh{name="R4 entrance light volume",hideFlags=HideFlags.DontUnloadUnusedAsset};
            own(volume);
            volume.vertices=vertices;volume.uv=lampXZ;volume.triangles=cube;
            volume.UploadMeshData(true);
            var light=new Material(shader){mainTexture=Texture2D.whiteTexture,hideFlags=HideFlags.DontUnloadUnusedAsset};
            own(light);
            entrance.Add((volume,light,circuit,lamp.y));
        }
    }

    internal void Prepare(Camera? view,int power,AirshipAsset ship,float strength)
    {
        const int windowCircuits=1|2|4|16;
        if(view==null || view.orthographic || (power&windowCircuits)==0 || strength<=0){
            if(draw!=null)Dispose();
            return;
        }
        if(draw!=null && camera!=view)Dispose();
        if(draw==null){
            draw=new CommandBuffer{name="R4 light through cabin windows"};
            camera=view;
            camera.AddCommandBuffer(Stage,draw);
        }
        var pose=root.localToWorldMatrix;
        bool deferred=view.actualRenderingPath==RenderingPath.DeferredShading;
        // The vertex shader carries brightness and the G-buffer flag in the same component.
        float signedStrength=deferred?strength:-strength;
        float doorSlide=(power&3)!=0?ship.DoorSlideFraction:0;
        float platformOuterX=doorSlide>0?ship.PlatformOuterX:0;
        bool record=power!=lastPower || !pose.Equals(lastPose) || deferred!=lastDeferred || (doorSlide>0)!=(lastSlide>0);
        bool lightingChanged=power!=lastPower || signedStrength!=lastSignedStrength;
        bool doorChanged=doorSlide!=lastSlide || Mathf.Abs(platformOuterX-lastPlatform)>=.001f;
        if(lightingChanged){
            var state=new Vector2(signedStrength,power);
            material.SetTextureOffset("_MainTex",state);
            bowMaterial.SetTextureOffset("_MainTex",state);
            lastSignedStrength=signedStrength;
        }
        if((lightingChanged || doorChanged) && doorSlide>0){
            foreach(var (_,light,circuit,height) in entrance){
                if((power&circuit)==0)continue;
                light.SetTextureScale("_MainTex",new Vector2(height,platformOuterX));
                light.SetTextureOffset("_MainTex",new Vector2(signedStrength,doorSlide));
            }
        }
        if(doorChanged){lastSlide=doorSlide;lastPlatform=platformOuterX;}
        if(!record)return;
        lastPose=pose;lastPower=power;lastDeferred=deferred;
        draw.Clear();
        if(deferred)draw.SetGlobalTexture(Albedo,new RenderTargetIdentifier(BuiltinRenderTextureType.GBuffer0));
        if((power&22)!=0)draw.DrawMesh(volumes,pose,material,0,6);
        if((power&1)!=0)draw.DrawMesh(volumes,pose,bowMaterial,1,6);
        if(doorSlide<=0)return;
        foreach(var (volume,light,circuit,_) in entrance){
            if((power&circuit)==0)continue;
            draw.DrawMesh(volume,pose,light,0,7);
        }
    }

    public void Dispose()
    {
        if(camera!=null && draw!=null)camera.RemoveCommandBuffer(Stage,draw);
        draw?.Release();draw=null;camera=null;lastPower=-1;
    }
}
