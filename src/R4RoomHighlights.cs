using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace TTAirship;

internal sealed class R4RoomHighlights : IDisposable
{
    internal sealed record Window(string Channel,float[] Position,float[] Normal,float Width,float Height);
    const CameraEvent ReadDepth=CameraEvent.AfterForwardAlpha;
    static AssetBundle? bundle;
    static Shader? shader;
    static string? bundleFile;
    readonly Mesh?[] rooms=new Mesh?[5];
    readonly Il2CppStructArray<Plane> viewPlanes=new(6);
    Bounds windowBounds;
    readonly List<(Mesh Geometry,Material Spill)> hull=new();
    readonly Transform root;
    readonly R4WindowGround? ground;
    readonly Material? maskMaterial,blurMaterial,displayMaterial;
    readonly Mesh? screenTriangle;
    Camera? world;
    CommandBuffer? gather,hullLighting,present;
    bool hullAttached,maskAttached;
    RenderTexture? coverage,mask,scratch,sceneCopy;
    int preparedFrame=-1;
    bool reportedDisplay;
    Matrix4x4 matrix;
    int power,recordedPower=-1;
    bool failed,reported;
    bool measured;
    int sampleCount;
    float nextSample;
    int firstDrawFrame;
    float lastNight=-1;
    float night;
    float exteriorLightStrength;
    string? waiting;

    internal static void Preload()
    {
        if(shader!=null)return;
        try{
            if(SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D11)
                throw new NotSupportedException(SystemInfo.graphicsDeviceType.ToString());
            if(bundle==null){
                if(bundleFile==null){
                    using var stream=typeof(R4RoomHighlights).Assembly.GetManifestResourceStream("TTAirship.R4WindowBloom.bundle")
                        ?? throw new InvalidDataException("缺少夜窗泛光资源");
                    bundleFile=Path.Combine(Path.GetTempPath(),$"TTAirship-window-{Guid.NewGuid():N}.bundle");
                    using(var file=File.Create(bundleFile))stream.CopyTo(file);
                }
                bundle=AssetBundle.LoadFromFile(bundleFile);
            }
            shader=bundle?.LoadAsset<Shader>("assets/ttairship/window-bloom.shader");
            if(shader==null || !shader.isSupported)throw new InvalidDataException("夜窗着色器不可用");
            shader.hideFlags|=HideFlags.DontUnloadUnusedAsset;
            MelonLogger.Msg("R4 夜窗泛光着色器已加载。");
        }catch(Exception ex){
            ReleaseShared();
            MelonLogger.Warning($"R4 夜窗泛光预加载失败：{ex.Message}");
        }
    }

    internal static void ReleaseShared()
    {
        shader=null;
        if(bundle!=null)bundle.Unload(true);
        bundle=null;
        if(bundleFile!=null){
            try{File.Delete(bundleFile);}catch(IOException ex){MelonLogger.Warning(ex.Message);}
            bundleFile=null;
        }
    }

