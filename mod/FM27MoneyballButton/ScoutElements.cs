using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;
internal sealed partial class ScoutPage
{
    internal static TextElement BodyFont, SubtitleFont;

    private static void Font(VisualElement label,TextElement sample)
    {
        // FM applies Text Scaling to its font assets. Share the live asset
        // so Unity applies the game's scale once, including in match views
        // where the career navigation samples may be absent.
        var font=sample?.resolvedStyle.unityFontDefinition;
        if(font?.fontAsset==null)
        {
            var primary=FM.UI.FontManager.Instance?.PrimaryFont;
            if(primary!=null)font=FontDefinition.FromSDFFont(primary);
        }
        // FontDefinition's Unity equality operator requires two native objects.
        if(font is not null)label.style.unityFontDefinition=new StyleFontDefinition(font);
    }

    private readonly System.Collections.Generic.List<(SI.UI.Image image,Label fallback)> _images=new();
    private float _nextImageCheck;

    internal void CheckImages()
    {
        if(_images.Count==0||Time.unscaledTime<_nextImageCheck)return;
        _nextImageCheck=Time.unscaledTime+.2f;
        for(int i=_images.Count-1;i>=0;i--)
        {
            var (image,label)=_images[i];
            if(image.panel==null){_images.RemoveAt(i);continue;}
            // Unity's white placeholder is only a few pixels across.
            if(image.sprite==null&&(image.image==null||image.image.width<=4))continue;
            image.style.opacity=1;
            if(label!=null)label.style.display=DisplayStyle.None;
            _images.RemoveAt(i);
        }
    }

    private void Picture(VisualElement host,string id,float size,Label fallback=null)
    {
        var image=new SI.UI.Image{pickingMode=PickingMode.Ignore,scaleMode=ScaleMode.ScaleToFit};
        image.style.width=image.style.height=size;
        image.style.flexShrink=0;
        image.style.marginRight=fallback==null?5:0;
        image.style.opacity=0;
        if(fallback!=null)Cover(image);
        host.Add(image);
        if(id=="")return;
        image.SetImage(id,null);
        _images.Add((image,fallback));
        image.RegisterCallback((EventCallback<DetachFromPanelEvent>)(_=>image.ClearImage()));
    }

    private void Portrait(VisualElement host,JsonElement row,float size)
    {
        string id=row.Str("img_id");
        var words=row.Str("name").Split(' ',StringSplitOptions.RemoveEmptyEntries);
        string initials=words.Length==0?"?":words[0][..1]+(words.Length>1?words[^1][..1]:"");
        var frame=Row(host,size);
        frame.style.width=size;
        frame.style.marginRight=5;
        frame.pickingMode=PickingMode.Ignore;
        var label=Text(frame,initials.ToUpperInvariant(),size*.42f,White,size);
        Font(label,_navSample);
        label.style.height=size;
        label.style.marginLeft=label.style.marginRight=0;
        label.style.flexShrink=0;
        label.style.unityTextAlign=TextAnchor.MiddleCenter;
        label.style.backgroundColor=new StyleColor(Light?Surface:new Color(.19f,.17f,.28f));
        Border(label,1,Line,size/2);
        if(row.Str("newgen")!="True"&&int.TryParse(id,out _))Picture(frame,"person_"+id,size,label);
    }
    private static string Badge(JsonElement row)=>row.Str("club_img_id") is string id&&id.Length>0?"club_"+id:"";

    private static VisualElement Space(VisualElement parent)
    {
        var v=new VisualElement{pickingMode=PickingMode.Ignore};
        Grow(v);parent.Add(v);return v;
    }

    private static void Rule(VisualElement row)
    {
        var v=new VisualElement();
        v.style.width=1;v.style.height=22;
        v.style.marginLeft=v.style.marginRight=8;
        v.style.backgroundColor=new StyleColor(Line);
        row.Add(v);
    }

