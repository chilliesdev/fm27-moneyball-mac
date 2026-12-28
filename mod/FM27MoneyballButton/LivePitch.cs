using System;
using System.Collections.Generic;
using System.Linq;

namespace FM27MoneyballButton;

// Coordinates from one playback slice. No interpolation, saved edits or phase data.
internal sealed record LivePitch(BoardPitch Size,Spot Ball,bool HomeRight,string Clock,
    Dictionary<BoardPlayer,Spot> Points)
{
    internal bool Paused {get;init;}
    internal long Slice {get;init;}=-1;
    internal string Match {get;init;}
    internal bool CanFreeze=>Paused&&Slice>=0&&!string.IsNullOrEmpty(Match)&&Points.Count>0;

    // Compare the last displayed frame with a new read at click time. Player
    // objects are scoped to the verified fixture, including their team.
    internal bool SamePause(LivePitch other)=>
        CanFreeze&&other?.CanFreeze==true&&Match==other.Match&&Slice==other.Slice&&
        Clock==other.Clock&&HomeRight==other.HomeRight&&Size==other.Size&&Ball==other.Ball&&
        Points.Count==other.Points.Count&&Points.All(pair=>
            other.Points.TryGetValue(pair.Key,out var point)&&point==pair.Value);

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
    internal readonly LivePitch Frame;
    internal readonly PreparationPlan Edits=new();

    private PausedPitch(LivePitch shown)=>Frame=shown with{Points=new(shown.Points)};
    internal static PausedPitch Capture(LivePitch shown,LivePitch current,PausedPitch previous)
    {
        if(shown?.SamePause(current)!=true)return null;
        return previous?.Frame.SamePause(shown)==true?previous:new(shown);
    }
    internal Dictionary<BoardPlayer,Spot> Positions()=>Frame.Points.ToDictionary(
        pair=>pair.Key,pair=>Edits.Moves.GetValueOrDefault(pair.Key.Key,pair.Value));
}
