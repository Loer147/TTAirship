using UnityEngine;
using UnityEngine.Rendering;

namespace TTAirship;

internal sealed partial class R4Navigation
{
    const int FontPixels=48;
    readonly record struct PrintedLine(string Text,Vector3 Center,float Height,float Width,Rect? Clip=null,DrawPoint? Point=null);
    readonly List<PrintedLine> printLabels=new();
    // The native font holds this callback. It owns no references to the ship.
    sealed class FontAtlasChange { internal bool Dirty; internal void Changed()=>Dirty=true; }
    readonly FontAtlasChange fontAtlas=new();
    Font? typeface;
    Material? typeInk;
    Mesh? lettering;
    MeshRenderer? letteringRenderer;
    readonly R4Presentation chartTextDisplay=new("艇载地图文字");
    bool chartTextPending;
    readonly Dictionary<char,CharacterInfo> glyphs=new();
    readonly HashSet<char> requestedGlyphs=new();
    readonly SymbolBatch textBatch=new();
    int chartFontVersion;

    void EnsureChartTextLayer()
    {
        if(typeInk==null)typeInk=Ink("地图地名",new Color(.105f,.095f,.075f),3001);
        if(lettering==null){
            lettering=new Mesh{name="航图文字与倍率"};
            own(lettering);
            lettering.MarkDynamic();
        }
        if(letteringRenderer==null){
            var layer=Child(chartControls,"航图文字与倍率");
            layer.gameObject.AddComponent<MeshFilter>().sharedMesh=lettering;
            letteringRenderer=layer.gameObject.AddComponent<MeshRenderer>();
            letteringRenderer.sharedMaterial=typeInk;
            letteringRenderer.shadowCastingMode=ShadowCastingMode.Off;
            letteringRenderer.receiveShadows=true;
        }
    }

    void EnsureChartFont()
    {
        if(typeface!=null)return;
        typeface=L10n.InterfaceFont(FontPixels);
        if(typeface==null)throw new InvalidOperationException("航图字体未加载");
        own(typeface);
        typeface.textureRebuildCallback=(Action)fontAtlas.Changed;
        requestedGlyphs.Clear();
        glyphs.Clear();
        fontAtlas.Dirty=true;
    }

    void PaintChartText()
    {
        if(!chartTextDisplay.Ready){
            chartTextPending=true;
            return;
        }
        try {
            EnsureChartTextLayer();
            EnsureChartFont();
            // A new glyph can repack the atlas. Request the entire sheet before
            // reading even the first UV, including the zoom legend and fallback.
            bool refresh=fontAtlas.Dirty | requestedGlyphs.Add('□');
            foreach(var line in printLabels)foreach(char c in line.Text)refresh|=requestedGlyphs.Add(c);
            foreach(char c in "0123456789 米其他地区Other regionm")refresh|=requestedGlyphs.Add(c);
            if(selectedPoint!=null)foreach(char c in selectedPoint.Label)refresh|=requestedGlyphs.Add(c);
            if(refresh){
                typeface!.RequestCharactersInTexture(new string(requestedGlyphs.ToArray()),FontPixels,FontStyle.Normal);
                glyphs.Clear();
                foreach(char c in requestedGlyphs)
                    if(typeface.GetCharacterInfo(c,out var glyph,FontPixels,FontStyle.Normal))glyphs.Add(c,glyph);
                fontAtlas.Dirty=false;
                chartFontVersion++;
            }
            textBatch.Clear();
            pins.RemoveAll(pin=>pin.IsLabel && pin.Point?.Airway!=null);
            foreach(var line in printLabels){
                if(SamePrintedPlace(line.Point,mutedSelectionName))continue;
                var ink=AddLine(textBatch,line,glyphs);
                if(line.Point?.Airway!=null && ink is {} b){
                    pins.Add(new Pin((b.xMin+b.width/2-ScreenX)/ScreenWidth+.5f,(b.yMin+b.height/2)/ScreenHeight+.5f,
                        b.width/(2*ScreenWidth),b.height/(2*ScreenHeight),line.Text,1,line.Point,true));
                }
            }
            var fontMaterial=typeface!.material;
            if(fontMaterial==null)throw new InvalidOperationException("航图字体材质未加载");
            fontMaterial.hideFlags|=HideFlags.DontUnloadUnusedAsset;
            var atlas=fontMaterial.mainTexture;
            if(atlas==null)throw new InvalidOperationException("航图字体纹理未加载");
            atlas.hideFlags|=HideFlags.DontUnloadUnusedAsset;
            typeInk!.mainTexture=atlas;
            textBatch.Apply(lettering!);
            chartTextPending=false;
            if(letteringRenderer!=null && !letteringRenderer.enabled)letteringRenderer.enabled=true;
        } catch(Exception ex) {
            chartTextPending=true;
            if(typeface!=null){
                UnityEngine.Object.Destroy(typeface);
                typeface=null;
            }
            requestedGlyphs.Clear();
            glyphs.Clear();
            fontAtlas.Dirty=true;
            if(letteringRenderer!=null)letteringRenderer.enabled=false;
            if(selectionLayer!=null && selectionLayer.gameObject.activeSelf)selectionLayer.gameObject.SetActive(false);
            chartTextDisplay.Failed(ex);
        }
    }

