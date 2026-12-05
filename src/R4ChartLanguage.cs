using Il2Cpp;
using UnityEngine;

namespace TTAirship;

internal sealed partial class R4Navigation
{
    bool chartEnglish=AirshipOptions.English;
    readonly Dictionary<string,Texture2D> cockpitLettering=new();
    readonly GameObject[] filterTargets=new GameObject[2];
    StringTable? extraPlaces;

    string PageInLanguage(string key)=>chartEnglish?key+".en":key;

    void PaintCockpitLettering(Texture2D texture,string key)
    {
        bool localized=charts.Value.Pages.ContainsKey(key+".en");
        if(localized)cockpitLettering.Add(key,texture);
        charts.Value.Paint(texture,localized?PageInLanguage(key):key,!localized);
    }

    string PlaceName(string key)
    {
        if(charts.Value.PlaceNames.TryGetValue(key,out var pair))return pair[chartEnglish?1:0];
        string language=chartEnglish?"English":"Simplified Chinese";
        // GetForLang only loads the game's active language and fallback. Look up
        // newly supplied DLC place names in the requested language's own table.
        if(Localization.Language!=language){
            if(extraPlaces==null){
                var bundle=AssetBundleManager.LoadBundle("ui/localization");
                if(bundle!=null){
                    try{extraPlaces=bundle.LoadAsset<StringTable>(language);}
                    finally{AssetBundleManager.UnloadBundle(bundle,false);}
                }
            }
            if(extraPlaces!=null && extraPlaces.DoesKeyExist(key)){
                var name=extraPlaces.GetStringForKeyAndLanguage(key,language);
                if(!string.IsNullOrEmpty(name))return name;
            }
        }
        return Localization.GetForLang(key,language);
    }

    internal void RefreshLanguage()
    {
        if(chartEnglish==AirshipOptions.English)return;
        chartEnglish=AirshipOptions.English;
        foreach(var (key,texture) in cockpitLettering)charts.Value.Paint(texture,PageInLanguage(key),false);
        filterTargets[0].SetActive(!chartEnglish);filterTargets[1].SetActive(chartEnglish);
        if(page!=null)PaintPage(page);
        placeNames.Clear();extraPlaces=null;
        foreach(var raw in observed.Values){
            for(int i=0;i<raw.Count;i++){
                var p=raw[i];
                if(!p.Personal)raw[i]=p with { Label=DisplayName(p.Loc,null,p.Layer) };
            }
        }
        var previous=selectedPoint;
        ClearSelection();
        markersDirty=true;nextSnapshot=0;
        if(selectedChart==null)return;
        RefreshMarkers(InterfaceManager.GetPanel<Panel_Map>());
        if(previous==null)return;
        selectedPoint=points.Find(p=>p.Loc==previous.Loc && p.Sprite==previous.Sprite &&
            p.X==previous.X && p.Y==previous.Y && p.Personal==previous.Personal &&
            (!p.Personal || p.Label==previous.Label));
        selectionFontVersion=-1;
        RefreshSelection(true);
    }
}
