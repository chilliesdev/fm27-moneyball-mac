using System;
using System.Collections.Generic;
using System.Linq;
using FM.UI;
using FM.GamePlugin;
using SI.Bindable;
using SI.Core;
using UnityEngine;
using UnityEngine.UIElements;
using Panel=SI.Bindable.Panel;
using Values=Il2CppSystem.Collections.Generic.List<SI.Core.TypedValue>;

namespace FM27MoneyballButton;

internal sealed partial class LiveFeed
{
    internal string Clock=>_clock;
    private PreparationRead _preparation;
    internal PreparationProgress PreparationStatus=>_preparation?.Progress??default;

    internal void Prepare(Panel host,Action<BoardFixture> show)
    {
        CancelPreparation();
        var live=host.name is "MatchTactics" or "TeamNewsPanel";
        var bindings=(!live?_tree:null)??PanelManager.Instance.Build(host.PanelID,host.Key,null,null,default).Bindings;
        if(live)
        {
            var match=Child(bindings.m_root,"Match")?.Value?.Get()?.TryCast<MatchReference>();
            if(match==null){show(new(){View=OpponentView.Match,Issue="Match binding unavailable."});return;}
            _preparation=new(bindings,0,_created,show,BoardPitch.Standard,match);
            return;
        }
        var team=ManagedTeam(bindings);
        if(team<=0){show(new());return;}
        _preparation=new(bindings,team,_created,show,BoardPitch.Standard);
    }
    private static int ManagedTeam(Bindings bindings)
    {
        for(var node=bindings?.m_root?.FirstChild;node!=null;node=node.NextSibling)
        {
            if(node.Name?.StartsWith("GameStateCache",StringComparison.Ordinal)!=true)continue;
            var team=Child(Child(Child(node,"Manager"),"Club"),"MainTeam");
            return team?.Value?.Get()?.TryCast<TeamReference>()?.Index??0;
        }
        return 0;
    }
    internal void CancelPreparation()
    {
        _preparation?.Cancel();
        _preparation=null;
    }
    internal void TickPreparation()
    {
        if(_preparation==null)return;
        try
        {
            if(_preparation.Tick())_preparation=null;
        }
        catch(Exception ex)
        {
            Plugin.Logger.LogWarning("Match Preparation · "+ex);
            var failed=_preparation;
            CancelPreparation();
            failed.Unavailable();
        }
    }

    // Each batch gets two independent native tactic reads. All binding reads and conversions run on the
    // Unity thread. Missing optional replies expire without blocking the UI.
    private sealed class PreparationRead
    {
        private readonly Bindings _bindings;
        private BoardPitch _size;
        private readonly BoardFixture _game;
        private readonly MatchReference _match;
        private readonly Action<BoardFixture> _show;
        private readonly Queue<Action> _queue=new();
        private readonly Dictionary<int,(Bindings.Key Key,string Path)> _waiting=new();
        private PreparationStage _stage;
        internal PreparationProgress Progress=>new(_stage,_waiting.Count+_queue.Count);
        private readonly float _started=Time.unscaledTime;
        private int _sequence;
        private float _deadline;
        private readonly TeamRead _home,_away;
        private sealed class TeamRead
        {
            internal readonly BoardTeam Team;
            internal readonly TacticFrame First=new(),Check=new();
            internal readonly List<int> Recent=new(),Next=new();
            internal readonly Dictionary<int,BoardPlayer> Squad=new();
            internal readonly HashSet<int> Available=new();
            internal readonly Dictionary<int,BoardPlayer> Players=new();
            internal readonly Dictionary<(OpponentView,bool),ReportShape> Reports=new();
            internal string PreviousDate;
            internal readonly HashSet<int> OnPitch=new();
            internal readonly Dictionary<int,string> Shirts=new();
            internal int Expected;
            internal bool? Pending;
            internal bool TacticConflict;
            internal bool? HasDefensiveData;
            internal readonly Dictionary<bool,ReportShape> Past=new();
            internal TeamRead(BoardTeam team)=>Team=team;
            internal BoardPlayer Player(int index)
            {
                if(!Players.TryGetValue(index,out var player))Players[index]=player=new(index);
                return player;
            }
        }
        internal PreparationRead(Bindings bindings,int team,string career,Action<BoardFixture> show,BoardPitch size,MatchReference match=null)
        {
            _bindings=bindings;_size=default;
            _game=new(){ManagerTeam=team,Career=career,Pitch=size};
            _show=show;
            _home=new(_game.Home);_away=new(_game.Away);
            if(string.IsNullOrEmpty(career))
                Request(GameReference.Instance,"DateCreated",v=>_game.Career=Plain(v));
            _match=match;
            if(match!=null)
            {
                _game.View=OpponentView.Match;
                Request(GameReference.Instance,"GameCurrentManager.Team",v=>
                    _game.ManagerTeam=v.Get()?.TryCast<TeamReference>()?.Index??0);
                Request(match,"MatchTime",v=>_game.Minute=Plain(v));
            }
            Il2CppSystem.Object source=match!=null?match:new TeamReference(team);
            string prefix=match!=null?"":"NextFixture.";
            Request(source,prefix+"Stadium.PitchLength",v=>_size=_size with{Length=BoardPitch.Metres(Plain(v))});
            Request(source,prefix+"Stadium.PitchWidth",v=>_size=_size with{Width=BoardPitch.Metres(Plain(v))});
            Request(source,prefix+"FixtureDate",v=>{
                var dt=GameDate.ToDateTime(v.Get().Unbox<GameDate>());
                if(dt.Year>0)_game.Date=$"{dt.Year:D4}-{dt.Month:D2}-{dt.Day:D2}";
            });
            foreach(var (side,key) in new[]{(_home,"Home"),(_away,"Away")})
            {
                Request(source,prefix+key+"Team",v=>
                    side.Team.Index=v.Get()?.TryCast<TeamReference>()?.Index??0);
                Request(source,prefix+key+"Lineup",v=>{
                    if(!BoardTeam.ReadLineup(PlayerRows(v),side.Next,true)&&side.Next.Count==0&&
                        match==null&&v.Get()?.TryCast<Values>()?.Count>0)
                        side.Team.LineupIssue="FM fixture XI has invalid or duplicate rows.";
                });
                if(match!=null)
                {
                    Request(match,"MatchRedCardCount",v=>{
                        if(int.TryParse(Plain(v),out int cards)&&cards>=0)side.Team.RedCards=cards;
                    },isHome:side==_home);
                    Request(match,"MatchTeamHasPendingChanges",v=>{
                        if(bool.TryParse(Plain(v),out bool pending))side.Pending=pending;
                    },isHome:side==_home);
                    Request(match,"PlayerMatchStatsOnPitch",v=>{
                        var rows=v.Get()?.TryCast<Values>();
                        if(rows==null||rows.Count is <1 or >11)return;
                        side.Expected=rows.Count;
                        for(int i=0;i<rows.Count;i++)
                        {
                            var stats=rows[i]?.Get()?.TryCast<PlayerMatchStatsReference>();
                            if(stats==null)continue;
                            Request(stats,"Player",player=>{
                                var id=player.Get()?.TryCast<PersonReference>()?.Index??0;
                                if(id<=0||!side.OnPitch.Add(id))return;
                                Request(stats,"SquadNumber",n=>{
                                    if(int.TryParse(Plain(n),out int shirt)&&shirt>0)side.Shirts[id]=shirt.ToString();
                                });
                            });
                        }
                    },isHome:side==_home);
                }
            }
        }

