using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage
{
    private string MetricName(string key)=>key switch{
        "proj_league_score"=>"Projected","proj_league_delta"=>"Change","avg_rating"=>"Avg Rat",
        "status"=>"Player status","nation"=>"Nationality","name"=>"Player","group"=>"Position","positions"=>"Natural positions","score"=>"Moneyball",
        "height_cm"=>"Height (cm)","club_rep"=>"Club reputation","club_league_pos"=>"League position",
        "second_nations"=>"Other nationalities","foot"=>"Preferred foot","hg_nations"=>"Home-grown nations",
        "club_option_ext"=>"Club extension","value"=>"Transfer value","wage"=>"Weekly wage",
        "contract_end"=>"Contract expiry","contract"=>"Contract year","accomplished"=>"Other positions",
        _=>_data.Field("labels").Str(key,CultureInfo.InvariantCulture.TextInfo.ToTitleCase(key.Replace('_',' ')))};

    private TextField Input(VisualElement host,string value,float width,string hint="")
    {
        // The FM edit box owns keyboard focus and suppresses career
        // shortcuts until editing ends, including on panel detach.
        var editBox=new SI.Bindable.BindableTextEditBox{MaxLength=100,ClearTextOnFocusChange=false};
        editBox.style.width=width;
        editBox.style.height=34;
        editBox.style.flexShrink=0;
        var field=editBox.m_textField??new TextField();
        field.SetValueWithoutNotify(value);
        field.maxLength=100;
        field.style.width=width-7;
        field.style.marginLeft=field.style.marginRight=0;
        // Unity commits value on blur in a delayed FM edit box. Read the
        // editing buffer for type-ahead and keep the native focus handling.
        field.isDelayed=false;
        field.style.height=34;
        Font(field,BodyFont);
        field.style.fontSize=14;
        field.style.paddingTop=field.style.paddingBottom=0;
        field.style.color=new StyleColor(White);
        var inner=field.Q<VisualElement>("unity-text-input")??field;
        inner.style.backgroundColor=new StyleColor(Base);
        inner.style.color=new StyleColor(White);
        inner.style.paddingLeft=6;
        inner.style.paddingTop=inner.style.paddingBottom=0;
        inner.style.unityTextAlign=TextAnchor.MiddleLeft;
        var text=inner.Q<TextElement>();
        if(text!=null)
        {
            Font(text,BodyFont);
            text.style.minHeight=23;
            text.style.paddingTop=text.style.paddingBottom=0;
            text.style.unityTextAlign=TextAnchor.MiddleLeft;
        }
        Border(inner,1,Line);
        var ghost=Text(field,hint,14,Muted);
        ghost.style.position=Position.Absolute;
        ghost.style.left=9;ghost.style.right=6;ghost.style.top=0;ghost.style.bottom=0;
        ghost.style.display=string.IsNullOrEmpty(value)?DisplayStyle.Flex:DisplayStyle.None;
        // Do not mutate a live panel during a Unity text change event.
        _inputs.Add((field,ghost));
        field.RegisterCallback((EventCallback<FocusInEvent>)(_=>{_typing=true;Border(inner,1,Accent);}));
        field.RegisterCallback((EventCallback<FocusOutEvent>)(_=>{_typing=false;Border(inner,1,Line);
            ghost.style.display=string.IsNullOrEmpty(field.text)?DisplayStyle.Flex:DisplayStyle.None;}));
        if(editBox.m_textField==null)host.Add(field);
        else
        {
            host.Add(editBox);
            field.isDelayed=false;
        }
        return field;
    }

    private void Pick(string title,IEnumerable<string> values,Action<string> changed,Func<string,string> label=null,Func<string,bool> selected=null,bool numeric=false)
    {
        Dismiss();
        label??=v=>v;
        var all=values.ToArray();

        bool confirmation=title.StartsWith("Replace")||title.StartsWith("Delete")||title.StartsWith("Rename")||title.StartsWith("Clear ");
        bool searchable=(all.Length>12||title.StartsWith("Compare with"))&&!numeric;
        float width=Math.Clamp(Math.Max(_menuWidth,all.Select(v=>label(v).Length).DefaultIfEmpty(10).Max()*8+(selected==null?50:82)),
            searchable?315:150,480);
        float height=Math.Clamp(10+all.Length*30+(searchable?43:0)+(confirmation?44:0),48,435);
        _popup=new VisualElement();
        Cover(_popup);
        _popup.style.backgroundColor=new StyleColor(confirmation?new Color(0,0,0,.62f):Clear);
        _popup.style.alignItems=Align.Center;
        _popup.style.justifyContent=Justify.Center;
        _page.Add(_popup);
        _popup.RegisterCallback((EventCallback<ClickEvent>)(e=>{
            if(e.target.TryCast<VisualElement>()?.Pointer==_popup?.Pointer)Dismiss();
        }));
        var dialog=new VisualElement();
        dialog.style.width=confirmation?Math.Max(350,width):width;
        dialog.style.height=height;
        dialog.style.backgroundColor=new StyleColor(Panel);
        Border(dialog,1,new Color(.39f,.40f,.43f),4);
        dialog.style.paddingLeft=dialog.style.paddingRight=3;
        dialog.style.paddingTop=dialog.style.paddingBottom=3;
        _popup.Add(dialog);
        FadeIn(dialog);
        if(confirmation)
        {
            var header=Row(dialog,42);
            Text(header,title,16,White);
            Add(header,"Cancel",Dismiss);
        }
        else
        {
            dialog.style.position=Position.Absolute;
            dialog.style.left=Math.Clamp(_menuPosition.x,0,Math.Max(0,_page.worldBound.width-width-6));
            dialog.style.top=_menuPosition.y+height+6>_page.worldBound.height?
                Math.Max(0,_menuPosition.y-height-34):_menuPosition.y+3;
        }
        Button Option(VisualElement list,string v)
        {
            bool check=selected?.Invoke(v)==true;
            var b=Button("",()=>{Dismiss();changed(v);},false,28,true);
            b.style.flexDirection=FlexDirection.Row;b.style.alignItems=Align.Center;
            b.style.justifyContent=Justify.FlexStart;
            b.style.paddingLeft=selected==null?16:7;
            if(selected!=null)CheckMark(b,check);
            var caption=Text(b,label(v),15,White);
            caption.style.marginLeft=selected==null?4:10;
            b.tooltip=caption.text;
            if(title is "Metric" or "Select or remove column" or "Add Condition" or "Career metric" or "X axis" or "Y axis")MetricHint(b,v);
            list.Add(b);
            return b;
        }
        if(!searchable)
        {
            var shortList=Scroll(dialog);
            foreach(var value in all)Option(shortList,value);
            if(all.Length==0)Text(Row(shortList,36),"No options available",15,Muted);
            _page.Focus();
            return;
        }
        var row=Row(dialog,40);
        var search=Input(row,"",width-77,"Type to search");
        var list=Scroll(dialog);
        int page=0;
        var captions=all.Select(v=>(key:v,text:label(v))).ToArray();
        void Render()
        {
            list.Clear();
            var query=search.text?.Trim()??"";
            var matches=captions.Where(v=>query==""||CultureInfo.InvariantCulture.CompareInfo.IndexOf(v.text,query,CompareOptions.IgnoreCase|CompareOptions.IgnoreNonSpace)>=0)
                .Take((page+1)*40+1).Select(v=>v.key).ToList();
            foreach(string v in matches.Skip(page*40).Take(40))
            {
                Option(list,v);
            }
            if(matches.Count==0)Text(Row(list,34),"No matches",14,Muted);
            if(page>0) Add(list,"Previous",()=>{page--;Render();});
            if(matches.Count>(page+1)*40)Add(list,"Next",()=>{page++;Render();});
            list.scrollOffset=Vector2.zero;
        }
        Add(row,"Find",()=>{page=0;Render();});
        WatchPicker(search,()=>{page=0;Render();});
        search.RegisterCallback((EventCallback<KeyDownEvent>)(e=>{
            if(e.keyCode is not (KeyCode.Return or KeyCode.KeypadEnter))return;
            e.StopPropagation();
            var matches=all.Where(v=>label(v).Contains(search.text??"",StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            _afterInput=()=>{
                if(search.panel==null)return;
                if(matches.Count==1 && !string.IsNullOrWhiteSpace(search.text)){Dismiss();changed(matches[0]);}
                else {page=0;Render();}
            };
        }),TrickleDown.TrickleDown);
        Render();
        search.Focus();
    }
    private void Flag(VisualElement row,string key,string label)
    {
        var b=Switch(row,label,State.On(key),()=>{Opt[key]=!State.On(key);Refresh();});
        b.tooltip=key switch{
            "dynamic"=>"Use the minutes and reputation limits to select comparison players",
            "agePeer"=>"Compare with similar ages where enough players are available",
            "shrink"=>"Adjust per-90 figures towards the average for players with few minutes",
            _=>label};
    }
    private readonly HashSet<string> _added=new();
    private void Filters(VisualElement host)
    {
        var bounds=Limits;
        TextField query=null;
        var edits=new Dictionary<string,(TextField lo,TextField hi)>();
        var ranges=State.Read("ranges",new Dictionary<string,string>());
        bool Capture()
        {
            if(query!=null)Opt["search"]=query.text.Trim();
            foreach(var (key,pair) in edits)
            {
                if(!ScoutState.TryLimit(pair.lo?.text,out var lo)||!ScoutState.TryLimit(pair.hi?.text,out var hi)||!ScoutState.ValidRange(key,lo,hi))
                {
                    _info.text=MetricName(key)+"   ·   Enter a valid range."+(ScoutState.Currency(key)?" Use 15M for £15,000,000.":"");
                    _info.style.color=new StyleColor(Series[2]);
                    (pair.lo??pair.hi).Focus();
                    return false;
                }
                if(ranges.GetValueOrDefault(key)=="Is")hi=lo;
                if(lo==null&&hi==null)bounds.Remove(key);
                else bounds[key]=new[]{lo,hi};
            }
            Opt["bounds"]=bounds;
            return true;
        }
        void Redraw()=>Show(_data);
        var top=Row(host,54);
        var title=Text(top,"Search Criteria",19,White,156);
        title.style.height=36;title.style.borderBottomWidth=2;title.style.borderBottomColor=new StyleColor(White);
        Population(top,Refresh,Capture);
        var leagueCount=_data.Field("choices").Items("league").Count();
        Text(top,_data.Str("leaguePending")=="True"?"Loading leagues…":leagueCount==1?"1 league":$"{leagueCount:N0} leagues",14,Muted);
        query=Input(top,State.Get("search"),Compact?190:248,"Player, club or nation");
        Add(top,"25 or younger · £15M · 900 mins",()=>{
            if(!Capture())return;
            bounds["age"]=new double?[]{null,25};bounds["value"]=new double?[]{null,15000000};
            bounds["minutes"]=new double?[]{900,null};
            foreach(var key in new[]{"age","value","minutes"})ranges.Remove(key);
            Opt["ranges"]=ranges;Redraw();
        });
        var panel=Box(host);
        panel.style.minHeight=0;
        var area=Remember(panel,"criteria");
        var form=Row(area,0,true);
        form.style.alignItems=Align.FlexStart;
        form.style.marginTop=form.style.marginBottom=14;
        float width=Math.Clamp((_page.worldBound.width-190)/5,206,400);
        VisualElement Column()
        {
            var column=new VisualElement();
            column.style.width=width;
            column.style.marginRight=12;
            form.Add(column);
            return column;
        }
        void Caption(VisualElement parent,string label)=>Text(Row(parent,27),label,16,White);
        void Range(VisualElement parent,string key,float w)
        {
            var v=bounds.GetValueOrDefault(key)??new double?[2];
            string mode=ranges.GetValueOrDefault(key,"Is Between");
            var op=Add(Row(parent,34),mode+"  ⌄",()=>Pick(MetricName(key),new[]{"Is At Least","Is At Most","Is Between","Is Not Between","Is"},choice=>{
                if(!Capture())return;
                ranges[key]=choice;Opt["ranges"]=ranges;
                if(bounds.TryGetValue(key,out var limit))
                {
                    if(choice=="Is At Most"){limit[1]??=limit[0];limit[0]=null;}
                    if(choice is "Is" or "Is At Least"){limit[0]??=limit[1];limit[1]=choice=="Is"?limit[0]:null;}
                }
                Redraw();
            }));
            op.style.width=w-8;
            bool between=mode is "Is Between" or "Is Not Between";
            var line=Row(parent,37);
            TextField Amount(int index)
            {
                float width=between?(w-48)/2:w-8;
                var box=Row(line,31);
                box.style.width=width;
                var input=Input(box,ScoutState.LimitLabel(key,v[index]),width,between?(index==0?"Min":"Max"):"Any");
                var inner=input.Q<VisualElement>("unity-text-input")??input;
                inner.style.backgroundColor=new StyleColor(Panel);
                inner.style.paddingRight=22;
                inner.style.fontSize=ScoutState.Currency(key)&&between?13:15;
                if(ScoutState.Currency(key))_currencyFields.Add(input);
                var choices=key=="contract"?Enumerable.Range(int.TryParse(_data.Str("date").Split('-')[0],out int year)?year:DateTime.Today.Year,10).Select(i=>(double)i):ScoutState.Suggestions(key);
                var arrow=Button("⌄",()=>{
                    _menuPosition=box.worldBound.min-_page.worldBound.min+new Vector2(0,box.worldBound.height);
                    _menuWidth=box.worldBound.width;
                    Pick(MetricName(key),choices.Select(n=>ScoutState.LimitLabel(key,n)).Prepend("Any"),amount=>{
                        input.SetValueWithoutNotify(amount=="Any"?"":amount);
                        var hint=input.Q<Label>();
                        if(hint!=null)hint.style.display=amount=="Any"?DisplayStyle.Flex:DisplayStyle.None;
                    },numeric:true);
                },false,28,true);
                arrow.tooltip=MetricName(key);
                arrow.style.position=Position.Absolute;arrow.style.right=5;arrow.style.width=25;
                arrow.style.paddingLeft=arrow.style.paddingRight=0;
                box.Add(arrow);
                return input;
            }
            var min=mode=="Is At Most"?null:Amount(0);
            if(between)Text(line,"and",13,Muted,35).style.unityTextAlign=TextAnchor.MiddleCenter;
            var max=between||mode=="Is At Most"?Amount(1):null;
            edits[key]=(min,max);
        }
        void Choice(VisualElement parent,string k,float w)
        {
            var selected=State.List(k);
            var line=Row(parent,38);
            int count=Choices(k).Count();
            var label=selected.Count switch{0=>count==0?"Unavailable":$"Any   ·   {count:N0}",1=>selected[0],_=>$"{selected.Count} selected"};
            var b=Add(line,label+"  ⌄",()=>{if(Capture()){Opt["countFacet"]=k;Refresh();}},selected.Count>0);
            b.SetEnabled(count>0);
            b.tooltip=selected.Count==0?$"{count:N0} options":string.Join(", ",selected);
            b.style.width=w-(selected.Count>0?47:8);
            if(selected.Count>0)Add(line,"×",()=>{if(Capture()){SetFacet(k,new());}});
        }

        var positions=Column();
        Caption(positions,"Position");
        var pitch=new VisualElement();
        pitch.style.height=168;
        pitch.style.backgroundColor=new StyleColor(Light?new Color(.74f,.88f,.84f):new Color(.045f,.24f,.22f));
        Border(pitch,1,new Color(.37f,.55f,.51f),4);
        positions.Add(pitch);
        pitch.generateVisualContent=(Action<MeshGenerationContext>)(ctx=>{
            var pen=ctx.painter2D;
            float x=pitch.contentRect.width/2,h=pitch.contentRect.height;
            var ink=new Color(1,1,1,.27f);
            PathLine(pen,ink,1,new(0,h/2),new(x*2,h/2));
            pen.BeginPath();pen.strokeColor=ink;pen.lineWidth=1;
            pen.Arc(new(x,h/2),23,Angle.Degrees(0),Angle.Degrees(360),ArcDirection.Clockwise);pen.Stroke();
            foreach(var edge in new[]{0f,h})
            {
                float y=edge==0?30:h-30;
                PathLine(pen,ink,1,new(x-47,edge),new(x-47,y));
                PathLine(pen,ink,1,new(x-47,y),new(x+47,y));
                PathLine(pen,ink,1,new(x+47,y),new(x+47,edge));
            }
        });
        foreach(var row in new[]{new[]{"ST"},new[]{"W","AM","W"},new[]{"CM"},new[]{"DM"},new[]{"FB_WB","CB","FB_WB"},new[]{"GK"}})
        {
            var line=Row(pitch,27);
            line.style.justifyContent=Justify.Center;
            foreach(var pos in row)
            {
                var b=Button(pos.Replace('_','/'),()=>{
                    if(!Capture())return;
                    State.Group=State.Group==pos?"Search":pos;
                    Opt.Remove("weights");Opt.Remove("role");Redraw();
                },State.Group==pos,23);
                b.style.width=(width-24)/3;
                b.style.paddingLeft=b.style.paddingRight=0;
                b.tooltip=pos is "W" or "FB_WB"?"Both sides   ·   "+pos.Replace('_','/'):pos;
                line.Add(b);
            }
        }
        var scope=Row(positions,37);
        foreach(var group in new[]{"Search","Squad","Shortlist"})
        {
            var b=Add(scope,group=="Search"?"All":group,()=>{
                if(!Capture())return;
                State.Group=group;Opt.Remove("role");Opt.Remove("weights");Redraw();
            },group==State.Group);
            b.style.paddingLeft=b.style.paddingRight=5;
        }
        foreach(var keys in new[]{new[]{"age","minutes","score"},new[]{"value","wage","status"},
            new[]{"nation","league","club"},new[]{"positions","foot","traits"}})
        {
            var column=Column();
            foreach(var k in keys)
            {
                MetricHint(Text(Row(column,27),MetricName(k),16,White),k);
                if(Facets.Contains(k))Choice(column,k,width);
                else Range(column,k,width);
            }
        }
        var head=Row(area,49);
        head.style.borderTopWidth=1;head.style.borderTopColor=new StyleColor(Line);
        Text(head,"Conditions",17,White,114);
        Text(head,"Leave a limit blank for any value. Use 15M or 30K for amounts.",14,Muted);
        var standard=new[]{"age","minutes","score","value","wage"};
        var extra=bounds.Keys.Concat(_added).Except(standard).ToList();
        var available=_data.Pairs("bounds").Select(p=>p.Name).Except(standard).Except(extra).ToArray();
        if(available.Length!=0)Add(head,"Add Condition  ⌄",()=>{
            if(Capture())Pick("Add Condition",available,k=>{_added.Add(k);Redraw();},MetricName);
        });
        foreach(var k in extra)
        {
            var line=Row(area,80);
            MetricHint(Text(line,MetricName(k),15,White,215),k);
            var limits=new VisualElement();line.Add(limits);Range(limits,k,325);
            Space(line);
            Add(line,"Remove",()=>{
                edits.Remove(k);
                if(!Capture())return;
                _added.Remove(k);bounds.Remove(k);ranges.Remove(k);Opt["ranges"]=ranges;Redraw();
            });
        }
        foreach(var key in Facets)
        {
            var chosen=State.List(key);
            if(chosen.Count==0)continue;
            var row=Row(area,0,true);
            Text(row,MetricName(key),15,White,215);
            foreach(var value in chosen)
                Add(row,value+"   ×",()=>{if(Capture()){chosen.Remove(value);SetFacet(key,chosen);}});
        }
        var footer=Row(host,51);
        Add(footer,"Clear all",()=>{State.ClearFilters(Facets);_added.Clear();State.Group="Search";Opt.Remove("role");Opt.Remove("weights");Refresh();});
        Switch(footer,"Include my squad",State.On("include"),()=>{if(Capture()){Opt.Remove("exclude");Opt["include"]=!State.On("include");Redraw();}});
        _info=Text(footer,"",14,Muted);
        Switch(footer,"Exclude my squad",State.On("exclude"),()=>{if(Capture()){Opt.Remove("include");Opt["exclude"]=!State.On("exclude");Redraw();}});
        Add(footer,"Cancel",()=>Finish(false));
        Primary(footer,"✓   Apply",()=>{if(Capture()){ClearZoom();Finish(true);}});
    }
    private string _category="All categories";
    private bool _enabledOnly=true;
    private string _metricQuery="",_presetName="",_originalRole="Overall";
    private TextField _metricSearch;
    private Action _filterMetrics;
    private bool _draftChanged;
    private void Scoring(VisualElement host)
    {
        var g=State.Group;
        if(_data.Field("defaults").Field(g).ValueKind!=JsonValueKind.Array)g=State.Get("model","ST");
        var top=Row(host,0,true);
        Add(top,"Position   "+g+"  ▾",()=>Pick("Position",_data.Items("groups").Select(x=>x.ToString()),s=>{
            State.Group=s;_originalRole="Overall";Opt.Remove("role");Opt.Remove("weights");Refresh();
        }));
        foreach(string role in _data.Field("profiles").Pairs(g).Select(x=>x.Name).Prepend("Overall"))
            Add(top,role,()=>{_originalRole=role;Opt.Remove("weights");Opt["role"]=role;Refresh();},State.Get("role","Overall")==role);
        Space(top);
        if(_draftChanged)Text(top,"Unsaved draft",14,Series[2],126);
        Add(top,"Reset to role",()=>{Opt.Remove("weights");Opt["role"]=_originalRole;Refresh();});
        Add(top,"Cancel",()=>Finish(false));
        Add(top,"Apply",()=>{
            if(State.Get("role")=="Custom"&&State.Read("weights",new Dictionary<string,double>()).Count==0)
            {Notify("Select at least one metric.");return;}
            if(State.Get("role","Overall")!="Overall")State.Group=g;
            Finish(true);
        },true);
        var options=Row(host,0,true);
        options.style.marginTop=4;options.style.marginBottom=9;
        foreach(string method in new[]{"Percentile","Z-score","Min-max"})
            Add(options,method,()=>{Opt["method"]=method;Refresh();},State.Get("method","Percentile")==method);
        Flag(options,"dynamic","Dynamic pool");Flag(options,"agePeer","Age peers");Flag(options,"shrink","Shrink rates");
        TargetLeague(options,Refresh);
        var area=Row(host,0);Grow(area);area.style.minHeight=0;
        var box=Box(area,2.3f);Title(box,"Score weights   ·   "+State.Get("role","Overall"));
        var keys=State.Get("role","Overall")=="Overall"?_data.Field("defaults").Items(g):_data.Field("profiles").Field(g).Items(State.Get("role"));
        var weights=State.Read("weights",keys.ToDictionary(k=>k.ToString(),_=>1d));
        var available=_data.Items("available").Select(k=>k.ToString()).ToHashSet();
        void Change(string key,double n)
        {
            n=Math.Round(n,1);
            if(n==0)weights.Remove(key);else weights[key]=Math.Clamp(n,-100,100);
            _draftChanged=true;
            Opt["weights"]=weights;Opt["role"]="Custom";Refresh();
        }
        var add=Row(box,0,true);
        Add(add,"Add metric",()=>Pick("Metric",_data.Pairs("labels").Select(p=>p.Name).Where(k=>!weights.ContainsKey(k)),s=>Change(s,1),MetricName));
        var name=Input(add,_presetName,180,"Preset name");
        name.RegisterCallback((EventCallback<FocusOutEvent>)(_=>_presetName=name.value.Trim()));
        Add(add,"Save preset",()=>{
            if(weights.Count==0){Notify("Select at least one metric.");return;}
            if(name.value.Trim()==""){Notify("Enter a preset name.");name.Focus();return;}
            var key="Preset "+g+" "+name.value.Trim();
            void SavePreset(){
                State.Save(key,JsonSerializer.Serialize(new{weights,method=State.Get("method","Percentile")}));
                _draftChanged=false;Notify("Preset saved.");Refresh();
            }
            if(ScoutState.Saved.ContainsKey(key))Pick("Replace this preset?",new[]{name.value.Trim()},_=>SavePreset());
            else SavePreset();
        });
        Add(add,"Load preset",()=>Pick("Scoring presets",ScoutState.Saved.Keys.Where(k=>k.StartsWith("Preset "+g+" ")),s=>{
            var saved=JsonSerializer.Deserialize<JsonElement>(ScoutState.Saved[s]);
            var data=saved.Field("weights");
            Opt["weights"]=JsonSerializer.Deserialize<Dictionary<string,double>>(data.ValueKind==JsonValueKind.Object?data.GetRawText():saved.GetRawText());
            if(saved.Str("method")!="")Opt["method"]=saved.Str("method");
            _presetName=s[("Preset "+g+" ").Length..];_draftChanged=false;
            Opt["role"]="Custom";Refresh();
        }));
        Add(add,"Delete preset",()=>Pick("Delete preset",ScoutState.Saved.Keys.Where(k=>k.StartsWith("Preset "+g+" ")),s=>Pick("Delete this preset?",new[]{s},v=>{State.Save(v,null);Notify("Preset deleted.");})));
        Add(add,"Rename",()=>Pick("Rename preset to "+name.value.Trim(),ScoutState.Saved.Keys.Where(k=>k.StartsWith("Preset "+g+" ")),s=>{
            string key="Preset "+g+" "+name.value.Trim();
            if(name.value.Trim()!=""&&!ScoutState.Saved.ContainsKey(key)){State.Save(key,ScoutState.Saved[s]);State.Save(s,null);}
        }));
        var metrics=Row(box,0,true);
        var categories=_data.Field("categories");
        _metricSearch=Input(metrics,_metricQuery,165,"Search metrics");
        Add(metrics,_category+"  ⌄",()=>Pick("Category",categories.EnumerateObject().Select(p=>p.Value.ToString())
            .Distinct().OrderBy(k=>k).Prepend("Position defaults").Prepend("All categories"),
            category=>{_category=category;_enabledOnly=false;Show(_data);}));
        Switch(metrics,"Enabled only",_enabledOnly,()=>{_enabledOnly=!_enabledOnly;Show(_data);});
        Add(metrics,"Defaults",()=>{_category="All categories";_enabledOnly=true;Opt.Remove("role");Opt.Remove("weights");Refresh();});
        Add(metrics,"Equal weights",()=>{Opt["role"]="Custom";Opt["weights"]=weights.ToDictionary(p=>p.Key,p=>(double)Math.Sign(p.Value));Refresh();});
        Add(metrics,"Clear all",()=>{_enabledOnly=false;Opt["role"]="Custom";Opt["weights"]=new Dictionary<string,double>();Refresh();});
        double total=weights.Where(x=>available.Contains(x.Key)).Sum(x=>Math.Abs(x.Value));
        Text(metrics,$"Total weight   {total:0.0}",14,Muted,164);
        var methodHint=State.Get("method") switch{
            "Min-max"=>"The lowest and highest values set the scale.",
            "Z-score"=>"50 is the mean. Three standard deviations span 50 points.",
            _=>"The score shows the player's rank among peers."};
        Text(Row(box,37),$"{_data.Num("peers"):N0} peers   ·   "+methodHint+"   Unavailable metrics have no weight.",14,Muted);
        var preview=Box(area,1);
        Title(preview,"Top five   ·   "+g+(_data.Str("previewFallback")=="True"?"   ·   All players":"   ·   Filtered"));
        if(!_data.Items("rows").Any())Text(Row(preview,44),total==0?"Select a metric to preview scores.":"No players match the current filters.",15,Muted);
        foreach(var player in _data.Items("rows"))
        {
            var line=Row(preview,38);
            Portrait(line,player,26);
            Text(line,player.Str("name")+"   ·   "+player.Display("club")+"   ·   "+player.Display("age")+" yrs",14,White);
            GradeBadge(line,player.Num("score"));
            Clickable(line);line.tooltip="View FM27 profile";
            line.RegisterCallback((EventCallback<ClickEvent>)(e=>{if(e.button==0)_profile(player.Str("img_id"));}));
        }
        var list=Remember(box,State.View);
        var defaults=_data.Field("defaults").Items(g).Select(k=>k.ToString()).ToHashSet();
        var catalog=weights.Keys.AsEnumerable();
        if(!_enabledOnly)catalog=catalog.Concat(_data.Pairs("labels").Select(p=>p.Name).Except(weights.Keys).OrderBy(MetricName));
        var lines=new List<(string text,VisualElement line)>();
        foreach(string key in catalog)
        {
            if(_category=="Position defaults"?!defaults.Contains(key):_category!="All categories"&&categories.Str(key)!=_category)continue;
            double n=weights.GetValueOrDefault(key);
            var row=Row(list,40);
            lines.Add((MetricName(key)+" "+key,row));
            if(list.contentContainer.childCount%2==1)row.style.backgroundColor=new StyleColor(Surface);
            bool present=available.Contains(key);
            var label=Text(row,MetricName(key)+(defaults.Contains(key)?"   ·   Default":""),15,present?White:Muted);
            MetricHint(label,key,n<0);
            if(!present)Text(row,"Unavailable",13,Muted,98);
            if(n==0){Add(row,"Add",()=>Change(key,1));continue;}
            Text(row,present&&total>0?(Math.Abs(n)/total).ToString("P1"):"—",14,Muted,68);
            bool lower=_data.Items("lower").Any(k=>k.ToString()==key)^(n<0);
            Add(row,lower?"Lower ↓":"Higher ↑",()=>Change(key,-n));
            int sign=Math.Sign(n);
            Add(row,"−",()=>Change(key,sign*Math.Max(0,Math.Abs(n)-.1)));
            if(!Compact)
            {
                var slider=new Slider(0f,Math.Max(5f,(float)Math.Abs(n)));
                slider.style.width=110;slider.value=(float)Math.Abs(n);
                slider.RegisterCallback((EventCallback<PointerUpEvent>)(_=>{
                    _afterInput=()=>Change(key,sign*slider.value);
                }),TrickleDown.TrickleDown);
                row.Add(slider);
            }
            var amount=Input(row,Math.Abs(n).ToString("0.0",CultureInfo.InvariantCulture),65);
            void Commit()
            {
                if(!double.TryParse(amount.text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number)
                    ||number>100||number<0){Notify("Use a weight from 0 to 100.");return;}
                Change(key,sign*number);
            }
            amount.RegisterCallback((EventCallback<KeyDownEvent>)(e=>{
                if(e.keyCode is KeyCode.Return or KeyCode.KeypadEnter){e.StopPropagation();_afterInput=Commit;}
            }),TrickleDown.TrickleDown);
            Add(row,"Set",Commit);
            Add(row,"+",()=>Change(key,n+sign*.1));
            Add(row,"Remove",()=>Change(key,0));
        }
        var noMatches=Row(list,38);
        Text(noMatches,"No metrics match these filters.",15,Muted);
        Add(noMatches,"Show all",()=>{_category="All categories";_enabledOnly=false;_metricQuery="";Show(_data);});
        _filterMetrics=()=>{
            int visible=0;
            foreach(var (text,line) in lines)
            {
                var match=text.Contains(_metricQuery,StringComparison.OrdinalIgnoreCase);
                line.style.display=match?DisplayStyle.Flex:DisplayStyle.None;
                if(match)visible++;
            }
            noMatches.style.display=visible==0?DisplayStyle.Flex:DisplayStyle.None;
        };
        _filterMetrics();
    }
    private void Views(VisualElement host)
    {
        var top=Row(host,50);

        var name=Input(top,"",215,"View name");
        string Snapshot()=>State.Snapshot();
        Add(top,"Save new view",()=>{
            var key="View "+name.value.Trim();
            if(key.Length<=5||ScoutState.Saved.ContainsKey(key)){Notify("Enter a new view name.");name.Focus();return;}
            State.Save(key,Snapshot());Notify("View saved.");Show(_data);
        });
        var cols=State.List("columns");
        if(cols.Count==0)cols=Basic.ToList();
        var extra="traits status league nation positions foot height_cm club_rep club_ppg contract_end release_clause injury_risk injuries_12m proj_league_score proj_league_delta proj_avg_rating proj_npxg_xa_p90 wage_efficiency value_efficiency".Split(' ');
        Add(top,"Columns  ▾",()=>Pick("Select or remove column",Basic.Concat(extra).Concat(_data.Pairs("labels").Select(x=>x.Name)).Distinct(),k=>{
            if(k!="name"){if(!cols.Remove(k))cols.Add(k);Opt["columns"]=cols;}Show(_data);
        },MetricName,cols.Contains));
        if(_data.Field("defaults").Items(State.Group).Any())
            Add(top,"Position defaults",()=>{
                Opt["columns"]=Basic.Concat(_data.Field("defaults").Items(State.Group).Select(k=>k.ToString())).Distinct().ToList();Show(_data);
            });
        Add(top,"Reset columns",()=>{Opt.Remove("columns");Show(_data);});
        Space(top);
        Add(top,"Cancel",()=>Finish(false));
        Add(top,"Apply",()=>{_columnStart=0;Finish(true);},true);
        var box=Box(host);
        Title(box,"Current columns");
        var presets=Row(box,0,true);
        foreach(var (title,set) in new[]{
            ("Attacking","name club group age minutes goals assists npxg_p90 xa_p90 sot_p90 score"),
            ("Defending","name club group age minutes tackles_cmp_p90 interceptions_p90 headers_won_pct clearances_p90 score"),
            ("Transfers","name club group age nation minutes contract_end value wage release_clause score")})
            Add(presets,title,()=>{Opt["columns"]=set.Split(' ').ToList();Show(_data);});
        Text(Row(box,34),"Select a column below to remove it. The player name stays visible.",14,Muted);
        var layout=Row(box,0,true);
        foreach(var k in cols)
        {
            if(k=="name"){Text(layout,"Player",15,White,68);continue;}
            MetricHint(Add(layout,MetricName(k)+"   ×",()=>{cols.Remove(k);Opt["columns"]=cols;Show(_data);}),k);
        }
        Title(box,"Saved views");
        var list=Remember(box,State.View);
        if(!ScoutState.Saved.Keys.Any(k=>k.StartsWith("View ")))
            Text(Row(list,40),"Save a view to reuse these columns, filters and scoring settings.",15,Muted);
        foreach(var entry in ScoutState.Saved.Where(k=>k.Key.StartsWith("View ")).ToList())
        {
            var row=Row(list,44);
            Text(row,entry.Key[5..],16,White);
            Add(row,"Load",()=>{
                State.RestoreView(entry.Value);_columnStart=0;Refresh();
            });
            Add(row,"Update",()=>{State.Save(entry.Key,Snapshot());Show(_data);});
            Add(row,"Rename",()=>{var key="View "+name.value.Trim();if(key.Length>5&&!ScoutState.Saved.ContainsKey(key)){
                State.Save(key,entry.Value);State.Save(entry.Key,null);Show(_data);}});
            Add(row,"Delete",()=>Pick("Delete this view?",new[]{entry.Key[5..]},_=>{State.Save("undoView",entry.Key);State.Save("undoData",entry.Value);State.Save(entry.Key,null);Show(_data);}));
        }
    }
}
