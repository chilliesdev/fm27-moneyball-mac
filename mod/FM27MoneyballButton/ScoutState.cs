using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FM27MoneyballButton;

// FM may keep a large UI Toolkit panel when the Mac window is resized.
// Lay out the content in readable units, then scale the complete surface
// so the text, control bounds and pointer coordinates stay together.
internal readonly record struct Viewport(float Width,float Height,float Scale)
{
    internal static Viewport For(float panelWidth,float surfaceWidth,float surfaceHeight,int pixels)
    {
        float scale=pixels>0?Math.Clamp(panelWidth/Math.Max(875,pixels*.60f),1,2.5f):1;
        return new(surfaceWidth/scale,surfaceHeight/scale,scale);
    }
}

internal sealed class ScoutState
{
    private string _currentGroup="Squad";
    internal string Group
    {
        get=>_currentGroup;
        set
        {
            if(value==_currentGroup)return;
            _currentGroup=value;
            ResetChart();
        }
    }
    internal void ResetChart()
    {
        ClearZoom();
        foreach(string key in new[]{"x","y","fullRange","hiddenSeries"})Options.Remove(key);
    }
    internal void ClearZoom()
    {
        foreach(string key in new[]{"panX","panY","zoom","zoomHistory"})Options.Remove(key);
    }
    internal void Zoom(float scale,float fromX,float fromY,float toX,float toY)
    {
        float z=Read("zoom",1f),x=Read("panX",0f),y=Read("panY",0f);
        float next=Math.Clamp(scale*z,1,30);
        if(z==next)return;
        var history=Read("zoomHistory",new List<float[]>());
        history.Add(new[]{z,x,y});
        if(history.Count>16)history.RemoveAt(0);
        Options["zoomHistory"]=history;
        Options["panX"]=Math.Clamp(x+fromX/z-toX/next,0,1-1/next);
        Options["panY"]=Math.Clamp(y+fromY/z-toY/next,0,1-1/next);
        Options["zoom"]=next;
    }
    internal void UndoZoom()
    {
        var history=Read("zoomHistory",new List<float[]>());
        if(history.Count==0)return;
        var last=history[^1];
        history.RemoveAt(history.Count-1);
        Options["zoomHistory"]=history;
        Options["zoom"]=last[0];Options["panX"]=last[1];Options["panY"]=last[2];
    }
    internal string View="Rankings", Image="", Position="", Export="";
    internal int Page;
    internal Dictionary<string,object> Options=new()
    {
        ["bounds"]=new Dictionary<string,double?[]>{["minutes"]=new double?[]{900,null}}
    };
    private record Location(string View,string Group,string Image,string Position,int Page,string Options,float Scroll);
    private readonly List<Location> _back=new(),_forward=new();
    internal float Scroll;
    internal bool CanForward=>_forward.Count!=0;
    private Location Here()=>new(View,Group,Image,Position,Page,JsonSerializer.Serialize(Options),Scroll);
    internal void Visit()
    {
        if(_committed!=null)return;
        _back.Add(Here());
        if(_back.Count>64)_back.RemoveAt(0);
        _forward.Clear();
        Scroll=0;
    }
    internal bool Travel(bool forward)
    {
        if(_committed!=null){Finish(false);return true;}
        var from=forward?_forward:_back;
        if(from.Count==0)return false;
        (forward?_back:_forward).Add(Here());
        var target=from[^1];
        from.RemoveAt(from.Count-1);
        View=target.View;Group=target.Group;Image=target.Image;Position=target.Position;
        Page=target.Page;Scroll=target.Scroll;
        Options=JsonSerializer.Deserialize<Dictionary<string,object>>(target.Options);
        Sync();
        return true;
    }
    private Dictionary<string,object> _committed;
    private string _group, _view;
    internal void Edit(string editor)
    {
        if(_committed==null)
        {
            _group=Group;
            _view=View;
            _committed=Options;
            Options=JsonSerializer.Deserialize<Dictionary<string,object>>(JsonSerializer.Serialize(Options));
        }
        View=editor;
    }
    internal void Finish(bool apply)
    {
        if(_committed==null)return;
        if(!apply){Group=_group;Options=_committed;}
        else Page=0;
        View=_view;
        _committed=null;
    }
    internal static bool Currency(string key)=>key is "value" or "wage" or "release_clause";
    internal static string LimitLabel(string key,double? amount)
    {
        if(amount==null)return "";
        if(key=="contract")return amount.Value.ToString("0");
        return (Currency(key)?"£":"")+amount.Value.ToString("#,##0.##",System.Globalization.CultureInfo.InvariantCulture);
    }
    internal static IEnumerable<double> Suggestions(string key) => key switch
    {
        "value" or "release_clause"=>new double[]{0,10000,25000,50000,100000,250000,500000,750000,
            1000000,1500000,2000000,3000000,4000000,5000000,7500000,10000000,15000000,20000000,25000000,
            30000000,40000000,50000000,75000000,100000000,150000000,200000000},
        "wage"=>new double[]{0,250,500,1000,2000,3000,5000,7500,10000,15000,20000,25000,30000,40000,
            50000,60000,75000,100000,125000,150000,200000,250000,300000,400000,500000,750000,1000000},
        "minutes"=>new double[]{0,90,180,270,450,600,750,900,1200,1350,1500,1800,2250,2700,3150,3600,4050,4500},
        "age"=>Enumerable.Range(15,46).Select(i=>(double)i),
        "height_cm"=>Enumerable.Range(30,14).Select(i=>i*5d),
        "club_rep"=>Enumerable.Range(0,21).Select(i=>i*500d),
        "avg_rating"=>Enumerable.Range(20,21).Select(i=>i*.25),
        "goals" or "assists" or "apps"=>new double[]{0,1,2,3,5,10,15,20,25,30,40,50,60},
        "score"=>Enumerable.Range(0,21).Select(i=>i*5d),
        "injuries_12m"=>Enumerable.Range(0,21).Select(i=>(double)i),
        _=>Array.Empty<double>()
    };

