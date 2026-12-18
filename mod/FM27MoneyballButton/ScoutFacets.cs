using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage
{
    private IEnumerable<string> Choices(string key)
    {
        var leagues=State.List("league");
        if(key=="club"&&leagues.Count>0)
            return leagues.SelectMany(name=>_data.Field("clubsByLeague").Items(name))
                .Select(item=>item.ToString()).Distinct().OrderBy(name=>name);
        return _data.Field("choices").Items(key).Select(item=>item.ToString());
    }

    private void SetFacet(string key,List<string> values)
    {
        if(values.Count==0)Opt.Remove(key);
        else Opt[key]=values;
        if(key=="league"&&values.Count>0&&State.List("club").Count>0)
            State.RestrictClubs(Choices("club"));
        Show(_data);
    }

    // Keep the draft local to the chooser. Escape and Cancel leave the form intact.
    private void ChooseFacet(string key)
    {
        Dismiss();
        var selected=State.List(key).ToList();
        var info=_data.Field("leagueInfo");
        var options=Choices(key).Select(name=>(name,detail:key=="league"?info.Str(name):"")).ToArray();
        _popup=new VisualElement();
        Cover(_popup);
        _popup.style.backgroundColor=new StyleColor(new Color(0,0,0,.65f));
        _popup.style.justifyContent=Justify.Center;
        _popup.style.alignItems=Align.Center;
        _page.Add(_popup);
        var dialog=new VisualElement();
        dialog.style.width=Math.Min(870,_page.worldBound.width-24);
        dialog.style.height=Math.Min(565,_page.worldBound.height-30);
        dialog.style.backgroundColor=new StyleColor(Surface);
        dialog.style.paddingLeft=dialog.style.paddingRight=13;
        dialog.style.paddingTop=dialog.style.paddingBottom=7;
        Border(dialog,1,Line,7);
        _popup.Add(dialog);
        var top=Row(dialog,46);
        Text(top,MetricName(key),18,White,166);
        var search=Input(top,"",332,key=="league"?"Search by league or country":"Type to search");
        var count=Text(top,"",14,Muted);
        count.style.unityTextAlign=TextAnchor.MiddleRight;
        var body=Row(dialog,0);Grow(body);body.style.minHeight=0;
        var left=Box(body,2.35f);
        var right=Box(body);
        var heading=Row(left,30);
        Text(heading,key=="league"?State.Get("leagueGroup","All leagues"):"Available",15,Accent);
        if(key=="league")Text(heading,"Country and division",14,Muted,194);
        Text(heading,"Players",14,Muted,64);
        var list=Scroll(left);
        var title=Text(Row(right,30),"",15,Accent);
        var chosen=Scroll(right);
        var footer=Row(dialog,47);
        const int size=30;
        int index=0;
        var matches=options;
        Button prev=null,next=null;
        Label page=null;
        prev=Add(footer,"‹ Previous",()=>Move(-1));
        page=Text(footer,"",14,Muted,102);
        page.style.unityTextAlign=TextAnchor.MiddleCenter;
        next=Add(footer,"Next ›",()=>Move(1));
        Space(footer);
        Add(footer,"Clear selection",()=>{selected.Clear();Render();});
        Add(footer,"Cancel",Dismiss);
        Primary(footer,"Done",()=>SetFacet(key,selected));
        void Move(int offset){index+=offset;Render();}
        void Toggle(string name)
        {
            if(!selected.Remove(name))selected.Add(name);
            Render(true);
        }
        void Render(bool keep=false)
        {
            var offset=keep?list.scrollOffset:Vector2.zero;
            list.Clear();chosen.Clear();
            int pages=Math.Max(1,(matches.Length+size-1)/size);
            index=Math.Clamp(index,0,pages-1);
            prev.SetEnabled(index>0);next.SetEnabled(index+1<pages);
            count.text=$"{matches.Length:N0} of {options.Length:N0}";
            page.text=$"{index+1} / {pages}";
            title.text=$"Selected   ·   {selected.Count}";
            if(selected.Count==0)Text(Row(chosen,32),"Any",15,Muted);
            foreach(string name in selected)
            {
                var remove=Button("",()=>Toggle(name),false,31,true);
                remove.style.flexDirection=FlexDirection.Row;
                remove.style.alignItems=Align.Center;
                remove.tooltip=name;
                Text(remove,name,14,White);Text(remove,"×",17,Accent,18);
                chosen.Add(remove);
            }
            foreach(var (name,detail) in matches.Skip(index*size).Take(size))
            {
                bool on=selected.Contains(name);
                var button=Button("",()=>Toggle(name),false,32,true);
                button.style.flexDirection=FlexDirection.Row;
                button.style.alignItems=Align.Center;
                button.tooltip=detail==""?name:name+"   ·   "+detail;
                CheckMark(button,on);
                Text(button,name,15,on?Accent:White).style.marginLeft=10;
                if(key=="league")Text(button,detail,14,Muted,188);
                Text(button,(_data.Field("facetCounts").Num(name)??0).ToString("N0"),14,Muted,55);
                list.Add(button);
            }
            if(matches.Length==0)Text(Row(list,38),"No matches",15,Muted);
            list.scrollOffset=offset;
        }
        void Find()
        {
            var terms=(search.text??"").Split(' ',StringSplitOptions.RemoveEmptyEntries);
            matches=terms.Length==0?options:options.Where(item=>terms.All(term=>
                CultureInfo.InvariantCulture.CompareInfo.IndexOf(item.name+" "+item.detail,term,
                    CompareOptions.IgnoreCase|CompareOptions.IgnoreNonSpace)>=0)).ToArray();
            index=0;
            Render();
        }
        WatchPicker(search,Find);
        search.RegisterCallback((EventCallback<KeyDownEvent>)(e=>{
            if(e.keyCode is not (KeyCode.Return or KeyCode.KeypadEnter))return;
            e.StopPropagation();
            _afterInput=()=>{
                if(search.panel==null)return;
                Find();
                if(matches.Length==1&&!selected.Contains(matches[0].name))Toggle(matches[0].name);
            };
        }),TrickleDown.TrickleDown);
        Render();
        search.Focus();
    }
}
