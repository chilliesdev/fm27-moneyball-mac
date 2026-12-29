using System;
using System.Collections.Generic;
using System.Linq;

namespace FM27MoneyballButton;

internal enum BoardMode { Live, Board, Preview }

// Coordinates from one playback slice. No interpolation, saved edits or phase data.
internal sealed record LivePitch(BoardPitch Size,Spot Ball,bool HomeRight,string Clock,
    Dictionary<BoardPlayer,Spot> Points)
{
    internal bool Paused {get;init;}
    internal long Slice {get;init;}=-1;
    internal string Match {get;init;}
    internal bool CanFreeze=>Paused&&Slice>=0&&!string.IsNullOrEmpty(Match)&&Points.Count>0;
    internal bool SameMoment(LivePitch other)=>
        CanFreeze&&other?.CanFreeze==true&&Match==other.Match&&Slice==other.Slice&&
        Clock==other.Clock&&HomeRight==other.HomeRight&&Size==other.Size&&Ball==other.Ball&&
        Points.Count==other.Points.Count;

    // Compare the last displayed frame with a new read at click time. Player
    // objects are scoped to the verified fixture, including their team.
    internal bool SamePause(LivePitch other)=>
        SameMoment(other)&&Points.All(pair=>
            other.Points.TryGetValue(pair.Key,out var point)&&point==pair.Value);

    // Display only. A refresh replaces the player objects, so a cached
    // frame can survive only if both sides still have the same identities.
    internal LivePitch ForDisplay(BoardFixture previous,BoardFixture next)
    {
        if(previous?.Live!=true||next?.Live!=true||previous.Key!=next.Key||
           next.OpposingConflict()||next.Home.HasConflicts()||next.Away.HasConflicts())return null;
        var points=new Dictionary<BoardPlayer,Spot>();
        foreach(bool home in new[]{true,false})
        {
            var old=home?previous.Home:previous.Away;
            var team=home?next.Home:next.Away;
            if(!old.OnPitch||!team.OnPitch||old.RedCards!=team.RedCards||old.Players.Count!=team.Players.Count)return null;
            foreach(var player in team.Players)
            {
                var match=old.Players.FirstOrDefault(p=>p.Index==player.Index&&p.Id==player.Id);
                if(string.IsNullOrEmpty(player.Id)||match==null||!Points.TryGetValue(match,out var point))return null;
                points.Add(player,point);
            }
        }
        return points.Count==Points.Count?this with{Points=points}:null;
    }

    // The same time slice can remain paused while a substitution is
    // pending. Ask again on pause entry and periodically during a pause.
    internal static bool RecheckRoster(bool paused,bool checkedWhilePaused,bool pending,float age)=>
        pending?age>.35f:paused&&(!checkedWhilePaused||age>=1f);
    internal static bool NeedsSample(bool engine,bool retainedPause)=>engine||retainedPause;
    internal static void ApplySample(PausedPitch pause,LivePitch frame,string reason,
        ref LivePitch shown,Action<LivePitch,string> display)
    {
        // A matching engine slice can retain the pause while the fixture is
        // still outstanding. Keep the quarantine notice and empty pitch.
        if(pause?.Verified==false)
        {
            shown=null;
            return;
        }
        shown=frame;
        display?.Invoke(frame,reason);
    }
    internal static string FrameHint(bool narrow,LivePitch frame,bool editable,bool? paused)
    {
        if(editable&&frame?.CanFreeze==true)
            return narrow?"Paused · Select Board to move players and draw.":"Paused · Select Tactics board to move players and draw.";
        return paused switch{
            true=>narrow?"Paused · Checking frame. Select Preview for lineups.":"Paused · No verified frame. Checking again. Select Phase preview for the lineups.",
            false=>"Match running · Pause to edit a verified frame.",
            _=>narrow?"Checking playback · Select Preview for lineups.":"Checking playback status · Select Phase preview for the lineups."};
    }
    internal static void ReleaseIfIdle(bool engine,bool retainedPause,Action cancel)
    {
        if(!NeedsSample(engine,retainedPause))cancel?.Invoke();
    }

    // Only the editable paused pitch owns pause gestures. Preview owns a
    // separate plan and stays mounted when its background pause expires.
    internal static void ExpirePause(BoardMode mode,Action cancelReader,Action leaveEditor,
        Action<LivePitch,string> display,string reason)
    {
        switch(mode)
        {
            case BoardMode.Preview:cancelReader();break;
            case BoardMode.Board:leaveEditor();break;
            case BoardMode.Live:display?.Invoke(null,reason);break;
        }
    }

    internal readonly record struct Dot(int Entity,int Side,string Id,bool Bench,Spot Position);

    internal static bool Current(long slice,long live,long frame,long roster,bool replay,bool pending)=>
        slice>=0&&slice==live&&slice==frame&&slice==roster&&!replay&&!pending;

    // The on-pitch list determines membership. A dismissed player can still have
    // a playback entity. Never remove a player by slot or by shirt number.
    internal static LivePitch Join(BoardFixture fixture,HashSet<int>[] roster,int[] cards,
        BoardPitch size,Spot ball,bool homeRight,string clock,IEnumerable<Dot> entities)
    {
        static bool Valid(Spot s)=>s.X is >=0 and <=1&&s.Y is >=0 and <=1;
        if(!fixture.Valid||!fixture.Live||!size.Valid||!Valid(ball)||roster.Length!=2||cards.Length!=2)return null;
        var expected=new Dictionary<string,(BoardPlayer Player,int Side)>();
        var people=new HashSet<int>();
        for(int i=0;i<2;i++)
        {
            var team=i==0?fixture.Home:fixture.Away;
            if(!team.OnPitch||cards[i]<0||team.RedCards!=cards[i]||team.Players.Count is <1 or >11||
               team.Players.Count+cards[i]>11||team.Players.Count!=roster[i].Count)return null;
            foreach(var p in team.Players)
                if(!roster[i].Contains(p.Index)||!people.Add(p.Index)||string.IsNullOrEmpty(p.Id)||
                   !expected.TryAdd(p.Id,(p,i)))return null;
        }
        var points=new Dictionary<BoardPlayer,Spot>();
        var seen=new HashSet<int>();
        var ids=new HashSet<string>();
        int[] extra={0,0};
        foreach(var dot in entities)
        {
            if(dot.Side is <0 or >1||dot.Entity<0||!seen.Add(dot.Entity)||string.IsNullOrEmpty(dot.Id)||
               !ids.Add(dot.Id))return null;
            if(!expected.TryGetValue(dot.Id,out var entry))
            {
                if(!dot.Bench&&++extra[dot.Side]>cards[dot.Side])return null;
                continue;
            }
            if(dot.Bench||entry.Side!=dot.Side||!Valid(dot.Position))return null;
            points.Add(entry.Player,BoardPitch.Plot(dot.Position.X,dot.Position.Y));
        }
        return points.Count==expected.Count&&points.Values.Distinct().Skip(1).Any()?new(size,BoardPitch.Plot(ball.X,ball.Y),homeRight,clock,points):null;
    }
}

