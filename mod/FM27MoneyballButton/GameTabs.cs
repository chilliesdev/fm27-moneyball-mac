using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UIElements;
using Panel = SI.Bindable.Panel;
using PanelManager = SI.Bindable.PanelManager;

namespace FM27MoneyballButton;

internal sealed partial class GameTabs : IDisposable
{
    private Il2CppSystem.Collections.Generic.List<Panel> _panels;
    private Panel _title, _report, _body;
    private EventCallback<PointerDownEvent> _titleDown;
    private Button _mainTab, _playerTab;
    private string _portrait="", _club="";
    private readonly LiveFeed _feed=new();
    private ScoutWorker _worker=new();
    private RefreshCycle _cycle=new();
    private float _publishRetry;
    private ScoutPage _page;
    private ScoutState _career=new();
    private bool _playerPage, _dirty, _warm;
    private bool _pendingRender,_automatic,_restoring,_buildingArchive;
    private float _priorityRefresh;
    private bool _firstResponse;
    private List<string> _removed=new();
    private float _flush;
    private int _revision, _sent,_lastCount;
    private float _nextScan, _nextRefresh, _retry;
    private string _requestedImage;
    private int _profilePerson;
    private float _firstResult;
    private VisualElement _continue;
    private float _resumeAt;

    private Dictionary<string,Dictionary<string,object>> _updates=new();

