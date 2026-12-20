using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage
{
    private IEnumerable<string> Facets=>_data.Items("facets").Select(item=>item.ToString());
    private Dictionary<string,double?[]> Limits=>State.Read("bounds",new Dictionary<string,double?[]>());
    private int FilterCount=>Facets.Sum(key=>State.List(key).Count)+Limits.Count+(Opt.ContainsKey("leagueGroup")?1:0)+(Opt.ContainsKey("gender")?1:0)+(State.On("include")||State.On("exclude")?1:0);

    private readonly List<(TextField field,Label ghost)> _inputs=new();
    private readonly List<TextField> _currencyFields=new();
    private Action _afterInput,_pickerRender;
    private TextField _picker;
    private VisualElement _suggestions;
    private int _suggestionIndex=-1;
    private readonly List<(Button button,string id,bool roster)> _matches=new();
    private float _searchDue,_pickerDue;
    private string _draft="",_pickerText="";
    private bool _searchPending;
    private void WatchPicker(TextField field,Action render)
    {
        _picker=field;_pickerText=field.text;_pickerRender=render;_pickerDue=0;
    }
    private void HideSuggestions()
    {
        _suggestions?.RemoveFromHierarchy();_suggestions=null;_suggestionIndex=-1;_matches.Clear();
    }
    internal void PollInput()
    {
        PollEffects();
        var deferred=_afterInput;_afterInput=null;
        if(deferred!=null){deferred();return;}
        if(!_typing)return;
        foreach(var field in _currencyFields)
        {
            var raw=field.text;
            if(string.IsNullOrEmpty(raw)||raw.Any(c=>c!='£'&&c!=','&&!char.IsDigit(c))||
               !ScoutState.TryLimit(raw,out var amount))continue;
            var formatted=ScoutState.LimitLabel("value",amount);
            if(raw==formatted)continue;
            int caret=Math.Clamp(field.cursorIndex+formatted.Length-raw.Length,0,formatted.Length);
            field.SetValueWithoutNotify(formatted);
            field.SelectRange(caret,caret);
        }
        for(int i=_inputs.Count-1;i>=0;i--)
        {
            var (field,ghost)=_inputs[i];
            if(field.panel==null){_inputs.RemoveAt(i);continue;}
            bool show=string.IsNullOrEmpty(field.text);
            if((ghost.style.display.value==DisplayStyle.Flex)!=show)
                ghost.style.display=show?DisplayStyle.Flex:DisplayStyle.None;
        }
        if(_metricSearch?.panel!=null&&_metricQuery!=_metricSearch.text.Trim())
        {
            _metricQuery=_metricSearch.text.Trim();_filterMetrics?.Invoke();
        }
        if(_picker?.panel!=null)
        {
            if(_pickerText!=_picker.text){_pickerText=_picker.text;_pickerDue=Time.unscaledTime+.14f;}
            if(_pickerDue>0&&Time.unscaledTime>=_pickerDue){_pickerDue=0;_pickerRender();}
            return;
        }
        if(_search?.panel==null||_popup!=null||_search.text==_draft)return;
        _draft=_search.text;
        HideSuggestions();
        _searchPending=_draft.Trim().Length>=2;
        _searchDue=Time.unscaledTime+.16f;
    }
    internal string TakeSearch()
    {
        if(!_typing||!_searchPending||_popup!=null||Time.unscaledTime<_searchDue)return null;
        _searchPending=false;
        return _draft.Trim();
    }
    internal void Suggestions(JsonElement data)
    {
        if(!_typing || _popup!=null || _search?.panel==null || _search.text.Trim()!=data.Str("query"))return;
        HideSuggestions();
        var menu=_suggestions=new VisualElement();
        var pos=_search.worldBound;
        menu.style.position=Position.Absolute;
        menu.style.top=pos.yMax-_page.worldBound.yMin+3;
        menu.style.width=375;
        menu.style.left=Math.Clamp(pos.xMin-_page.worldBound.xMin,0,Math.Max(0,_page.worldBound.width-380));
        menu.style.backgroundColor=new StyleColor(Surface);
        Border(menu,1,Line,6);
        _page.Add(menu);
        foreach(bool roster in new[]{false,true})
        {
          var items=data.Items(roster?"profiles":"suggestions");
          if(roster&&items.Any())Text(Row(menu,28),"Other profiles   ·   Outside search criteria",14,Muted);
          foreach(var item in items)
          {
            string id=item[0].GetString();
            var b=Button(item[1]+"   ·   "+item[2],()=>Open(id,roster?"":State.Group),false,32,true);
            b.style.unityTextAlign=TextAnchor.MiddleLeft;
            menu.Add(b);_matches.Add((b,id,roster));
          }
        }
        if(menu.childCount==0)Text(Row(menu,35),"No matching players",14,Muted);
        else Add(menu,"Show all results",SubmitSearch,true);
    }
    private void SubmitSearch()
    {
        if(_search?.panel==null)return;
        string query=_search.text.Trim();
        if(query!=State.Get("search"))Visit();
        Opt["search"]=query;
        if(State.Group=="Squad"&&query!="")State.Group="Search";
        ResultsChanged();
    }

    private void ResultsChanged()
    {
        State.Page=0;
        _lastTable=null;
        ClearZoom();
        Refresh();
    }
    private void ClearZoom()=>State.ClearZoom();
    private void ResetOperator(string key)
    {
        var ranges=State.Read("ranges",new Dictionary<string,string>());
        if(ranges.Remove(key))Opt["ranges"]=ranges;
    }
    private void ClearSearch(){State.ClearFilters(Facets);ResultsChanged();}

    private static readonly string[] LeagueGroups={"All leagues","Current league","Current nation","Playable leagues",
        "Europe · top 5","Top 5 · second divisions","Top 5 · divisions 1 + 2",
        "Europe · top divisions","Europe · second divisions","Europe","Outside Europe"};
    private void Population(VisualElement tools,Action changed,Func<bool> capture=null)
    {
        void Set(string key,string value,string reset)
        {
            if(capture!=null&&!capture())return;
            if(value==reset)Opt.Remove(key);else Opt[key]=value;
            Opt.Remove("league");
            if(State.List("club").Count>0)Opt["reconcileClubs"]=true;
            if(key=="gender"&&State.Get("leagueGroup")=="Current league")Opt.Remove("leagueGroup");
            changed();
        }
        var gender=State.Get("gender",_data.Str("managedGender"));
        Add(tools,gender+"  ⌄",()=>Pick("Gender",new[]{"Men","Women"},v=>{if(v!=gender)Set("gender",v,_data.Str("managedGender"));},selected:v=>v==gender));
        LeaguePicker(tools,State.Get("leagueGroup",LeagueGroups[0]),v=>Set("leagueGroup",v,LeagueGroups[0]));
    }

    private Button LeaguePicker(VisualElement tools,string leagues,Action<string> select)
    {
        if(leagues=="Top 5 leagues")leagues="Europe · top 5";
        var button=Add(tools,leagues+"  ⌄",()=>Pick("Leagues",LeagueGroups,v=>{
            if(v!=leagues)select(v);
        },v=>v=="Current league"&&_data.Str("homeLeague")!=""?v+"   ·   "+_data.Str("homeLeague"):v,
            v=>v==leagues));
        button.tooltip="Top 5 covers England, France, Germany, Italy and Spain";
        return button;
    }

    private void QuickFilters()
    {
        var choices=new[]{"900+ minutes","Under 21","25 or younger","Value up to £15M","Free agents","Expiring contracts","Web app defaults","Relax default caps","Clear filters"};
        Pick("Quick Filters",choices,key=>{
            if(key==choices[^1]){ClearSearch();return;}
            if(key==choices[6]||key==choices[7])
            {
                var limits=Limits;
                foreach(var k in new[]{"age","value","club_rep"}){limits.Remove(k);ResetOperator(k);}
                if(key==choices[6]){
                    limits["age"]=new double?[]{null,25};limits["value"]=new double?[]{null,15000000};
                    limits["club_rep"]=new double?[]{5500,null};limits["minutes"]=new double?[]{900,null};
                    ResetOperator("minutes");Opt["dynamic"]=true;Opt.Remove("exclude");Opt["include"]=true;
                }
                Opt["bounds"]=limits;ResultsChanged();return;
            }
            if(key==choices[4]||key==choices[5])
                Opt["status"]=new[]{key==choices[4]?"Free agent":"Expiring soon"}.ToList();
            else
            {
                var limits=Limits;
                ResetOperator(key==choices[0]?"minutes":key==choices[3]?"value":"age");
                if(key==choices[0])limits["minutes"]=new double?[]{900,null};
                else if(key==choices[3])limits["value"]=new double?[]{null,15000000};
                else limits["age"]=new double?[]{null,key==choices[1]?20:25};
                Opt["bounds"]=limits;
            }
            ResultsChanged();
        });
    }

    private void Toolbar(VisualElement host)
    {
        var tools=Row(host,0,true);
        if(!State.On("compact"))
        {
        tools.style.marginBottom=5;
        Population(tools,ResultsChanged);
        if(State.Group=="Shortlist")
        {
            Add(tools,State.Get("shortPosition","All positions")+"  ⌄",()=>Pick("Position",
                _data.Items("groups").Select(s=>s.ToString()).Prepend("All positions"),v=>{
                    if(v=="All positions")Opt.Remove("shortPosition");else Opt["shortPosition"]=v;
                    ResultsChanged();
                }));
            var order=new[]{"added","score","value","age","name"};
            string OrderLabel(string k)=>k=="added"?"Recently added":MetricName(k);
            Add(tools,OrderLabel(State.Get("sort","added"))+"  ⌄",()=>Pick("Shortlist order",order,k=>{
                Opt.Remove("then");Opt.Remove("ascending");Opt.Remove("sort");
                if(k!="added"){Opt["sort"]=k;Opt["ascending"]=k is "age" or "name";}
                ResultsChanged();
            },OrderLabel));
        }
        Space(tools);
        var search=_search=Input(tools,State.Get("search"),Compact?200:234,State.Group=="Shortlist"?"Player, club or note":"Player, club or nation");
        _draft=search.text;
        search.RegisterCallback((EventCallback<KeyDownEvent>)(e=>{
            if(_suggestions!=null&&e.keyCode==KeyCode.Escape)
            {e.StopPropagation();HideSuggestions();return;}
            if(_suggestions!=null&&_matches.Count>0&&e.keyCode is KeyCode.DownArrow or KeyCode.UpArrow)
            {
                e.StopPropagation();
                int step=e.keyCode==KeyCode.DownArrow?1:-1;
                _suggestionIndex=_suggestionIndex<0?(step==1?0:_matches.Count-1):(_suggestionIndex+step+_matches.Count)%_matches.Count;
                for(int i=0;i<_matches.Count;i++)
                    _matches[i].button.style.backgroundColor=new StyleColor(i==_suggestionIndex?Active:Clear);
                return;
            }
            if(e.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
            {
                e.StopPropagation();
                if(_suggestions!=null&&_suggestionIndex>=0&&_suggestionIndex<_matches.Count){
                    var match=_matches[_suggestionIndex];
                    _afterInput=()=>Open(match.id,match.roster?"":State.Group);
                }
                else _afterInput=SubmitSearch;
            }
        }),TrickleDown.TrickleDown);
        Add(tools,"Search",SubmitSearch);
        Add(tools,"Clear",ClearSearch);
        Add(tools,"Quick Filters  ⌄",QuickFilters);
        Primary(tools,FilterCount>0?$"Edit Search ({FilterCount})":"Edit Search",()=>Edit("Filters"));
        FilterChips(host);
        }
        else Add(tools,"Show filters",()=>{Opt.Remove("compact");Show(_data);});
        tools=Row(host,0,true);
        tools.style.marginBottom=5;
        var count=_data.Num("count")??0;
        if(_data.Str("leaguePending")!="True")
            Text(tools,count==1?"1   Player Found":$"{count:N0}   Players Found",16,White);
        if(State.List("club").Count>0||State.Get("search")!=""||State.List("league").Count>0)
            Add(tools,"Squad profiles",()=>{
                Visit();
                if(_data.Items("groups").Any(k=>k.ToString()==State.Group))Opt["rosterPosition"]=State.Group;
                State.Group="Search";
                foreach(var k in Facets.Where(k=>k!="club"&&k!="league"))Opt.Remove(k);
                foreach(var k in new[]{"bounds","ranges","include","exclude","sort","then","role","weights","competition"})Opt.Remove(k);
                Opt["roster"]=true;State.View="Rankings";ResultsChanged();
            },State.On("roster")).tooltip="See all players in the selected clubs or leagues, including those with no minutes";
        Tab(tools,"Table",()=>{if(State.View!="Rankings"){Visit();Navigate("Rankings");}},State.View=="Rankings");
        Tab(tools,"Scatter Graph",()=>{if(State.View!="Scatter"){Visit();Navigate("Scatter");}},State.View=="Scatter");
        Rule(tools);
        if(State.View is "Rankings" or "Scatter")
            Add(tools,(State.List("columns").Count>0?"Custom View":"Overview")+"  ⌄",()=>Edit("Views"));
        Add(tools,State.Get("role","Overall")+"  ⌄",()=>Edit("Scoring")).tooltip="Choose a role, scoring method or target league";
        TargetLeague(tools,ResultsChanged);
        if(State.View=="Rankings")
        {
            if(_data.Items("targets").Any())Add(tools,"Projected",()=>{Opt["sort"]=State.Get("sort")=="proj_league_score"?"score":"proj_league_score";
                Opt.Remove("then");Opt["ascending"]=false;_columnStart=0;ResultsChanged();},State.Get("sort")=="proj_league_score").tooltip="Sort by projected score in the target league";
            Switch(tools,"Multi-sort",_multiSort,()=>{_multiSort=!_multiSort;Show(_data);}).tooltip="Keep the current order and click another column to break ties";
            Add(tools,"Percentiles",()=>{Opt["percentiles"]=!State.On("percentiles");Refresh();},State.On("percentiles"))
                .tooltip="Show the score next to each available statistic";
        }


        if(State.View=="Scatter")Switch(tools,"Table below",State.On("split"),()=>{Opt["split"]=!State.On("split");Refresh();});
        var selected=State.List("compare");
        if(selected.Count==0)return;
        var shelf=Row(host,0,true);
        shelf.style.marginBottom=5;
        var first=selected.FirstOrDefault(id=>_data.Field("selection").Str(id)!="");
        Text(shelf,"Comparison",14,Muted,92);
        foreach(var id in selected)
        {
            var item=Add(shelf,_data.Field("selection").Str(id,"Unavailable player")+"   ×",()=>ToggleComparison(id));
            item.style.maxWidth=Compact?155:225;
            item.style.color=new StyleColor(Accent);
        }
        Space(shelf);
        Add(shelf,"Clear selection",()=>{State.Save("compare",null);State.Sync();Refresh();});
        if(first!=null)Add(shelf,selected.Count>1?"Compare players":"Add a player",()=>{
            Visit();State.Image=first;
            State.Position=_data.Items("rows").FirstOrDefault(p=>p.Str("img_id")==first).Str("group");
            Navigate("Compare");
        },true);
    }
    private int _columnStart;
    private List<string> VisibleColumns(VisualElement box,List<string> columns)
    {
        // Keep the player's identity and score visible even on a narrow panel.
        var optional=columns.Where(k=>k!="name" && k!="score").ToList();
        int max=Math.Max(1,(int)((_page.worldBound.width-480)/(State.On("percentiles")?119:99)));
        if(optional.Count<=max){_columnStart=0;return columns;}
        _columnStart=Math.Clamp(_columnStart,0,optional.Count-1);
        var visible=optional.Skip(_columnStart).Take(max).ToList();
        var line=Row(box,34);
        Text(line,$"Columns {_columnStart+1}–{_columnStart+visible.Count} of {optional.Count}",14,Muted);
        if(_columnStart>0)Add(line,"‹ Earlier columns",()=>{_columnStart=Math.Max(0,_columnStart-max);Show(_data);});
        if(_columnStart+max<optional.Count)Add(line,"More columns ›",()=>{_columnStart+=max;Show(_data);});
        return columns.Where(k=>k=="name"||k=="score"||visible.Contains(k)).ToList();
    }

    private void EmptyResults(VisualElement host)
    {
        var row=Row(host,68);
        if(FilterCount>0||State.Get("search")!="")
        {
            var limits=Limits;
            if(State.Get("competition")!=""&&limits.ContainsKey("minutes"))
            {
                Text(row,"No matches with this minutes filter.",16,White);
                Add(row,"Any minutes",()=>{limits.Remove("minutes");ResetOperator("minutes");Opt["bounds"]=limits;ResultsChanged();});
            }
            else Text(row,"No players match this search.",16,White);
            Add(row,"Edit Search",()=>Edit("Filters"));
            Add(row,"Clear",ClearSearch,true);
        }
        else if(State.Group=="Shortlist")
        {
            Text(row,"Select the star beside a player to add them to this shortlist.",16,Muted);
            Add(row,"Player Search",()=>Group("Search"),true);
        }
        else Text(row,_data.Str("provisional")=="True"?"Waiting for FM27 player data…":"No players available in this group.",16,Muted);
    }
}
