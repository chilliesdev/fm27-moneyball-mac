using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FM.UI;
using FM.GamePlugin;
using SI.Bindable;
using SI.Bindable.Reference.Core;
using SI.Core;
using UnityEngine;
using Values = Il2CppSystem.Collections.Generic.List<SI.Core.TypedValue>;
using Node = SI.Bindable.Bindings.Node;
using Panel = SI.Bindable.Panel;

namespace FM27MoneyballButton;

// Read the same channels as FM's squad and player panels on the Unity thread.
// Only copy plain values across the worker boundary. Never retain a pooled TypedValue.
internal sealed partial class LiveFeed
{
    private const string Stats =
        "StartingAppearances SubAppearances Minutes OverallGoals OverallAssists OverallAverageRating ManOfMatch " +
        "ExpectedGoals NonPenaltyExpectedGoals ExpectedAssists ShotAttempts ShotsOnTarget ShotsOutsideBoxPer90 " +
        "FreeKickShots PenaltiesTaken PenaltiesScored PassAttempts PassCompleted ProgressivePasses KeyPasses " +
        "OpenPlayKeyPasses ChancesCreated CrossAttempts CrossesCompleted OpenPlayCrossesAttempted OpenPlayCrossesCompleted " +
        "DribblesMade Offsides DistanceRan SprintsPer90 HeaderAttempts HeaderCompleted KeyHeaders TackleAttempts " +
        "TackleCompleted KeyTackles Interceptions PossessionWon PossessionLost PressuresAttempted PressuresCompleted " +
        "Blocks ShotsBlockedDefending Clearances FoulsMade FoulsAgainst YellowCards RedCards GoalMistakes CleanSheets " +
        "Conceded SavesHeld SavesParried SavesTipped ExpectedGoalsPrevented TotalSavePercentage";
    private static readonly string[] Fields = (Stats + " Name Age BestPositionShortString NaturalPositionShortString Regenerated IsPersonFemale IsGoalkeeper Division SeasonStatsList Team.Club.ShortName Team.Club.UniqueId Division.Name Nation.Name").Split(' ');
    private static readonly string[] LeagueFields = "Appearances StartingAppearances Goals Assists AverageRating ExpectedGoals ExpectedAssists PlayerOfTheMatchAwards YellowCards RedCards".Split(' ');
    private static readonly Dictionary<string,uint> Keys = new();
    private readonly Dictionary<int,string> _squad = new();
    private readonly Dictionary<int,float> _seen = new();
    private readonly Queue<(int index,string id)> _pending = new();
    private readonly HashSet<int> _queued = new();
    private readonly List<Batch> _jobs = new();
    private Bindings _tree;
    private readonly Dictionary<string,string> _previous = new();
    private int _epoch;
    private int _player;
    private int _profileLookup;
    private string _profileId;
    private float _profileRetry;
    private float _nextRead;
    private bool _scoutUsed;
    private string _lastSquadClock="";
    internal string Date { get; private set; } = "";
    internal string Club { get; private set; } = "";
    internal string[] Squad => _squad.Values.ToArray();
    internal readonly Dictionary<string,Dictionary<string,object>> Changes = new();
    // A transiently empty FM binding after Continue does not confirm an old
    // managed squad. Unmanaged careers have no roster to wait for.
    internal bool ReadingProfiles => _jobs.Count>0 || _pending.Count>0 ||
        (_squad.Count>0 && _lastSquadClock!=_clock);
    internal bool Changed;
    internal bool Ready => Date.Length > 0;
    internal bool Processing => _tree!=null &&
        Child(Child(_tree.m_root,"game"),"GameProcessing")?.Value?.AsString()=="True";

    private static Node Child(Node parent, string name)
    {
        for (var p=parent?.FirstChild; p!=null; p=p.NextSibling)
            if (p.Name==name) return p;
        return null;
    }

