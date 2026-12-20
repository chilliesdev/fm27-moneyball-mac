using DateTime=System.DateTime;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FM.GamePlugin;
using FM.UI;
using SI.Bindable;
using SI.Core;
using UnityEngine;
using Values = Il2CppSystem.Collections.Generic.List<SI.Core.TypedValue>;

namespace FM27MoneyballButton;

internal sealed partial class LiveFeed
{
    // All references and pooled return values stay on Unity's thread.
    // Only integer team indexes, fixture dates and player indexes survive a reply.
    private enum Fetch { Teams, Men, Women, Next, Last, Home, Away, Roster, Division, PromotionDivision, RelegationDivision, Nation, Reputation, Continent, Gender, Name, IsPersonFemale }
    private readonly record struct RequestItem(Fetch Field,int Index,uint Stamp=0);
    private readonly Queue<RequestItem> _schedule=new(), _results=new(), _leagueReads=new();
    private bool _loadingLeagues;
    private readonly Dictionary<IntPtr,(RequestItem item,Bindings.Key key,float time,Il2CppSystem.Object source)> _waiting=new();
    private readonly Queue<(IntPtr id,float time)> _timeouts=new(),_dates=new();
    private readonly HashSet<int> _clubs=new(), _nations=new(), _continents=new();
    private Dictionary<int,int> _clubByTeam=new();
    private readonly Dictionary<int,int> _leagueNation=new();
    private readonly Queue<RequestItem> _lineups=new();
    private bool _reused;
    private bool _leagueDetailsDeferred;
    internal void OpenScout()
    {
        if(!_scoutUsed)_nextRead=0;
        _scoutUsed=true;
        if(!_leagueDetailsDeferred)return;
        _leagueDetailsDeferred=false;
        _priming=true;
        _lastCalendarLog=_primeTime=_now;
        QueueDivisions();
    }
    private float _lastCalendarLog;
    private void SaveCalendar()
    {
        if(_priming||!Synced||_clubByTeam.Count==0||Identity is not string identity)return;
        var entries=new (int,int,long,uint)[_clubByTeam.Count];
        int i=0;
        foreach(var (team,club) in _clubByTeam)
            entries[i++]=(team,club,_fixtures.Next.GetValueOrDefault(team).Ticks,_fixtures.Previous(team));
        _=FixtureCalendar.Store(ScoutWorker.CalendarPath,identity,entries);
    }
    private readonly HashSet<int> _sampledLeagues=new();
    private readonly Dictionary<int,List<int>> _divisionClubs=new();
    private readonly Dictionary<int,string> _leagueNames=new();
    private readonly Dictionary<int,double> _leagueRep=new(), _coefficients=new();
    private readonly Dictionary<(int,uint),int> _sides=new();
    private readonly Dictionary<int,int> _division=new(),_up=new(),_down=new(),_levels=new();
    private readonly Dictionary<int,string> _nationNames=new();
    private readonly HashSet<int> _europe=new(),_playable=new(),_women=new();
    private readonly Queue<int> _priorityChecks=new();
    private bool _migrating;
    private readonly HashSet<int> _touched=new();
    private FixtureIndex _fixtures=new();
    private Bindings.ValueChangedWithArgCallback _fixtureReply;
    private DateTime _fromDay,_toDay;
    private bool _priming,_fixturePass,_catalogued;
    private int _fixturesRead, _fallbacks, _fixtureErrors;
    private float _primeTime;
    internal bool LeagueOrderChanged;
    internal Dictionary<string,object> LeagueGroups()
    {
        var result=new Dictionary<string,object>();
        foreach(var (club,name) in _leagueNames)
        {
            if(!_leagueNation.TryGetValue(club,out var nation))continue;
            result[_division[club].ToString()]=new {name,clubs=_divisionClubs[_division[club]].ToArray(),id=_division[club],level=_levels.GetValueOrDefault(_division[club]),
                up=_up.GetValueOrDefault(club,-1),down=_down.GetValueOrDefault(club,-1),
                nation=_nationNames.GetValueOrDefault(nation),europe=_europe.Contains(nation),
                playable=_playable.Contains(_division.GetValueOrDefault(club)),women=_women.Contains(club)};
        }
        return result;
    }
    internal Dictionary<string,double?[]> LeagueOrder()
    {
        LeagueOrderChanged=false;
        var result=new Dictionary<string,double?[]>();
        foreach(var (club,name) in _leagueNames)
        {
            double? coeff=_leagueNation.TryGetValue(club,out int nation)&&_coefficients.TryGetValue(nation,out double c)?c:null;
            result[_division[club].ToString()]=new double?[]{coeff,_leagueRep.TryGetValue(club,out var r)?r:null};
        }
        return result;
    }