    internal R4RoomHighlights(Transform root,MeshData glass,Window[] windows,Func<string,int> circuit,Action<Object> own,
        List<(Mesh Geometry,Texture Paint)> windowSurfaces)
    {
        this.root=root;
        Preload();
        if(shader==null)return;
        ground=new R4WindowGround(root,shader,own);
        // These draws have no scene Renderer to keep the materials and meshes alive.
        maskMaterial=new Material(shader){hideFlags=HideFlags.DontUnloadUnusedAsset};
        blurMaterial=new Material(shader){hideFlags=HideFlags.DontUnloadUnusedAsset};
        displayMaterial=new Material(shader){hideFlags=HideFlags.DontUnloadUnusedAsset};
        screenTriangle=new Mesh{name="R4 window display triangle",hideFlags=HideFlags.DontUnloadUnusedAsset};
        own(screenTriangle);
        screenTriangle.vertices=new[]{new Vector3(-1,-1,0),new Vector3(-1,3,0),new Vector3(3,-1,0)};
        screenTriangle.uv=new Vector2[3];
        screenTriangle.triangles=new[]{0,1,2};screenTriangle.UploadMeshData(true);
        blurMaterial.SetTextureScale("_MainTex",Vector2.zero);
        displayMaterial.SetTextureScale("_MainTex",Vector2.zero);
        own(displayMaterial);
        own(maskMaterial);
        own(blurMaterial);
        foreach(var surface in windowSurfaces){
            var spill=new Material(shader){mainTexture=surface.Paint,hideFlags=HideFlags.DontUnloadUnusedAsset};
            own(spill);
            hull.Add((surface.Geometry,spill));
        }
        var sides=windows.Where(w=>w.Channel!="cockpit").Select(w=>(Center:AirshipAsset.V(w.Position),Room:circuit(w.Channel))).ToArray();
        var vertices=new Vector3[glass.Vertices.Length/3];
        for(int i=0;i<vertices.Length;i++)
            vertices[i]=new Vector3(glass.Vertices[3*i],glass.Vertices[3*i+1],glass.Vertices[3*i+2]);
        windowBounds=new Bounds(vertices[0],Vector3.zero);
        foreach(var vertex in vertices)windowBounds.Encapsulate(vertex);
        windowBounds.Expand(.9f); // Include the adjacent hull lit by the window edges.
        var indices=rooms.Select(_=>new List<int>()).ToArray();
        for(int i=0;i<glass.Triangles.Length;i+=3){
            int a=glass.Triangles[i],b=glass.Triangles[i+1],c=glass.Triangles[i+2];
            var center=(vertices[a]+vertices[b]+vertices[c])/3f;
            int room=center.z>16.5f?circuit("cockpit"):sides.MinBy(p=>(p.Center-center).sqrMagnitude).Room;
            indices[room].Add(a); indices[room].Add(b); indices[room].Add(c);
        }
        for(int i=0;i<rooms.Length;i++){
            if(indices[i].Count==0)continue;
            var mesh=new Mesh{name="R4 window mask "+i,hideFlags=HideFlags.DontUnloadUnusedAsset};
            own(mesh);
            mesh.vertices=vertices;
            mesh.uv=new Vector2[vertices.Length];
            mesh.triangles=indices[i].ToArray();
            mesh.UploadMeshData(true);
            rooms[i]=mesh;
        }
    }

    internal void SetPower(int i,bool on)=>power=on ? power|(1<<i) : power&~(1<<i);

    internal void PrepareGround(Camera? view,AirshipAsset ship)=>ground?.Prepare(view,power,ship,exteriorLightStrength);

    internal void Update(float daylight)
    {
        exteriorLightStrength=1f-Mathf.SmoothStep(0f,1f,daylight);
        if(failed)return;
        try{
            night=0;
            if(maskMaterial==null || blurMaterial==null){Wait("窗光材质缺失");return;}
            if(power==0){Wait("当前没有开启的舱灯");return;}
            night=exteriorLightStrength;
            if(night<=0){Wait("时段为白天");return;}
        }catch(Exception ex){Disable(ex);}
    }

