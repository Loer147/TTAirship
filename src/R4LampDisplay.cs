using MelonLoader;
using UnityEngine;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal sealed class R4LampDisplay
{
    internal enum Lens { Grey, Yellow, Red }

    internal sealed class Finishes
    {
        readonly Action<UObject> own;
        readonly Texture2D?[] paints=new Texture2D?[3];
        Material? lit;

        internal Finishes(Action<UObject> own)=>this.own=own;

        internal Material Lit
        {
            get
            {
                if(lit!=null)return lit;
                var shader=Shader.Find("Unlit/Texture");
                if(shader==null)throw new InvalidOperationException("Warning lamp shader is unavailable.");
                lit=new Material(shader){name="R4 illuminated warning glass",hideFlags=HideFlags.DontUnloadUnusedAsset};
                own(lit);
                return lit;
            }
        }

        internal Texture2D Paint(Lens lens)
        {
            var paint=paints[(int)lens];
            if(paint!=null)return paint;
            var (name,color)=lens switch {
                Lens.Yellow=>("R4 amber warning",new Color(1f,.63f,.018f)),
                Lens.Red=>("R4 red warning",new Color(1f,.022f,.008f)),
                _=>("R4 neutral warning",new Color(1f,1f,1f))
            };
            paint=new Texture2D(1,1,TextureFormat.RGBA32,false,true);
            try{
                paint.name=name;
                paint.hideFlags=HideFlags.DontUnloadUnusedAsset;
                paint.SetPixel(0,0,color);
                paint.Apply(false,true);
            }catch{UObject.Destroy(paint);throw;}
            own(paint);
            paints[(int)lens]=paint;
            return paint;
        }
    }

    readonly Renderer renderer;
    Material? grey;
    readonly Finishes finishes;
    readonly bool useTexturedGrey;
    MaterialPropertyBlock? block;
    Material? appliedMaterial;
    Texture2D? appliedPaint;
    Lens? shown;
    float stage=-1, since, nextCheck;
    readonly float[] retryAfter=new float[3];
    internal readonly string Input;

    internal R4LampDisplay(Renderer renderer,string input,Finishes finishes,bool useTexturedGrey=false)
    {
        this.renderer=renderer;
        this.finishes=finishes;
        Input=input;
        this.useTexturedGrey=useTexturedGrey;
    }

    internal void Update(float value,float now)
    {
        if(value!=stage){stage=value;since=now;}
        var next=Show(stage,now-since);
        int phase=(int)next;
        if(now<retryAfter[phase] || (shown==next && now<nextCheck))return;
        try{
            nextCheck=now+2f;
            bool needsPaint=next!=Lens.Grey || !useTexturedGrey;
            if(shown==next && appliedMaterial!=null && (!needsPaint || appliedPaint!=null))return;
            if(renderer==null)throw new InvalidOperationException("Warning lamp renderer is unavailable.");
            if(grey is null){
                var original=renderer.sharedMaterial;
                if(original==null)throw new InvalidOperationException("Warning lamp lens material is unavailable.");
                // The original ship-owned lens is detached while the warning is lit.
                original.hideFlags|=HideFlags.DontUnloadUnusedAsset;
                grey=original;
            }
            var material=next==Lens.Grey ? grey : finishes.Lit;
            if(material==null)throw new InvalidOperationException("Warning lamp lens material is unavailable.");
            var paint=needsPaint ? finishes.Paint(next) : null;
            block??=new MaterialPropertyBlock();
            block.Clear();
            if(needsPaint){
                if(paint==null)throw new InvalidOperationException("Warning lamp texture is unavailable.");
                block.SetTexture("_MainTex",paint);
                if(next==Lens.Grey)block.SetColor("_Color",new Color(.47f,.47f,.47f));
            }
            renderer.sharedMaterial=material;
            renderer.SetPropertyBlock(block);
            appliedMaterial=material;
            appliedPaint=paint;
            shown=next;
            retryAfter[phase]=0f;
        }catch(Exception ex){
            if(retryAfter.All(deadline=>deadline==0f))MelonLogger.Warning($"Airship warning lamp {Input} will retry: {ex.Message}");
            // A failed dark phase must not suppress the next red flash.
            retryAfter[phase]=now+2f;
            shown=null;
        }
    }

    // Stage 3 starts lit. Continuing to sample the phase makes it flash even
    // when the pressure value and all mechanical parts are stationary.
    internal static Lens Show(float stage,float secondsSinceChange) => stage switch
    {
        1 => Lens.Yellow,
        2 => Lens.Red,
        3 when secondsSinceChange % 1f < .5f => Lens.Red,
        _ => Lens.Grey
    };

}
