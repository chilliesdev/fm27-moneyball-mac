using System;
using System.Collections.Generic;
using System.Linq;
using FM.UI;
using SI.Bindable;
using SI.Core;
using UnityEngine;

namespace FM27MoneyballButton;

// One-shot reads run on Unity's thread. One delegate per property, shared by all
// players. The callback argument owns the person reference until the reply.
internal sealed partial class LiveFeed
{
    private sealed class Read
    {
        internal int Index, Left;
        internal float Start;
        internal PersonReference Person;
        internal Batch Row;
        internal string Id;
        internal string Kind;
        internal Bindings.Key Key;
        internal int Club, Apps;
        internal double? Minutes,Rating;
        internal bool Valid, Measured, Shared, Failed, NoDivision, FirstProbe;
    }

    private static readonly string[] Identify={"IsPlayer"};
    private static readonly string[] Check={"UniqueId","Minutes","Club"};
    private static readonly string[] Watch={"Minutes"};
    private static readonly string[] Fingerprint={"Minutes","OverallAverageRating"};
    private static readonly string[] RollbackCheck={"UniqueId","Minutes","OverallAverageRating"};
    private static readonly string[] RollbackIdle={"UniqueId","Minutes"};
    internal readonly List<string> Verified=new();
    private bool _rollback;
    private int _session;
    private HashSet<int> _knownClubs=new();
    private Dictionary<int,string> _leagueSamples=new();
    private static readonly string[] Validate={"OverallAverageRating","OverallGoals","OverallAssists","ExpectedGoals","ExpectedAssists"};
    private static readonly string[] Bio={"IsPersonFemale","Name","Age","BestPositionShortString","NaturalPositionShortString","Nation.Name","Regenerated"};
    private static readonly string[] Team={"Team.Club.ShortName","Team.Club.UniqueId","Division.Name","Division"};
    private static readonly string[] Performance=(Stats+" IsGoalkeeper").Split(' ');
    private readonly Dictionary<string,Bindings.ValueChangedWithArgCallback> _handlers=new();
    private readonly Dictionary<string,Il2CppSystem.ReadOnlySpan<char>> _paths=new();
    private readonly List<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<char>> _pathStorage=new();
    private readonly Queue<Bindings.Key> _release=new();
    private readonly Dictionary<IntPtr,Read> _reads=new();
    private readonly Queue<(IntPtr ptr,float start)> _expires=new();
    private readonly HashSet<int> _retryChecks=new();
    private readonly Queue<int> _repairs=new();
    private float _readTime;
    private Dictionary<int,PlayerRecord> _records=new();
    private readonly Queue<int> _inspect=new(), _detail=new(), _urgent=new(), _verify=new();
    private WorldCache _cache;
    private Queue<int> _genderChecks=new();
    private readonly HashSet<string> _visible=new();
    private readonly Queue<int> _priority=new();
    internal bool UpdatingMatches=>_fixturePass;
    internal void WatchPage(IEnumerable<string> ids)
    {
        _visible.Clear();
        foreach(string id in ids)
            if(!string.IsNullOrEmpty(id))_visible.Add(id);
    }
    private bool Visible(PlayerRecord row)=>_squad.ContainsKey(row.Index)||_player==row.Index||_visible.Contains(row.Id);

    private int _frames,_fields,_verified;
    private int _idleFrames;
    private float _idleStart;
    private double _work;
    private int _incomplete,_hits,_logged;
    internal float FirstResultAt;
    private float _changedAt;
    private string _observed="",_directoryDate="";
    private PanelManager _owner;

    private string _created="";
    private float _waitingSince;
    private bool _started, _restored;
    private FrameBudget _budget=new();
    internal bool Restored => _restored;
    internal float StartupSeconds=>Time.realtimeSinceStartup-_waitingSince;
    internal bool PriorityChanged, CheckpointDue;
    internal bool Starting => !_started;
    internal string Identity => _created.Length==0 || Club.Length==0 || _squad.Count<3 ? null :
        _created+"|"+Club+"|"+_clock+"|"+string.Join(",",_squad.OrderBy(p=>p.Key).Select(p=>p.Key+"="+p.Value));