    private static TypedValue Get(DynamicReference row, string name)
    {
        if (row == null) return null;
        if (!Keys.TryGetValue(name,out var id))
            {
                var e = row.GetEnumerator();
                while (e.MoveNext())
                {
                    var key=e.Current.Key;
                    if (PropertyIdentifierSet.Instance.HasID(key))
                        Keys[PropertyIdentifierSet.Instance.GetInfo(key).Name]=key;
                }
                if (!Keys.TryGetValue(name,out id)) return null;
            }
        return row.TryGetValue(id,out var value) && value != null && !value.IsNull ? value : null;
    }

    private static double? Number(TypedValue value) =>
        value != null && !value.IsNull && double.TryParse(value.AsString(),NumberStyles.Float,
            CultureInfo.InvariantCulture,out double n) && double.IsFinite(n) ? n : null;

    private sealed class Batch
    {
        public int Index, Epoch, Replies, StatReplies, Division = -1;
        public string Id;
        public float Start;
        public readonly Dictionary<string,object> Data = new();
        public Dictionary<int,Dictionary<string,double?>> Competitions;

        public void Read(string key, TypedValue value)
        {
            if (value == null || value.IsNull) return;
            switch(key)
            {
                case "Name": case "BestPositionShortString": case "IsGoalkeeper":
                case "IsPersonFemale": case "Regenerated": case "NaturalPositionShortString":
                case "Nation.Name": case "Team.Club.ShortName": case "Team.Club.UniqueId": case "Division.Name":
                    Data[key.Replace("Team.","")] = value.AsString(); break;
                case "Age": Data[key] = Number(value); break;
                case "Division":
                    Division=value.Get().TryCast<CompReference>()?.Index??-1;
                    if(Division>=0)Data["DivisionIndex"]=Division;
                    break;
                case "SeasonStatsList":
                    Competitions ??= new();
                    var rows = value.Get().TryCast<Values>();
                    for (int i=0;rows!=null && i<rows.Count;i++)
                    {
                        var row = rows[i]?.Get()?.TryCast<DynamicReference>();
                        int comp = Get(row,"Competition")?.Get()?.TryCast<CompReference>()?.Index ?? -1;
                        if (comp < 0) continue;
                        Competitions[comp] = LeagueFields.ToDictionary(k=>k,k=>Number(Get(row,k)));
                    }
                    break;
                default:
                    var pair = value.Get()?.TryCast<DynamicReference>();
                    // Count zero means FM has no observations for this field.
                    Data[key] = Number(Get(pair,"Count"))>0 ? Number(Get(pair,"PropertyValue")) : null;
                    break;
            }
        }
    }

    internal void Reset()
    {
        _epoch++;
        _session++;ResetFixtures();ClearWorld();
        _tree = null;
        _profileLookup=0;_profileId=null;_profileRetry=0;
        Date = Club = "";
        _player = 0; _nextRead=0; _lastSquadClock=""; _scoutUsed=false;
        _pending.Clear(); _queued.Clear(); _seen.Clear(); _squad.Clear(); _jobs.Clear(); Changes.Clear(); _previous.Clear();
        Changed = true;
    }