    static Rect? AddLine(SymbolBatch batch,PrintedLine line,Dictionary<char,CharacterInfo> glyphs)
    {
        int pen=0;
        float left=float.PositiveInfinity,right=float.NegativeInfinity,top=float.NegativeInfinity,bottom=float.PositiveInfinity;
        foreach(char c in line.Text){
            if(!glyphs.TryGetValue(c,out var glyph) && !glyphs.TryGetValue('□',out glyph))continue;
            int x0=pen+glyph.minX,x1=pen+glyph.maxX,y0=glyph.minY,y1=glyph.maxY;
            pen+=glyph.advance;
            if(x0==x1 || y0==y1)continue;
            left=Math.Min(left,x0);right=Math.Max(right,x1);bottom=Math.Min(bottom,y0);top=Math.Max(top,y1);
        }
        if(right<=left || top<=bottom)return null;
        float scale=ScreenWidth/1024*Math.Min(line.Height/FontPixels,
            Math.Min(line.Width/(right-left),line.Height/(top-bottom)));
        float cx=(left+right)*.5f,cy=(bottom+top)*.5f;
        pen=0;
        foreach(char c in line.Text){
            if(!glyphs.TryGetValue(c,out var glyph) && !glyphs.TryGetValue('□',out glyph))continue;
            float x0=line.Center.x+(pen+glyph.minX-cx)*scale,x1=line.Center.x+(pen+glyph.maxX-cx)*scale;
            float y0=line.Center.y+(glyph.minY-cy)*scale,y1=line.Center.y+(glyph.maxY-cy)*scale;
            pen+=glyph.advance;
            if(x1<=x0 || y1<=y0)continue;
            float l=x0,r=x1,b=y0,t=y1;
            if(line.Clip is Rect clip){
                l=Math.Max(l,clip.xMin);r=Math.Min(r,clip.xMax);b=Math.Max(b,clip.yMin);t=Math.Min(t,clip.yMax);
                if(r<=l || t<=b)continue;
            }
            var bl=glyph.uvBottomLeft;var br=glyph.uvBottomRight;var tl=glyph.uvTopLeft;var tr=glyph.uvTopRight;
            var i=batch.positions.Count;
            Vertex(l,b);Vertex(r,b);Vertex(r,t);Vertex(l,t);
            batch.triangles.Add(i);batch.triangles.Add(i+2);batch.triangles.Add(i+1);
            batch.triangles.Add(i);batch.triangles.Add(i+3);batch.triangles.Add(i+2);
            void Vertex(float x,float y){
                float u=(x-x0)/(x1-x0),v=(y-y0)/(y1-y0);
                var uv=new Vector2((1-v)*(bl.x+u*(br.x-bl.x))+v*(tl.x+u*(tr.x-tl.x)),
                    (1-v)*(bl.y+u*(br.y-bl.y))+v*(tl.y+u*(tr.y-tl.y)));
                batch.positions.Add(new Vector3(x,y,line.Center.z));batch.uv.Add(uv);
            }
        }
        // Airway names always fit inside the sheet; use their typeset extent for picking.
        float w=(right-left)*scale,h=(top-bottom)*scale;
        return new Rect(line.Center.x-w/2,line.Center.y-h/2,w,h);
    }
}