    internal void Begin(PlayerDirectory directory)
    {
        if(_started)return;
        if(_waitingSince==0)_waitingSince=_now;
        _started=true;
        _nextRead=0;
        _scanThrough=directory?.ScanThrough??0;
        if(_scanThrough>0)_directory=directory.Scan;
        if(_scanThrough>0)Plugin.Logger.LogInfo($"World scan through at least {_scanThrough:N0}. No old results imported.");
        if(directory?.Roster.Count>0)
        {
            _records=directory.Records;_genderChecks=directory.GenderChecks;
            _roster=directory.Roster;
            _restored=true;
            _rollback=directory.Rollback;
            _knownClubs=directory.Clubs;
            _leagueSamples=directory.LeagueSamples;
            _discovering=false;
            _directory.High=_roster.Max();
            if(directory.Fixtures)
            {
                _checking=false;_passes=1;
                _again=float.PositiveInfinity;
                _passClock=directory.Previous.Split('|')[2];
                _directoryDate=_passClock.Split('/')[0];
                Status=$"Live   ·   {_records.Count:N0} players";
                Plugin.Logger.LogInfo($"Fixture restore · {_records.Count:N0} players · 0 world player checks");
                _idleStart=_now;
                IndexTeams(directory.Calendar);
            }
            else _end=_roster.Count;
            WorldChanged=true;
            if(_checking)Status=$"Checking saved rankings   ·   {_roster.Count:N0} players";
        }
        Plugin.Logger.LogInfo($"World start · {_roster.Count:N0} restored · {_now-_waitingSince:0.00}s");
    }
    private readonly Queue<(int index,bool attached)> _bio=new();
    private List<int> _roster=new();
    private DirectoryScan _directory=new();
    private int _scanThrough,_end,_scan,_outstanding,_passes,_updated,_errors;
    private float _now,_again,_began,_progress;
    private string _clock="",_passClock="";
    private bool _discovering=true,_checking=true;
    internal bool WorldChanged;
    internal string Status {get;private set;}="";
    internal int Players=>_records.Count;
    internal string DirectoryDate=>_directoryDate;
    internal bool Provisional=>_passes==0 || _incomplete>0;
    internal bool Synced=>!Provisional && !_checking && !_discovering && _passClock==_clock && _directoryDate==Date;
    internal readonly List<string> Removed=new();

    private void ClearWorld()
    {
        if(_passes==0)_cache?.Save();
        _budget=new();
        _release.Clear();
        _knownClubs=new();_leagueSamples=new();_rollback=false;Verified.Clear();_created="";_started=_restored=PriorityChanged=CheckpointDue=false;_waitingSince=0;
        _reads.Clear();_expires.Clear();_retryChecks.Clear();_repairs.Clear();_readTime=0;_records=new();_inspect.Clear();_detail.Clear();_roster=new();_bio.Clear();
        _visible.Clear();_priority.Clear();_genderChecks.Clear();_urgent.Clear();_verify.Clear();_cache=null;_owner=null;
        _idleFrames=0;_idleStart=0;
        _frames=_fields=_verified=0;_work=0;
        _hits=_logged=_incomplete=0;_observed=_clock=_directoryDate="";FirstResultAt=_changedAt=0;
        _directory=new();_end=_scan=_outstanding=_passes=_updated=_errors=0;
        _again=_began=_progress=0;_clock=_passClock=Status="";
        _discovering=_checking=true;Removed.Clear();WorldChanged=false;
    }

