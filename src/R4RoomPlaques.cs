using System.IO.Compression;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace TTAirship;

internal sealed partial class AirshipAsset
{
    Material? roomPlaqueMaterial;
    Texture englishRoomPlaques = null!;
    Texture2D chineseRoomPlaques = null!;

    void InitRoomPlaques(R4Materials finishes, Action<UnityEngine.Object> own)
    {
        roomPlaqueMaterial = finishes.Get("通道 / 搪瓷门牌");
        englishRoomPlaques = roomPlaqueMaterial.mainTexture;
        englishRoomPlaques.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("TTAirship.R4RoomPlaques.zh.bc1.gz")
            ?? throw new InvalidDataException("Missing Chinese room plaques");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var decoded = new MemoryStream();
        gzip.CopyTo(decoded);
        chineseRoomPlaques = new Texture2D(englishRoomPlaques.width, englishRoomPlaques.height, TextureFormat.DXT1, true, false)
        {
            name = "舱室搪瓷标牌（中文）",
            hideFlags = HideFlags.DontUnloadUnusedAsset,
            wrapMode = englishRoomPlaques.wrapMode,
            filterMode = englishRoomPlaques.filterMode,
            anisoLevel = englishRoomPlaques.anisoLevel
        };
        own(chineseRoomPlaques);
        chineseRoomPlaques.LoadRawTextureData(new Il2CppStructArray<byte>(decoded.ToArray()));
        chineseRoomPlaques.Apply(false, true);
        RefreshRoomPlaques(AirshipOptions.English);
    }

    void RefreshRoomPlaques(bool english)
    {
        if (roomPlaqueMaterial != null)
            roomPlaqueMaterial.mainTexture = english ? englishRoomPlaques : chineseRoomPlaques;
    }
}
