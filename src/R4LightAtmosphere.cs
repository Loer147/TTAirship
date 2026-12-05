using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace TTAirship;

internal sealed class R4LightAtmosphere
{
    const float BeamLength=66f;
    readonly List<Beam> beams=new();
    readonly Color beamTint=new(1f,.88f,.67f,1f);
    readonly Il2CppStructArray<RaycastHit> hits=new(16);
    readonly MaterialPropertyBlock tint=new();
    readonly int colorId;
    readonly int textureTransform=Shader.PropertyToID("_MainTex_ST");
    readonly float particleColorScale;
    float nextTrace;

    sealed class Beam
    {
        internal readonly Light Lamp;
        internal readonly MeshRenderer Drawing;
        internal readonly float Taper;
        internal float Length;
        internal float TargetLength;
        internal bool Started;
        internal Beam(Light lamp,MeshRenderer drawing){
            Lamp=lamp; Drawing=drawing;
            Taper=MathF.Tan(lamp.innerSpotAngle*.5f*Mathf.Deg2Rad)*.87f;
        }
    }

    internal R4LightAtmosphere(IEnumerable<Light> searchlights,Action<Object> own)
    {
        var shader=Shader.Find("Legacy Shaders/Particles/Additive");
        bool additive=shader!=null && shader.isSupported;
        if(!additive)shader=Shader.Find("Sprites/Default");
        if(shader==null || !shader.isSupported)return;
        colorId=Shader.PropertyToID(additive?"_TintColor":"_Color");
        particleColorScale=additive?.5f:1f;
        var beamMaterial=CreateBeamMaterial(shader,own);
        var mesh=CreateVolume();
        own(mesh);

        foreach(var light in searchlights){
            var drawing=Install(light.transform,light.name+" scattering",beamMaterial,mesh);
            beams.Add(new Beam(light,drawing));
        }
    }

    static Mesh CreateVolume()
    {
        // Concentric cones approximate the beam's radial density. Their
        // geometry stays attached to the lamp even when viewed along its axis.
        const int shells=12,sides=24;
        float[] stations={0f,.045f,.28f,.84f,1f};
        var vertices=new List<Vector3>();
        var uv=new List<Vector2>();
        var colors=new List<Color32>();
        var triangles=new List<int>();
        for(int shell=0;shell<shells;shell++){
            float inner=(float)shell/shells,outer=(float)(shell+1)/shells;
            float weight=MathF.Pow(1-inner*inner,2)-MathF.Pow(1-outer*outer,2);
            float radius=(inner+outer)*.5f;
            for(int k=0;k<stations.Length;k++){
                float z=stations[k];
                int ring=vertices.Count;
                for(int j=0;j<sides;j++){
                    float angle=2*Mathf.PI*j/sides;
                    vertices.Add(new Vector3(radius*z*Mathf.Cos(angle),radius*z*Mathf.Sin(angle),z));
                    uv.Add(new Vector2(.5f,z));
                    colors.Add(new Color32(255,255,255,(byte)Mathf.RoundToInt(255*weight*(k==stations.Length-1?0f:1f))));
                    if(k==0)continue;
                    int a=ring+j,b=ring+(j+1)%sides;
                    triangles.AddRange(new[]{a-sides,b-sides,b,a-sides,b,a});
                }
            }
        }
        var mesh=new Mesh{name="R4 lamp-fixed scattering volume"};
        mesh.vertices=vertices.ToArray();mesh.uv=uv.ToArray();mesh.colors32=colors.ToArray();
        mesh.triangles=triangles.ToArray();mesh.RecalculateBounds();mesh.UploadMeshData(true);
        return mesh;
    }

    static MeshRenderer Install(Transform root,string name,Material material,Mesh mesh)
    {
        var part=new GameObject(name){layer=root.gameObject.layer};
        part.transform.SetParent(root,false);
        part.AddComponent<MeshFilter>().sharedMesh=mesh;
        var drawing=part.AddComponent<MeshRenderer>();
        drawing.sharedMaterial=material;
        drawing.shadowCastingMode=ShadowCastingMode.Off;
        drawing.receiveShadows=false;
        drawing.enabled=false;
        return drawing;
    }

