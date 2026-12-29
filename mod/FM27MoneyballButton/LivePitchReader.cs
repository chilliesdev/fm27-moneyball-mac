using System;
using System.Collections.Generic;
using System.Linq;
using FM.UI;
using FM.GamePlugin;
using SI.Bindable;
using SI.Core;
using UnityEngine;
using Values=Il2CppSystem.Collections.Generic.List<SI.Core.TypedValue>;
using Controller=FM.Match.MatchPlaybackController;
using Simulation=FM.Match.Simulation.Match2DSimulation;

namespace FM27MoneyballButton;

internal sealed partial class LiveFeed
{
    // Only the match tactics panel owns a playback view. Never look up a
    // controller for team selection, the opposition report or team news.
    internal sealed class LivePitchReader
    {
        private readonly SI.Bindable.Panel _host;
        private Controller _controller;
        private Simulation _sim;
        private Roster _check;
        private Bindings _bindings;
        private float _retry;
        internal bool? Paused {get;private set;}
        internal bool LineupChanged {get;private set;}
        internal bool CheckingPause {get;private set;}
        internal bool ChangedFrame {get;private set;}
        internal LivePitchReader(SI.Bindable.Panel host)=>_host=host;

        private sealed class Roster
        {
            internal long Slice;
            internal float Started=Time.unscaledTime;
            internal int[] Cards={-1,-1};
            internal HashSet<int>[] Players={new(),new()};
            internal int[] Count={-1,-1};
            internal bool Invalid,Pending,Paused;
            internal string Error;
            internal int Requests;
            internal MatchReference Match;
            internal Dictionary<int,Bindings.Key> Waiting=new();
            internal readonly List<Bindings.Key> Watches=new();
        }

        internal void Cancel()
        {
            var check=_check;
            _check=null;
            if(check==null)return;
            foreach(var item in check.Waiting.Values.Concat(check.Watches).Distinct().ToArray())
            {
                var key=item;
                if(_bindings.TryGetNode(ref key,out _))_bindings.Remove(ref key);
            }
        }
        private void Check(BoardFixture fixture,MatchReference match,long slice,Action ready)
        {
            var check=_check=new(){Match=match,Slice=slice,Paused=Paused==true};
            bool issued=false;
            static Il2CppSystem.ReadOnlySpan<char> Span(string s)=>
                new(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<char>(s.ToCharArray()));
            void Read(Il2CppSystem.Object source,string path,Action<TypedValue> accept,int side=-1,bool watch=false)
            {
                int id=++check.Requests;
                var request=BindingUtils.BuildRequest(_bindings,TypedValue.CreateFromBoxed(source));
                if(side>=0)request=request.AddContext(Span("isHomeTeam"),TypedValue.Create(side==0));
                check.Waiting.Add(id,default);
                Action<Bindings.Key,TypedValue> callback=(_,value)=>{
                    if(check!=_check||!check.Waiting.Remove(id)&&!watch)return;
                    try{if(value==null)check.Invalid=true;else accept(value);}
                    catch{check.Invalid=true;}
                    if(check.Invalid)check.Error??=path;
                    // FM may finish the roster later in this Unity update. Take
                    // another synchronous sample before the next tick, but only
                    // for the original slice. Never start a request in a callback.
                    if(issued&&(check.Pending||check.Waiting.Count==0)&&_controller!=null&&
                       _controller.Match?.CurrentTimeSlice==slice)ready();
                };
                var key=watch?request.Bind(Span(path),PanelManager.Instance,callback):
                    request.BindOneShot(Span(path),PanelManager.Instance,callback);
                if(watch)check.Watches.Add(key);
                if(check.Waiting.ContainsKey(id))check.Waiting[id]=key;
            }
            Read(match,"MatchCurrentTimeSlice",v=>check.Invalid|=!long.TryParse(PreparationRead.Plain(v),out long t)||t!=slice);
            Read(match,"MatchIsLive",v=>check.Invalid|=PreparationRead.Plain(v)!="True");
            Read(match,"MatchIsInReplay",v=>check.Invalid|=PreparationRead.Plain(v)!="False");
            foreach(int side in new[]{0,1})
            {
                var team=side==0?fixture.Home:fixture.Away;
                Read(match,side==0?"HomeTeam":"AwayTeam",v=>check.Invalid|=v.Get()?.TryCast<TeamReference>()?.Index!=team.Index);
                Read(match,"MatchRedCardCount",v=>check.Invalid|=!int.TryParse(PreparationRead.Plain(v),out check.Cards[side]),side);
                // While paused, keep both subscriptions until the roster
                // is replaced. A pending change latches even if FM clears it.
                Read(match,"MatchTeamHasPendingChanges",v=>{
                    string pending=PreparationRead.Plain(v);
                    if(pending=="True")check.Pending=true;
                    else if(pending!="False")check.Invalid=true;
                },side,check.Paused);
                Read(match,"PlayerMatchStatsOnPitch",v=>{
                    var list=v.Get()?.TryCast<Values>();
                    if(list==null||list.Count is <1 or >11){check.Invalid=true;return;}
                    check.Count[side]=list.Count;
                    for(int i=0;i<list.Count;i++)
                    {
                        var stats=list[i]?.Get()?.TryCast<PlayerMatchStatsReference>();
                        if(stats==null){check.Invalid=true;return;}
                        Read(stats,"Player",p=>{
                            int person=p.Get()?.TryCast<PersonReference>()?.Index??0;
                            if(person<=0||!check.Players[side].Add(person))check.Invalid=true;
                        });
                    }
                },side);
            }
            issued=true;
        }

