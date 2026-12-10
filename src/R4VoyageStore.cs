extern alias Il2Cpp;
using System.IO.Compression;
using System.Text.Json;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTLD.Encryption;
using MelonLoader.Utils;

namespace TTAirship;

internal static class R4VoyageStore
{
    const string Entry="TTAirship_flight-r4-voyage";
    static readonly string[] oldEntries={Entry,"TTAirship_flight-r4-steam","TTAirship_flight-r4-layout110","TTAirship_flight-r4","TTAirship_flight-v1"};

    internal static R4VoyageState Load(string name,string region,bool existingGame)
    {
        var slot=SaveGameSlots.GetSaveSlotFromName(name);
        if(slot==null && existingGame)throw new IOException("正在等待游戏载入存档槽。");
        if(slot!=null && SaveGameSlots.HasFilenameInSlot(name,Entry)){
            var json=ReadSlotJson(slot);
            return Parse(json);
        }
        if(!existingGame)return new();
        using var archive=OpenArchive(name);
        return archive==null?new():ReadArchive(archive,region);
    }

    internal static bool SlotHasAirshipEntry(SlotData? slot)
    {
        if(slot==null)return false;
        slot.Lock();
        try{return slot.m_Dict!=null && slot.m_Dict.ContainsKey(Entry);}
        finally{slot.UnLock();}
    }

    internal static bool TryReadRawJson(string name,string region,out string json)
    {
        json="";
        if(string.IsNullOrEmpty(name))return false;
        var slot=SaveGameSlots.GetSaveSlotFromName(name);
        if(slot!=null && SaveGameSlots.HasFilenameInSlot(name,Entry)){
            json=ReadSlotJson(slot);
            _=Parse(json);
            return true;
        }
        using var archive=OpenArchive(name);
        if(archive==null)return false;
        foreach(var key in oldEntries){
            if(archive.GetEntry(key) is not {} entry)continue;
            using var reader=new StreamReader(entry.Open());
            var raw=reader.ReadToEnd();
            if(key==Entry){_=Parse(raw);json=raw;return true;}
            var regions=JsonSerializer.Deserialize<Dictionary<string,SavedShip>>(raw)??throw new InvalidDataException("旧飞艇存档为空。");
            var migrated=R4VoyageState.Migrate(regions,region);
            json=JsonSerializer.Serialize(migrated);
            return true;
        }
        return false;
    }

    static string ReadSlotJson(SlotData slot)
    {
        Il2CppStructArray<byte>? record;
        slot.Lock();
        try{slot.m_Dict.TryGetValue(Entry,out record);}
        finally{slot.UnLock();}
        if(record==null)throw new IOException("正在等待游戏载入飞艇记录。");
        var bytes=EncryptString.DecompressBytes(record);
        if(bytes==null || bytes.Length==0)throw new InvalidDataException("飞艇存档记录解压失败。");
        return JsonSerializer.Deserialize<string>((byte[])bytes) ?? throw new InvalidDataException("飞艇存档记录为空。");
    }

    internal static R4VoyageState ReadArchive(ZipArchive archive,string region)
    {
        foreach(var key in oldEntries){
            if(archive.GetEntry(key) is not {} entry)continue;
            using var reader=new StreamReader(entry.Open());
            var json=reader.ReadToEnd();
            if(key==Entry)return Parse(json);
            var regions=JsonSerializer.Deserialize<Dictionary<string,SavedShip>>(json)??throw new InvalidDataException("旧飞艇存档为空。");
            return R4VoyageState.Migrate(regions,region);
        }
        return new();
    }

    static R4VoyageState Parse(string json)
    {
        var state=JsonSerializer.Deserialize<R4VoyageState>(json);
        return state?.Format==1?state:throw new InvalidDataException("无法读取飞艇存档格式。");
    }

    static ZipArchive? OpenArchive(string name)
    {
        var path=Path.Combine(MelonEnvironment.ModsDirectory,"ModData",Path.GetFileName(name)+".moddata");
        try{return ZipFile.OpenRead(path);}
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
    }

    internal static IEnumerable<R4CargoPose> HistoricalCargo(string name,string region)
    {
        using var archive=OpenArchive(name);
        if(archive==null)yield break;
        foreach(var key in oldEntries){
            if(archive.GetEntry(key) is not {} entry)continue;
            using var reader=new StreamReader(entry.Open());
            var json=reader.ReadToEnd();
            IEnumerable<SavedShip> ships;
            if(key==Entry){
                var state=Parse(json);
                ships=state.Legacy.GetValueOrDefault(region)??Enumerable.Empty<SavedShip>();
                if(state.ParkedIn(region) is {} parked)ships=ships.Prepend(parked);
            }else{
                var regions=JsonSerializer.Deserialize<Dictionary<string,SavedShip>>(json);
                ships=regions?.GetValueOrDefault(region) is {} old?new[]{old}:Array.Empty<SavedShip>();
            }
            foreach(var ship in ships)foreach(var row in ship.Cargo??Array.Empty<R4CargoPose>())
                if(row?.Payload!=null && row.Valid)yield return row;
        }
    }

    internal static void Write(string name,SlotData slot,string json)
    {
        if(name.Length==0 || SaveGameSystem.GetCurrentSaveName()!=name)throw new IOException(L10n.Pick("当前存档槽已改变。","The active save slot has changed."));
        if(slot==null || !SaveGameSlots.SaveDataToSlot(slot,Entry,(Il2Cpp::Il2CppSystem.String)json))
            throw new IOException(L10n.Pick("游戏存档槽暂时无法写入飞艇记录。","The game cannot write the airship record to this save slot yet."));
    }
}
