using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace TTAirship;

internal sealed class R4MaterialSpec
{
    public string Canonical { get; set; } = "";
    public int Texture { get; set; }
    public float[] Color { get; set; } = Array.Empty<float>();
    public float Alpha { get; set; }
    public float Metallic { get; set; }
    public float Roughness { get; set; }
    public float[] Emission { get; set; } = Array.Empty<float>();
    public float[]? Fresnel { get; set; }
}

internal sealed class R4TextureSpec
{
    public string Name { get; set; } = "";
    public string Format { get; set; } = "";
    public string Wrap { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public int ByteLength { get; set; }
    public int StoredLength { get; set; }
}

internal sealed class R4MaterialHeader
{
    public Dictionary<string,R4MaterialSpec> Materials { get; set; } = new();
    public R4TextureSpec[] Textures { get; set; } = Array.Empty<R4TextureSpec>();
}

internal sealed class R4Materials
{
    internal readonly R4PhysicalLabels Labels;
    readonly R4MaterialHeader header;
    readonly Dictionary<string,Material> materials = new();
    readonly bool glassAvailable;
    readonly R4CabinWindows? cabinWindows;
    readonly List<GlassCover> covers = new();
    readonly int colorProperty = Shader.PropertyToID("_Color");

    internal R4Materials(Action<UObject> own)
    {
        Labels=new R4PhysicalLabels(own);
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("TTAirship.R4Materials.bin")
            ?? throw new InvalidDataException("R4 material resource missing");
        using var reader = new BinaryReader(stream, Encoding.UTF8, true);
        if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != "TTR4MAT1")
            throw new InvalidDataException("R4 material resource version");
        header = JsonSerializer.Deserialize<R4MaterialHeader>(reader.ReadBytes(reader.ReadInt32()))
            ?? throw new InvalidDataException("R4 material header missing");
        var standard = Shader.Find("Standard") ?? throw new InvalidOperationException("Standard shader unavailable");
        var glass = Shader.Find("Legacy Shaders/Transparent/Diffuse");
        bool litGlass=glass!=null && glass.isSupported;
        if (!litGlass) glass = Shader.Find("Sprites/Default");
        glassAvailable = glass != null && glass.isSupported;
        var textures = ReadTextures(stream, header.Textures, own);
        foreach (var (name,spec) in header.Materials)
        {
            if (spec.Canonical != name) continue;
            bool transparent = IsTransparent(name);
            var material = new Material(transparent && glassAvailable ? glass! : standard) { name = name };
            own(material);
            materials.Add(name, material);
            material.color = Tint(spec);
            if (transparent)
            {
                material.mainTexture = Texture2D.whiteTexture;
                if(name==R4CabinWindows.MaterialName && litGlass) cabinWindows=new R4CabinWindows(material,own);
                material.SetOverrideTag("RenderType","Transparent");
                material.renderQueue = 3000;
                if (material.HasProperty("_ZWrite")) material.SetInt("_ZWrite",0);
                continue;
            }
            material.SetFloat("_Metallic",spec.Metallic);
            material.SetFloat("_Glossiness",1f - spec.Roughness);
            if (spec.Texture >= 0)
            {
                material.mainTexture = textures[spec.Texture];
                Labels.Bind(header.Textures[spec.Texture].Name,material,textures[spec.Texture]);
                if (header.Textures[spec.Texture].Format == "DXT5")
                {
                    material.SetFloat("_SmoothnessTextureChannel",1);
                    material.SetFloat("_GlossMapScale",1);
                    material.EnableKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A");
                }
            }
            var emission = spec.Emission;
            if (emission.Any(x => x > 0))
            {
                material.EnableKeyword("_EMISSION");
                material.SetColor("_EmissionColor",new Color(emission[0],emission[1],emission[2]).gamma);
            }
        }
        MelonLoader.MelonLogger.Msg($"R4 materials: {materials.Count} shared, {textures.Length} textures, glass: {(glassAvailable ? glass!.name : "hidden")}");
    }

    static void ReadFully(Stream stream, byte[] buf, int length)
    {
        int pos = 0;
        while (pos < length)
        {
            int count = stream.Read(buf,pos,length-pos);
            if (count == 0) throw new EndOfStreamException("Incomplete R4 texture");
            pos += count;
        }
    }