    // Gather visibility with the actual padded world projection, before it is reset.
    internal bool Prepare(CameraGlobalRT rig,RenderTexture target)
    {
        StopCollecting();
        preparedFrame=-1;
        if(failed || night<=0 || power==0)return false;
        try{
            var nextWorld=rig.m_WorldCamera;
            if(nextWorld==null || nextWorld.orthographic)return false;
            if(rig.m_OverrideCamera!=null && !rig.m_OverrideCameraParamsOnly)return false;
            if(R4CabinShape.Contains(root.InverseTransformPoint(nextWorld.transform.position)))return false;
            var pose=root.localToWorldMatrix;
            GeometryUtility.CalculateFrustumPlanes(nextWorld.cullingMatrix*pose,viewPlanes);
            if(!GeometryUtility.TestPlanesAABB(viewPlanes,windowBounds))return false;
            waiting=null;
            int width=target.width,height=target.height;
            if(world!=nextWorld || coverage==null || coverage.width!=width || coverage.height!=height ||
                sceneCopy==null || sceneCopy.graphicsFormat!=target.graphicsFormat){
                Detach();
                coverage=Target(width,height,"R4 full scene window coverage");
                mask=Target((width+3)/4,(height+3)/4,"R4 visible windows",RenderTextureFormat.ARGBHalf);
                displayMaterial!.SetTexture("_WindowFalloff",mask);
                displayMaterial.SetTexture("_WindowCoverage",coverage);
                blurMaterial!.SetTexture("_WindowFalloff",coverage);
                scratch=Target(mask.width,mask.height,"R4 horizontal window falloff",RenderTextureFormat.ARGBHalf);
                var format=target.descriptor;
                format.depthBufferBits=0;format.msaaSamples=1;format.bindMS=false;
                format.useMipMap=false;format.autoGenerateMips=false;
                sceneCopy=new RenderTexture(format){name="R4 window background",hideFlags=HideFlags.DontSave};
                if(!sceneCopy.Create())throw new InvalidOperationException("无法分配夜窗背景画面");
                displayMaterial.mainTexture=sceneCopy;
                present=new CommandBuffer{name="R4 display visible window glow"};
                gather=new CommandBuffer{name="R4 visible window mask and blur"};
                hullLighting=new CommandBuffer{name="R4 diffuse light at window edges"};
                world=nextWorld;
                firstDrawFrame=Time.frameCount;
                recordedPower=-1;
            }
            if(Mathf.Abs(night-lastNight)>.001f || power!=recordedPower){
                blurMaterial!.SetTextureOffset("_MainTex",new Vector2(0,QualitySettings.activeColorSpace==ColorSpace.Linear?1f:0f));
                displayMaterial!.SetTextureOffset("_MainTex",new Vector2(night,
                    QualitySettings.activeColorSpace==ColorSpace.Linear?1f:0f));
                foreach(var surface in hull)surface.Spill.SetTextureOffset("_MainTex",new Vector2(night,power));
                lastNight=night;
            }
            if(!measured && sampleCount<3 && Time.frameCount-firstDrawFrame>=20 && Time.unscaledTime>=nextSample){
                ++sampleCount;
                nextSample=Time.unscaledTime+5f;
                MeasureGlow(mask!);
            }
            preparedFrame=Time.frameCount;
            hullAttached=true;
            world!.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,hullLighting!);
            maskAttached=true;
            world.AddCommandBuffer(ReadDepth,gather!);
            if(recordedPower==power && pose.Equals(matrix))return true;
            matrix=pose; recordedPower=power;
            hullLighting!.Clear();
            foreach(var surface in hull)hullLighting.DrawMesh(surface.Geometry,pose,surface.Spill,0,5);
            var cmd=gather!;
            cmd.Clear();
            cmd.SetRenderTarget(new RenderTargetIdentifier(coverage));
            cmd.SetViewport(new Rect(0,0,width,height));
            cmd.ClearRenderTarget(false,true,Color.black);
            for(int i=0;i<rooms.Length;i++)
                if((power&(1<<i))!=0 && rooms[i]!=null)cmd.DrawMesh(rooms[i],pose,maskMaterial,0,0);
            cmd.SetRenderTarget(new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget),
                RenderBufferLoadAction.Load,RenderBufferStoreAction.Store);
            cmd.SetViewport(new Rect(0,0,width,height));
            if(!reported){
                reported=true;
                MelonLogger.Msg($"R4 夜窗已采集 {world!.name} 可见窗口，场景 {width}×{height}，衰减图 {mask!.width}×{mask.height}");
            }
            return true;
        }catch(Exception ex){Disable(ex);return false;}
    }

    internal void Finish(CameraGlobalRT rig,RenderTexture? scene)
    {
        StopCollecting();
        if(preparedFrame!=Time.frameCount || night<=0 || power==0 || failed || scene==null ||
            rig.m_WorldCamera!=world || mask==null || sceneCopy==null || displayMaterial==null)return;
        preparedFrame=-1;
        var previous=RenderTexture.active;
        bool previousWrite=GL.sRGBWrite;
        try{
            GL.sRGBWrite=false;
            // The blur reads the graded image. Take a same-format color snapshot;
            // neither this copy nor an MSAA resolve writes into the native scene.
            if(scene.antiAliasing==1)Graphics.CopyTexture(scene,0,0,sceneCopy,0,0);
            else scene.ResolveAntiAliasedSurface(sceneCopy);
            Graphics.Blit(sceneCopy,mask,blurMaterial,4);
            Graphics.Blit(mask,scratch,blurMaterial,1);
            Graphics.Blit(scratch,mask,blurMaterial,2);
            // Load the original color target. The display pass discards every pixel
            // outside the visible halo and writes RGB only; the world is never copied back.
            GL.sRGBWrite=scene.sRGB;
            present!.Clear();
            present.SetRenderTarget(new RenderTargetIdentifier(scene),RenderBufferLoadAction.Load,RenderBufferStoreAction.Store);
            present.SetViewport(new Rect(0,0,scene.width,scene.height));
            present.DrawMesh(screenTriangle,Matrix4x4.identity,displayMaterial,0,3);
            Graphics.ExecuteCommandBuffer(present);
            if(!reportedDisplay){
                reportedDisplay=true;
                MelonLogger.Msg($"R4 夜窗已在调色后合成，裁切前 {scene.width}×{scene.height}，{scene.graphicsFormat}。");
            }
        }catch(Exception ex){Disable(ex);}
        finally{
            try{RenderTexture.active=previous;}
            finally{GL.sRGBWrite=previousWrite;}
        }
    }

    void StopCollecting()
    {
        if(!hullAttached && !maskAttached)return;
        try{
            if(hullAttached && world!=null && hullLighting!=null)
                world.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,hullLighting);
            hullAttached=false;
        }finally{
            if(maskAttached && world!=null && gather!=null)world.RemoveCommandBuffer(ReadDepth,gather);
            maskAttached=false;
        }
    }

    void Disable(Exception ex)
    {
        failed=true;
        Detach();
        MelonLogger.Warning($"R4 夜窗泛光关闭：{ex.Message}");
    }

    static RenderTexture Target(int width,int height,string name,RenderTextureFormat format=RenderTextureFormat.R8)
    {
        var rt=new RenderTexture(width,height,0,format,RenderTextureReadWrite.Linear){
            name=name,hideFlags=HideFlags.DontUnloadUnusedAsset,filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
        if(rt.Create())return rt;
        Object.Destroy(rt);
        throw new InvalidOperationException("无法分配夜窗遮罩");
    }

    // Read one completed blur image without waiting for the GPU. A separate
    // copy survives a camera change while the readback is outstanding.
    void MeasureGlow(RenderTexture source)
    {
        if(!SystemInfo.supportsAsyncGPUReadback)return;
        RenderTexture? copy=null;
        try{
            copy=Target(source.width,source.height,"R4 window glow sample");
            var active=RenderTexture.active;
            try{Graphics.Blit(source,copy);}
            finally{RenderTexture.active=active;}
            var snapshot=copy;
            int pixels=snapshot.width*snapshot.height;
            System.Action<AsyncGPUReadbackRequest> done=request=>{
                try{
                    if(request.hasError || request.layerDataSize!=pixels){
                        MelonLogger.Warning("R4 夜窗泛光像素读回不可用。");
                        return;
                    }
                    var bytes=new byte[pixels];
                    System.Runtime.InteropServices.Marshal.Copy(request.GetDataRaw(0),bytes,0,pixels);
                    int lit=bytes.Count(value=>value!=0);
                    int peak=bytes.Max();
                    if(lit>128 && peak>=16)measured=true;
                    MelonLogger.Msg($"R4 夜窗模糊图读回：{lit}/{pixels} 个像素有光，峰值 {peak}/255。");
                }catch(Exception ex){MelonLogger.Warning($"R4 夜窗像素读回：{ex.Message}");}
                finally{snapshot.Release();Object.Destroy(snapshot);}
            };
            AsyncGPUReadback.Request(snapshot,0,done);
        }catch(Exception ex){
            if(copy!=null){copy.Release();Object.Destroy(copy);}
            MelonLogger.Warning($"R4 夜窗像素读回：{ex.Message}");
        }
    }

    void Wait(string reason)
    {
        if(world!=null || gather!=null)Detach();
        if(reason==waiting)return;
        waiting=reason;
        MelonLogger.Msg($"R4 夜窗泛光未绘制：{reason}，舱灯位图 {power}。");
    }

    void Detach()
    {
        preparedFrame=-1;
        StopCollecting();
        if(sceneCopy!=null){sceneCopy.Release();Object.Destroy(sceneCopy);sceneCopy=null;}
        present?.Release();present=null;
        hullLighting?.Release(); hullLighting=null;
        gather?.Release(); gather=null;
        if(coverage!=null){coverage.Release();Object.Destroy(coverage);coverage=null;}
        if(mask!=null){mask.Release();Object.Destroy(mask);mask=null;}
        if(scratch!=null){scratch.Release();Object.Destroy(scratch);scratch=null;}
        world=null;recordedPower=-1;
    }

    public void Dispose(){try{ground?.Dispose();}finally{Detach();}}
}
