using UnityEngine;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal sealed class R4LampDisplay
{
    internal enum Lens { Grey, Yellow, Red }

    internal sealed class Finishes
    {
        internal readonly Material Lit;
        internal readonly Texture2D Yellow,Red;

        internal Finishes(Action<UObject> own)
        {
            Lit=new Material(Shader.Find("Unlit/Texture")){name="R4 illuminated warning glass"};
            own(Lit);
            Texture2D Signal(string name,Color linear)
            {
                var texture=new Texture2D(1,1,TextureFormat.RGBA32,false,true){name=name};
                own(texture);
                texture.SetPixel(0,0,linear);texture.Apply(false,true);
                return texture;
            }
            Yellow=Signal("R4 amber warning",new Color(1f,.63f,.018f));
            Red=Signal("R4 red warning",new Color(1f,.022f,.008f));
        }
    }

    readonly Renderer renderer;
    readonly Material grey;
    readonly Finishes finishes;
    readonly bool useTexturedGrey;
    readonly MaterialPropertyBlock block=new();
    Lens? shown;
    float stage=-1, since;
    internal readonly string Input;

    internal R4LampDisplay(Renderer renderer,string input,Finishes finishes,bool useTexturedGrey=false)
    {
        this.renderer=renderer;
        this.finishes=finishes;
        Input=input;
        grey=renderer.sharedMaterial;
        this.useTexturedGrey=useTexturedGrey;
    }

    internal void Update(float value,float now)
    {
        if(value!=stage){stage=value;since=now;}
        var next=Show(stage,now-since);
        if(shown==next)return;
        // The opaque unlit pass samples only _MainTex in the installed game.
        // The dark phase restores the original opaque, light-receiving lens.
        renderer.sharedMaterial=next==Lens.Grey ? grey : finishes.Lit;
        block.Clear();
        if(next!=Lens.Grey)block.SetTexture("_MainTex",next==Lens.Yellow ? finishes.Yellow : finishes.Red);
        else if(!useTexturedGrey){
            block.SetTexture("_MainTex",Texture2D.whiteTexture);
            block.SetColor("_Color",new Color(.47f,.47f,.47f));
        }
        renderer.SetPropertyBlock(block);
        shown=next;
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
