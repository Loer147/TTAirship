using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;
using Object = UnityEngine.Object;

namespace TTAirship;

// TLD fog is a post-process on *opaque scene depth*. A character or piece of
// furniture placed on board consequently needs no material or layer exception.
internal sealed class R4CabinFog : IDisposable
{
    const string Resource = "TTAirship.R4CabinFog.bundle";
    const string ShaderAsset = "assets/ttairship/cabin-fog-depth.shader";
    static AssetBundle? depthBundle;
    static Shader? depthShader;
    static string? depthBundleFile;
    static R4CabinFog? current;
    readonly Transform root;
    readonly Mesh apertures;
    static readonly int CameraDepth = Shader.PropertyToID("_CameraDepthTexture");
    Material? writeDistance, cabinFog;
    RenderTexture? distances;
    bool failed;
    int rendered;

    internal R4CabinFog(Transform root, AssetData data)
    {
        this.root = root;
        apertures = BuildApertures(data);
        current = this;
    }

    static Mesh BuildApertures(AssetData data)
    {
        var pivots = data.Nodes.ToDictionary(node => node.Name, node => AirshipAsset.V(node.Pivot));
        var points = new List<Vector3>();
        var indices = new List<int>();
        foreach (var pane in data.Meshes.Where(mesh => mesh.Material == R4CabinWindows.MaterialName))
        {
            int start = points.Count;
            var pivot = pane.Node.Length == 0 ? Vector3.zero : pivots[pane.Node];
            for (int i = 0; i < pane.Vertices.Length; i += 3)
                points.Add(pivot + new Vector3(pane.Vertices[i], pane.Vertices[i + 1], pane.Vertices[i + 2]));
            foreach (int index in pane.Triangles) indices.Add(start + index);
        }
        // Fixed threshold, shared with the cabin membership calculation. An
        // opaque sliding door in front of this quad contributes zero outdoor air.
        int door = points.Count;
        points.Add(new Vector3(-4.413f, 0, 13.453f));
        points.Add(new Vector3(-4.413f, 2.291f, 13.453f));
        points.Add(new Vector3(-4.413f, 2.291f, 15.037f));
        points.Add(new Vector3(-4.413f, 0, 15.037f));
        indices.AddRange(new[] { door, door + 1, door + 2, door, door + 2, door + 3 });
        var mesh = new Mesh { name = "R4 cabin weather apertures",hideFlags=HideFlags.DontUnloadUnusedAsset };
        try{
            mesh.vertices = points.ToArray();
            mesh.uv = new Vector2[points.Count];
            mesh.triangles = indices.ToArray();
            mesh.RecalculateBounds();
            return mesh;
        }catch{Object.Destroy(mesh);throw;}
    }

