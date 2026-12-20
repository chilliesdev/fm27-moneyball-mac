using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage
{
    private void Scatter(VisualElement host)
    {
        var r=Row(host,0,true);
        r.style.marginBottom=7;
        string x=_data.Str("x"),y=_data.Str("y");
        var keys=_data.Pairs("labels").Select(p=>p.Name).Concat(new[]{"score","value","wage","age","proj_league_score"})
            .Distinct().OrderBy(MetricName).ToArray();
        var charts=_data.Items("presets").ToArray();
        void SetAxes(string a,string b)
        {
            State.ResetChart();Opt["x"]=a;Opt["y"]=b;Refresh();
        }
        string selected=charts.FirstOrDefault(p=>p.Str("x")==x&&p.Str("y")==y).Str("label","Custom chart");
        var preset=Add(r,selected+"  ⌄",()=>Pick("Chart presets",charts.Select(p=>p.Str("label")),name=>{
            var pair=charts.First(p=>p.Str("label")==name);
            SetAxes(pair.Str("x"),pair.Str("y"));
        }));
        preset.style.width=Compact?266:294;
        Rule(r);
        foreach(var axis in new[]{"X","Y"})
        {
            bool horizontal=axis=="X";
            var name=horizontal?x:y;
            var b=Add(r,axis+"    "+MetricName(name)+"  ⌄",()=>Pick(axis+" axis",keys.Where(k=>k!=(horizontal?y:x)),
                k=>SetAxes(horizontal?k:x,horizontal?y:k),MetricName));
            b.style.maxWidth=Compact?193:252;
            MetricHint(b,name);
        }
        Add(r,"Swap axes",()=>SetAxes(y,x));
        if(Opt.ContainsKey("x"))Add(r,"Reset",()=>{State.ResetChart();Refresh();});
        Space(r);
        var squad=_data.Field("benchmarks");
        var benchmark=Add(r,squad.Str(State.Get("benchmark"),"Benchmark")+"  ⌄",()=>Pick("Benchmark player",
            squad.EnumerateObject().OrderBy(v=>v.Value.ToString()).Select(v=>v.Name).Prepend(""),id=>{
                if(id=="")Opt.Remove("benchmark");else Opt["benchmark"]=id;
                ClearZoom();Refresh();
            },id=>squad.Str(id,"None")));
        benchmark.style.maxWidth=178;
        benchmark.tooltip="Highlight a squad player and include them in comparisons";
        Switch(r,"Names",State.On("names"),()=>{Opt["names"]=!State.On("names");Refresh();});
        if((_data.Num("outside")>0||State.On("fullRange"))&&State.Read("zoom",1f)<=1)
            Add(r,State.On("fullRange")?"Focus range":"Full range",()=>{Opt["fullRange"]=!State.On("fullRange");Refresh();});
        if(State.Read("zoomHistory",new List<float[]>()).Count>0)
            Add(r,"Undo zoom",()=>{State.UndoZoom();Refresh();});
        if(State.Read("zoom",1f)>1)Add(r,"Reset zoom",()=>{ClearZoom();Refresh();});
        Add(r,"Export PNG",()=>{State.Export="png";Refresh();});
        var box=Box(host);
        box.style.backgroundColor=new StyleColor(Light?Base:new Color(.145f,.156f,.188f));
        box.style.minHeight=0;
        Plot(box,x,y);
    }

    private void TargetLeague(VisualElement row,Action changed)
    {
        var targets=_data.Items("targets").Select(x=>x.ToString()).ToArray();
        if(targets.Length==0)return;
        var home=_data.Str("homeLeague");
        var target=_data.Str("targetLeague");
        string Label(string value)=>value+(value==home?"   ·   My league":"")+"   ·   Rep "+_data.Field("targetReps").Display(value);
        var b=Add(row,"Project to   "+(target==""?"Select league":target)+"  ⌄",()=>
            Pick("Target league",targets,v=>{
                if(v==home)Opt.Remove("target");else Opt["target"]=v;
                changed();
            },Label,v=>v==target));
        b.style.maxWidth=Compact?240:325;
        b.tooltip="Project performance in "+target+". Your club plays in "+home+".";
    }

    private void Projection(VisualElement host,JsonElement p)
    {
        var row=Row(host,_data.Items("targets").Any()?62:32);
        row.style.backgroundColor=new StyleColor(Surface);
        row.style.marginTop=4;
        row.style.paddingLeft=row.style.paddingRight=10;
        Border(row,1,Line,5);
        if(!_data.Items("targets").Any())
        {
            Text(row,"Projection unavailable   ·   No target leagues for this player and season.",14,Muted);
            return;
        }
        var destination=new VisualElement();
        row.Add(destination);
        Text(Row(destination,20),"Current → projected",14,Muted,185);
        TargetLeague(Row(destination,33),Refresh);
        if(p.Num("projection_step") is not float step)
        {
            var reason=p.Num("minutes") is null or <=0?"No minutes recorded":
                _data.Str("targetLeague")==""?"Select a target league":"League strength unavailable";
            Text(row,"No projection   ·   "+reason,14,Muted);
            return;
        }

        void Estimate(string title,string key,string format,float weight=1)
        {
            Rule(row);
            var column=new VisualElement();Grow(column,weight);row.Add(column);
            var projected="proj_"+(key=="score"?"league_score":key);
            MetricHint(Text(Row(column,21),title,14,Muted),projected);
            var values=Row(column,29);
            var current=p.Num(key)?.ToString(format)??"—";
            Text(values,current+"  →",16,White,key=="npxg_xa_p90"?80:64);
            if(key=="npxg_xa_p90")
                Text(values,p.Num(projected)?.ToString(format)??"—",17,White);
            else
                GradeBadge(values,p.Num(projected),key=="avg_rating");
        }
        Estimate("Score / 100","score","0.#");
        Rule(row);
        var change=new VisualElement();row.Add(change);
        MetricHint(Text(Row(change,21),"Change",14,Muted,76),"proj_league_delta");
        var delta=p.Num("proj_league_delta");
        Text(Row(change,29),delta?.ToString("+0.0;-0.0;0.0")??"—",17,delta>0?Bright:delta<0?Series[2]:White,76);
        Estimate("Rating / 10","avg_rating","0.00");
        Estimate("np-xG + xA / 90","npxg_xa_p90","0.###",1.12f);
        Rule(row);
        var context=new VisualElement();Grow(context,1.35f);row.Add(context);
        bool proxy=p.Str("projection_proxy")=="True";
        var strength=step==0?"Similar strength":step>0?"Stronger league":"Weaker league";
        Text(Row(context,21),p.Str("verdict")=="Same league"?"Same league":strength,15,White);
        var reps=p.Display("origin_rep")+" → "+p.Display("target_rep");
        Text(Row(context,29),(proxy?"Est. rep ":"Reputation ")+reps,14,Muted);
        Hint(context,"League strength",p.Display("league")+" → "+_data.Str("targetLeague")+
            "\nLeague reputation "+reps+". Higher means stronger."+
            (proxy?" Origin estimated from "+p.Str("league_rep_source","club reputation")+".":"")+
            (p.Num("sample_transfers") is float n?$"\nModel sample · {n:N0} transfers.":""));
    }

    private void PeerSelector(VisualElement summary,JsonElement p)
    {
        var block=new VisualElement();
        block.style.width=Compact?204:248;
        block.style.flexShrink=0;
        summary.Add(block);
        var count=_data.Num("peers");
        string label=_data.Str("peerPending")=="True"?"Loading leagues…":
            count==0?"No peers · Change leagues":$"Score against · {count:N0} "+(count==1?"peer":"peers");
        var caption=Text(Row(block,21),label,14,count==0?White:Muted);
        Hint(caption,"Comparison group",_data.Str("gender")+" · "+p.Display("group")+
            "\nLeague selection changes the reference players for scores and rank. Raw match stats stay the same. Each stat excludes missing values.");
        var picker=LeaguePicker(Row(block,33),_data.Str("profileLeague","All leagues"),v=>{
            Opt["profileLeague"]=v;
            State.Position=p.Str("group");
            Refresh();
        });
        picker.style.maxWidth=Compact?198:242;
        Rule(summary);
    }

    private void Profile(VisualElement host,JsonElement p)
    {
        var summary=Row(host,65);
        summary.style.backgroundColor=new StyleColor(Surface);
        summary.style.paddingLeft=12;
        Border(summary,1,Line,5);
        if(_data.Num("peers")!=null)PeerSelector(summary,p);
        void Number(string key,string title,string value,Color color,float weight=1)
        {
            var box=new VisualElement();
            Grow(box,weight);
            summary.Add(box);
            MetricHint(Text(Row(box,21),title,14,Muted),key);
            var figure=Text(Row(box,29),value,20,color);
            Font(figure,_navSample);
        }
        var grade=new VisualElement();Grow(grade);summary.Add(grade);
        MetricHint(Text(Row(grade,21),"Moneyball",14,Muted),"score");
        var score=GradeBadge(Row(grade,29),p.Num("score"));
        score.style.height=25;score.style.width=65;score.style.fontSize=19;
        Font(score,_navSample);
        Rule(summary);
        string rank=_data.Num("positionRank") is float rankNo?$"{rankNo:N0} / {_data.Num("positionCount"):N0}":"—";
        Number("positionRank",(_data.Str("estimatedRank")=="True"?"Est. ":"")+p.Display("group")+" rank",rank,White,1.35f);
        foreach(var (label,key) in new[]{(Compact?"Apps":"Appearances","apps"),("Minutes","minutes"),("Goals","goals"),
            ("Assists","assists"),(Compact?"Avg Rat":"Avg Rating","avg_rating"),("xG / 90","xg_p90"),("xA / 90","xa_p90")})
        {
            Rule(summary);
            if(key!="avg_rating"){Number(key,label,p.Display(key),White);continue;}
            var rating=new VisualElement();Grow(rating);summary.Add(rating);
            MetricHint(Text(Row(rating,21),label,14,Muted),key);
            var chip=GradeBadge(Row(rating,29),p.Num(key),true);
            chip.style.height=25;chip.style.width=65;chip.style.fontSize=19;
            Font(chip,_navSample);
        }
        if(_data.Str("rosterOnly")=="True")
        {
            Text(Row(host,40),"Roster profile   ·   No scouting sample for this season.",15,Muted);
            if(State.List("shortlist").Contains(State.Image))NoteEditor(Row(host,40),State.Image);
            Facts(host,p);return;
        }
        if(p.Str("source")=="Shortlist snapshot"){
            Text(Row(host,44),"Saved shortlist details only. This player is unavailable in the selected season.",16,Muted);
            NoteEditor(Row(host,40),State.Image);Facts(host,p);return;
        }
        Projection(host,p);
        if(State.View=="Progression"){Progression(host);return;}
        if(State.View=="Player info"){Facts(host,p);return;}
        if(State.View=="Report" && State.List("shortlist").Contains(State.Image))
            NoteEditor(Row(host,40),State.Image);
        var body=Row(host,0);
        Grow(body);
        body.style.minHeight=0;
        body.style.marginTop=8;
        var comparisons=_data.Items("compare").ToList();
        if(State.View is "Compare" or "Report")
        {
            var left=Box(body,.95f);
            Title(left,p.Display("group")+"   ·   "+(_data.Str("defaultAxes")=="True"?"Position overview":_data.Str("activeRole","Overall"))+"   ·   "+State.Get("method","Percentile"));
            Text(Row(left,24),_data.Items("axes").Count()<=2?"Each ring shows the score for one player.":
                comparisons.Count==0?"Longer segments show higher scores. A gap means no data.":"Each ring adds 20 points. A gap means no data.",14,Muted);
            if(State.View=="Compare")
            {
                var candidates=_data.Pairs("candidates").ToDictionary(p=>p.Name,p=>p.Value.GetString());
                var excluded=State.List("compare").Concat(comparisons.Select(row=>row.Str("img_id")));
                var available=candidates.Keys.Except(excluded);
                Add(left,"Add player  ⌄",()=>Pick("Compare with another "+p.Display("group"),available,
                    ToggleComparison,id=>candidates[id]));
            }
            Radar(left);
            int n=0;
            foreach(var person in comparisons.Prepend(p))
            {
                var row=Row(left,34);
                Portrait(row,person,23);
                var name=Button(person.Str("name"),()=>_profile(person.Str("img_id")),false,28,true);
                name.style.color=new StyleColor(Series[n++%Series.Length]);
                name.style.unityTextAlign=TextAnchor.MiddleLeft;Grow(name);row.Add(name);
                Text(row,person.Display("club"),14,Muted);
                Text(row,person.Display("minutes")+" min",14,Muted,86);
                GradeBadge(row,person.Num("score"));
                if(n>1)
                {
                    var id=person.Str("img_id");
                    Add(row,id==State.Get("pin")?"Unpin":"Remove",()=>{
                        if(id==State.Get("pin"))State.Pin(null,null);
                        if(id==State.Get("benchmark"))Opt.Remove("benchmark");
                        if(State.List("compare").Contains(id))State.Toggle("compare",id);
                        Refresh();
                    });
                }
                else if(comparisons.Count>0)
                {
                    var reserve=Add(row,"Remove",()=>{});
                    reserve.style.visibility=Visibility.Hidden;
                }
            }
            if(State.View=="Report")Add(left,comparisons.Count==0?"Compare with another player":"Compare statistics",()=>{Visit();Navigate("Compare");});
        }
        var stats=Box(body,1.35f);
        Title(stats,State.On("globalRoles")?"Role suitability   ·   All leagues":"Role suitability");
        var roles=Row(stats,0,true);
        foreach(var role in _data.Pairs("roles"))
            Add(roles,role.Name+"   "+_data.Field("roles").Display(role.Name),()=>{
                State.Position=p.Str("group");Opt["role"]=role.Name;Opt.Remove("weights");Refresh();
            },_data.Str("activeRole","Overall")==role.Name);
        Switch(roles,"Global scores",State.On("globalRoles"),()=>{Opt["globalRoles"]=!State.On("globalRoles");Refresh();})
            .tooltip="Use global percentiles in the role breakdown only";
        if(State.View is "Report" or "Compare")
            Switch(roles,"Position radar",State.On("positionRadar"),()=>{Opt["positionRadar"]=!State.On("positionRadar");Refresh();});
        var metrics=_data.Items("metrics").ToList();
        var heading=Row(stats,38);
        var poolText=Text(heading,State.Get("method","Percentile")+"   ·   "+_data.Str("profileLeague","All leagues"),16,Accent);
        Font(poolText,_navSample);
        string filter=State.View=="Report"?"Overview":State.Get("statistics","Available");
        if(State.View!="Report")
            Add(heading,filter+"  ⌄",()=>Pick("Statistics",new[]{"Available","Role metrics","All metrics"},v=>{
                Opt["statistics"]=v;Refresh();
            }));
        if(State.View=="Report")
            Add(heading,"All statistics",()=>{Visit();Navigate("Statistics");});
        var cols=Row(stats,30);
        Text(cols,"Metric",13,Muted);
        bool compare=State.View=="Compare"&&comparisons.Count>0;
        float width=Compact?81:114;
        if(compare)
        {
            int index=0;
            foreach(var player in comparisons.Prepend(p))
            {
                var name=player.Str("name");
                var label=Text(cols,name.Split(' ').Last(),14,Series[index++],width);
                label.pickingMode=PickingMode.Position;
                label.tooltip=name;
            }
        }
        else
        {
            Text(cols,"Value",13,Muted,84);
            Text(cols,"Score out of 100",13,Muted);
        }
        if(!compare)Text(cols,"",13,Muted,51);
        var list=Remember(stats,"metrics-"+State.View+filter);
        int i=0;
        foreach(var m in metrics)
        {
            if(State.View=="Report" && i>=10 && m.Num("weight")==null)continue;
            if(filter=="Available"&&m.Num("value")==null&&(!compare||!m.Items("others").Any(x=>x.ValueKind==JsonValueKind.Number)))continue;
            if(filter=="Role metrics"&&m.Num("weight")==null)continue;
            var r=Row(list,32);
            if(i++%2==0)r.style.backgroundColor=new StyleColor(Surface);
            var key=m.Str("key");
            bool lower=_data.Items("lower").Any(k=>k.ToString()==key)^(m.Num("weight")<0);
            var label=Text(r,m.Str("label")+(lower?" ↓":""),15,White);
            MetricHint(label,key,m.Num("weight")<0);
            float? pct=m.Num("pct");
            if(compare)
            {
                void Stat(string value,float? rating,int index)
                {
                    var cell=Row(r,28);cell.style.width=width;cell.style.marginLeft=cell.style.marginRight=4;
                    Text(cell,value,Compact?12:14,Series[index]);
                    var badge=GradeBadge(cell,rating);
                    badge.text=rating?.ToString("0")??"—";
                    badge.style.width=30;badge.style.fontSize=12;
                    badge.style.marginLeft=badge.style.marginRight=0;
                }
                Stat(m.Display("value",currency:false),pct,0);
                int otherIndex=0;
                foreach(var other in m.Items("others"))
                {
                    var rating=m.Field("scores")[otherIndex++];
                    Stat(other.ValueKind==JsonValueKind.Number?other.GetDouble().ToString("0.###"):"—",
                        rating.ValueKind==JsonValueKind.Number?rating.GetSingle():null,otherIndex);
                }
            }
            else
            {
                Text(r,m.Display("value",currency:false),15,White,84);
                var track=new VisualElement();Grow(track);
                track.style.height=7;
                track.style.backgroundColor=new StyleColor(Line);
                r.Add(track);
                if(pct!=null)
                {
                    var bar=new VisualElement();
                    bar.style.height=7;
                    bar.style.width=Length.Percent(Math.Clamp(pct.Value,0,100));
                    bar.style.backgroundColor=new StyleColor(Rating(pct));
                    track.Add(bar);
                }
            }
            if(!compare)GradeBadge(r,pct);
        }
        if(i==0)Text(Row(list,42),"No statistics available for this player and season.",15,Muted);
        if(State.View=="Report")
        {
            var highlights=_data.Items("metrics").Where(m=>m.Num("pct")!=null && m.Num("weight")!=null)
                .OrderByDescending(m=>m.Num("pct")).ToArray();
            if(highlights.Length>=4)
            {
                var area=Row(stats,118);
                foreach(var (title,items) in new[]{("Highest scores",highlights.Take(2)),("Lowest scores",Enumerable.Reverse(highlights).Take(2))})
                {
                    var section=Box(area);
                    Title(section,title);
                    foreach(var item in items)
                    {
                        var line=Row(section,31);
                        MetricHint(Text(line,item.Str("label"),14,White),item.Str("key"),item.Num("weight")<0);
                        GradeBadge(line,item.Num("pct"));
                    }
                }
            }
        }
        var league=p.Field("leagueStats");
        if(league.ValueKind==JsonValueKind.Object)
        {
            Title(stats,"League   ·   "+p.Str("league"));
            var r=Row(stats,30);
            foreach(var (label,key) in new[]{("Apps","Appearances"),("Goals","Goals"),("Asts","Assists"),("xG","ExpectedGoals"),("xA","ExpectedAssists"),("Avg Rat","AverageRating")})
            {
                var metric=key switch{"Appearances"=>"apps","Goals"=>"goals","Assists"=>"assists",
                    "ExpectedGoals"=>"xg","ExpectedAssists"=>"xa",_=>"avg_rating"};
                if(key=="AverageRating")
                {
                    MetricHint(Text(r,label,14,Muted,63),metric);
                    GradeBadge(r,league.Num(key),true);
                }
                else MetricHint(Text(r,label+"  "+(league.Num(key)?.ToString("0.##")??"—"),14,White),metric);
            }
        }
    }
    private void Progression(VisualElement host)
    {
        var box=Box(host);
        var rows=_data.Items("history").ToArray();
        var other=_data.Items("comparisonHistory").ToArray();
        string measure=State.Get("progress","pair");
        string Label(string k)=>k=="pair"?"Position pair":MetricName(k);
        var choice=_data.Pairs("labels").Select(p=>p.Name).OrderBy(MetricName).Prepend("score").Prepend("pair");
        var controls=Row(box,40);
        MetricHint(Add(controls,Label(measure)+"  ⌄",()=>Pick("Career metric",choice,k=>{
            Opt["progress"]=k;Refresh();
        },Label,k=>k==measure)),measure);
        Text(controls,_data.Field("player").Str("name"),16,Series[0],215);
        if(other.Length>0)
        {
            var rival=_data.Items("compare").First();
            Text(controls,"vs   "+rival.Str("name"),16,Series[1],235);
        }
        Text(controls,_data.Str("active")=="True"?State.Get("competition","All competitions")+"   ·   Previous seasons, league only":"League history",14,Muted);
        var fields=(measure=="pair"?_data.Items("pair").Select(k=>k.ToString()):new[]{measure}).Append("score").Distinct().ToArray();
        if(rows.Length>1)
        {
            var plots=Row(box,0);
            plots.style.height=Length.Percent(48);
            plots.style.alignItems=Align.Stretch;
            foreach(var key in fields)
            {
                var area=Box(plots);
                MetricHint(Title(area,MetricName(key)+(_data.Items("lower").Any(k=>k.ToString()==key)?"   ↓":"")+(key=="score"?"   ·   "+_data.Str("activeRole"):"")),key);
                Trend(area,Enumerable.Reverse(rows).ToArray(),Enumerable.Reverse(other).ToArray(),key);
            }
        }
        else Text(Row(box,40),"Only one season available.",14,Muted);
        var keys=new[]{"season","club","minutes","apps","goals","assists","avg_rating"}.Concat(fields).Distinct().ToArray();
        var header=Row(box,38);
        foreach(var k in keys)
        {
            var label=Text(header,MetricName(k),14,Muted);
            MetricHint(label,k);
        }
        var list=Scroll(box);
        for(int i=0;i<rows.Length;i++)
        {
            void Values(JsonElement item,Color tone)
            {
                var line=Row(list,29);
                if(i%2==0)line.style.backgroundColor=new StyleColor(Surface);
                foreach(var k in keys)Text(line,item.Display(k),14,tone);
            }
            Values(rows[i],other.Length==0?White:Series[0]);
            if(other.Length>i)Values(other[i],Series[1]);
        }
    }
    private void Facts(VisualElement host,JsonElement p)
    {
        var area=Row(host,0);Grow(area);area.style.minHeight=0;area.style.marginTop=9;
        var left=Remember(Box(area),"player-details");
        var right=Remember(Box(area),"player-contract");
        void Section(VisualElement list,string title,string fields)
        {
            var keys=fields.Split(' ');
            Title(list,title);
            int count=0;
            foreach(string key in keys)
            {
                if(p.Display(key)=="—")continue;
                var row=Row(list,32);
                if(count++%2==0)row.style.backgroundColor=new StyleColor(Surface);
                MetricHint(Text(row,MetricName(key),14,Muted,Compact?165:235),key);
                var value=p.Display(key);
                if(key=="height_cm"&&p.Num(key) is float cm)
                {
                    int inches=(int)Math.Round(cm/2.54);
                    value+=$" cm   ·   {inches/12}′ {inches%12}″";
                }
                var detail=Text(row,value,15,key=="contract_end"&&p.Str("status").Contains("Expiring soon")?Series[2]:White);
                detail.pickingMode=PickingMode.Position;detail.tooltip=detail.text;
            }
            if(count==0)Text(Row(list,36),"No data available for this season.",14,Muted);
        }
        Section(left,"Player","nation second_nations age height_cm foot positions accomplished traits hg_nations hg_managed_club hg_managed_nation");
        Section(left,"League and club","club league club_rep league_avg_rep club_league_pos club_league_size club_ppg club_est_poss_pct club_join_date club_tenure_yrs");
        Section(left,"Season","apps starts minutes goals assists avg_rating save_pct clean_sheet_pct");
        Section(left,"Form and experience   ·   "+_data.Str("archiveDate"),"avail_mins_pct home_rating away_rating rating_std big_game_rating cont_minutes cont_avg_rating intl_minutes intl_avg_rating");
        Section(right,"Contract   ·   "+_data.Str("archiveDate"),"value wage contract_end release_clause release_clause_type relegation_clause non_promotion_clause club_option_ext bargain_clause clause_active_trigger clause_discount_pct on_loan loan_parent squad_status");
        Section(right,"Availability","injury_risk injuries_total injuries_match injuries_training injuries_12m injuries_major last_injury suspended");
        Section(right,"Projection and value","projection_target verdict origin_rep target_rep projection_step projection_proxy inferred_league league_rep_source sample_transfers tracking_reliable proj_league_score proj_league_delta proj_avg_rating proj_npxg_xa_p90 wage_efficiency value_efficiency");
    }
}