        internal LivePitch Read(BoardFixture fixture,Action ready,out string reason)
        {
            reason="Waiting for live match data";
            Paused=null;
            LineupChanged=false;
            CheckingPause=false;
            ChangedFrame=false;
            if(Time.unscaledTime<_retry)return null;
            try
            {
                if(_controller==null||_sim==null)
                {
                    Cancel();
                    _controller=UnityEngine.Object.FindObjectOfType<Controller>();
                    _sim=UnityEngine.Object.FindObjectOfType<Simulation>();
                    _bindings=PanelManager.Instance.Build(_host.PanelID,_host.Key,null,null,default).Bindings;
                    if(_controller==null||_sim==null){_retry=Time.unscaledTime+1;return null;}
                }
                var c=_controller;
                Paused=c.IsPausedLocally&&!c.m_isPlaying.Value;
                var match=c.MatchReference;
                var panelMatch=Child(_bindings.m_root,"Match")?.Value?.Get()?.TryCast<MatchReference>();
                var m=c.Match;
                var frame=m?.m_matchFrame;
                var setup=c.Setup;
                if(match==null||panelMatch==null||!match.Equals(panelMatch)||frame==null||setup==null||_sim.m_setup?.Pointer!=setup.Pointer||
                   !c.MatchKickedOff||c.IsFinished||c.IsPastMatch||!c.MatchHandle.IsValid()||
                   c.PlaybackInterface==null||c.MatchInterface==null){Cancel();return null;}
                if(c.IsPkmReplay||m.m_matchIsInReplay.Value||m.SpectatorCatchUpActive||c.m_isCutscenePlaying.Value)
                {ChangedFrame=true;reason="Replay or cutscene · waiting for live play";Cancel();return null;}
                var t=m.CurrentTimeSlice;
                ChangedFrame=_check!=null&&(_check.Slice!=t||!match.Equals(_check.Match)||_check.Pending);
                int start=Time.frameCount;
                if(!m.m_matchIsLive.Value||m.m_waitingForFirstFrame||!frame.MatchEntitiesEnabled||
                   m.MatchPeriod.ToString() is not ("FirstHalf" or "SecondHalf" or "ExtraTimeFirstHalf" or "ExtraTimeSecondHalf")||
                   m.CurrentMatchPlaybackMode.ToString() is not ("Highlight" or "BetweenHighlightsFast" or "BetweenHighlightsSlow" or "CommentaryHighlight")||
                   t<0||t!=m.LiveTimeSlice||t!=frame.CurrentTimeSlice)
                {reason="Waiting for live play";Cancel();return null;}

                // Bindings can complete several frames later. Keep only identity
                // checks for this slice, never a previous set of coordinates.
                if(_check==null||_check.Slice!=t||!match.Equals(_check.Match)||
                   LivePitch.RecheckRoster(Paused==true,_check.Paused,_check.Waiting.Count!=0||_check.Invalid||_check.Pending,
                       Time.unscaledTime-_check.Started))
                {
                    if(ready==null)return null;
                    if(Paused==true&&_check?.Waiting.Count>0&&Time.unscaledTime-_check.Started>.35f)
                    {
                        Cancel();
                        reason="FM lineup check timed out.";
                        return null;
                    }
                    Cancel();
                    Check(fixture,match,t,ready);
                }
                var check=_check;
                reason="Checking FM lineups";
                if(check.Pending){ChangedFrame=true;reason="Waiting for FM to apply changes";return null;}
                if(check.Invalid){reason="FM could not verify "+check.Error;return null;}
                if(check.Waiting.Count!=0)
                {
                    CheckingPause=Paused==true&&check.Paused&&!check.Pending;
                    return null;
                }
                if(check.Count[0]!=check.Players[0].Count||check.Count[1]!=check.Players[1].Count)
                {reason="Incomplete player list";return null;}
                for(int side=0;side<2;side++)
                {
                    var team=side==0?fixture.Home:fixture.Away;
                    if(team.RedCards==check.Cards[side]&&check.Players[side].SetEquals(team.Players.Select(p=>p.Index)))continue;
                    LineupChanged=true;
                    ChangedFrame=true;
                    reason=team.Name+" · checking new lineup";
                    return null;
                }
                reason="Checking direction of play";
                bool upfield=c.MatchInterface.IsTeamKickingUpfield(c.MatchHandle,t,0);
                // The dashboard's direction binding and the simulation camera
                // can lag the playback slice indefinitely on a paused screen.
                // Read both directions for this exact slice from the engine.
                if(upfield==c.MatchInterface.IsTeamKickingUpfield(c.MatchHandle,t,1))return null;
                // FM's 2D camera can reverse the world Z axis. Use the same
                // transform as the dots to map upfield to screen left/right.
                float axis=_sim.NormalisePosition(Vector3.forward).x-_sim.NormalisePosition(Vector3.zero).x;
                if(!float.IsFinite(axis)||axis==0)return null;
                bool right=upfield==(axis>0);

                var pitch=setup.Stadium.pitchSetupInfo;
                var entities=setup.Entities;
                var data=_sim.m_data;
                var players=data?.Players;
                if(data?.Ball==null||players==null||entities==null){reason="Waiting for FM’s 2D pitch";return null;}
                reason="Checking ball position";
                // FM's own pitch transform handles field dimensions and touchlines.
                // Both sources must agree exactly, including the ball.
                var b=c.PlaybackInterface.GetBallWorldTransform(1).pos;
                if(!float.IsFinite(b.x)||!float.IsFinite(b.z))return null;
                var ball=_sim.NormalisePosition(new Vector3(b.x,b.y,b.z));
                if(!ball.Equals(data.Ball.Position))return null;
                reason="Checking player identities";
                var rows=new List<LivePitch.Dot>(players.Count);
                var active=new Dictionary<string,BoardPlayer>();
                foreach(var player in fixture.Home.Players.Concat(fixture.Away.Players))
                    if(player.Id==null||!active.TryAdd(player.Id,player))return null;
                for(int i=0;i<players.Count;i++)
                {
                    var dot=players[i];
                    if(dot==null)return null;
                    int index=dot.EntityIndex;
                    if(index<0||index>=c.EntityCount||index>=entities.Length)return null;
                    var entity=entities[index];
                    if(entity.kind!=SI.Match.EntityKind.Player||entity.uniqueID<=0||entity.shirtNumber!=dot.ShirtNumber)return null;
                    var at=dot.Position;
                    var uid=entity.uniqueID.ToString();
                    if(active.TryGetValue(uid,out var player))
                    {
                        if(dot.IsSubstitute||player.Number!=null&&player.Number!=entity.shirtNumber.ToString())return null;
                        var p=c.PlaybackInterface.GetEntityWorldTransform(index).pos;
                        if(!float.IsFinite(p.x)||!float.IsFinite(p.z)||!_sim.NormalisePosition(new Vector3(p.x,p.y,p.z)).Equals(at))return null;
                    }
                    rows.Add(new(index,entity.teamIndex,uid,dot.IsSubstitute,new(at.x,at.y)));
                }
                if(start!=Time.frameCount||t!=m.CurrentTimeSlice||
                   !LivePitch.Current(t,m.LiveTimeSlice,frame.CurrentTimeSlice,check.Slice,m.m_matchIsInReplay.Value,check.Pending))return null;
                reason="FM player dots differ from the match XI";
                var sample=LivePitch.Join(fixture,check.Players,check.Cards,new(pitch.pitchLength,pitch.pitchWidth),
                    new(ball.x,ball.y),right,$"{frame.ClockMinutes}:{frame.ClockSeconds:D2}",rows);
                if(sample==null)return null;
                return sample with{
                    Match=setup.UniqueIds.matchUniqueId+"/"+m.MatchPeriod,
                    Slice=t,Paused=setup.UniqueIds.matchUniqueId!=0&&Paused==true
                };
            }
            catch(Exception e)
            {
                Plugin.Logger.LogWarning("Live pitch · "+e.Message);
                _retry=Time.unscaledTime+3;
                Cancel();
                _controller=null;_sim=null;
                return null;
            }
        }
    }
}
