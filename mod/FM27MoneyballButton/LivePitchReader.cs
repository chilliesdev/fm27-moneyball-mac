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
        internal LivePitchReader(SI.Bindable.Panel host)=>_host=host;

        private sealed class Roster
        {
            internal long Slice;
            internal float Started=Time.unscaledTime;
            internal int Direction=-1;
            internal int[] Cards={-1,-1};
            internal HashSet<int>[] Players={new(),new()};
            internal int[] Count={-1,-1};
            internal bool Invalid,Pending;
            internal int Requests;
            internal MatchReference Match;
            internal Dictionary<int,Bindings.Key> Waiting=new();
        }

        internal void Cancel()
        {
            var check=_check;
            _check=null;
            if(check==null)return;
            foreach(var item in check.Waiting.Values.ToArray())
            {
                var key=item;
                if(_bindings.TryGetNode(ref key,out _))_bindings.Remove(ref key);
            }
        }
        private void Check(BoardFixture fixture,MatchReference match,long slice,Action ready)
        {
            var check=_check=new(){Match=match,Slice=slice};
            bool issued=false;
            static Il2CppSystem.ReadOnlySpan<char> Span(string s)=>
                new(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<char>(s.ToCharArray()));
            void Read(Il2CppSystem.Object source,string path,Action<TypedValue> accept,int side=-1)
            {
                int id=++check.Requests;
                var request=BindingUtils.BuildRequest(_bindings,TypedValue.CreateFromBoxed(source));
                if(side>=0)request=request.AddContext(Span("isHomeTeam"),TypedValue.Create(side==0));
                check.Waiting.Add(id,default);
                Action<Bindings.Key,TypedValue> callback=(_,value)=>{
                    if(check!=_check||!check.Waiting.Remove(id))return;
                    try{if(value==null)check.Invalid=true;else accept(value);}
                    catch{check.Invalid=true;}
                    // FM may finish the roster later in this Unity update. Take
                    // another synchronous sample before the next tick, but only
                    // for the original slice. Never start a request in a callback.
                    if(issued&&check.Waiting.Count==0&&!check.Invalid&&_controller!=null&&
                       _controller.Match?.CurrentTimeSlice==slice)ready();
                };
                var key=request.BindOneShot(Span(path),PanelManager.Instance,callback);
                if(check.Waiting.ContainsKey(id))check.Waiting[id]=key;
            }
            Read(match,"MatchCurrentTimeSlice",v=>check.Invalid|=!long.TryParse(v.AsString(),out long t)||t!=slice);
            Read(match,"MatchIsLive",v=>check.Invalid|=v.AsString()!="True");
            Read(match,"MatchIsInReplay",v=>check.Invalid|=v.AsString()!="False");
            Read(match,"TeamIndexKickingUpfield",v=>check.Invalid|=!int.TryParse(v.AsString(),out check.Direction));
            foreach(int side in new[]{0,1})
            {
                var team=side==0?fixture.Home:fixture.Away;
                Read(match,side==0?"HomeTeam":"AwayTeam",v=>check.Invalid|=v.Get()?.TryCast<TeamReference>()?.Index!=team.Index);
                Read(match,"MatchRedCardCount",v=>check.Invalid|=!int.TryParse(v.AsString(),out check.Cards[side]),side);
                Read(match,"MatchTeamHasPendingChanges",v=>check.Pending|=v.AsString()!="False",side);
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
                var match=c.MatchReference;
                var panelMatch=Child(_bindings.m_root,"Match")?.Value?.Get()?.TryCast<MatchReference>();
                var m=c.Match;
                var frame=m?.m_matchFrame;
                var setup=c.Setup;
                if(match==null||panelMatch==null||!match.Equals(panelMatch)||frame==null||setup==null||_sim.m_setup?.Pointer!=setup.Pointer||
                   !c.MatchKickedOff||c.IsFinished||c.IsPastMatch||!c.MatchHandle.IsValid()||
                   c.PlaybackInterface==null||c.MatchInterface==null)return null;
                if(c.IsPkmReplay||m.m_matchIsInReplay.Value||m.SpectatorCatchUpActive||c.m_isCutscenePlaying.Value)
                {reason="Replay or cutscene · waiting for live play";Cancel();return null;}
                var t=m.CurrentTimeSlice;
                int start=Time.frameCount;
                if(!m.m_matchIsLive.Value||m.m_waitingForFirstFrame||!frame.MatchEntitiesEnabled||
                   m.MatchPeriod.ToString() is not ("FirstHalf" or "SecondHalf" or "ExtraTimeFirstHalf" or "ExtraTimeSecondHalf")||
                   m.CurrentMatchPlaybackMode.ToString() is not ("Highlight" or "BetweenHighlightsFast" or "BetweenHighlightsSlow" or "CommentaryHighlight")||
                   t<0||t!=m.LiveTimeSlice||t!=frame.CurrentTimeSlice)
                {reason="Waiting for live play";Cancel();return null;}

                // Bindings can complete several frames later. Keep only identity
                // checks for this slice, never a previous set of coordinates.
                if(_check==null||_check.Slice!=t||!match.Equals(_check.Match)||
                   (_check.Waiting.Count!=0||_check.Invalid||_check.Pending)&&Time.unscaledTime-_check.Started>2f)
                {
                    if(ready==null)return null;
                    Cancel();
                    Check(fixture,match,t,ready);
                }
                var check=_check;
                reason="Waiting for FM to confirm both lineups";
                if(check.Waiting.Count!=0||check.Invalid||check.Count[0]!=check.Players[0].Count||
                   check.Count[1]!=check.Players[1].Count)return null;
                if(check.Pending){reason="Waiting for FM to apply changes";return null;}
                bool right=c.MatchInterface.IsTeamKickingUpfield(c.MatchHandle,t,0);
                if(right==c.MatchInterface.IsTeamKickingUpfield(c.MatchHandle,t,1)||check.Direction!=(right?0:1)||
                   _sim.m_teamKickingUpfield?.Value!=check.Direction)return null;

                var pitch=setup.Stadium.pitchSetupInfo;
                var entities=setup.Entities;
                var data=_sim.m_data;
                var players=data?.Players;
                if(data?.Ball==null||players==null||entities==null)return null;
                reason="Waiting for a consistent match frame";
                // FM's own pitch transform handles field dimensions and touchlines.
                // Both sources must agree exactly, including the ball.
                var b=c.PlaybackInterface.GetBallWorldTransform(1).pos;
                if(!float.IsFinite(b.x)||!float.IsFinite(b.z))return null;
                var ball=_sim.NormalisePosition(new Vector3(b.x,b.y,b.z));
                if(!ball.Equals(data.Ball.Position))return null;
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
                reason="Lineup changed · checking players";
                var sample=LivePitch.Join(fixture,check.Players,check.Cards,new(pitch.pitchLength,pitch.pitchWidth),
                    new(ball.x,ball.y),right,$"{frame.ClockMinutes}:{frame.ClockSeconds:D2}",rows);
                if(sample==null)return null;
                return sample with{
                    Match=setup.UniqueIds.matchUniqueId+"/"+m.MatchPeriod,
                    Slice=t,Paused=setup.UniqueIds.matchUniqueId!=0&&c.IsPausedLocally&&!c.m_isPlaying.Value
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
