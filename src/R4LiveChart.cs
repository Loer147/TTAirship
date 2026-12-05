using Il2Cpp;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal sealed partial class R4Navigation
{
    Zone? liveZone;
    string? liveTitleKey;
    float nextLiveLookup;
    Texture2D? liveTerrain;
    AsyncOperationHandle<Texture2D>? liveBase,liveDetail;
    Rect detailArea;

    Zone? FindLiveZone(Panel_Map? map,string? active,string? native)
    {
        if(liveZone!=null)return liveZone;
        if(map==null || string.IsNullOrEmpty(active) || Time.unscaledTime<nextLiveLookup)return null;
        nextLiveLookup=Time.unscaledTime+2;
        if(!GameManager.IsOutDoorsScene(active) || map.m_MapObjects==null)return null;
        foreach(var region in map.m_MapObjects){
            if(region==null || !(region.IsRegionMatch(active) || !string.IsNullOrEmpty(native) && region.IsRegionMatch(native)))continue;
            var root=region.m_RegionMapObject;
            var fog=root?.GetComponentInChildren<FogOfWar>(true);
            var widget=root?.GetComponent<UIWidget>();
            if(fog==null || widget==null || string.IsNullOrEmpty(fog.m_MapBackgroundFilename))continue;
            var r=region.m_RadiusOfScene;var c=region.m_CenterOfScene;
            if(r.x<=0 || r.z<=0 || widget.width<=0 || widget.height<=0)continue;
            var detail=fog.m_ZoomDetailsUITexture;
            if(detail==null)detail=root!.transform.Find("RegionDetailMap")?.GetComponent<UITexture>();
            var pos=detail==null?Vector3.zero:root!.transform.InverseTransformPoint(detail.transform.position);
            float w=detail==null?1:detail.width*detail.transform.localScale.x/widget.width;
            float h=detail==null?1:detail.height*detail.transform.localScale.y/widget.height;
            detailArea=new Rect(.5f+pos.x/widget.width-w/2,.5f+pos.y/widget.height-h/2,w,h);
            var key=region.m_RegionName;
            if(string.IsNullOrEmpty(key))continue;
            try{
                liveBase=fog.LoadTextureAsset(fog.m_MapBackgroundFilename);
                if(!string.IsNullOrEmpty(fog.m_MapDetailsFilename))liveDetail=fog.LoadTextureAsset(fog.m_MapDetailsFilename);
            }catch(Exception ex){
                ReleaseLiveChart();nextLiveLookup=Time.unscaledTime+30;
                MelonLoader.MelonLogger.Warning($"飞艇未能取得原版地区图：{ex.Message}");return null;
            }
            liveTitleKey=region.m_Zone?.ZoneNameId;
            liveZone=new(key,false,charts.Value.Zones.Values.First().MapRect,new[]{widget.width,widget.height},
                new[]{c.x,c.z},new[]{r.x,r.z},region.m_Angle);
            return liveZone;
        }
        return null;
    }

    internal void ReleaseLiveChart()
    {
        if(liveBase?.IsValid()==true)Addressables.Release(liveBase);
        if(liveDetail?.IsValid()==true)Addressables.Release(liveDetail);
        liveBase=liveDetail=null;
    }

    void FinishLiveChart()
    {
        if(liveBase?.IsValid()!=true || !liveBase.IsDone || liveDetail?.IsValid()==true && !liveDetail.IsDone)return;
        try{
            if(liveBase.Status!=AsyncOperationStatus.Succeeded || liveBase.Result==null){
                MelonLoader.MelonLogger.Warning("飞艇未能读取当前地区的原版地形图。");return;
            }
            const int size=768;
            var pixels=ReadChartPixels(liveBase.Result,size);
            var detail=liveDetail?.IsValid()==true && liveDetail.Status==AsyncOperationStatus.Succeeded && liveDetail.Result!=null
                ? ReadChartPixels(liveDetail.Result,size):null;
            for(int y=0;y<size;y++){
                float v=((y+.5f)/size-detailArea.yMin)/detailArea.height;
                for(int x=0;x<size;x++){
                    int i=y*size+x;
                    var p=pixels[i];
                    float grey=Luma(p)*p.a/255f+255-p.a;
                    float u=((x+.5f)/size-detailArea.xMin)/detailArea.width;
                    if(detail!=null && v>=0 && v<1 && u>=0 && u<1){
                        var d=detail[(int)(v*size)*size+(int)(u*size)];
                        grey+=(Luma(d)-grey)*d.a/255f;
                    }
                    pixels[i]=new Color32((byte)(83+102*grey/255),(byte)(79+98*grey/255),(byte)(67+86*grey/255),255);
                }
            }
            var sheet=Texture("本区原版地形",size,size,TextureFormat.RGBA32);
            sheet.SetPixels32(pixels);sheet.Apply(true,true);
            liveTerrain=sheet;
            if(selectedChart==liveZone){chartInk.mainTexture=sheet;chartInk.color=Color.white;}
        }catch(Exception ex){MelonLoader.MelonLogger.Warning($"飞艇地区图无法绘制：{ex.Message}");}
        finally{ReleaseLiveChart();}
    }

    static float Luma(Color32 c)=>(299*c.r+587*c.g+114*c.b)/1000f;

    static Color32[] ReadChartPixels(Texture2D texture,int size)
    {
        var prior=RenderTexture.active;
        var surface=RenderTexture.GetTemporary(size,size,0,RenderTextureFormat.ARGB32);
        var readable=new Texture2D(size,size,TextureFormat.RGBA32,false);
        try{
            Graphics.Blit(texture,surface);
            RenderTexture.active=surface;
            readable.ReadPixels(new Rect(0,0,size,size),0,0,false);
            return readable.GetPixels32().ToArray();
        }finally{
            RenderTexture.active=prior;
            RenderTexture.ReleaseTemporary(surface);
            UObject.Destroy(readable);
        }
    }
}