    internal void Scan(Panel title, Panel report, string portrait, string club)
    {
        if(_tree==null)
        {
            _tree=PanelManager.Instance.Build(title.PanelID,title.Key,null,null,default).Bindings;
            var session=_tree.Pointer;
            Action<Bindings.Key,TypedValue> created=(_,value)=>{
                if(_tree?.Pointer==session && !string.IsNullOrEmpty(value?.AsString()))
                {
                    _created=value.AsString();
                    _cache=new WorldCache(Performance,_created);
                }
            };
            BindingUtils.Request(_tree,TypedValue.CreateFromBoxed(GameReference.Instance),"DateCreated",PanelManager.Instance,created);
        }
        var root = _tree.m_root;
        var day = Child(Child(root,"game"),"CurrentGameDay")?.Value;
        if (day == null || day.IsNull) return;
        var dt = GameDate.ToDateTime(day.Get().Unbox<GameDate>());
        var date = $"{dt.Year:D4}-{dt.Month:D2}-{dt.Day:D2}";
        _clock=date+"/"+Child(Child(root,"game"),"CurrentGameDate")?.Value?.AsString();
        bool newDay = date != Date || club != Club;
        if (_clock != _lastSquadClock) _nextRead = 0;
        if (newDay)
        {
            _epoch++;
            _pending.Clear(); _queued.Clear(); _jobs.Clear();
            Date = date;
            Club = club;
            Changed = true;
        }
        int index=ProfileIndex(report);
        if(index<=0&&portrait.Length>0)index=ViewedPlayer();
        if (index > 0 && portrait.Length>0 && (index != _player || Due(index,12)))
            Start(index,portrait);
        _player = index;
        if (!newDay && Time.unscaledTime < _nextRead) return;
        _nextRead = Time.unscaledTime + 2;
        Node cache=null;
        for(var p=root.FirstChild;p!=null;p=p.NextSibling)
            if(p.Name?.StartsWith("GameStateCache",StringComparison.Ordinal)==true){cache=p;break;}
        foreach (var part in new[]{"Manager","Club","MainTeam","Players","ListLoader0"}) cache=Child(cache,part);
        if(cache?.FirstChild==null) return;
        var current = new Dictionary<int,string>();
        for(var p=cache.FirstChild;p!=null;p=p.NextSibling)
        {
            var person=p.Value?.Get()?.TryCast<PersonReference>();
            var id=Child(p,"UniqueId")?.Value?.AsString();
            if(person==null || string.IsNullOrEmpty(id) || !id.All(char.IsDigit)) continue;
            current[person.Index]=id;
        }
        if(current.Count==0) return;
        _lastSquadClock=_clock;
        bool rosterChanged=current.Count!=_squad.Count || current.Any(x=>_squad.GetValueOrDefault(x.Key)!=x.Value);
        if(rosterChanged)
        {
            foreach(var item in current)
                if(_squad.GetValueOrDefault(item.Key)!=item.Value)_seen.Remove(item.Key);
            _squad.Clear();
            foreach(var entry in current) _squad.Add(entry.Key,entry.Value);
            Changed=true;
        }
        // Lineups refresh match participants. Only read new arrivals here.
        // First allow the worker to identify an exact roster match. Avoid
        // duplicate full profiles on a cached load. Transfers still get read.
        if(_started || _scoutUsed)
            foreach(var entry in current)
            {
                if(!rosterChanged && !_scoutUsed && _restored &&
                    _records.TryGetValue(entry.Key,out var saved) && saved.Id==entry.Value && saved.Complete)continue;
                Enqueue(entry.Key,entry.Value,float.PositiveInfinity);
            }
    }

    // The portrait belongs to Overview. The panel argument belongs to the
    // player across every subpage, including tabs with a different header.
    internal int ViewedPlayer()
    {
        if(_tree==null)return 0;
        var tabs=Child(_tree.m_root,"gameworldsubtabsandbookmarks");
        return Child(tabs,"CurrentViewedPlayer")?.Value?.Get()?.TryCast<PersonReference>()?.Index??0;
    }