    private void ResetFixtures()
    {
        _sampledLeagues.Clear();_divisionClubs.Clear();
        _levels.Clear();_up.Clear();_down.Clear();_division.Clear();_nationNames.Clear();_europe.Clear();_playable.Clear();_women.Clear();
        _priorityChecks.Clear();_migrating=false;
        _lineups.Clear();_reused=_leagueDetailsDeferred=false;_fixtures=new();_clubs.Clear();_nations.Clear();_continents.Clear();
        _clubByTeam.Clear();_leagueNation.Clear();_leagueNames.Clear();_leagueRep.Clear();_coefficients.Clear();
        _schedule.Clear();_results.Clear();_waiting.Clear();_timeouts.Clear();_dates.Clear();_sides.Clear();_touched.Clear();
        _leagueReads.Clear();_loadingLeagues=false;
        _priming=_fixturePass=_catalogued=LeagueOrderChanged=false;
        _fixturesRead=_fallbacks=_fixtureErrors=0;
        _fixtureReply=null;
    }

    private static DateTime Day(string value)=>DateTime.ParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture);
    private void IndexTeams(FixtureCalendar saved=null)
    {
        if(_catalogued)return;
        _catalogued=_priming=true;
        _lastCalendarLog=_primeTime=_now;
        if(saved!=null)
        {
            _fixtures=saved.Index;_clubByTeam=saved.Teams;
            _reused=true;
            _clubs.UnionWith(_knownClubs);
            Plugin.Logger.LogInfo($"Fixture calendar restored · {_clubByTeam.Count:N0} teams");
            // The restored calendar already covers club and national teams.
            // Promotion paths and league filters are only needed in scouting.
            if(!_scoutUsed)
            {
                _priming=false;
                _leagueDetailsDeferred=true;
                return;
            }
        }
        QueueDivisions();
        foreach(int club in _knownClubs)AddClub(club);
    }

    private void QueueDivisions()
    {
        foreach(var (person,name) in _leagueSamples)
            if(!string.IsNullOrEmpty(name))_leagueReads.Enqueue(new(Fetch.Division,person));
        _loadingLeagues=_leagueReads.Count>0;
    }

    private void AddClub(int club)
    {
        if(club>0&&_clubs.Add(club))_schedule.Enqueue(new(Fetch.Teams,club));
    }

    private void MatchesSince(string day)
    {
        _fromDay=Day(day);_toDay=Day(Date);
        _fixturePass=true;
        _fixturesRead=_fallbacks=0;
        _fixtures.Candidates.Clear();_touched.Clear();
        // If the clock advances during the first schedule build, a newly
        // returned NextFixture may already point past the current match.
        foreach(int team in _clubByTeam.Keys)
        {
            if((!_priming||_reused)&&!_fixtures.Due(team,_fromDay,_toDay))continue;
            if(_fixtures.Next.GetValueOrDefault(team)!=default)_lineups.Enqueue(new(Fetch.Last,team));
            else _results.Enqueue(new(Fetch.Last,team));
        }
    }

    private void Candidate(int index)
    {
        if(index<=0||!_fixtures.Candidates.Add(index))return;
        _touched.Add(index);
        if(_records.TryGetValue(index,out var player)&&Visible(player))_priorityChecks.Enqueue(index);
        else _inspect.Enqueue(index);
    }
    private void Fallback(int team,uint stamp)
    {
        _fallbacks++;
        _lineups.Enqueue(new(Fetch.Roster,team,stamp));
    }
    private void FixtureValue(RequestItem job,TypedValue value)
    {
        int id=job.Index;
        var obj=value==null||value.IsNull?null:value.Get();
        switch(job.Field)
        {
            case Fetch.Teams: case Fetch.Men: case Fetch.Women:
                var teams=obj?.TryCast<Values>();
                for(int i=0;i<(teams?.Count??0);i++)
                {
                    int team=teams[i]?.Get()?.TryCast<TeamReference>()?.Index??0;
                    if(team<=0||!_clubByTeam.TryAdd(team,job.Field==Fetch.Teams?id:0))continue;
                    if(_fixturePass)_results.Enqueue(new(Fetch.Last,team));
                    else _schedule.Enqueue(new(Fetch.Next,team));
                }
                break;
            case Fetch.Last: case Fetch.Next:
                var date=default(DateTime);
                uint packed=0;
                if(obj!=null)
                {
                    var gameDate=obj.Unbox<GameDate>();
                    var dt=GameDate.ToDateTime(gameDate);
                    if(dt.Year>0){date=new DateTime(dt.Year,dt.Month,dt.Day);packed=gameDate.m_packedDate;}
                }
                if(job.Field==Fetch.Next){_fixtures.Schedule(id,date);break;}
                if(date<_fromDay||date>_toDay||_fixtures.Seen(id,packed))
                {
                    if(!_fixtures.Next.TryGetValue(id,out var old)||(old!=default&&old<_toDay))
                        _schedule.Enqueue(new(Fetch.Next,id));
                    break;
                }
                _schedule.Enqueue(new(Fetch.Next,id));
                _fixturesRead++;
                _sides[(id,packed)]=0;
                _lineups.Enqueue(new(Fetch.Home,id,packed));
                _lineups.Enqueue(new(Fetch.Away,id,packed));
                // Several fixtures can complete between two loads.
                if((_toDay-_fromDay).TotalDays>1)Fallback(id,packed);
                break;
            case Fetch.Home: case Fetch.Away: case Fetch.Roster:
                var rows=obj?.TryCast<Values>();
                int count=0;
                for(int i=0;i<(rows?.Count??0);i++)
                {
                    var row=rows[i]?.Get();
                    var person=job.Field==Fetch.Roster?row?.TryCast<PersonReference>():
                        Get(row?.TryCast<DynamicReference>(),"Player")?.Get()?.TryCast<PersonReference>();
                    if(person==null||person.Index<=0)continue;
                    count++;
                    Candidate(person.Index);
                }
                if(job.Field==Fetch.Roster)
                {
                    if(count>0)_fixtures.Complete(id,job.Stamp);
                    break;
                }
                var key=(id,job.Stamp);
                int mask=_sides.GetValueOrDefault(key)|(job.Field==Fetch.Home?1:2)|(count==0?4:0);
                if((mask&3)!=3){_sides[key]=mask;break;}
                _sides.Remove(key);
                if(mask==3)_fixtures.Complete(id,job.Stamp);
                else if((_toDay-_fromDay).TotalDays<=1)Fallback(id,job.Stamp);
                break;
            case Fetch.PromotionDivision:
            case Fetch.RelegationDivision:
                if(obj?.TryCast<CompReference>() is { } other)
                    (job.Field==Fetch.PromotionDivision?_up:_down)[id]=other.Index;
                break;
            case Fetch.Division:
                var division=obj?.TryCast<CompReference>();
                if(division==null||division.Index<0||!_records.TryGetValue(id,out var sample))break;
                // Several countries use the same competition name. Only resolve
                // nation, tier and reputation once per actual FM competition.
                if(_divisionClubs.TryGetValue(division.Index,out var clubs))
                {
                    clubs.Add(sample.Club);
                    break;
                }
                _divisionClubs[division.Index]=new(){sample.Club};
                _leagueNames[id]=_leagueSamples[id];
                _division[id]=division.Index;
                _leagueReads.Enqueue(new(Fetch.PromotionDivision,id,(uint)division.Index));
                _leagueReads.Enqueue(new(Fetch.RelegationDivision,id,(uint)division.Index));
                _leagueReads.Enqueue(new(Fetch.Gender,id,(uint)division.Index));
                _leagueReads.Enqueue(new(Fetch.Nation,id,(uint)division.Index));
                _leagueReads.Enqueue(new(Fetch.Reputation,id,(uint)division.Index));
                break;
            case Fetch.Nation:
                var nation=obj?.TryCast<NationReference>();
                if(nation==null||nation.Index<=0)break;
                _leagueNation[id]=nation.Index;
                if(!_nations.Add(nation.Index))break;
                _leagueReads.Enqueue(new(Fetch.Continent,nation.Index));
                _leagueReads.Enqueue(new(Fetch.Name,nation.Index));
                for(int gender=0;gender<=1;gender++)
                {
                    ReadDivisions(nation,gender,"DivisionList");
                    ReadDivisions(nation,gender,"PlayableLeagues");
                }
                if(_reused)break;
                _schedule.Enqueue(new(Fetch.Men,nation.Index));
                _schedule.Enqueue(new(Fetch.Women,nation.Index));
                break;
            case Fetch.Name:
                if(obj!=null)_nationNames[id]=value.AsString().Split((char)2)[^1].Trim((char)1);
                break;
            case Fetch.Gender:
                if(value?.AsString()=="True")_women.Add(id);
                break;
            case Fetch.IsPersonFemale:
                if(_records.TryGetValue(id,out var player)&&value?.AsString() is "False" or "True")
                    Publish(player,new(){{"IsPersonFemale",value.AsString()}});
                break;
            case Fetch.Reputation:
                if(Number(value) is double n)_leagueRep[id]=n;
                break;
            case Fetch.Continent:
                var continent=obj?.TryCast<ContinentReference>();
                if(continent?.Index==2)_europe.Add(id);
                if(continent!=null&&_continents.Add(continent.Index))ReadCoefficients(continent);
                break;
        }
    }

    private void ReadDivisions(NationReference nation,int gender,string path)
    {
        int epoch=_session;
        Action<Bindings.Key,TypedValue> read=(_,response)=>{
            if(epoch!=_session)return;
            var list=response?.Get()?.TryCast<Values>();
            for(int i=0;i<(list?.Count??0);i++)
            {
                if(list[i]?.Get()?.TryCast<CompReference>() is not { } league)continue;
                bool added=path=="DivisionList"?_levels.TryAdd(league.Index,i+1):_playable.Add(league.Index);
                if(added&&!_loadingLeagues)LeagueOrderChanged=true;
            }
        };
        BindingUtils.BuildRequest(_tree,TypedValue.CreateFromBoxed(nation))
            .AddContext(new Il2CppSystem.ReadOnlySpan<char>(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<char>("Gender".ToCharArray())),TypedValue.Create(gender))
            .BindOneShot(new Il2CppSystem.ReadOnlySpan<char>(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<char>(path.ToCharArray())),_owner,read);
    }

    private void ReadCoefficients(ContinentReference continent)
    {
        int epoch=_session;
        Action<Bindings.Key,TypedValue> read=(_,response)=>{
            if(epoch!=_session)return;
            try
            {
                var list=response?.Get()?.TryCast<Values>();
                for(int i=0;i<(list?.Count??0);i++)
                {
                    var entry=list[i]?.Get()?.TryCast<DynamicReference>();
                    var nation=Get(entry,"Nation")?.Get()?.TryCast<NationReference>();
                    if(nation!=null&&Number(Get(entry,"TotalCoefficientThisSeason")) is double total)
                        _coefficients[nation.Index]=total;
                }
                if(!_loadingLeagues)LeagueOrderChanged=true;
            }
            catch(Exception ex){Plugin.Logger.LogWarning("League order: "+ex.Message);}
        };
        BindingUtils.BuildRequest(_tree,TypedValue.CreateFromBoxed(continent))
            .AddContext(new Il2CppSystem.ReadOnlySpan<char>(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<char>("Gender".ToCharArray())),TypedValue.Create(0))
            .BindOneShot(new Il2CppSystem.ReadOnlySpan<char>(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<char>("NationCoefficients.NationCoefficientList".ToCharArray())),_owner,read);
    }

    private void ReadFixture(RequestItem item)
    {
        // Request returns the root key, while the callback receives a leaf key.
        // Pin one reference per request as in the player feed.
        _fixtureReply??=(Action<Bindings.Key,TypedValue,Il2CppSystem.Object>)((k,v,arg)=>{
            if(!_waiting.Remove(arg.Pointer,out var pending))return;
            try{FixtureValue(pending.item,v);}
            catch(Exception ex){if(++_fixtureErrors<4)Plugin.Logger.LogWarning($"Fixture {pending.item.Field}: {ex}");}
        });
        int id=item.Index;
        Il2CppSystem.Object source=item.Field switch{
            Fetch.Teams=>new ClubReference(id),
            Fetch.Name or Fetch.Men or Fetch.Women or Fetch.Continent=>new NationReference(id),
            Fetch.Division or Fetch.Gender or Fetch.IsPersonFemale=>new PersonReference(id),
            Fetch.Nation or Fetch.Reputation or Fetch.PromotionDivision or Fetch.RelegationDivision=>new CompReference((int)item.Stamp),
            _=>new TeamReference(id)};
        string path=item.Field switch{
            Fetch.Men=>"MainMenTeamContainer.Teams", Fetch.Women=>"MainWomanTeamContainer.Teams",
            Fetch.Next=>"NextFixture.FixtureDate", Fetch.Last=>"LastFixture.FixtureDate",
            Fetch.Home=>"LastFixture.HomeLineup", Fetch.Away=>"LastFixture.AwayLineup",
            Fetch.Gender=>"IsPersonFemale", Fetch.Roster=>"Players", _=>item.Field.ToString()};
        var key=BindingUtils.Request(_tree,TypedValue.CreateFromBoxed(source),path,_owner,_fixtureReply,source);
        _waiting[source.Pointer]=(item,key,_readTime,source);
        (item.Field is Fetch.Last or Fetch.Next?_dates:_timeouts).Enqueue((source.Pointer,_readTime));
    }

    private void FixtureTick(long deadline)
    {
        if(!_catalogued)return;
        if(_priming&&_now-_lastCalendarLog>15)
        {
            _lastCalendarLog=_now;
            Plugin.Logger.LogInfo($"Calendar progress · {_clubByTeam.Count} teams · {_fixtures.Next.Count} dates · {_schedule.Count} schedules · {_results.Count} results · {_waiting.Count} pending");
        }
        void Expire(Queue<(IntPtr id,float time)> queue,float age)
        {
            while(queue.TryPeek(out var t)&&_readTime-t.time>age)
            {
                queue.Dequeue();
                if(!_waiting.TryGetValue(t.id,out var pending)||pending.time!=t.time)continue;
                _waiting.Remove(t.id);
                var key=pending.key;
                if(_tree.TryGetNode(ref key,out _))_tree.Remove(ref key);
                FixtureValue(pending.item,null);
            }
        }
        // Missing optional paths (no future fixture) do not produce a callback.
        // FM normally delivers valid dates within two frames.
        Expire(_dates,.50f);Expire(_timeouts,2);
        // The league catalogue can finish long before the match backlog.
        // Wait for its own replies, including nation and promotion lookups.
        if(_loadingLeagues && _leagueReads.Count==0 &&
           !_waiting.Values.Any(p=>p.item.Field is >=Fetch.Division and <=Fetch.Name))
        {
            _loadingLeagues=false;
            LeagueOrderChanged=WorldChanged=CheckpointDue=true;
        }
        if(_leagueReads.Count+_lineups.Count+_results.Count+_schedule.Count>0)
        {
            // A lineup reply can contain an entire team. Limit the number
            // that can arrive together even if issuing requests is cheap.
            int max=_jobs.Count>0?12:64;
            int teams=4;
            var today=Day(Date);
            while(max-->0&&teams>0&&_waiting.Count<1200&&System.Diagnostics.Stopwatch.GetTimestamp()<deadline
                  &&(_leagueReads.TryDequeue(out var item)||_lineups.TryDequeue(out item)||_results.TryDequeue(out item)||_schedule.TryDequeue(out item)))
            {
                if(item.Field==Fetch.Next&&_fixtures.Next.TryGetValue(item.Index,out var known)&&known>today)continue;
                if(item.Field is Fetch.Home or Fetch.Away or Fetch.Roster)teams--;
                ReadFixture(item);
            }
        }
        else if(_priming&&_waiting.Count==0)
        {
            _priming=false;
            if(_clubByTeam.Count==0)
            {
                Plugin.Logger.LogWarning("No team schedules available. Retrying the calendar.");
                _clubs.Clear();_catalogued=false;IndexTeams();return;
            }
            WorldChanged=CheckpointDue=true;
            if(!_reused)SaveCalendar();
            Plugin.Logger.LogInfo($"Leagues · {_europe.Count} European nations · {_women.Count} women’s divisions · {_playable.Count} playable");
            Plugin.Logger.LogInfo($"Fixture calendar · {_clubs.Count:N0} clubs · {_clubByTeam.Count:N0} teams · {_fixtures.Next.Count(p=>p.Value!=default):N0} scheduled · {_leagueNames.Count} leagues · {_coefficients.Count} coefficients · {_fixtureErrors} errors · {_now-_primeTime:0.0}s");
        }
        else if(!_checking&&_jobs.Count==0&&_genderChecks.Count>0&&Time.unscaledDeltaTime<.05f)
        {
            // One-time upgrade of older checkpoints. Yield immediately to fixtures.
            _migrating=true;
            int cap=64;
            while(cap-->0&&_waiting.Count<500&&System.Diagnostics.Stopwatch.GetTimestamp()<deadline&&_genderChecks.TryDequeue(out var index))
                ReadFixture(new(Fetch.IsPersonFemale,index));
        }
        else if(_migrating&&_genderChecks.Count==0&&_waiting.Count==0)
        {
            _migrating=false;WorldChanged=CheckpointDue=true;
            Plugin.Logger.LogInfo("Player gender checks complete.");
        }
    }
    private bool FixturesPending=>_fixturePass&&(_loadingLeagues||_waiting.Count>0||_schedule.Count>0||_results.Count>0||_lineups.Count>0);
}