        private void Request(Il2CppSystem.Object source,string path,Action<TypedValue> read, bool? possession=null,int? slot=null,Projection? projection=null,int? teamContext=null,bool? isHome=null,int? group=null)
        {
            _queue.Enqueue(()=>{
                int id=++_sequence;
                Action<Bindings.Key,TypedValue> callback=(_,value)=>{
                    if(!_waiting.Remove(id)||value==null||value.IsNull)return;
                    try{read(value);}
                    catch(Exception ex){Plugin.Logger.LogWarning("Match Preparation "+path+" · "+ex.Message);}
                };
                var request=BindingUtils.BuildRequest(_bindings,TypedValue.CreateFromBoxed(source));
                if(isHome.HasValue)request=request.AddContext(Span("isHomeTeam"),TypedValue.Create(isHome.Value));
                if(teamContext.HasValue)request=request.AddContext(Span("team"),
                    TypedValue.CreateFromBoxed(new TeamReference(teamContext.Value)));
                if(group.HasValue)request=request.AddContext(Span("PlayerInstructionGroupID"),TypedValue.Create(group.Value));
                if(_match==null&&(path=="Tactic"||path.StartsWith("Tactic.",StringComparison.Ordinal)))
                    request=request.AddContext(Span("Boolean"),TypedValue.Create(true));
                if(path is "TeamReportExpectedTactic" or "ExpectedTactic" or "ExpectedTacticalStyle")
                    request=request.AddContext(Span("TeamRequestingReport"),
                        TypedValue.CreateFromBoxed(new TeamReference(_game.ManagerTeam)));
                if(possession.HasValue)
                    request=request.AddContext(Span("InPossession"),TypedValue.Create(possession.Value));
                if(slot.HasValue)
                    request=request.AddContext(Span("TeamSelectionIndex"),TypedValue.Create(slot.Value));
                if(projection is Projection ball)
                    request=request.AddContext(Span("PitchLength"),TypedValue.Create(_size.Length))
                        .AddContext(Span("PitchWidth"),TypedValue.Create(_size.Width))
                        .AddContext(Span("PitchPositionX"),TypedValue.Create(ball.X))
                        .AddContext(Span("PitchPositionY"),TypedValue.Create(ball.Y));
                // A visible match page can answer cached bindings inline.
                // Register before binding and never resurrect completed keys.
                _waiting.Add(id,(default,path));
                var key=request.BindOneShot(Span(path),PanelManager.Instance,callback);
                if(_waiting.ContainsKey(id))_waiting[id]=(key,path);
            });
        }
        private static Il2CppSystem.ReadOnlySpan<char> Span(string text)=>
            new(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<char>(text.ToCharArray()));
        internal void Unavailable()=>_show(new());
        internal void Cancel()
        {
            _queue.Clear();
            if(_waiting.Count==0)return;
            var keys=_waiting.Values.ToArray();_waiting.Clear();
            foreach(var entry in keys)
            {
                var key=entry.Key;
                if(_bindings.TryGetNode(ref key,out _))_bindings.Remove(ref key);
            }
        }
        internal bool Tick()
        {
            if(_queue.Count!=0)
            {
                for(int i=0;i<48&&_queue.TryDequeue(out var send);i++)send();
                // FM can take several seconds to wake a fixture or an AI
                // team. Never splice a partial response into a later read.
                _deadline=Time.unscaledTime+4f;
                return false;
            }
            if(_waiting.Count>0&&Time.unscaledTime<_deadline)return false;
            if(_waiting.Count>0)
            {
                var paths=_waiting.Values.GroupBy(item=>item.Path).OrderByDescending(g=>g.Count()).Take(5);
                Plugin.Logger.LogWarning($"Match Preparation · {_stage} · {_waiting.Count} unanswered after 4s · "+
                    string.Join(", ",paths.Select(g=>$"{g.Key} ({g.Count()})")));
            }
            Cancel();
            if(_game.Valid&&_stage==PreparationStage.Fixture)
            {
                if(_size.Valid)_game.Pitch=_size;
                _stage=PreparationStage.Teams;
                ReadTeam(_home);
                ReadTeam(_away);
                return false;
            }
            if(_game.Valid&&_stage==PreparationStage.Teams)
            {
                _stage=PreparationStage.Profiles;
                if(_match!=null)
                {
                    foreach(var side in new[]{_home,_away})
                    {
                        BoardTeam.FilterDismissals(side.OnPitch,side.Expected,side.Team.RedCards,side.Players);
                        var reason=BoardTeam.MatchIssue(side.OnPitch,side.Expected,side.Pending,side.Players.Values);
                        if(reason==null)continue;
                        Plugin.Logger.LogWarning($"Match Preparation · {side.Team.Name} · {reason} · {side.OnPitch.Count}/{side.Expected} on pitch, {side.Players.Count} in tactic");
                        // Playback needs the on-field identities, not a complete tactic.
                        if(side.Expected!=side.OnPitch.Count||side.Expected==0)
                        {
                            side.First.Issue=reason;
                            side.Team.LineupIssue=reason;
                            // An incomplete on-field read can still display
                            // the announced XI. It cannot confirm playback.
                            if(side.Team.RedCards is null or 0&&side.Next.Count==11)
                            {
                                foreach(int id in side.Next)side.Player(id);
                                foreach(int id in side.Players.Keys.Except(side.Next).ToArray())side.Players.Remove(id);
                            }
                            continue;
                        }
                        side.First.Issue=reason;
                        foreach(int id in side.OnPitch)side.Player(id);
                        foreach(int id in side.Players.Keys.Except(side.OnPitch).ToArray())side.Players.Remove(id);
                    }
                }
                ReadFrame(_home,_home.First);
                ReadFrame(_away,_away.First);
                ReadProfiles(_home);
                ReadProfiles(_away);
                return false;
            }
            if(_game.Valid&&_stage==PreparationStage.Profiles)
            {
                _stage=PreparationStage.Stats;
                Select(_home);Select(_away);
                var opponent=_game.Opponent==_home.Team?_home:_away;
                if(NeedsSquad())ReadSquad(opponent);
                var extra=_game.Alternatives.Values
                    .SelectMany(f=>f.Opponent.Players).ToArray();
                foreach(var p in extra)ReadPerson(p);
                foreach(var p in _game.Home.Players.Concat(_game.Away.Players))
                    if(string.IsNullOrEmpty(p.Name)||string.IsNullOrEmpty(p.Id))ReadPerson(p);
                // A projected person can be absent from every lineup, including
                // an incomplete Visualiser XI. Resolve only their display name.
                var frame=_game.Opponent.Index==_home.Team.Index?_home.First:_away.First;
                foreach(var p in _game.Opponent.Players.Concat(extra))
                    frame.People.TryAdd(p.Index,p);
                foreach(int id in frame.Zones.Values.SelectMany(rows=>rows).Select(row=>row.Index).Distinct())
                {
                    if(frame.People.ContainsKey(id))continue;
                    var person=frame.People[id]=new BoardPlayer(id);
                    Request(new PersonReference(id),"Name",value=>person.Name=Plain(value));
                }
                foreach(var group in _game.Home.Players.Concat(_game.Away.Players).Concat(extra).GroupBy(p=>p.Index))
                {
                    var person=new PersonReference(group.Key);
                    Request(person,"PlayerTraitsVisible",v=>{
                        if(Plain(v)!="True")return;
                        foreach(var p in group)p.TraitsVisible=true;
                        Request(person,"PlayerTraits",value=>{
                            var traits=ReadTraits(value);
                            foreach(var p in group)p.Traits=traits;
                        });
                    });
                    foreach(string field in new[]{"Minutes","OverallGoals","OverallAssists","OverallAverageRating"})
                        Request(person,field,v=>{
                            var pair=v.Get()?.TryCast<DynamicReference>();
                            var count=Number(Get(pair,"Count"));
                            var value=Number(Get(pair,"PropertyValue"));
                            foreach(var p in group)p.Observe(field,count,value);
                        });
                }
                return false;
            }
            if(_game.Valid&&_stage==PreparationStage.Stats)
            {
                var fixtures=_game.Alternatives.Values.Append(_game).ToArray();
                if(_match==null)
                    foreach(var team in fixtures.SelectMany(f=>new[]{f.Home,f.Away}).Distinct())team.RejectConflicts();
                if(NeedsSquad())CompleteLineup(_game.Opponent==_home.Team?_home:_away);
                _stage=PreparationStage.Confirm;
                if(_match!=null)Request(_match,"MatchTime",v=>_game.Minute=Plain(v));
                ReadFrame(_home,_home.Check);
                ReadFrame(_away,_away.Check);
                return false;
            }
            if(_game.Valid)
            {
                Publish(_home);
                Publish(_away);
                _game.Revision=_game.Key+"|"+_home.Check.Stamp+"|"+_away.Check.Stamp+"|"+
                    string.Join("|",_game.Alternatives.Values.Append(_game).SelectMany(f=>new[]{f.Home,f.Away})
                        .Distinct().Select(t=>t.Source+"/"+t.LineupIssue+"/"+t.RedCards+"/"+t.Unavailable+"/"+t.Comparison+"/"+t.SlotDifferences+"/"+string.Join(",",t.Players
                            .Select(p=>p.Index+"/"+p.Id+"/"+p.Number+"/"+p.PitchSlot(true)+p.Badge(true)+"/"+p.PitchSlot(false)+p.Badge(false)+"/"+
                                string.Join(",",p.Visualiser.Values.Select(a=>$"{a.X:R} {a.Y:R}"))))));
                foreach(var team in new[]{_game.Home,_game.Away}.Concat(_game.Alternatives.Values.Select(f=>f.Opponent)))
                {
                    Plugin.Logger.LogInfo($"Preparation · {team.Name} · {team.Source} · {team.Players.Count(p=>p.VisibleTraits!=null)} visible trait lists · "+
                        $"{(team.News.Lines?.Length.ToString()??"unknown")} fixture news items");
                    int total=18*team.Players.Count;
                    int count=team.Players.Sum(p=>p.Visualiser.Keys.Count(key=>key.Zone>=0));
                    int ip=team.Players.Sum(p=>p.Visualiser.Keys.Count(key=>key.Attack&&key.Zone>=0));
                    string source=team.Source;
                    Plugin.Logger.LogInfo($"Preparation · {team.Name} · {source} · {count}/{total} FM zone positions · "+
                        $"IP {ip} OOP {count-ip} · "+
                        $"{team.Comparison??team.Unavailable??"live Visualiser"} · "+
                        $"{team.Players.Count(p=>p.AttackRole!=null)}/{team.Players.Count(p=>p.DefendRole!=null)} IP/OOP roles");
                }
                foreach(var view in _game.Alternatives.Values.Append(_game))
                foreach(var p in view.Opponent.Players)
                foreach(bool attack in new[]{true,false})
                    if(p.RoleConflict(attack) is string menu)
                        Plugin.Logger.LogInfo($"Preparation · {view.View} · FM role conflict · {p.PitchSlot(attack)}/{p.Badge(attack)} · menu {menu}");
                Plugin.Logger.LogInfo($"Match Preparation · {_game.Date} · {_game.Home.Name} {_game.Home.Players.Count} {_game.Home.Source} · {_game.Away.Name} {_game.Away.Players.Count} {_game.Away.Source} · {Time.unscaledTime-_started:0.0}s");
            }
            else Plugin.Logger.LogWarning($"Match Preparation · missing fixture data · {_game.Date} · {_game.ManagerTeam} · {_game.Home.Index} v {_game.Away.Index} · {_game.Minute}");
            _show(_game);
            return true;
        }
        internal static string Plain(TypedValue value)
        {
            var text=value?.AsString()?.Split((char)2)[^1].Trim((char)1,' ');
            return string.IsNullOrWhiteSpace(text)?null:text;
        }
        private static IEnumerable<int> PlayerRows(TypedValue value)
        {
            var list=value.Get()?.TryCast<Values>();
            for(int i=0;i<(list?.Count??0);i++)
            {
                var entry=list[i]?.Get();
                var player=entry?.TryCast<PersonReference>()??Get(entry?.TryCast<DynamicReference>(),"Player")?.Get()?.TryCast<PersonReference>();
                yield return player?.Index??0;
            }
        }
        private bool NeedsSquad()
        {
            var team=_game.Opponent;
            if(_match!=null)return team.Players.Count==0;
            return !_game.Alternatives.Values.Append(_game).Any(f=>f.CompleteXI);
        }
        private void ReadSquad(TeamRead side)
        {
            var team=new TeamReference(side.Team.Index);
            void ReadPlayers(IEnumerable<int> ids)
            {
                foreach(var index in ids.Where(i=>i>0).Distinct().Take(64))
                {
                    if(side.Squad.ContainsKey(index))continue;
                    var p=new BoardPlayer(index);
                    side.Squad[index]=p;
                    ReadPerson(p);
                    Request(new PersonReference(index),"Minutes",v=>{
                        var pair=v.Get()?.TryCast<DynamicReference>();
                        p.Observe("Minutes",Number(Get(pair,"Count")),Number(Get(pair,"PropertyValue")));
                    });
                }
            }
            Request(team,"Players",v=>ReadPlayers(PlayerRows(v)));
            Request(team,"AvailableFirstTeamPlayers",v=>{
                side.Available.UnionWith(PlayerRows(v).Where(i=>i>0));
                ReadPlayers(side.Available);
            });
        }
        private void CompleteLineup(TeamRead side)
        {
            var excluded=(_game.Home==side.Team?_game.Away:_game.Home).Players;
            var squad=side.Squad.Values.Concat(side.Team.Players).Where(p=>!excluded.Any(q=>q.Index==p.Index||q.Id!=null&&q.Id==p.Id));
            if(side.Available.Count>=11)squad=squad.Where(p=>side.Available.Contains(p.Index));
            int count=_match==null?11:Math.Clamp(11-(side.Team.RedCards??0),1,11);
            var fallback=side.Team.Estimate(squad,side.Recent,count);
            if(_match==null)_game.Compare(OpponentView.Estimated,fallback);
            else
            {
                side.Team.Estimated=true;
                side.Team.Source=fallback.Source;
                side.Team.Players.AddRange(fallback.Players);
            }
        }
        private void ReadTacticalReport(TeamReference team,TacticalReport data)
        {
            Request(team,"ExpectedTactic",v=>{
                var report=v.Get()?.TryCast<DynamicReference>();
                if(Plain(Get(report,"IsValid"))!="True")return;
                data.Formation=Plain(Get(report,"FormationType"));
                data.Summary=TeamNews.Clean(Get(report,"TacticSummaryString")?.AsString());
            });
            Request(team,"ExpectedTacticalStyle",v=>{
                var style=v.Get()?.TryCast<DynamicReference>();
                if(style==null)return;
                data.Style=Plain(Get(style,"TacticalStyleName"));
                data.Description=TeamNews.Clean(Get(style,"TacticalStyleString")?.AsString());
                var assets=Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<TacticTeamInstructionData>());
                if(assets.Length!=1)return;
                var instructions=assets[0].Cast<TacticTeamInstructionData>();
                string[] ReadList(string key)
                {
                    var list=Get(style,key)?.Get()?.TryCast<Values>();
                    if(list==null)return null;
                    var labels=new string[list.Count];
                    for(int i=0;i<list.Count;i++)
                    {
                        if(!int.TryParse(Plain(list[i]),out int id))continue;
                        var entry=instructions.GetEntry((TacticTeamInstructionOptions)id);
                        if(entry==null||(int)entry.OptionID!=id)continue;
                        int index=i;
                        Request(entry,"FullContextName",name=>labels[index]=Plain(name));
                    }
                    return labels;
                }
                data.InPossession=ReadList("InPossessionInstructionList");
                data.OutOfPossession=ReadList("OutOfPossessionInstructionList");
            });
        }
        private void ReadTeam(TeamRead side)
        {
            var team=new TeamReference(side.Team.Index);
            if(side.Team==_game.Opponent)ReadTacticalReport(team,side.Team.Scout);
            if(_match!=null)
            {
                Request(team,"Name",v=>side.Team.Name=Plain(v)??side.Team.Name);
                foreach(bool attack in new[]{true,false})
                    Request(_match,"Tactic.TacticalPositions",v=>Positions(v,side,attack,true),attack,teamContext:side.Team.Index);
                Request(_match,"Tactic.TacticalPositionsCombined",v=>Positions(v,side,null,true),teamContext:side.Team.Index);
                return;
            }
            Request(new TeamReference(_game.ManagerTeam),"NextFixture.TeamNewsLong",v=>{
                var rows=v.Get()?.TryCast<Values>();
                if(rows==null)return;
                var lines=new string[rows.Count];
                for(int i=0;i<rows.Count;i++)
                {
                    lines[i]=TeamNews.Clean(Get(rows[i]?.Get()?.TryCast<DynamicReference>(),"Text")?.AsString());
                    if(string.IsNullOrWhiteSpace(lines[i]))return;
                }
                side.Team.News.Lines=lines;
            },teamContext:side.Team.Index);
            Request(team,"CurrentInjuryList",v=>{
                foreach(int id in PlayerRows(v).Where(id=>id>0).Distinct())
                {
                    var injured=new BoardPlayer(id);
                    side.Team.News.Players[id]=injured;
                    ReadIdentity(injured);
                }
            });
            Request(team,"Name",v=>side.Team.Name=Plain(v)??side.Team.Name);
            if(side.Team.Index!=_game.ManagerTeam)
                Request(team,"LastFixture.ContextTeamLineup",v=>BoardTeam.ReadLineup(PlayerRows(v),side.Recent,false));
            if(side.Team.Index!=_game.ManagerTeam)
            {
                Request(team,"LastFixture.PastMatchOOPPlayerDataAvailable",v=>side.HasDefensiveData=bool.TryParse(Plain(v),out bool available)?available:null,teamContext:side.Team.Index);
                Request(team,"LastFixture.FixtureDate",v=>{
                    var date=GameDate.ToDateTime(v.Get().Unbox<GameDate>());
                    if(date.Year>0)side.PreviousDate=$"{date.Year:D4}-{date.Month:D2}-{date.Day:D2}";
                });
                foreach(bool attack in new[]{true,false})
                {
                    Request(team,"TeamReportExpectedTactic",
                        v=>side.Reports[(OpponentView.Report,attack)]=ReadReport(v),attack);
                    Request(team,"LastFixture.PastMatchPlayerTacticData",
                        v=>side.Past[attack]=ReadPast(v),attack,teamContext:side.Team.Index);
                    Request(team,"TeamReportLastTactic",
                        v=>side.Reports[(OpponentView.Previous,attack)]=ReadReport(v),attack);
                }
            }
            ReadTactic(team,side);
        }
        private static ReportShape ReadReport(TypedValue value)
        {
            var report=value.Get()?.TryCast<DynamicReference>();
            if(Plain(Get(report,"IsValid"))!="True")return null;
            var rows=Get(report,"Players")?.Get()?.TryCast<Values>();
            if(rows?.Count!=11)return null;
            var slots=new ReportSlot[11];
            for(int i=0;i<11;i++)
            {
                var row=rows[i]?.Get()?.TryCast<DynamicReference>();
                slots[i]=new(Get(row,"Player")?.Get()?.TryCast<PersonReference>()?.Index??0,
                    Plain(Get(row,"Position")),Plain(Get(row,"Role")));
            }
            return new(Plain(Get(report,"FormationType")),slots);
        }
        private static PlayerTrait[] ReadTraits(TypedValue value)
        {
            var rows=value.Get()?.TryCast<Values>();
            if(rows==null)return null;
            var traits=new PlayerTrait[rows.Count];
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i]?.Get()?.TryCast<DynamicReference>();
                var text=Plain(Get(row,"Text"));
                if(text==null)return null;
                traits[i]=new(text,Plain(Get(row,"Hint")));
            }
            return traits;
        }
        private static ReportShape ReadPast(TypedValue value)
        {
            var rows=value.Get()?.TryCast<Values>();
            if(rows==null)return null;
            var players=new List<MatchSlot>();
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i]?.Get()?.TryCast<DynamicReference>();
                if(Plain(Get(row,"MatchWasSubbedOn"))=="True")continue;
                if(!int.TryParse(Plain(Get(row,"TeamSelectionIndex")),out int slot))return null;
                players.Add(new(Get(row,"Player")?.Get()?.TryCast<PersonReference>()?.Index??0,slot,
                    Plain(Get(row,"MatchWasSubbedOn"))=="False"?false:null,Plain(Get(row,"Position")),Plain(Get(row,"PositionRole"))));
            }
            return MatchSlot.Starters(players);
        }
        private void ReadProfiles(TeamRead side)
        {
            if(_match!=null)
            {
                foreach(var p in side.Players.Values)ReadPerson(p);
                return;
            }
            IEnumerable<int> indices=side.Players.Keys.Concat(side.Next);
            string tactic=side.Team.Index==_game.ManagerTeam?"Tactic":"ProjectedLineup";
            foreach(int index in indices.Distinct().Take(64).ToArray())
            {
                var p=side.Player(index);
                if(p.Slot is >=0 and <=10)
                {
                    string path=tactic+".PositionRole";
                    if(p.AttackRole==null)Request(new TeamReference(side.Team.Index),path,
                        v=>p.Bind(p.Slot,true,null,ReadRole(v,true)),true,p.Slot);
                    if(p.DefendRole==null)Request(new TeamReference(side.Team.Index),path,
                        v=>p.Bind(p.Slot,false,null,ReadRole(v,false)),false,p.Slot);
                }
                if(side.Team.Index!=_game.ManagerTeam&&p.Slot is >=0 and <=10)
                    foreach(bool attack in new[]{true,false})
                        Request(new TeamReference(side.Team.Index),tactic+".PositionAvailableRoles",v=>{
                            var options=v.Get()?.TryCast<Values>();
                            if(options==null)return;
                            var menu=Enumerable.Range(0,options.Count).Select(i=>ReadRole(options[i],attack)).ToArray();
                            p.CheckMenu(attack,menu);
                        },attack,p.Slot);
                ReadPerson(p);
            }
        }
        private void ReadIdentity(BoardPlayer p)
        {
            var person=new PersonReference(p.Index);
            Request(person,"Name",v=>p.Name=Plain(v));
            Request(person,"Surname",v=>p.Surname=Plain(v));
            Request(person,"UniqueId",v=>p.ObserveIdentity(int.TryParse(Plain(v),out int id)&&id>0?id.ToString():null));
        }
        private void ReadPerson(BoardPlayer p)
        {
            ReadIdentity(p);
            var person=new PersonReference(p.Index);
            Request(person,"Nation.Name",v=>p.Nation=Plain(v));
            Request(person,"Age",v=>p.Age=Plain(v));
            if(_match==null)Request(person,"SquadNumber",v=>p.Number=int.TryParse(Plain(v),out int n)&&n>0&&n<100?n.ToString():null);
            Request(person,"NaturalPositionShortString",v=>p.Natural=Plain(v));
            Request(person,"BestPositionMask",v=>p.Best=BoardPlayer.Mask(Plain(v)));
        }
        // Resolve a fresh native handle for each read. Every instruction,
        // assignment and ball query below uses that very same handle.
        private static readonly string[] TeamFields=(
            "Mentality TacticalStyle TacticWidth DefensiveLine LineOfEngagement AttackingTransition "+
            "BuildUpStrategy CreativeFreedom CrossEngagement CrossingStyle DefensiveLineBehaviour "+
            "DefensiveTransition Dribbling GoalKicks GoalkeeperDistributionSpeed GoalkeeperDistributionTarget "+
            "PassReception PassingDirectness Patience PressingTrap PressingTrigger PreventGKShort ProgressThrough "+
            "ShotsFromDistance StoppageStrategy SupportingRuns SupportingRunsSecondary Tackling Tempo TimeWasting GoalkeeperUpForSetPieces").Split();

        private void ReadFrame(TeamRead side,TacticFrame frame)
        {
            if(!_size.Valid){frame.Issue="FM did not supply pitch dimensions.";return;}
            bool live=_match!=null;
            int id=side.Team.Index,other=side==_home?_away.Team.Index:_home.Team.Index;
            var team=new TeamReference(id);
            Il2CppSystem.Object root=live?_match:team;
            string prefix=live?"":"NextFixture.";
            void Require(Il2CppSystem.Object source,string path,Func<TypedValue,string> extract,
                         string key=null,bool? attack=null,int? slot=null,int? group=null,bool? home=null,int? context=null)
            {
                key??=path;
                frame.Context.Add(key,null);
                Request(source,path,v=>frame.Context[key]=extract(v),attack,slot,teamContext:context,isHome:home,group:group);
            }
            string TeamId(TypedValue v,int expected)=>v.Get()?.TryCast<TeamReference>()?.Index==expected?expected.ToString():null;
            Require(root,prefix+"Stadium.PitchLength",v=>BoardPitch.Metres(Plain(v))==_size.Length?Plain(v):null);
            Require(root,prefix+"Stadium.PitchWidth",v=>BoardPitch.Metres(Plain(v))==_size.Width?Plain(v):null);
            Require(root,prefix+"HomeTeam",v=>TeamId(v,_home.Team.Index));
            Require(root,prefix+"AwayTeam",v=>TeamId(v,_away.Team.Index));
            Require(root,prefix+"FixtureDate",v=>{
                var date=GameDate.ToDateTime(v.Get().Unbox<GameDate>());
                return $"{date.Year:D4}-{date.Month:D2}-{date.Day:D2}"==_game.Date?_game.Date:null;
            });
            if(live)
            {
                Require(root,"MatchTeamHasPendingChanges",v=>Plain(v)=="False"?"ready":null,home:side==_home);
                Require(root,"PlayerMatchStatsOnPitch",v=>{
                    var list=v.Get()?.TryCast<Values>();
                    if(list==null||list.Count!=side.Expected)return null;
                    var found=new HashSet<int>();
                    for(int i=0;i<list.Count;i++)
                    {
                        var stats=list[i]?.Get()?.TryCast<PlayerMatchStatsReference>();
                        if(stats==null)return null;
                        Require(stats,"Player",p=>{
                            int person=p.Get()?.TryCast<PersonReference>()?.Index??0;
                            return side.OnPitch.Contains(person)&&found.Add(person)?person.ToString():null;
                        },"OnPitch/"+i);
                    }
                    return list.Count.ToString();
                },home:side==_home);
            }
            else
            {
                Require(team,"NextMatchOpponent",v=>TeamId(v,other));
                if(side.Team==_game.Opponent)
                {
                    Request(team,"ExpectedTacticalStyle",v=>{
                        var style=v.Get()?.TryCast<DynamicReference>();
                        foreach(string key in new[]{"InPossessionInstructionList","OutOfPossessionInstructionList"})
                        {
                            var rows=Get(style,key)?.Get()?.TryCast<Values>();
                            if(rows==null)return;
                            for(int i=0;i<rows.Count;i++)
                            {
                                if(Plain(rows[i]) is not string option)return;
                                frame.ReportOptions.Add(option);
                            }
                        }
                        frame.ReportStyle=Plain(Get(style,"TacticalStyleType"));
                    });
                }
            }

            Require(root,"Tactic",value=>{
                var tactic=value.Get()?.TryCast<TacticReference>();
                if(tactic==null||(live?tactic.TryCast<MatchTacticReference>()==null:tactic.TryCast<TeamTacticReference>()==null))return null;
                if(tactic.m_index!=id||(!live&&!tactic.m_is_full_tactic))return null;
                if(live)
                {
                    Require(tactic,"BaselineMentality",v=>frame.Baseline["Mentality"]=Plain(v));
                    Require(tactic,"BaselineTeamInstructions",v=>Baseline(frame,v,null));
                    // MatchTeamHasPendingChanges only covers submitted edits.
                    // FM exposes the local draft through Match.Tactic sooner.
                    foreach(string field in new[]{"CanRevert","CanUndo","IsMakingSubstitutions"})
                        Require(tactic,field,v=>{
                            if(Plain(v)=="True")frame.Issue="Unconfirmed changes in Tactics.";
                            return Plain(v)=="False"?"clear":null;
                        });
                    foreach(string field in new[]{"TacticActiveTweaks","TacticPendingTweakOps"})
                        Require(tactic,field,v=>{
                            var list=v.Get()?.TryCast<Values>();
                            if(list?.Count>0)frame.Issue="FM has a tactical tweak we cannot verify.";
                            return list?.Count==0?"none":null;
                        });
                }
                Require(tactic,"Team",v=>TeamId(v,id));
                Require(tactic,"IsDuringMatch",v=>Plain(v)==live.ToString()?Plain(v):null);
                if(!live)
                {
                    Require(tactic,"NextOppositionInstructionsTeam",v=>TeamId(v,other));
                    Require(tactic,"NextOppositionTacticIsValid",v=>Plain(v)=="True"?"valid":null);
                    Require(tactic,"CurrentTacticSlot",Plain);
                    Require(tactic,"ForNextMatchOnly",Plain);
                }
                foreach(var path in TeamFields)
                    Require(tactic,path,v=>{
                        var text=Plain(v);
                        if(text!=null&&path is not ("Mentality" or "TacticalStyle"))frame.TeamOptions.Add(text);
                        return text;
                    });
                foreach(bool attack in new[]{true,false})
                    Require(tactic,"TacticalPositions",v=>Assignments(frame,v,attack,side),"State/"+attack,attack);
                Require(tactic,"TacticalPositionsCombined",v=>{
                    var signature=Assignments(frame,v,null,side);
                    if(signature==null)return null;
                    foreach(var player in frame.XI.Values)
                    {
                        int index=player.Slot.Value;
                        if(live)Require(tactic,"BaselinePlayerInstructions",v=>Baseline(frame,v,index),
                            "BaselinePI/"+index,slot:index);
                        foreach(bool attack in new[]{true,false})
                            Require(tactic,"PlayerUsesPersonalisedInstructions",Plain,$"Personal/{index}/{attack}",attack,index);
                        foreach(var group in Enum.GetValues<PlayerInstructionGrouping>())
                        {
                            if(group==PlayerInstructionGrouping.Invalid)continue;
                            bool attack=group is not (PlayerInstructionGrouping.TriggerPress or PlayerInstructionGrouping.Marking
                                or PlayerInstructionGrouping.Tackling or PlayerInstructionGrouping.MarkingTarget);
                            Require(tactic,"SelectedPlayerInstruction",Plain,$"PI/{index}/{group}",attack,index,(int)group);
                        }
                    }
                    return signature;
                });
                foreach(var ball in Projection.Requests())
                    Request(tactic,"ProjectedTacticalPositions",v=>ReadProjection(frame,ball,v),ball.Attack,projection:ball);
                return live?"Match.Tactic":"Team.Tactic";
            },context:live?id:null);
        }

        private static string Baseline(TacticFrame frame,TypedValue value,int? slot)
        {
            var list=value.Get()?.TryCast<Values>();
            bool player=slot.HasValue;
            if(list==null||list.Count!=(player?17:29))return null;
            for(int i=0;i<list.Count;i++)
            {
                var row=list[i]?.Get()?.TryCast<DynamicReference>();
                if(!int.TryParse(Plain(Get(row,"UniqueId")),out var id))return null;
                string key=player?$"PI/{slot}/{(PlayerInstructionGrouping)id}":(TacticTeamInstructions)id switch{
                    TacticTeamInstructions.TeamWidth=>"TacticWidth",
                    TacticTeamInstructions.PlayForSetPieces=>"StoppageStrategy",
                    TacticTeamInstructions.PreventShortGKDistribution=>"PreventGKShort",
                    TacticTeamInstructions.GoalkeeperUpForAttackingSetPieces=>"GoalkeeperUpForSetPieces",
                    _=>((TacticTeamInstructions)id).ToString()
                };
                var option=Plain(Get(row,player?"SelectedPlayerInstruction":"SelectedTeamInstructionOption"));
                if(option==null||!frame.Baseline.TryAdd(key,option))return null;
            }
            return list.Count.ToString();
        }

        private static string Assignments(TacticFrame frame,TypedValue value,bool? attack,TeamRead side)
        {
            var rows=value.Get()?.TryCast<Values>();
            bool live=side.Expected>0;
            int expected=live?side.Expected:11;
            if(rows==null||rows.Count<expected)return null;
            var people=new HashSet<int>();
            var slots=new HashSet<int>();
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i]?.Get()?.TryCast<DynamicReference>();
                int id=Get(row,"Player")?.Get()?.TryCast<PersonReference>()?.Index??0;
                // Match.TacticalPositions pads both states to 26. Only
                // discard the exact vacant row, never a named substitute.
                if(live&&id==0&&Plain(Get(row,"TeamSelectionIndex"))=="-1"&&
                   Plain(Get(row,"PlayerIndex"))=="-1"&&Plain(Get(row,"Position"))=="0")continue;
                if(id<=0||!people.Add(id)||(live&&!side.OnPitch.Contains(id))||
                   !int.TryParse(Plain(Get(row,"TeamSelectionIndex")),out int slot)||slot<0||(!live&&slot>10)||!slots.Add(slot))return null;
                if(!frame.XI.TryGetValue(id,out var player))frame.XI[id]=player=new(id);
                foreach(bool ip in new[]{true,false})
                {
                    if(attack.HasValue&&attack!=ip)continue;
                    var mask=Plain(Get(row,attack.HasValue?"Position":ip?"IPPosition":"OOPPosition"));
                    var role=Plain(Get(row,attack.HasValue?"PositionRole":ip?"IPRole":"OOPRole"));
                    player.Bind(slot,ip,mask,PreparationRole.Find(ip,role),live);
                    if(!player.Matches(ip,slot,mask,role))return null;
                    frame.Context[$"Link/{attack}/{slot}/{ip}"]=$"{id}/{mask}/{role}";
                }
            }
            return people.Count==expected?people.Count.ToString():null;
        }

        private void ReadProjection(TacticFrame frame,Projection ball,TypedValue value)
        {
            var result=value.Get()?.TryCast<DynamicReference>();
            var rows=Get(result,"ProjectedPlayerPositions")?.Get()?.TryCast<Values>();
            if(rows==null||rows.Count==0)return;
            if(!ball.Matches(Number(Get(result,"BallPositionX")),Number(Get(result,"BallPositionY")),_size))
            {
                frame.Zones.Remove(ball);
                return;
            }
            var points=new List<ProjectedSlot>();
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i]?.Get()?.TryCast<DynamicReference>();
                if(Plain(Get(row,"IsOpponent"))=="True")continue;
                int index=Get(row,"Player")?.Get()?.TryCast<PersonReference>()?.Index??0;
                if(Plain(Get(row,"IsOpponent"))!="False"||index<=0||
                    !int.TryParse(Plain(Get(row,"TeamSelectionIndex")),out var slot))return;
                points.Add(new(index,slot,Plain(Get(row,"Position")),Plain(Get(row,"Role")),
                    Number(Get(row,"GraphPointX")),Number(Get(row,"GraphPointY"))));
            }
            if(!frame.Zones.TryAdd(ball,points))frame.Zones.Remove(ball);
        }

        private void Publish(TeamRead side)
        {
            foreach(var frame in new[]{side.First,side.Check})
            {
                var missing=frame.CheckContext();
                if(missing.Length==0)continue;
                Plugin.Logger.LogWarning($"Visualiser · {side.Team.Name} · {missing.Length} missing · {string.Join(" ",missing.Take(5))}");
            }
            foreach(var team in new[]{side.Team}.Concat(_game.Alternatives.Values.Select(f=>f.Opponent).Where(t=>t.Index==side.Team.Index)))
            {
                side.First.PublishLineup(team,_size,side.Check,team.Index==_game.Opponent.Index,
                    _game.Alternatives.GetValueOrDefault(OpponentView.Report)?.Opponent==team);
                if(team.SlotDifferences!=null)Plugin.Logger.LogInfo($"Visualiser · {team.Name} · {team.SlotDifferences}");
            }
        }
        private void Select(TeamRead side)
        {
            if(_match!=null)
            {
                side.Team.OnPitch=side.Expected>0&&side.Expected==side.OnPitch.Count&&
                    side.OnPitch.SetEquals(side.Players.Keys);
                side.Team.Source=side.Team.OnPitch?"Match XI":side.Next.Count==11?"Starting XI":"Match lineup · unconfirmed";
                side.Team.Players.AddRange(side.Players.Values.OrderBy(p=>p.Slot));
                foreach(var p in side.Team.Players)
                {
                    p.Number=side.Shirts.GetValueOrDefault(p.Index);
                    p.Source=side.Team.Source;
                }
                Plugin.Logger.LogInfo($"On pitch · {_game.Minute} · {side.Team.Name} · {string.Join(" ",side.Team.Players.Select(p=>p.Index+"="+p.Caption+"/"+p.Badge(true)+"/"+p.Badge(false)))}");
                return;
            }
            var players=side.Players;
            var fixture=side.Next.Count==11;
            var tactic=side.TacticConflict?Enumerable.Empty<BoardPlayer>():players.Values.Where(p=>p.Source!=null);
            var selected=fixture?side.Next.Select(side.Player):tactic;
            if(side.Team.Index==_game.ManagerTeam)
            {
                if(fixture&&!side.First.MatchesFixture(side.Next))
                {
                    side.Team.LineupIssue="FM fixture XI differs from the tactic.";
                    selected=side.Next.Select(index=>new BoardPlayer(index){Source="Fixture XI"});
                }
                side.Team.Choose(selected,fixture?"Fixture XI":"Selected XI");
            }
            else
            {
                side.Team.Choose(tactic,"FM projected XI");
                if(fixture)
                {
                    var confirmed=new BoardTeam{Index=side.Team.Index,Name=side.Team.Name,Source="Fixture XI"};
                    if(!side.First.MatchesFixture(side.Next))confirmed.LineupIssue="FM fixture XI differs from the tactic.";
                    foreach(int person in side.Next)
                    {
                        var p=new BoardPlayer(person){Source=confirmed.Source};
                        if(confirmed.LineupIssue==null&&side.First.XI.TryGetValue(person,out var live))
                        {
                            p.Slot=live.Slot;
                            p.Attack=live.Attack;p.AttackRole=live.AttackRole;p.AttackSide=live.AttackSide;
                            p.Defend=live.Defend;p.DefendRole=live.DefendRole;p.DefendSide=live.DefendSide;
                        }
                        confirmed.Players.Add(p);
                    }
                    _game.Compare(OpponentView.Fixture,confirmed);
                }
                _game.Compare(OpponentView.Visualiser,side.First.VisualiserLineup(side.Team));
                ReadAlternative(side,OpponentView.Report);
                if(side.PreviousDate!=null&&string.CompareOrdinal(side.PreviousDate,_game.Date)<0)
                    ReadAlternative(side,OpponentView.Previous);
            }
        }

        private static BoardTeam Alternative(TeamRead side,OpponentView view)
        {
            bool previous=view==OpponentView.Previous;
            // A full match record supersedes the last-tactic summary.
            // Never patch a single summary role from a different source.
            return previous&&side.HasDefensiveData==true&&side.Past.Count>0
                ?side.Team.PreviousTeam(side.Past.GetValueOrDefault(true),side.Past.GetValueOrDefault(false),
                    side.PreviousDate,side.Recent)
                :side.Team.ReportTeam(side.Reports.GetValueOrDefault((view,true)),
                side.Reports.GetValueOrDefault((view,false)),previous?side.PreviousDate:null,previous?side.Recent:null);
        }

        private void ReadAlternative(TeamRead side,OpponentView view)
        {
            var team=Alternative(side,view);
            if(team==null&&view==OpponentView.Previous&&side.Recent.Count>=11)
            {
                team=new BoardTeam{Index=side.Team.Index,Name=side.Team.Name,
                    Source="Previous starters",PreviousDate=side.PreviousDate};
                foreach(var id in side.Recent.Take(11))
                    team.Players.Add(new(id){Source=team.Source});
            }
            if(team==null)return;
            if(view==OpponentView.Previous&&side.HasDefensiveData==false)
                team.WithoutDefensiveData();
            _game.Compare(view,team);
        }

        private void ReadTactic(TeamReference team,TeamRead side)
        {
            bool managed=team.Index==_game.ManagerTeam;
            string tactic=managed?"Tactic":"ProjectedLineup";
            foreach(bool possession in new[]{true,false})
                Request(team,tactic+".TacticalPositions",v=>Positions(v,side,possession,managed),possession);
            Request(team,tactic+".TacticalPositionsCombined",v=>Positions(v,side,null,managed));
        }

        // Read DynamicNumber directly as an unsigned integer. Converting
        // via a floating-point role score would risk losing mask bits.
        private static PreparationRole ReadRole(TypedValue value,bool attack)=>
            PreparationRole.Find(attack,Plain(value));

        private void Positions(TypedValue value,TeamRead side,bool? possession,bool managed)
        {
            var rows=value.Get()?.TryCast<Values>();
            var seen=new HashSet<int>();
            var slots=new HashSet<int>();
            for(int i=0;i<(rows?.Count??0);i++)
            {
                var row=rows[i]?.Get()?.TryCast<DynamicReference>();
                int index=Get(row,"Player")?.Get()?.TryCast<PersonReference>()?.Index??0;
                if(index<=0)continue;
                if(!seen.Add(index)||seen.Count>11)
                {
                    side.TacticConflict=true;
                    side.First.Issue="FM supplied duplicate or excess tactic rows.";
                    side.Team.LineupIssue=side.First.Issue;
                    continue;
                }
                string mask=Plain(Get(row,"Position"));
                string ip=Plain(Get(row,"IPPosition"))??(possession==true?mask:null);
                string oop=Plain(Get(row,"OOPPosition"))??(possession==false?mask:null);
                var p=side.Player(index);
                int? slot=int.TryParse(Plain(Get(row,"TeamSelectionIndex")),out int number)?number:null;
                if(slot.HasValue&&!slots.Add(slot.Value))
                {
                    side.TacticConflict=true;
                    side.First.Issue=side.Team.LineupIssue="FM supplied conflicting selection slots.";
                    continue;
                }
                if(possession!=false)p.Bind(slot,true,ip,ReadRole(Get(row,possession==null?"IPRole":"PositionRole"),true),_match!=null);
                if(possession!=true)p.Bind(slot,false,oop,ReadRole(Get(row,possession==null?"OOPRole":"PositionRole"),false),_match!=null);
                p.Source=managed?"FM tactic":"FM projected XI";
            }
        }
    }
}