    internal int ProfileIndex(Panel panel)
    {
        if(panel==null||_tree==null)return 0;
        var key=panel.Key;
        return Child(_tree.GetNode(ref key)?.TryCast<Node>(),"Player")?.Value?.Get()?.TryCast<PersonReference>()?.Index??0;
    }
    internal string ProfileId(int index,string portrait)
    {
        var known=_squad.GetValueOrDefault(index)??_records.GetValueOrDefault(index)?.Id;
        if(known!=null)return known;
        if(portrait!=""||_tree==null)return portrait;
        // An opponent can be outside the scanned directory and have no
        // portrait. Ask FM for this player's ID without waiting for a scan.
        if(_profileLookup!=index)
        {
            _profileLookup=index;
            _profileId=null;
            _profileRetry=0;
        }
        if(_profileId==null&&Time.unscaledTime>=_profileRetry)
        {
            _profileRetry=Time.unscaledTime+5;
            int epoch=_epoch;
            Action<Bindings.Key,TypedValue> receive=(_,value)=>{
                var id=value?.AsString();
                if(epoch==_epoch&&_profileLookup==index&&int.TryParse(id,out int uid)&&uid>0)
                    _profileId=id;
            };
            BindingUtils.Request(_tree,TypedValue.CreateFromBoxed(new PersonReference(index)),
                "UniqueId",PanelManager.Instance,receive);
        }
        return _profileId??"";
    }
    private bool Due(int index,float seconds) => !_seen.TryGetValue(index,out var t) || Time.unscaledTime-t>seconds;

    internal void Enqueue(int index,string id,float seconds=120)
    {
        if(index>0 && Due(index,seconds) && _queued.Add(index)) _pending.Enqueue((index,id));
    }

    private void Start(int index,string id)
    {
        if(_jobs.Any(j=>j.Index==index)) return;
        _seen[index]=Time.unscaledTime;
        var job=new Batch{Index=index,Id=id,Epoch=_epoch,Start=Time.unscaledTime};
        _jobs.Add(job);
        Request(job,"UniqueId");
    }

    private void Request(Batch job,string field)
    {
        Action<Bindings.Key,TypedValue> receive=(_,value)=>{
            if(job.Epoch!=_epoch) return;
            try
            {
                if(field=="UniqueId")
                {
                    if(value?.AsString()==job.Id) job.Replies=1;
                    else job.Replies=-1;
                }
                else
                {
                    job.Read(field,value);
                    job.Replies++;
                    if(Array.IndexOf(Performance,field)>=0)job.StatReplies++;
                }
            }
            catch(Exception e){job.Epoch=-1;job.Replies=-1;Plugin.Logger.LogWarning("Moneyball field "+field+": "+e.Message);}
        };
        BindingUtils.Request(_tree,TypedValue.CreateFromBoxed(new PersonReference(job.Index)),field,
            PanelManager.Instance,receive);
    }

    internal void Tick()
    {
        if(_tree==null) return;

        int budget=24;
        for(int i=_jobs.Count-1;i>=0;i--)
        {
            var job=_jobs[i];
            var age=Time.unscaledTime-job.Start;
            if(job.Replies==1)
            {
                job.Replies++;
                foreach(string field in Fields) Request(job,field);
                break;
            }
            if(job.Replies>=0 && job.Replies<Fields.Length+2 && age<5) continue;
            _jobs.RemoveAt(i);
            job.Epoch=-1;
            // A late optional profile field is harmless. Never let partial
            // statistics replace a complete world read after a timeout.
            if(!PlayerDirectory.CompleteStats(job.Data,Performance.Length-job.StatReplies,job.Replies<2))continue;
            Dictionary<string,double?> league=null;
            if(job.Competitions?.TryGetValue(job.Division,out league)==true) job.Data["League"]=league;
            var signature=string.Join("|",job.Data.OrderBy(p=>p.Key).Select(p=>p.Key+"="+p.Value))+
                System.Text.Json.JsonSerializer.Serialize(league);
            if(_previous.GetValueOrDefault(job.Id)==signature) continue;
            PriorityChanged=true;
            _previous[job.Id]=signature;
            if(!Changes.TryGetValue(job.Id,out var values))Changes[job.Id]=values=new();
            foreach(var kv in job.Data)values[kv.Key]=kv.Value;
            values["Index"]=job.Index;
            values["NoGames"]=false;
            Changed=true;
        }
        while(_jobs.Count<4 && --budget>0 && _pending.TryDequeue(out var item))
        {
            _queued.Remove(item.index);
            if(Due(item.index,10)) Start(item.index,item.id);
        }
        WorldTick();
    }
}