    internal void Update()
    {
        try
        {
            // Keep the board instance, menu and edits intact during native prompts.
            if(_board?.YieldToDialog()==true||Time.unscaledTime<_retry)return;
            // Let FM rebuild the screen and advance the clock first. Do not
            // expire pending requests while game processing suspends replies.
            if(_title!=null)
            {
                float now=Time.realtimeSinceStartup;
                if(now<_resumeAt)return;
                if(Time.unscaledTime>=_nextScan && _title.panel!=null && _feed.Processing)
                {
                    _resumeAt=now+.35f;
                    return;
                }
            }
            if(_page!=null || _portrait.Length>0)_feed.OpenScout();
            _page?.PollInput();
            if(_board!=null)
            {
                if(!_board.Attached)CloseBoard();
                else if(_boardClock!=_feed.Clock)ReadBoard();
                else if(Time.unscaledTime>=_nextBoardCheck)ReadBoard(true);
            }
            _board?.TickLive(_feed.PreparationStatus);
            _feed.TickPreparation();
            _feed.Tick();
            DispatchProfile();
            if(Time.unscaledTime>=_nextScan)
            {
                _nextScan=Time.unscaledTime+.2f;
                Scan();
            }
            if(_title==null) return;
            JsonElement data;
            bool received;
            try{received=_worker.Receive(out data);}
            catch
            {
                _worker.Dispose();_worker=new();_feed.Reset();
                _cycle=new();_publishRetry=0;
                _updates.Clear();_removed.Clear();_warm=_restoring=_firstResponse=false;
                throw;
            }
            if(received && _cycle.Publishing)
            {
                bool success=data.Str("published")=="True";
                _cycle.Finish(success);
                if(!success)
                {
                    Plugin.Logger.LogWarning("Keeping previous scouting data. "+data.Str("error"));
                    _publishRetry=Time.unscaledTime+4;
                }
                else
                {
                    _pendingRender=true;
                    _nextRefresh=0;
                }
            }
            else if(received)
            {
                if(_firstResult>0)
                {
                    Plugin.Logger.LogInfo($"First result processed · {Time.realtimeSinceStartup-_firstResult:0.000}s after FM clock");
                    _firstResult=0;
                }
                if(data.Field("point").ValueKind==JsonValueKind.String && _sent==_revision)_page?.PointResult(data);
                if(data.Field("query").ValueKind==JsonValueKind.String && _sent==_revision)_page?.Suggestions(data);
                if(_restoring)
                {
                    _restoring=false;
                    var directory=_worker.TakeDirectory();
                    _feed.Begin(directory);
                    if(directory?.Fixtures==true)_cycle.Observe(true,_feed.DirectoryDate);
                    if(data.Str("error")!="")Plugin.Logger.LogWarning(data.Str("error"));
                }
                if(!_firstResponse && data.Str("ready")=="True" && data.Str("active")=="True")
                {
                    _firstResponse=true;
                    Plugin.Logger.LogInfo($"World ready · {data.Num("observed")??0:N0} players · {_feed.StartupSeconds:0.00}s");
                }
                if(data.Str("ready")=="True"&&data.Str("ack")!="True")_buildingArchive=data.Str("building")=="True";
                if(data.Str("updated")=="True")
                {
                    _pendingRender=true;
                    if(_cycle.Staging)_nextRefresh=0;
                }
                if(data.Str("saved")=="False")Plugin.Logger.LogWarning("Player cache incomplete. Will retry after the next check.");
                if(_feed.Synced && data.Num("observed") is float observed && observed!=_lastCount)
                {
                    _lastCount=(int)observed;
                    Plugin.Logger.LogInfo($"World worker · {observed:N0} people · {data.Num("ranked")??0:N0} with minutes · {_feed.Players:N0} in FM");
                }
                if (_sent==_revision && data.Str("ack")!="True")
                {
                    foreach(var pair in data.Pairs("requests")) _feed.Enqueue(pair.Value.GetInt32(),pair.Name);
                    if(_page!=null)_feed.WatchPage(data.Items("rows").Select(r=>r.Str("img_id"))
                        .Concat(_page.State.List("shortlist")).Concat(_page.State.List("compare")).Append(_requestedImage));
                    if(_requestedImage==_portrait && _playerTab!=null && (_page==null || _playerPage))
                        ScoutPage.ProfileScore(_playerTab,data.Field("player").Num("score"));
                    if(_page!=null)
                    {
                        if(_automatic && _page.Editing)_pendingRender=true;
                        else _page.Show(data);
                    }
                    if(data.Str("active")=="True" && data.Str("ready")=="True" && (_page!=null || data.Str("count")!="0"))
                        Plugin.Logger.LogInfo($"Moneyball {_page?.State.View}: {data.Str("date")}, {_feed.Squad.Length} squad, {data.Str("count")} results, player {data.Field("player").Str("source")} {data.Field("player").Str("score")}");
                    if(data.Str("error")!="") Plugin.Logger.LogWarning(data.Str("error"));
                }
            }
            _page?.CheckImages();
            var status=_cycle.Observe(_feed.Synced,_feed.Date) ?? _feed.Status;
            _page?.Progress(status);
            bool stage=_cycle.Staging;
            if(_feed.Changed)
            {
                _feed.Changed=false;
                foreach(var id in _feed.Removed){_removed.Add(id);_updates.Remove(id);}
                _feed.Removed.Clear();
                foreach(var (id,patch) in _feed.Changes)
                {
                    if(!_updates.TryGetValue(id,out var row))_updates[id]=patch;
                    else foreach(var field in patch)row[field.Key]=field.Value;
                }
                // During validation, most players have not changed. Wait for
                // the worker to confirm a delta before rebuilding the UI.
                if(!stage && (!_feed.Restored || _feed.PriorityChanged || _feed.Changes.Count==0))_pendingRender=true;
                _feed.Changes.Clear();
            }
            if(_feed.WorldChanged)
            {
                if(!stage){_pendingRender=true;_nextRefresh=0;}
                _feed.WorldChanged=false;
            }
            if(_feed.PriorityChanged && !stage)
            {
                _flush=0;
                _feed.PriorityChanged=false;
                _nextRefresh=Math.Min(_nextRefresh,_priorityRefresh);
                if(Time.unscaledTime>=_priorityRefresh)_priorityRefresh=Time.unscaledTime+.35f;
            }
            if(_worker.Busy)return;
            if(_feed.Starting && _feed.Ready)
            {
                if(_feed.Identity is string identity)
                {
                    _worker.Restore(identity);
                    _restoring=true;
                }
                return;
            }
            // Publish even with the page closed and no final player delta.
            // Let profile reads triggered by the last lineup finish first.
            if(Time.unscaledTime>=_publishRetry && _cycle.BeginPublish(_feed.Synced,_feed.Date,_feed.ReadingProfiles))
            {
                _feed.PriorityChanged=false;
                SendPublish();
                return;
            }
            if(!_dirty && _page?.TakePoint() is string idAtPoint)
            {
                _sent=_revision;
                var chart=_page.State;
                _worker.Query(new {stage,view="Point",point=idAtPoint,date=_feed.Date,squad=_feed.Squad,club=_feed.Club,
                    group=chart.Group,options=JsonSerializer.SerializeToElement(chart.Options),changes=new {}});
                return;
            }
            if(!_dirty && _page?.TakeSearch() is string term)
            {
                _sent=_revision;
                var search=_page.State;
                _worker.Query(new {stage,view="Suggest",text=term,date=_feed.Date,squad=_feed.Squad,club=_feed.Club,
                    group=search.Group,options=JsonSerializer.SerializeToElement(search.Options),changes=new {}});
                return;
            }
            if(_buildingArchive&&_page!=null)_pendingRender=true;
            bool render=_dirty||!_warm||(_pendingRender&&Time.unscaledTime>=_nextRefresh &&
                (_page!=null?!_page.Editing:_portrait!=""));
            if(!render && !_feed.LeagueOrderChanged && _updates.Count+_removed.Count+_feed.Verified.Count==0)
            {
                if(!stage && _feed.CheckpointDue && _feed.Synced)
                {
                    _feed.CheckpointDue=false;
                    if(_feed.Identity is string identity)_worker.Checkpoint(identity,_feed.Players);
                }
                return;
            }
            if(!render && Time.unscaledTime<_flush && _updates.Count+_feed.Verified.Count<2048 && !_feed.CheckpointDue)return;
            if(!_feed.Ready && _page==null)return;
            var state=_page?.State;
            _requestedImage=state?.Image??_portrait;
            _sent=_revision;
            _automatic=!_dirty;
            _dirty=false;
            if(render){_pendingRender=false;_nextRefresh=Time.unscaledTime+(_feed.UpdatingMatches?1f:_feed.Synced?2:12);}
            _flush=Time.unscaledTime+(_feed.UpdatingMatches?.12f:.7f);
            _warm=true;

            _firstResult=_feed.FirstResultAt;
            _feed.FirstResultAt=0;
            _worker.Query(new {stage,date=_feed.Date, leagueGroups=_feed.LeagueOrderChanged?_feed.LeagueGroups():null, leagues=_feed.LeagueOrderChanged?_feed.LeagueOrder():null, squad=_feed.Squad, club=_feed.Club, changes=_updates,verified=_feed.Verified.ToArray(),removed=_removed,synced=_feed.Synced,provisional=_feed.Provisional,
                view=!render?"Sync":state?.View??(_portrait.Length>0?"Score":"Warm"),group=state?.Group??"Squad",
                image=_requestedImage, position=state?.Position??"", options=JsonSerializer.SerializeToElement(state?.Options??new()),
                page=state?.Page??0, checkSave=state!=null, size=30, export=state?.Export??""});
            _feed.Verified.Clear();_updates=new();_removed=new();
            if(render&&state!=null) state.Export="";
        }
        catch(Exception e)
        {
            Plugin.Logger.LogWarning("Moneyball: "+e);
            _retry=Time.unscaledTime+4;
            _page?.Message("Unable to read Moneyball data. Select Retry.");
        }
    }