    private static Button Tab(VisualElement row,string label,Action click,bool selected)
    {
        var b=Button(label,click,false,30,true);
        Font(b,SubtitleFont??_navSample);
        b.style.color=b.style.borderBottomColor=new StyleColor(selected?Accent:White);
        b.style.borderBottomWidth=selected?2:0;
        b.style.marginRight=10;
        b.style.fontSize=16;
        row.Add(b);return b;
    }

    private static Color Rating(float? score)=>score switch
    {
        >=90 => new(.12f,.87f,.54f), >=75 => new(.32f,.88f,.27f),
        >=60 => new(.20f,.65f,.48f), >=40 => new(.97f,.76f,.25f),
        >=20 => new(1,.51f,.24f), null => Surface, _=>new(.94f,.32f,.36f)
    };

    private static Button Primary(VisualElement host,string text,Action action)
    {
        var button=Add(host,text,action,true);
        var color=Light?Active:new Color(.73f,.015f,.53f);
        button.style.backgroundColor=new StyleColor(color);
        Border(button,1,new Color(.82f,.08f,.61f),3);
        button.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>button.style.backgroundColor=new StyleColor(color)));
        return button;
    }
    internal static void ProfileScore(Button tab,float? score)
    {
        tab.text="";
        tab.Clear();
        tab.style.flexDirection=FlexDirection.Row;
        tab.style.alignItems=Align.Center;
        Text(tab,"Moneyball",14,Color.white,89).style.flexShrink=0;
        var badge=GradeBadge(tab,score);
        badge.style.flexShrink=0;
        badge.style.width=42;
        badge.style.height=18;
    }
    private static Label GradeBadge(VisualElement host,float? score,bool rating=false)
    {
        var c=Rating(rating?score*40-210:score);
        var label=Text(host,score?.ToString(rating?"0.00":"0.#")??"—",14,score==null?Muted:new Color(.057f,.061f,.078f),48);
        label.style.height=20;
        label.style.unityTextAlign=TextAnchor.MiddleCenter;
        label.style.backgroundColor=new StyleColor(c);
        Border(label,0,Clear,3);
        return label;
    }

    private void FilterChips(VisualElement host)
    {
        var filters=_data.Items("facets").Select(x=>x.ToString()).Where(k=>State.List(k).Count>0).ToArray();
        var bounds=State.Read("bounds",new System.Collections.Generic.Dictionary<string,double?[]>());
        if(filters.Length==0&&bounds.Count==0&&!State.On("include")&&!State.On("exclude")&&!State.On("roster"))return;
        var r=Row(host,0,true);
        r.style.marginBottom=5;
        void Clear(string key){Opt.Remove(key);ResultsChanged();}
        if(State.On("exclude"))Add(r,"Exclude my squad   ×",()=>Clear("exclude"));
        if(State.On("roster"))Add(r,"Squad profiles   ×",()=>Clear("roster"));
        foreach(var k in filters)
        {
            var names=State.List(k);
            var b=Add(r,(names.Count==1?names[0]:MetricName(k)+" ("+names.Count+")")+"   ×",()=>Clear(k));
            b.style.maxWidth=235;
        }
        foreach(var pair in bounds)
        {
            var limits=pair.Value;
            string Format(double? n)=>pair.Key is "value" or "wage" or "release_clause"?
                Tick((float)n.Value,pair.Key=="wage"?"wage":"value"):n?.ToString("#,##0.##");
            var label=limits[0]==null?"≤ "+Format(limits[1]):limits[1]==null?"≥ "+Format(limits[0]):Format(limits[0])+" – "+Format(limits[1]);
            if(State.Read("ranges",new System.Collections.Generic.Dictionary<string,string>()).GetValueOrDefault(pair.Key)=="Is Not Between")
                label="outside "+label;
            Add(r,MetricName(pair.Key)+" "+label+"   ×",()=>{
                ResetOperator(pair.Key);bounds.Remove(pair.Key);Opt["bounds"]=bounds;ResultsChanged();
            });
        }
        if(State.On("include"))Add(r,"Include my squad   ×",()=>Clear("include"));
    }
}
