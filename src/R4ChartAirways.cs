using UnityEngine;
using WorldPoint=System.Numerics.Vector3;

namespace TTAirship;

internal sealed partial class R4Navigation
{
    const string AirwaySprite="TTAirship_Airway";

    static string AirwayScene(string pageKey,string? active)=>
        pageKey=="BlackrockRegion" && SameSelectionScene(active,"BlackrockPrisonSurvivalZone")
            ?"BlackrockPrisonSurvivalZone":pageKey;

    // Panel_Map uses a 300-unit reference radius even for the 650-unit paper
    // and the half-height Ravine chart. WidgetSize only enters the view mapping.
    static Vector2 ProjectOnChart(Zone zone,WorldPoint world)=>
        ProjectChartOffset(zone,world.X-zone.Center[0],world.Z-zone.Center[1]);

    static Vector2 ProjectChartOffset(Zone zone,float x,float z)
    {
        x*=300f/zone.Radius[0];z*=300f/zone.Radius[1];
        float angle=zone.Angle*MathF.PI/180f,cos=MathF.Cos(angle),sin=MathF.Sin(angle);
        return new Vector2(cos*x-sin*z,sin*x+cos*z);
    }

    static string AirwayLabel(R4AirRoutes.Endpoint e)=>L10n.Pick("飞往","Fly to ")+e.DisplayName+(e.Id switch {
        "timberwolf-ash"=>L10n.Pick("（地表通道）"," (surface pass)"),
        "timberwolf-ash-cave"=>L10n.Pick("（洞口）"," (cave entrance)"),
        _=>""
    });

    static bool SameNativeExit(DrawPoint point,Vector2 anchor)
    {
        if(point.Personal || point.Airway!=null)return false;
        bool exitSymbol=point.Sprite is "icoMap_transitions" or "map_transition_map";
        bool passage=point.Sprite is "icoMap_cave" or "icoMap_mine" &&
            (point.Loc.StartsWith("GAMEPLAY_Enter",StringComparison.Ordinal) || point.Loc=="GAMEPLAY_MineTransitionZone");
        if(!exitSymbol && !passage)return false;
        // Authored exit arrows coincide with the walking trigger. Some cave
        // markers sit slightly inside their entrances. Nearby named landmarks,
        // ordinary caves, and the dam's separate one-way window keep their pins.
        float dx=point.X-anchor.x,dy=point.Y-anchor.y;
        float reach=passage?12:2;
        return dx*dx+dy*dy<=reach*reach;
    }

    static void AddAirways(Zone zone,string routeScene,List<DrawPoint> merged)
    {
        foreach(var e in R4AirRoutes.From(routeScene)){
            var anchor=ProjectOnChart(zone,e.Anchor);
            merged.RemoveAll(p=>SameNativeExit(p,anchor));
            var pos=ProjectOnChart(zone,e.Gate);
            var heading=ProjectChartOffset(zone,e.Outward.X,e.Outward.Z);
            var halfWidth=zone.WidgetSize[0]*.5f;
            var halfHeight=zone.WidgetSize[1]*.5f;
            bool offSheet=MathF.Abs(pos.x)>halfWidth || MathF.Abs(pos.y)>halfHeight;
            if(offSheet){
                // Keep all of the selectable arrow inside the paper. Project
                // along the bearing to the true gate rather than folding its Y
                // coordinate to an arbitrary place on the railway drawing.
                float scale=MathF.Max(MathF.Abs(pos.x)/(halfWidth-18),MathF.Abs(pos.y)/(halfHeight-18));
                pos=new Vector2(pos.x/scale,pos.y/scale);
            }
            float angle=MathF.Atan2(-heading.x,heading.y)*180f/MathF.PI;
            merged.Add(new DrawPoint("airway."+e.Scene+"/"+e.Id,AirwaySprite,AirwayLabel(e)+(offSheet?L10n.Pick("（图外）"," (off map)"):""),
                pos.x,pos.y,Layer.Other,false,false,angle,Airway:e));
        }
    }

    // Reuse the native navigator arrow's silhouette. Its red ink and light
    // keyline get a separate atlas entry, leaving native pins and sprays intact.
    static void InstallAirwayInk(ObjectAtlas atlas,byte[] source,byte[] pixels)
    {
        var arrow=atlas.Sprites["ico_map_directional"];
        const int rim=3;
        int w=arrow[2]+2*rim,h=arrow[3]+2*rim;
        int top=atlas.Sprites.Values.Max(r=>r[1]+r[3])+8;
        if(top+h>atlas.Height || w+8>atlas.Width)throw new InvalidDataException("航线箭头超出航图图集。");
        var rect=new[]{8,top,w,h};
        int Alpha(int x,int y){
            if(x<0 || x>=arrow[2] || y<0 || y>=arrow[3])return 0;
            return source[((atlas.Height-1-arrow[1]-y)*atlas.Width+arrow[0]+x)*4+3];
        }
        for(int y=0;y<h;y++)for(int x=0;x<w;x++){
            int sx=x-rim,sy=y-rim,fill=Alpha(sx,sy),edge=fill;
            for(int dy=-rim;dy<=rim;dy++)for(int dx=-rim;dx<=rim;dx++){
                if(dx*dx+dy*dy<=rim*rim)edge=Math.Max(edge,Alpha(sx+dx,sy+dy));
            }
            if(edge==0)continue;
            int i=((atlas.Height-1-top-y)*atlas.Width+rect[0]+x)*4;
            int border=edge-fill;
            pixels[i]=(byte)((162*fill+251*border)/edge);
            pixels[i+1]=(byte)((44*fill+235*border)/edge);
            pixels[i+2]=(byte)((25*fill+201*border)/edge);
            pixels[i+3]=(byte)edge;
        }
        atlas.Sprites.Add(AirwaySprite,rect);
    }
}