    static Texture2D[] ReadTextures(Stream stream, R4TextureSpec[] specs, Action<UObject> own)
    {
        var result = new Texture2D[specs.Length];
        var compressed = new byte[specs.Max(i => i.StoredLength)];
        var raw = new byte[specs.Max(i => i.ByteLength)];
        var pin = GCHandle.Alloc(raw,GCHandleType.Pinned);
        try
        {
            for (int i = 0; i < specs.Length; ++i)
            {
                var spec = specs[i];
                ReadFully(stream,compressed,spec.StoredLength);
                using var blob = new MemoryStream(compressed,0,spec.StoredLength,false);
                using var gzip = new GZipStream(blob,CompressionMode.Decompress);
                ReadFully(gzip,raw,spec.ByteLength);
                R4Markings.ApplyPrint(spec.Name,raw,spec.ByteLength);
                var format = spec.Format == "DXT1" ? TextureFormat.DXT1 : TextureFormat.DXT5;
                var texture = new Texture2D(spec.Width,spec.Height,format,true,false);
                own(texture);
                texture.name = spec.Name;
                texture.wrapMode = spec.Wrap == "EXTEND" ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
                texture.filterMode = FilterMode.Trilinear;
                texture.anisoLevel = 4;
                texture.LoadRawTextureData(pin.AddrOfPinnedObject(),spec.ByteLength);
                texture.Apply(false,true);
                result[i] = texture;
            }
        }
        finally { pin.Free(); }
        return result;
    }

    static Color Tint(R4MaterialSpec spec)
    {
        var c = spec.Color;
        return new Color(c[0],c[1],c[2],spec.Alpha).gamma;
    }

    internal string CanonicalKey(string name) => header.Materials[name].Canonical;
    internal Material Get(string name) => materials[CanonicalKey(name)];
    internal Material? Find(string name) => header.Materials.ContainsKey(name)?Get(name):null;
    internal bool IsTransparent(string name) => header.Materials[name].Alpha < .999f;
    internal bool IsVisible(string name) => !IsTransparent(name) || glassAvailable;
    internal MeshData WindowVisual(MeshData mesh) =>
        mesh.Material==R4CabinWindows.MaterialName && cabinWindows!=null ? cabinWindows.Map(mesh) : mesh;

    sealed class GlassCover
    {
        internal readonly Renderer Renderer;
        internal readonly Transform Transform;
        internal readonly Vector3 Center, Normal;
        internal readonly float Ior, Low, High, MinAlpha, MaxAlpha;
        internal readonly MaterialPropertyBlock Properties = new();
        internal Color Color;
        internal GlassCover(Renderer renderer, Vector3 center, Vector3 normal, R4MaterialSpec spec)
        {
            Renderer = renderer;
            Transform = renderer.transform;
            Center = center;
            Normal = normal;
            var f = spec.Fresnel!;
            Ior = f[0]; Low = f[1]; High = f[2]; MinAlpha = f[3]; MaxAlpha = f[4];
            Color = Tint(spec);
        }
    }

    internal void BindGlass(Renderer renderer, string name)
    {
        var spec = header.Materials[name];
        if (!glassAvailable || spec.Fresnel == null) return;
        var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
        var vs = mesh.vertices;
        // The glass is a shallow convex disk. Build its plane from widely separated rim vertices.
        Vector3 first = vs[0], a = first, b = first;
        foreach (var v in vs)
            if ((v-first).sqrMagnitude > (a-first).sqrMagnitude) a = v;
        foreach (var v in vs)
            if ((v-a).sqrMagnitude > (b-a).sqrMagnitude) b = v;
        Vector3 diameter = b-a, normal = Vector3.zero;
        foreach (var v in vs)
        {
            var candidate = Vector3.Cross(diameter,v-a);
            if (candidate.sqrMagnitude > normal.sqrMagnitude) normal = candidate;
        }
        covers.Add(new GlassCover(renderer,mesh.bounds.center,normal.normalized,spec));
    }

    internal void UpdateGlass(Vector3 cameraPosition)
    {
        foreach (var g in covers)
        {
            var direction = g.Transform.InverseTransformPoint(cameraPosition) - g.Center;
            float cos = Mathf.Clamp01(Mathf.Abs(Vector3.Dot(direction.normalized,g.Normal)));
            float f0 = (1f-g.Ior)/(1f+g.Ior);
            float fresnel = f0*f0 + (1f-f0*f0)*Mathf.Pow(1f-cos,5);
            float alpha = Mathf.Lerp(g.MinAlpha,g.MaxAlpha,Mathf.InverseLerp(g.Low,g.High,fresnel));
            if (Mathf.Abs(alpha-g.Color.a) < .003f) continue;
            g.Color.a = alpha;
            g.Properties.SetColor(colorProperty,g.Color);
            g.Renderer.SetPropertyBlock(g.Properties);
        }
    }
}