// This plan never enters the persistent phase/zone store.
internal sealed class PausedPitch
{
    internal LivePitch Frame {get;private set;}
    private readonly PreparationPlan _edits=new();
    internal bool Verified {get;private set;}=true;
    internal bool AwaitingFixture {get;private set;}
    internal PreparationPlan Edits=>Verified?_edits:null;
    private string _warning;
    internal void Quarantine(bool fixture=false,Action<LivePitch,string> live=null,string reason=null)
    {
        Verified=false;
        // A transient engine read must not replace an outstanding fixture warning.
        if(!AwaitingFixture||(fixture&&!string.IsNullOrWhiteSpace(reason)))
            _warning=reason??(fixture?"Checking FM lineups":"Checking the paused frame…");
        AwaitingFixture|=fixture;
        RestoreWarning(live);
    }
    internal void RestoreWarning(Action<LivePitch,string> live)
    {
        if(!Verified&&_warning!=null)live?.Invoke(null,_warning);
    }
    internal bool Reverify(LivePitch current)
    {
        bool same=Frame.SamePause(current);
        Verified=same&&!AwaitingFixture;
        if(Verified)_warning=null;
        return same;
    }

    private PausedPitch(LivePitch shown)=>Frame=shown with{Points=new(shown.Points)};
    internal static PausedPitch Capture(LivePitch shown,LivePitch current,PausedPitch previous)
    {
        if(shown?.SamePause(current)!=true)return null;
        if(previous?.Reverify(shown)==true)return previous.Verified?previous:null;
        return new(shown);
    }
    // Refresh creates new BoardPlayer instances. Rebind only after a
    // fresh engine read agrees on both teams and every player's identity
    // and exact position. Retain the same plan and its undo stack.
    internal bool Refresh(BoardFixture previous,BoardFixture next,LivePitch current,bool rebind=true)
    {
        Quarantine(next?.Valid!=true);
        if(previous?.Live!=true||next?.Live!=true||!next.Valid||previous.Key!=next.Key||next.OpposingConflict()||
           !Frame.SameMoment(current))return false;
        foreach(bool home in new[]{true,false})
        {
            var old=home?previous.Home:previous.Away;
            var team=home?next.Home:next.Away;
            if(!old.OnPitch||!team.OnPitch||old.RedCards!=team.RedCards||old.Players.Count!=team.Players.Count)return false;
            foreach(var p in old.Players)
            {
                var matches=team.Players.Where(n=>n.Index==p.Index&&n.Id==p.Id).Take(2).ToArray();
                if(string.IsNullOrEmpty(p.Id)||matches.Length!=1||!Frame.Points.TryGetValue(p,out var point)||
                   !current.Points.TryGetValue(matches[0],out var now)||point!=now)return false;
            }
        }
        if(rebind)Frame=current with{Points=new(current.Points)};
        AwaitingFixture=false;
        Verified=true;
        _warning=null;
        return true;
    }
    internal Dictionary<BoardPlayer,Spot> Positions()=>!Verified?new():Frame.Points.ToDictionary(
        pair=>pair.Key,pair=>Edits.TryMove(pair.Key,out var moved)?moved:pair.Value);
}

// A delayed roster reply may span a pointer release. Retain only the
// completion, never apply it to an unverified or replacement frame.
internal sealed class BoardGesture
{
    private Action _completion;
    private Action _rollback;
    internal bool Pressed {get;private set;}
    internal bool InProgress=>Pressed||_completion!=null;
    internal bool Begin(Action rollback=null)
    {
        if(InProgress)return false;
        _rollback=rollback;
        Pressed=true;
        return true;
    }
    internal void Release(Action completion,bool editable,bool canDefer)
    {
        if(!Pressed)return;
        if(!editable&&!canDefer){Cancel();return;}
        Pressed=false;
        _completion=completion;
        if(editable)Resume();
    }
    internal void Resume()
    {
        var completion=_completion;
        _completion=null;
        if(completion!=null)_rollback=null;
        completion?.Invoke();
    }
    internal void Cancel()
    {
        Pressed=false;
        _completion=null;
        var rollback=_rollback;
        _rollback=null;
        rollback?.Invoke();
    }
}