    internal static bool TryLimit(string text,out double? value)
    {
        value=null;
        if(string.IsNullOrWhiteSpace(text))return true;
        text=text.Trim().TrimStart('£').ToUpperInvariant();
        double scale=text.EndsWith("M")?1000000:text.EndsWith("K")?1000:1;
        if(scale>1)text=text[..^1];
        if(!double.TryParse(text,System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,
            out var n)||!double.IsFinite(n*scale)||n<0)return false;
        value=n*scale;
        return true;
    }
    internal void RestrictClubs(IEnumerable<string> available)
    {
        var clubs=List("club").Intersect(available).ToList();
        if(clubs.Count==0)Options.Remove("club");else Options["club"]=clubs;
    }
    internal static bool ValidRange(string key,double? lo,double? hi)
    {
        if(lo>hi)return false;
        foreach(double? value in new[]{lo,hi})
        {
            if(value==null)continue;
            if(key is not ("avg_rating" or "score")&&!Currency(key)&&value%1!=0)return false;
            if(key=="score"&&value>100||key=="avg_rating"&&value>10||key=="age"&&value>100||
                key=="contract"&&(value<1000||value>9999))return false;
        }
        return true;
    }
    internal void ClearFilters(IEnumerable<string> facets)
    {
        foreach(var key in facets.Concat(new[]{"bounds","ranges","include","search","shortPosition","roster","rosterPosition","exclude","gender","leagueGroup","reconcileClubs"}))Options.Remove(key);
    }
    private static string FileName => Path.Combine(Plugin.DirectoryPath,"moneyball.preferences.json");
    private static Dictionary<string,string> _saved;
    internal static Dictionary<string,string> Saved => _saved ??= Load();
    private static Dictionary<string,string> Load()
    {
        try { if(File.Exists(FileName)) return JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(FileName)); }
        catch(Exception e){Plugin.Logger.LogWarning(e.Message);}
        return new();
    }
    internal void Save(string key,string value)
    {
        if(value==null) Saved.Remove(key); else Saved[key]=value;
        File.WriteAllText(FileName+".tmp",JsonSerializer.Serialize(Saved));
        File.Move(FileName+".tmp",FileName,true);
    }
    internal string Get(string key,string fallback="") => Options.TryGetValue(key,out var v)?v?.ToString()??fallback:fallback;
    internal bool On(string key) => Get(key)=="True";
    internal T Read<T>(string key,T fallback) => Options.TryGetValue(key,out var v)?
        v is T typed?typed:JsonSerializer.Deserialize<T>(v.ToString()):fallback;
    internal List<string> List(string key)=>Read(key,new List<string>());
    internal string Snapshot()
    {
        var options=Options.Where(kv=>kv.Key is not ("shortlist" or "notes" or "compare" or "sequence" or "pin" or "pinGroup" or "snapshots"))
            .ToDictionary(kv=>kv.Key,kv=>kv.Value);
        return JsonSerializer.Serialize(new{group=Group,view=View=="Scatter"||View=="Views"&&_view=="Scatter"?"Scatter":"Rankings",options});
    }
    internal void RestoreView(string json)
    {
        var view=JsonSerializer.Deserialize<JsonElement>(json);
        var options=JsonSerializer.Deserialize<Dictionary<string,object>>(view.Field("options").GetRawText());
        Finish(true);
        Group=view.Str("group");View=view.Str("view","Rankings");Page=0;
        Position=Image="";
        Options=options;
        Sync();
    }
    internal void SortBy(string key,bool append)
    {
        var primary=Get("sort",Group is "Search" or "Shortlist"?"":"score");
        if(!append||key==primary||primary=="")
        {
            Options["ascending"]=key==primary?!On("ascending"):key is "name" or "club";
            Options["sort"]=key;
            if(!append)Options.Remove("then");
            return;
        }
        var order=List("then");
        var i=order.FindIndex(item=>item[1..]==key);
        if(i<0)order.Add((key is "name" or "club"?"+":"-")+key);
        else order[i]=(order[i][0]=='+'?"-":"+")+key;
        Options["then"]=order;
    }
    internal void Pin(string id,string group)
    {
        Save("pin",id);Save("pinGroup",group);Sync();
    }
    internal void Sync()
    {
        foreach(string key in new[]{"pin","pinGroup"})
            if(Saved.TryGetValue(key,out var val))Options[key]=val;else Options.Remove(key);
        foreach(string key in new[]{"shortlist","compare"})
            Options[key]=JsonSerializer.Deserialize<List<string>>(Saved.GetValueOrDefault(key,"[]"));
        Options["snapshots"]=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(Saved.GetValueOrDefault("snapshots","{}"));
        Options["notes"]=JsonSerializer.Deserialize<Dictionary<string,string>>(Saved.GetValueOrDefault("notes","{}"));
    }
    internal void Note(string id,string text)
    {
        var notes=Read("notes",new Dictionary<string,string>());
        if(text=="")notes.Remove(id);else notes[id]=text;
        Options["notes"]=notes;
        Save("notes",JsonSerializer.Serialize(notes));
    }
    internal void ChangeShortlist(string id,JsonElement player=default)
    {
        var entries=List("shortlist");
        var snapshots=Read("snapshots",new Dictionary<string,JsonElement>());
        Saved["undoList"]=JsonSerializer.Serialize(entries);
        Saved["undoSnapshots"]=JsonSerializer.Serialize(snapshots);
        if(id==null){entries.Clear();snapshots.Clear();}
        else if(entries.Remove(id))snapshots.Remove(id);
        else
        {
            entries.Add(id);
            if(player.ValueKind==JsonValueKind.Object)
                snapshots[id]=JsonSerializer.SerializeToElement(player.EnumerateObject()
                    .Where(p=>p.Name is "img_id" or "name" or "club" or "gender" or "age" or "league" or "nation"
                        or "positions" or "position_groups" or "group" or "score" or "minutes" or "value" or "wage"
                        or "avg_rating" or "contract_end" or "foot" or "uid" or "club_img_id")
                    .ToDictionary(p=>p.Name,p=>p.Value));
        }
        Saved["snapshots"]=JsonSerializer.Serialize(snapshots);
        Save("shortlist",JsonSerializer.Serialize(entries));Sync();
    }
    internal void UndoShortlist()
    {
        if(!Saved.Remove("undoList",out var json))return;
        if(Saved.Remove("undoSnapshots",out var snapshots))Saved["snapshots"]=snapshots;
        Save("shortlist",json);Sync();
    }
    internal void Toggle(string key,string value)
    {
        var list=List(key);
        if(!list.Remove(value))
        {
            if(key=="compare" && list.Count>=4)return;
            list.Add(value);
        }
        Options[key]=list;
        if(key is "shortlist" or "compare") Save(key,JsonSerializer.Serialize(list));
    }
}