    private void Send(int index,string kind,string[] fields,bool team=false,bool firstProbe=false)
    {
        var person=new PersonReference(index);
        var r=new Read{Index=index,FirstProbe=firstProbe,Start=_readTime,Kind=kind,Person=person,Left=fields.Length+(team?Team.Length:0)};
        if(kind is "bio" or "stats" or "verify")
        {
            r.Row=new Batch{Index=index};
            r.Row.Data.EnsureCapacity(kind=="bio"?16:kind=="verify"?Validate.Length:Performance.Length+2);
        }
        var ptr=person.Pointer;
        _reads.Add(ptr,r);
        _outstanding+=r.Left;
        _expires.Enqueue((ptr,_readTime));
        var source=TypedValue.CreateFromBoxed(person);
        // A multi-field read needs only one person root. Independent one-shot
        // leaves share that root until the last callback or timeout.
        r.Shared=r.Left>1;
        if(r.Shared)r.Key=BindingUtils.BuildRequest(_tree,source).Root;
        void Field(string name)
        {
            if(!_handlers.TryGetValue(name,out var receive))
            {
                receive=(Action<Bindings.Key,TypedValue,Il2CppSystem.Object>)((_,v,a)=>Reply(a.Pointer,name,v));
                _handlers.Add(name,receive);
            }
            if(!r.Shared)
            {
                r.Key=BindingUtils.Request(_tree,source,name,_owner,receive,person);
                return;
            }
            if(!_paths.TryGetValue(name,out var path))
            {
                var buffer=new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<char>(name.ToCharArray());
                _pathStorage.Add(buffer);
                _paths[name]=path=new(buffer);
            }
            _tree.BindOneShot(ref r.Key,ref path,_owner,receive,person);
        }
        foreach(var f in fields)Field(f);
        if(team)foreach(var f in Team)Field(f);
    }

    private void Reply(IntPtr ptr,string field,TypedValue value)
    {
        if(!_reads.TryGetValue(ptr,out var r))return;
        try
        {
            switch(field)
            {
                case "IsPlayer":
                    _directory.High=Math.Max(_directory.High,r.Index);
                    r.Valid=value?.AsString()=="True";
                    break;
                case "UniqueId":
                    var id=value?.AsString();
                    if(int.TryParse(id,out int uid)&&uid>0)
                    {
                        r.Valid=true;
                        r.Id=id;
                    }
                    break;
                case "Club":
                    r.Club=value?.Get()?.TryCast<ClubReference>()?.Index??0;
                    break;
                case "OverallAverageRating" when r.Kind=="fingerprint":
                    var rating=value?.Get()?.TryCast<DynamicReference>();
                    if(Number(Get(rating,"Count"))>0)r.Rating=Number(Get(rating,"PropertyValue"));
                    break;
                case "Minutes" when r.Kind!="stats":
                    var pair=value?.Get()?.TryCast<DynamicReference>();
                    if(Number(Get(pair,"Count")) is double apps)
                    {
                        r.Apps=(int)apps;
                        r.Minutes=apps>0?Number(Get(pair,"PropertyValue")):null;
                        r.Measured=true;
                    }
                    break;
                case "Nation.Name": case "Team.Club.ShortName": case "Division.Name": case "Team.Club.UniqueId":
                    r.Row.Data[field.Replace("Team.","")]=value?.AsString();break;
                case "Division":
                    r.NoDivision=value!=null && value.IsNull;
                    r.Row.Read(field,value);
                    break;
                default:
                    r.Row.Read(field,value);
                    // A null observation must also invalidate a previously non-null cache entry.
                    if(r.Kind=="verify")r.Row.Data.TryAdd(field,null);
                    break;
            }
        }
        catch(Exception e){r.Failed=true;if(++_errors<=3)Plugin.Logger.LogWarning("World "+field+" "+e.Message);}
        _outstanding--;
        if(--r.Left==0)
        {
            if(r.Shared)_release.Enqueue(r.Key);
            _reads.Remove(ptr);Finish(r);
        }
    }

    private void Publish(PlayerRecord p,Dictionary<string,object> data)
    {
        // A completed request owns its values. Transfer the dictionary once
        // and merge only if a second patch arrives during the same frame.
        data["Index"]=p.Index;
        if(!Changes.TryAdd(p.Id,data))
        {
            var dest=Changes[p.Id];
            foreach(var kv in data)dest[kv.Key]=kv.Value;
        }
        Changed=true;
    }

