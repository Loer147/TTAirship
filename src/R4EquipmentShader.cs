using MelonLoader;
using UnityEngine;

namespace TTAirship;

internal static class R4EquipmentShader
{
    internal static Shader? Specular { get; private set; }
    static AssetBundle? bundle;
    static string? file;

    internal static void Preload()
    {
        if(Specular!=null)return;
        try{
            using var resource=typeof(R4EquipmentShader).Assembly.GetManifestResourceStream("TTAirship.R4EquipmentSpecular.bundle")
                ?? throw new InvalidDataException("缺少配件反光资源");
            file=Path.Combine(Path.GetTempPath(),$"TTAirship-equipment-{Guid.NewGuid():N}.bundle");
            using(var output=File.Create(file))resource.CopyTo(output);
            bundle=AssetBundle.LoadFromFile(file);
            var shader=bundle?.LoadAsset<Shader>("assets/ttairship/equipment-specular.shader");
            if(shader==null || !shader.isSupported)throw new InvalidDataException("原版配件着色器加载失败");
            shader.hideFlags|=HideFlags.DontUnloadUnusedAsset;
            Specular=shader;
        }catch(Exception ex){
            ReleaseShared();
            var stock=Shader.Find("Standard (Specular setup)");
            if(stock!=null && stock.isSupported)Specular=stock;
            MelonLogger.Warning($"飞艇配件独立反光资源加载失败：{ex.Message}");
        }
    }

    internal static void ReleaseShared()
    {
        Specular=null;
        if(bundle!=null)bundle.Unload(true);
        bundle=null;
        if(file==null)return;
        try{File.Delete(file);}catch(IOException ex){MelonLogger.Warning(ex.Message);}
        file=null;
    }
}
