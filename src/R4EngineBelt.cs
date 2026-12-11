using System.IO.Compression;
using System.Text.Json;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TTAirship;

internal sealed class R4EngineBelt
{
    sealed record Pack(byte[] Albedo, byte[] SpecGloss, float ArcTileMetres, float FlywheelRadius, MeshData Mesh);

    static readonly Lazy<Pack> art = new(() =>
    {
        using var resource = typeof(R4EngineBelt).Assembly.GetManifestResourceStream("TTAirship.R4EngineBelt.bin")
            ?? throw new InvalidDataException("Missing R4 engine belt asset");
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Pack>(gzip) ?? throw new InvalidDataException("Invalid R4 engine belt asset");
    });

    readonly Material material;
    readonly float arcTileMetres;
    readonly float flywheelRadius;
    readonly bool hasSpecGloss;
    float lastDegrees = float.NaN;
    float scrollV;

    internal R4EngineBelt(Transform root, Action<Object> own, Func<MeshData, Mesh> geometry)
    {
        var pack = art.Value;
        arcTileMetres = pack.ArcTileMetres;
        flywheelRadius = pack.FlywheelRadius;

        Texture2D Texture(string name, byte[] data, bool linear)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear)
            {
                name = name,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8
            };
            own(texture);
            if (!ImageConversion.LoadImage(texture, new Il2CppStructArray<byte>(data), true))
                throw new InvalidDataException("Cannot decode " + name);
            return texture;
        }

        var albedo = Texture("R4 steam engine belt leather", pack.Albedo, false);
        var specular = R4EquipmentShader.Specular;
        var shader = specular != null ? specular : Shader.Find("Standard");
        material = new Material(shader) { name = "R4 steam engine drive belt", mainTexture = albedo, color = Color.white };
        own(material);
        if (specular != null)
        {
            hasSpecGloss = true;
            material.SetTexture("_SpecGlossMap", Texture("R4 steam engine belt sheen", pack.SpecGloss, true));
            material.SetFloat("_GlossMapScale", 1f);
            material.SetFloat("_NormalMapStrength", 0f);
        }

        var mesh = geometry(pack.Mesh);
        mesh.UploadMeshData(true);
        var child = new GameObject("R4 steam engine drive belt");
        child.transform.SetParent(root, false);
        child.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = child.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.receiveShadows = true;
        renderer.shadowCastingMode = ShadowCastingMode.On;
    }

    internal void SetCrankDegrees(float degrees)
    {
        if (!float.IsFinite(degrees)) return;
        if (float.IsNaN(lastDegrees))
        {
            lastDegrees = degrees;
            return;
        }
        float delta = Mathf.DeltaAngle(lastDegrees, degrees);
        if (Mathf.Abs(delta) < .01f) return;
        lastDegrees = degrees;
        scrollV = Mathf.Repeat(scrollV + delta * (MathF.PI / 180f) * flywheelRadius / arcTileMetres, 1f);
        var offset = new Vector2(0f, scrollV);
        material.mainTextureOffset = offset;
        if (hasSpecGloss) material.SetTextureOffset("_SpecGlossMap", offset);
    }
}