    private void Finish(Read r)
    {
        if(r.Kind=="find")
        {
            if(r.Failed)
            {
                _directory.Miss(r.Index,r.FirstProbe);
                if(_records.TryGetValue(r.Index,out var known))known.Complete=false;
                return;
            }
            if(r.Valid)_inspect.Enqueue(r.Index);
            else if(_records.Remove(r.Index,out var retired)){Removed.Add(retired.Id);Changed=true;}
            return;
        }
        _records.TryGetValue(r.Index,out var p);
        if(r.Kind=="fingerprint")
        {
            if(p==null)return;
            // Recheck identity and club before accepting a changed player.
            // A stable player needs no biography or full statistics request.
            if(r.Failed||r.Left!=0||!r.Measured||(_rollback&&r.Id!=p.Id))
            {
                p.Complete=false;
                if(_retryChecks.Add(r.Index))_repairs.Enqueue(r.Index);
                return;
            }
            if(p.Pending)return;
            if(p.Matches(r.Apps,r.Minutes,r.Rating,p.Apps>0))
            {
                p.Identified=true;
                if(!p.Complete && !p.Pending)
                {
                    Verified.Add(p.Id);p.Complete=true;_hits++;
                }
                return;
            }
            p.Complete=false;
            _inspect.Enqueue(r.Index);
            return;
        }
        if(r.Kind=="check")
        {
            if(!r.Valid || r.Failed){if(p!=null)p.Complete=false;return;}
            if(r.Club>0)
            {
                _knownClubs.Add(r.Club);
                if(_catalogued)AddClub(r.Club);
            }
            _verified++;
            if(p==null || p.Id!=r.Id)
            {
                if(p!=null)Removed.Add(p.Id);else _roster.Add(r.Index);
                _records[r.Index]=p=new PlayerRecord{Index=r.Index,Id=r.Id,Club=-1};
            }
            if(_restored && !p.Identified && _discovering && r.Measured &&
                p.Matches(r.Apps,r.Minutes,null,false) && p.Club==r.Club)
            {
                p.Complete=true;
                Verified.Add(p.Id);
            }
            p.Identified=true;
            if(!r.Measured)p.Complete=false;
            if(p.Club!=r.Club||!p.Described)
            {
                p.Club=r.Club;
                _bio.Enqueue((r.Index,r.Club>0));
                p.Complete=false;
            }
        }
        if(p==null)return;
        if(r.Kind=="bio")
        {
            p.Described=!r.Failed && r.Row.Data.ContainsKey("Name");
            if(!p.Described)return;
            r.Row.Data["ClubIndex"]=p.Club;
            if(p.Club>0&&r.Row.Data.GetValueOrDefault("Division.Name") is string league&&
                (r.Row.Division<0||_sampledLeagues.Add(r.Row.Division)))
                _leagueSamples[p.Index]=league.Split((char)2)[^1].Trim((char)1);
            r.Row.Data.TryAdd("Club.ShortName",null);
            r.Row.Data.TryAdd("Club.UniqueId",null);
            r.Row.Data.TryAdd("Division.Name",null);
            Publish(p,r.Row.Data);
            return;
        }
        if(r.Kind=="verify")
        {
            if(p.Urgent||!p.Pending)return;
            if(!r.Failed && r.Left==0 && _cache.TryRead(p.Id,p.Club,p.Apps,p.Minutes,r.Row.Data))
            {
                _hits++;
                p.Pending=false;p.Complete=true;
                r.Row.Data["NoGames"]=false;
                Publish(p,r.Row.Data);
            }
            else _detail.Enqueue(p.Index);
            return;
        }
        if(r.Kind=="stats")
        {
            p.Pending=false;p.Urgent=false;
            if(!PlayerDirectory.CompleteStats(r.Row.Data,r.Left,r.Failed))
            {
                _errors++;p.Complete=false;
                return;
            }
            _cache?.Store(p.Id,p.Club,p.Apps,r.Row.Data);
            p.Complete=true;
            r.Row.Data["NoGames"]=false;
            _updated++;
            Publish(p,r.Row.Data);
            if(_fixturePass)
            {
                if(Visible(p))PriorityChanged=true;
                if(_updated==1)
                {
                    FirstResultAt=_changedAt;
                    Plugin.Logger.LogInfo($"First result · {_now-_changedAt:0.000}s after FM clock · {_fields} fields");
                }
            }
            return;
        }
        if(!r.Measured)return;
        bool different=p.Minutes!=r.Minutes||p.Apps!=r.Apps;
        if(p.Complete && !different)return;
        if(different&&_fixturePass&&_squad.ContainsKey(r.Index))
        {
            _seen.Remove(r.Index);
            Enqueue(r.Index,p.Id);
        }
        p.Minutes=r.Minutes;p.Apps=r.Apps;
        if(p.Pending)
        {
            if(different&&!p.Urgent){p.Urgent=true;(Visible(p)?_priority:_urgent).Enqueue(p.Index);}
            return;
        }
        if(r.Apps==0)
        {
            p.Complete=true;
            Publish(p,new(){{"Minutes",null},{"NoGames",true}});
        }
        else
        {
            p.Pending=true;
            if(_restored||p.Complete||_passes>0){p.Urgent=true;(Visible(p)?_priority:_urgent).Enqueue(p.Index);}
            else if(_cache?.CanCheck(p.Id,p.Club,p.Apps,p.Minutes)==true)_verify.Enqueue(p.Index);
            else _detail.Enqueue(p.Index);
        }
    }

