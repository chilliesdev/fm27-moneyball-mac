using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage
{
    // Unity's tooltip property is not drawn by all runtime panels. Keep one
    // non-interactive card above the page, outside clipped tables and charts.
    private VisualElement _hintSource, _hintCard;
    private string _hintTitle, _hintText, _lastScreen;
    private float _hintDue;
    private readonly System.Collections.Generic.List<(VisualElement item,float start)> _fades=new();

    private void FadeIn(VisualElement item)
    {
        item.style.opacity=0;
        _fades.Add((item,Time.unscaledTime));
    }

    private void HideHint()
    {
        _hintSource=null;
        _hintCard?.RemoveFromHierarchy();
        _hintCard=null;
    }

    private void Hint(VisualElement item,string title,string text)
    {
        item.pickingMode=PickingMode.Position;
        item.tooltip="";
        item.RegisterCallback((EventCallback<MouseEnterEvent>)(_=>{
            HideHint();
            _hintSource=item;
            _hintTitle=title;
            _hintText=text;
            _hintDue=Time.unscaledTime+.32f;
        }));
        item.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>{
            if(_hintSource==item)HideHint();
        }));
    }

    private void MetricHint(VisualElement item,string key,bool inverted=false,string extra="")
    {
        var text=_data.Field("tips").Str(key);
        if(text=="")return;
        if(key.EndsWith("_p90") && !key.StartsWith("adj_") && !key.StartsWith("padj_") && !key.StartsWith("proj_"))
            text+="\nPer 90 = total × 90 ÷ minutes played.";
        if(_data.Field("labels").Str(key)!="")
        {
            bool lower=_data.Items("lower").Any(k=>k.ToString()==key)^inverted;
            text=text.Replace(" (lower is better)","")+(lower?"\nLower values score higher.":"\nHigher values score higher.");
        }
        Hint(item,_data.Field("labels").Str(key,key=="positionRank"?"Position rank":MetricName(key)),text+extra);
    }

    private void PollEffects()
    {
        float now=Time.unscaledTime;
        for(int i=_fades.Count-1;i>=0;i--)
        {
            var (item,start)=_fades[i];
            float t=Math.Clamp((now-start)/.14f,0,1);
            item.style.opacity=1-(1-t)*(1-t);
            if(t>=1 || item.panel==null)_fades.RemoveAt(i);
        }
        if(_hintSource==null || now<_hintDue)return;
        if(_hintSource.panel==null){HideHint();return;}
        if(_hintCard!=null)return;
        var area=_page.worldBound;
        var source=_hintSource.worldBound;
        float width=Math.Min(340,area.width-16);
        var card=_hintCard=new VisualElement{pickingMode=PickingMode.Ignore};
        var s=card.style;
        s.position=Position.Absolute;
        s.width=width;
        s.left=Math.Clamp(source.xMin-area.xMin,8,area.width-width-8);
        s.paddingLeft=s.paddingRight=10;
        s.paddingTop=s.paddingBottom=8;
        s.backgroundColor=new StyleColor(Light?Panel:new Color(.12f,.14f,.18f));
        Border(card,1,Line,4);
        void LineOfText(string value,float size,Color color)
        {
            var line=new Label(value){pickingMode=PickingMode.Ignore,enableRichText=false};
            Font(line,BodyFont);
            line.style.whiteSpace=WhiteSpace.Normal;
            line.style.fontSize=size;
            line.style.color=new StyleColor(color);
            card.Add(line);
        }
        LineOfText(_hintTitle,15,Light?Accent:Bright);
        LineOfText(_hintText,14,White);
        // Anchor from the nearest edge of the label. Let Unity measure the
        // wrapped text, including long formulas and scaled fonts.
        if(source.center.y<area.center.y)s.top=source.yMax-area.yMin+5;
        else s.bottom=area.yMax-source.yMin+5;
        _page.Add(card);
        FadeIn(card);
    }
}