    private void SendPublish()
    {
        _worker.Query(new {view="Publish",date=_feed.Date,club=_feed.Club,squad=_feed.Squad,
            leagueGroups=_feed.LeagueOrderChanged?_feed.LeagueGroups():null,
            leagues=_feed.LeagueOrderChanged?_feed.LeagueOrder():null,
            changes=_updates,verified=_feed.Verified.ToArray(),removed=_removed});
        _feed.Verified.Clear();_updates=new();_removed=new();
    }

    private void Scan()
    {
        _board?.CheckTextScaling();
        var manager=PanelManager.Instance;
        if(manager==null) return;
        _panels??=new();
        _panels.Clear();
        manager.GetAllOpenPanels(_panels);
        Panel title=null,report=null,body=null,prep=null,selectionTitle=null;
        for(int i=0;i<_panels.Count;i++)
        {
            var p=_panels[i];
            if(p.panel==null) continue;
            if(p.name=="OverviewTitleBar") title=p;
            if(!p.IsVisible) continue;
            if(p.name=="MatchTactics"){prep=p;continue;}
            if(prep?.name=="MatchTactics")continue;
            if(p.name=="TeamSelectionTitleBar")selectionTitle=p;
            if(p.name is "TeamNewsPanel" or "MatchPreparationCard" or "MatchPreparationMessageCard" or "FullScreenTeamSelection")
                prep=p;
            else if(p.name=="TacticalPlannerTool")prep??=p;
            if(p.parent?.name=="MenuBody") body=p;
            if(p.name=="PlayerReport"||p.parent?.name=="ReportBody") report=p;
        }
        // The matchday title hosts the same secondary tabs as the career
        // title. The career title can still be open behind Team Selection.
        title=selectionTitle??title;
        if(_title?.Pointer!=title?.Pointer)
        {
            Close();
            _title?.UnregisterCallback(_titleDown,TrickleDown.TrickleDown);
            _playerTab?.RemoveFromHierarchy();
            _mainTab?.RemoveFromHierarchy();
            _mainTab=_playerTab=null;
            // Switching headers for a match keeps the current career and scan.
            if(_title!=null&&(title==null||title.name==_title.name))
            {
                _feed.Reset();
                _worker.Dispose();
                _worker=new();
                _cycle=new();_publishRetry=0;
                _updates.Clear();_removed.Clear();
                _warm=_restoring=_pendingRender=_firstResponse=false;_lastCount=0;_priorityRefresh=0;
                _portrait=_club="";
                _profilePerson=0;
                ResetNavigation();
                _career=new();
            }
            _title=title;
            _continue=title?.Q<VisualElement>("ContinueButton");
            _back=title?.Q<VisualElement>("ShouldEnableBackButton");
            _next=title?.Q<VisualElement>("ShouldEnableForwardButton");
            _enabledBack=_enabledNext=null;
            if(title!=null)
            {
                _titleDown??=(EventCallback<PointerDownEvent>)TitleDown;
                title.RegisterCallback(_titleDown,TrickleDown.TrickleDown);
            }
        }
        // FM keeps the team panel open when a player report takes over
        // its tabs. Remove the board entry even while the player ID loads.
        bool playerReport=report?.name?.StartsWith("PlayerReport",StringComparison.Ordinal)==true;
        var person=_feed.ProfileIndex(report);
        var playerLabel=title?.Q<TextElement>("PlayerName");
        if(person==0&&(playerReport||playerLabel?.worldBound.width>0))person=_feed.ViewedPlayer();
        if(selectionTitle!=null&&report==null)person=0;
        if(playerReport||person>0)prep=null;
        PreparationEntry(prep,selectionTitle);
        if(_boardButton!=null&&_prepHost?.name is "TacticalPlannerTool" or "FullScreenTeamSelection")ScoutPage.SecondaryStyle(_boardButton,_board!=null);
        if(title==null) return;
        if(_body?.Pointer!=body?.Pointer || _report?.Pointer!=report?.Pointer) Close();
        _body=body;
        _report=report;
        if(selectionTitle==null&&_mainTab?.panel==null)
        {
            var bar=title.Q<VisualElement>("MainNavigationBar");
            var right=bar?.Q<VisualElement>("RightAlignedContainer");
            if(right!=null)
            {
                _mainTab=ScoutPage.Nav("MONEYBALL",()=>Toggle(false),true);
                _mainTab.name="moneyball-career-tab";
                var menu=bar.Q<VisualElement>("ManagingClubButtons");
                if(menu!=null && menu.resolvedStyle.width>0) menu.Add(_mainTab);
                else bar.Insert(bar.IndexOf(right),_mainTab);
                Plugin.Logger.LogInfo("Added Moneyball to FM27 career navigation.");
            }
        }
        var sample=title.Q<VisualElement>("PortalButton")?.Q<TextElement>("text");
        ScoutPage.BodyFont=title.Q<VisualElement>("SearchButton")?.Q<TextElement>()??
            title.Q<VisualElement>("SecondaryTabsList")?.Q<TextElement>();
        ScoutPage.SubtitleFont=title.Q<TextElement>("MainTabText")??ScoutPage.BodyFont;
        if(sample!=null&&_mainTab!=null) ScoutPage.MatchNav(_mainTab,sample,_page!=null&&!_playerPage);
        var header=report?.name=="PlayerReport"
            ?report.Q<VisualElement>("ReportHeader")??report.Q<VisualElement>("PersonPicture")
            :null;
        var address=header?.Q<VisualElement>("PersonImage")?.TryCast<SI.UI.Image>()?.m_imageAddressableID??"";
        string id=address.StartsWith("person_")||address.StartsWith("newgen_") ? address[7..]:"";
        if(!id.All(char.IsDigit)) id="";
        if(person>0)
            id=_feed.ProfileId(person,person==_profilePerson?_portrait:id);
        _profilePerson=person;
        if(_portrait!=id)
        {
            if(_playerPage) Close();
            _portrait=id;
            _playerTab?.RemoveFromHierarchy();
            _playerTab=null;
            if(id!="") Refresh();
        }
        var nav=id==""?null:title.Q<VisualElement>("SecondaryNavigationTabs");
        if(nav!=null && (_playerTab?.panel==null||_playerTab.parent?.Pointer!=nav.Pointer))
        {
            _playerTab?.RemoveFromHierarchy();
            _playerTab=ScoutPage.Nav("Moneyball",()=>Toggle(true),false);
            _playerTab.name="moneyball-player-tab";
            _playerTab.style.flexShrink=0;
            nav.Add(_playerTab);
        }
        if(nav==null && _playerTab!=null){_playerTab.RemoveFromHierarchy();_playerTab=null;}
        if(_playerTab!=null)ScoutPage.SecondaryStyle(_playerTab,_playerPage);
        TrackNavigation();
        var logo=title.Q<VisualElement>("ClubImage")?.TryCast<SI.UI.Image>()?.m_imageAddressableID;
        if(logo?.StartsWith("club_")==true) _club=logo[5..];
        var before=_feed.Date;
        var club=_feed.Club;
        _feed.Scan(title,id!=""?report:null,id,_club);
        if((!_cycle.HasPublished || _feed.Synced) && (before!=_feed.Date || club!=_feed.Club))Refresh();
    }

    private void Refresh(){_revision++;_dirty=true;}
    private void Close()
    {
        CloseBoard();
        _page?.Dispose();
        _page=null;
        _playerPage=false;
        _revision++;
    }
    private void Toggle(bool player)
    {
        bool hide=_page!=null && _playerPage==player;
        Close();
        _forward=_departing=_arriving=null;
        if(hide)return;
        Mount(player,player?new ScoutState {Image=_portrait,View="Report"}:_career);
    }
    private void Mount(bool player,ScoutState state)
    {
        if(state==null || player&&state.Image!=_portrait)return;
        var slot=player?(_report?.Q<VisualElement>("content-container")??_report??_body):_report??_body;
        if(slot==null) return;
        _playerPage=player;

        _page=new ScoutPage(slot,state,Refresh,Close,Profile,player,_title.Q<VisualElement>("SecondaryNavigationBar"));
        _page.OpenPreparation=OpenBoard;
        Refresh();
    }
    public void Dispose(){Close();_worker.Dispose();}
}