    private void WorldTick()
    {
        if(!Ready)return;
        _now=Time.realtimeSinceStartup;

        if(!_started)
        {
            if(_waitingSince==0)_waitingSince=_now;
            Status="Loading player list…";
            // Some careers have no managed team or do not expose DateCreated.
            if(_now-_waitingSince>4 && Identity==null)Begin(null);
            else return;
        }
        // A load screen or a suspended game gives FM no opportunity to
        // deliver replies. Count only time spent processing frames.
        _readTime+=PlayerDirectory.ReadInterval(Time.unscaledDeltaTime);
        _owner??=PanelManager.Instance;
        if(_clock!=_observed){_observed=_clock;_changedAt=_now;}
        if(_began==0&&_passes==0){_began=_now;_passClock=_clock;_directoryDate=Date;}
        var frameStart=System.Diagnostics.Stopwatch.GetTimestamp();
        while(_release.TryDequeue(out var root))_tree.Remove(ref root);
        double ms=_budget.Next(Time.unscaledDeltaTime,!_restored&&_passes==0,_jobs.Count>0);
        long ticks=(long)(System.Diagnostics.Stopwatch.Frequency*ms/1000);
        // Fixture requests and player reads compete for the same frame.
        bool playersWaiting=_inspect.Count+_detail.Count+_priority.Count+_urgent.Count+_priorityChecks.Count>0;
        FixtureTick(frameStart+(playersWaiting?ticks/3:ticks));
        while(_expires.TryPeek(out var item)&&_readTime-item.start>1.8f)
        {
            _expires.Dequeue();
            if(!_reads.TryGetValue(item.ptr,out var r)||r.Start!=item.start)continue;
            _reads.Remove(item.ptr);
            _outstanding-=r.Left;
            var expired=r.Key;
            if(_tree.TryGetNode(ref expired,out _))_tree.Remove(ref expired);
            if(r.Kind=="find")
            {
                _directory.Miss(r.Index,r.FirstProbe);
                if(_records.TryGetValue(r.Index,out var cached))cached.Complete=false;
            }
            else if(r.Kind=="bio" && PlayerDirectory.MissingDivisionName(r.Row.Data,r.Left,r.NoDivision))
            {
                // Finish still requires a valid name and no field errors.
                Finish(r);
            }
            else if(r.Kind=="check"||r.Kind=="bio")
            {
                // Never publish partial identities or overwrite a known
                // club with an unanswered field during a long frame.
                if(_records.TryGetValue(r.Index,out var stale))stale.Described=false;
                if(_retryChecks.Add(r.Index))_inspect.Enqueue(r.Index);
                else if(++_errors<=3)Plugin.Logger.LogWarning($"Incomplete {r.Kind} · {r.Left} outstanding · identity {r.Valid} · minutes {r.Measured}");
            }
            else Finish(r);
        }
        bool clockChanged=_clock!=_passClock||Date!=_directoryDate;
        // Continue can publish several clock ticks while the fixture screen
        // is being rebuilt. Wait for a settled tick before querying lineups.
        if(!_checking && (clockChanged ? _now-_changedAt>1.2f : _now>=_again))
        {
            if(clockChanged)_budget.RetryDelay(0,true);
            _checking=true;_hits=0;_logged=0;_scan=0;_updated=0;_began=_now;
            _frames=_fields=_verified=0;_work=0;
            CheckpointDue=false;_retryChecks.Clear();
            _end=0;
            _discovering=false;
            if(clockChanged&&FixtureIndex.NewSeason(Day(_directoryDate),Day(Date)))
            {
                // July resets the season totals, including players with no fixture.
                _session++;ResetFixtures();_knownClubs.Clear();_leagueSamples.Clear();
                _passes=0;_directory=new(){End=_directory.High+DirectoryScan.Page,High=_directory.High};_discovering=true;
                foreach(var record in _records.Values)record.Described=false;
            }
            else if(clockChanged)MatchesSince(_directoryDate);
            _directoryDate=Date;
            _passClock=_clock;
        }
        if(!_checking)
        {
            if(_idleStart>0 && _passes==1)
            {
                _idleFrames++;
                if(_now-_idleStart>=20)
                {
                    Plugin.Logger.LogInfo($"World idle · {_idleFrames/(_now-_idleStart):0.0} frames/s over {_now-_idleStart:0.0}s");
                    _idleStart=0;
                }
            }
            return;
        }
        // Count future callbacks as well as time spent sending requests.
        int limit=FrameBudget.FieldLimit(ms,Performance.Length);
        // Missing optional properties stay outstanding until their timeout.
        // Leave space for them without increasing the per-frame allowance.
        int budget=Math.Min(limit,Math.Max(0,640-_outstanding));
        int available=budget;
        var start=System.Diagnostics.Stopwatch.GetTimestamp();
        long deadline=frameStart+ticks;
        bool TimeLeft()=>System.Diagnostics.Stopwatch.GetTimestamp()<deadline;
        void Details(int cap)
        {
            while(cap-->0&&budget>=Performance.Length&&TimeLeft())
            {
                if(_priority.TryDequeue(out var first)||_urgent.TryDequeue(out first))
                {
                    if(!_records.TryGetValue(first,out var p)||!p.Pending||!p.Urgent)continue;
                    Send(first,"stats",Performance);budget-=Performance.Length;
                }
                else if(_verify.TryDequeue(out var verify))
                {
                    Send(verify,"verify",Validate);budget-=Validate.Length;
                }
                else if(_detail.TryDequeue(out var index))
                {
                    if(!_records.TryGetValue(index,out var p)||!p.Pending||p.Urgent)continue;
                    Send(index,"stats",Performance);budget-=Performance.Length;
                }
                else break;
            }
        }
        while(budget>0&&TimeLeft()&&_repairs.TryDequeue(out int repair))
        {
            _touched.Add(repair);Send(repair,"find",Identify);budget--;
        }
        // Recheck the currently visible players ahead of pending world details.
        while(budget>=Check.Length&&TimeLeft()&&_priorityChecks.TryDequeue(out var watched))
        {
            Send(watched,"check",Check);
            budget-=Check.Length;
        }
        // A match may finish during initial discovery. Give changed players
        // immediate service without starving new records on consecutive days.
        if(_priority.Count>0||_urgent.Count>0)Details(2);
        int n=0;
        // Drain each pipeline stage before discovering more people. Without
        // backpressure, biography and statistics queues grow to the world size.
        Details(2);
        n=0;
        while(budget>0&&n++<Math.Max(2,limit/18)&&TimeLeft()&&_bio.TryDequeue(out var b))
        {
            Send(b.index,"bio",Bio,b.attached);budget-=Bio.Length+(b.attached?Team.Length:0);
        }
        n=0;
        while(_discovering&&budget>0&&n++<Math.Max(4,limit/3)&&TimeLeft()
            &&_inspect.Count<1024&&_bio.Count<1024&&_detail.Count+_verify.Count<1024)
        {
            if(!_directory.Next(out int index,out bool first))break;
            Send(index,"find",Identify,firstProbe:first);budget--;
        }
        if(_discovering&&_directory.Cursor>_directory.End&&
            _directory.Finished(_reads.Values.Any(x=>x.Kind=="find"),
                Math.Max(_scanThrough,_squad.Count==0?0:_squad.Keys.Max()),_cache?.CachedCount??0))
        {
            _discovering=false;
            _roster.RemoveAll(i=>!_records.ContainsKey(i));
            Plugin.Logger.LogInfo($"World directory through {_directory.High:N0} · {_records.Count:N0} players");
        }
        n=0;
        while(budget>0 && n++<(_inspect.Count>0?Math.Max(4,limit/7):limit) && TimeLeft())
        {
            if(_inspect.TryDequeue(out int idx)){Send(idx,"check",Check);budget-=Check.Length;}
            else if(_scan<_end)
            {
                int index=_roster[_scan++];
                if(!_records.TryGetValue(index,out var record))continue;
                var fields=record.Apps>0?(_rollback?RollbackCheck:Fingerprint):(_rollback?RollbackIdle:Watch);
                Send(index,"fingerprint",fields);budget-=fields.Length;
            }
            else break;
        }
        Details(100);
        // Keep completed raw reads across match screen and game reloads.
        // Rankings remain provisional until the entire live pass succeeds.
        if(_passes==0 && _cache?.CheckpointDue==true)_cache.Save();
        if(ms>0)_budget.Finish(ms,(System.Diagnostics.Stopwatch.GetTimestamp()-frameStart)*1000.0/System.Diagnostics.Stopwatch.Frequency);
        _frames++;_fields+=available-budget;
        _work+=(System.Diagnostics.Stopwatch.GetTimestamp()-start)*1000.0/System.Diagnostics.Stopwatch.Frequency;
        if(!FixturesPending&&!_discovering&&_repairs.Count==0&&_priorityChecks.Count==0&&_inspect.Count==0&&_bio.Count==0&&_detail.Count==0&&_reads.Count==0&&
            _priority.Count==0&&_urgent.Count==0&&_verify.Count==0&&
            _scan>=_end)
        {
            _checking=false;_passes++;_again=float.PositiveInfinity;
            if(_passes==1)_idleStart=_now;
            WorldChanged=_passes==1||_updated>0||_incomplete>0;
            if(_passes==1)
            {
                PlayerDirectory.QueueIncomplete(_records,_repairs);
                IndexTeams();
            }
            else
            {
                foreach(var index in _touched)
                    if(_records.TryGetValue(index,out var row)&&(!row.Complete||!row.Described))_repairs.Enqueue(index);
            }
            if(_fixturePass)
            {
                Plugin.Logger.LogInfo($"Fixture updates · {_fixturesRead} team results · {_fallbacks} roster fallbacks · {_fixtures.Candidates.Count} candidates · {_verified} checked · {_updated} changed · {_fixtureErrors} errors");
                _fixturePass=false;
            }
            _incomplete=_repairs.Count;
            int retry=_budget.RetryDelay(_incomplete,false);
            if(retry>0)_again=_now+retry;
            if(Synced)
            {
                _cache?.Save();
                SaveCalendar();
                CheckpointDue=true;
            }
            Plugin.Logger.LogInfo($"Dispatch · {_work/Math.Max(1,_frames):0.00} ms/frame · {_fields:N0} fields");
            Plugin.Logger.LogInfo($"World pass {_passes} · {_passClock} · {_records.Count:N0} players · {_updated:N0} stat updates · {_hits:N0} checked cache hits · {_incomplete:N0} incomplete · {_errors} errors · {_frames/Math.Max(.01f,_now-_began):0.0} frames/s · {_now-_began:0.0}s");
        }
        if(_now>=_progress||!_checking)
        {
            if((int)(_now-_began)/20>_logged){
                _logged=(int)(_now-_began)/20;
                Plugin.Logger.LogInfo($"World · {Status} · {_frames} frames · {_work/_frames:0.00} ms dispatch/frame · {_fields:N0} fields · {_directory.Probes} references · {_updated} updates · {_hits} cache hits · {_outstanding} pending · {_errors} errors");
            }
            _progress=_now+1;
            Status=!_checking?(_incomplete>0?$"{_records.Count-_incomplete:N0} players   ·   {_incomplete:N0} pending":$"Live   ·   {_records.Count:N0} players"):_discovering?(_restored&&_passes==0?$"Checking players   ·   {_verified:N0} / {_records.Count:N0}":$"Finding players   ·   {_records.Count:N0}") :
                _repairs.Count>0?$"Retrying   ·   {_repairs.Count:N0} players":
                FixturesPending?$"Match results   ·   {_fixturesRead:N0} teams   ·   {_updated:N0} updated":
                _scan<_end?$"Checking players   ·   {_scan:N0} / {_end:N0}":
                _inspect.Count>0?$"Checking players   ·   {_inspect.Count:N0} remaining":
                _bio.Count>0?$"Reading profiles   ·   {_bio.Count:N0} remaining":
                $"Updating statistics   ·   {_detail.Count+_verify.Count+_urgent.Count:N0} remaining";
        }
    }
}