    static Material CreateBeamMaterial(Shader shader,Action<Object> own)
    {
        const string name="R4 searchlight haze";
        const int size=64;
        var texture=new Texture2D(size,size,TextureFormat.RGBA32,false){
            name=name+" profile",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp
        };
        own(texture);
        var pixels=new Color32[size*size];
        for(int y=0;y<size;y++)
        for(int x=0;x<size;x++){
            float u=2f*x/(size-1)-1f,v=(float)y/(size-1);
            float edge=Math.Max(0f,1f-u*u);
            float strength=edge*edge*Mathf.SmoothStep(0f,1f,v/.045f)*
                (1f-Mathf.SmoothStep(0f,1f,(v-.28f)/.72f))*(1f-.44f*v);
            pixels[y*size+x]=new Color32(255,255,255,(byte)MathF.Round(strength*255f));
        }
        texture.SetPixels32(pixels);texture.Apply(false,true);
        var material=new Material(shader){name=name,mainTexture=texture,renderQueue=3011};
        own(material);
        return material;
    }

    void Show(Beam beam,float strength)
    {
        var drawing=beam.Drawing;
        bool show=strength>.002f;
        if(drawing.enabled!=show)drawing.enabled=show;
        if(!show)return;
        float scale=particleColorScale;
        tint.SetColor(colorId,new Color(beamTint.r*scale,beamTint.g*scale,beamTint.b*scale,strength*scale*.62f));
        tint.SetVector(textureTransform,new Vector4(1,beam.Length/BeamLength,0,0));
        drawing.SetPropertyBlock(tint);
    }

    internal void Update(Camera? camera,float daylight,float weather,Func<Collider?,bool> outside)
    {
        float dusk=1f-Mathf.SmoothStep(0f,1f,daylight);
        float now=Time.unscaledTime;
        bool recast=now>=nextTrace;
        foreach(var beam in beams){
            var lamp=beam.Lamp;
            float amount=camera!=null && lamp.enabled ? (.11f+.13f*dusk)*(.64f+.78f*weather) : 0f;
            if(amount>0f){
                var origin=lamp.transform.position;
                var axis=lamp.transform.forward;
                if(recast || !beam.Started){
                    float center=Trace(origin,axis,outside);
                    var right=lamp.transform.right*.075f;
                    var leftRay=(axis-right).normalized;
                    var rightRay=(axis+right).normalized;
                    float left=Trace(origin,leftRay,outside)*Vector3.Dot(axis,leftRay);
                    float rightDistance=Trace(origin,rightRay,outside)*Vector3.Dot(axis,rightRay);
                    float length=Mathf.Clamp(center,Math.Min(left,rightDistance),Math.Max(left,rightDistance));
                    beam.TargetLength=Math.Max(0,length-.12f);
                }
                // A broad obstruction shortens the shaft promptly. On clearing
                // it the light fills the distance again without a one-frame jump.
                float rate=beam.TargetLength<beam.Length?18f:5f;
                beam.Length=beam.Started ? Mathf.Lerp(beam.Length,beam.TargetLength,1-Mathf.Exp(-rate*Time.unscaledDeltaTime)) : beam.TargetLength;
                beam.Started=true;
                float width=beam.Length*beam.Taper;
                beam.Drawing.transform.localScale=new Vector3(width,width,beam.Length);
                amount*=Mathf.Clamp01(beam.Length/4f);
            }
            Show(beam,amount);
        }
        if(recast)nextTrace=now+.12f;
    }

    internal void Clear()
    {
        foreach(var beam in beams){beam.Drawing.enabled=false;beam.Started=false;}
        nextTrace=0;
    }

    float Trace(Vector3 origin,Vector3 direction,Func<Collider?,bool> outside)
    {
        int count=Physics.RaycastNonAlloc(new Ray(origin,direction),hits,BeamLength,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);
        var candidates=count==hits.Length ? Physics.RaycastAll(new Ray(origin,direction),BeamLength,
            AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore) : hits;
        if(count==hits.Length)count=candidates.Length;
        float length=BeamLength;
        for(int i=0;i<count;i++){
            var hit=candidates[i];
            if(hit.distance<length && outside(hit.collider))length=hit.distance;
        }
        return length;
    }

}