    internal static void Install(HarmonyLib.Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(Fog), nameof(Fog.Render)),
            prefix: new HarmonyMethod(typeof(R4CabinFog), nameof(BeforeFog)),
            finalizer: new HarmonyMethod(typeof(R4CabinFog), nameof(AfterFog)));
    }

    // Prepare once on Unity's main thread. Keep the file and its native bundle
    // alive with the shader across camera transitions and scene changes.
    internal static void Preload()
    {
        if (depthBundle != null) return;
        try
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !SystemInfo.usesReversedZBuffer ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat)) return;
            using var resource = typeof(R4CabinFog).Assembly.GetManifestResourceStream(Resource)
                ?? throw new InvalidDataException(Resource);
            var path = Path.Combine(Path.GetTempPath(), $"TTAirship-fog-{Guid.NewGuid():N}.bundle");
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                depthBundleFile = path;
                resource.CopyTo(file);
            }
            depthBundle = AssetBundle.LoadFromFile(path);
            if (depthBundle == null) throw new InvalidDataException("无法读取舱内雾着色器包");
            var shader = depthBundle.LoadAsset<Shader>(ShaderAsset);
            if (shader == null || !shader.isSupported) throw new InvalidDataException("舱内雾着色器不可用");
            shader.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            depthShader = shader;
            MelonLogger.Msg("R4 舱内雾着色器已从临时文件预加载。");
        }
        catch (Exception ex)
        {
            ReleaseShared();
            MelonLogger.Warning($"R4 舱内雾预加载失败，使用原版绘制：{ex.Message}");
        }
    }

    internal static void ReleaseShared()
    {
        var bundle = depthBundle;
        var path = depthBundleFile;
        depthShader = null;
        depthBundle = null;
        depthBundleFile = null;
        try
        {
            if (bundle != null) bundle.Unload(true);
            if (path != null) File.Delete(path);
        }
        catch (Exception ex)
        {
            MelonLogger.Warning($"R4 舱内雾资源清理：{ex.Message}");
        }
    }

    struct DrawState
    {
        internal PropertySheet? Sheet;
        internal Material? Original;
    }

    // Fog.Render still records the game's own pass, fog colour, active variant,
    // weather gradients and sky exclusion. Only its material has an alternative
    // depth input for this command. The stock camera depth remains bound globally.
    static void BeforeFog(PostProcessRenderContext __0, out DrawState __state)
    {
        __state = default;
        var cabin = current;
        if (cabin == null || cabin.failed) return;
        try
        {
            if(cabin.root==null)return;
            var rig = GameManager.GetCameraGlobalRT();
            var cam = __0.camera;
            if (cam == null || rig == null || rig.m_OverrideCamera != null || cam != rig.m_WorldCamera ||
                cam.orthographic || !R4CabinShape.Contains(cabin.root.InverseTransformPoint(cam.transform.position))) return;
            var sheet = __0.propertySheets.Get(__0.resources.shaders.deferredFog);
            if (sheet?.material == null) return;
            if (!cabin.Prepare(sheet.material, __0.width, __0.height)) return;
            cabin.writeDistance!.SetTextureOffset("_MainTex", new Vector2(cam.nearClipPlane, cam.farClipPlane));
            var cmd = __0.command;
            cmd.SetRenderTarget(new RenderTargetIdentifier(cabin.distances));
            cmd.ClearRenderTarget(true, true, Color.white);
            cmd.DrawMesh(cabin.apertures, cabin.root.localToWorldMatrix, cabin.writeDistance, 0, 0);
            __state.Sheet = sheet;
            __state.Original = sheet.material;
            sheet.material = cabin.cabinFog;
            if (++cabin.rendered == 1)
                MelonLogger.Msg($"R4 已在 {cam.name} 的 {cabin.cabinFog!.shader.name} 接入舱内雾距离。");
        }
        catch (Exception ex)
        {
            cabin.failed = true;
            MelonLogger.Warning($"R4 舱内雾回到原版绘制：{ex.Message}");
        }
    }

    static void AfterFog(DrawState __state)
    {
        try{
            if (__state.Sheet != null && __state.Original != null)
                __state.Sheet.material = __state.Original;
        }catch(Exception error){
            if(current!=null)current.failed=true;
            MelonLogger.Warning("恢复原版雾材质时发生错误。\n"+error);
        }
    }

    bool Prepare(Material original, int width, int height)
    {
        if (width <= 0 || height <= 0 || depthShader == null) return false;
        if (writeDistance == null) writeDistance = new Material(depthShader){hideFlags=HideFlags.DontUnloadUnusedAsset};
        if (cabinFog == null || cabinFog.shader != original.shader)
        {
            if (cabinFog != null) Object.Destroy(cabinFog);
            cabinFog = new Material(original){hideFlags=HideFlags.DontUnloadUnusedAsset};
        }
        if (distances == null || distances.width != width || distances.height != height)
        {
            ReleaseTarget();
            distances = new RenderTexture(width, height, 24, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
            {
                name = "R4 outdoor fog depth", hideFlags=HideFlags.DontUnloadUnusedAsset,filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp, useMipMap = false, autoGenerateMips = false
            };
            if (!distances.Create()) throw new InvalidOperationException("无法分配舱内雾深度");
        }
        cabinFog.SetTexture(CameraDepth, distances);
        return true;
    }

    void ReleaseTarget()
    {
        if (distances == null) return;
        distances.Release();
        Object.Destroy(distances);
        distances = null;
    }

    public void Dispose()
    {
        if (current == this) current = null;
        ReleaseTarget();
        Object.Destroy(apertures);
        if (cabinFog != null) Object.Destroy(cabinFog);
        if (writeDistance != null) Object.Destroy(writeDistance);
    }
}
