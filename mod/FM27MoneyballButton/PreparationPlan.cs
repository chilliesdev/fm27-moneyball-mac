using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace FM27MoneyballButton;

// All edits use pitch fractions. No Unity or game references are retained.
internal readonly record struct Spot(float X,float Y)
{
    internal Vector2 Pixel(float width,float height)=>new(X*width,Y*height);
}

internal readonly record struct BoardDrag(float X,float Y)
{
    // Preserve the grab offset when the visible label is away from its anchor.
    internal bool Started(float x,float y)=>(x-X)*(x-X)+(y-Y)*(y-Y)>=16;
    internal Spot Destination(Spot origin,float x,float y,float width,float height)=>
        new(Math.Clamp(origin.X+(x-X)/width,0,1),Math.Clamp(origin.Y+(y-Y)/height,0,1));
}

internal record Drawing(string Tool,int Ink,Spot From,Spot To)
{
    internal Spot At(float t)
    {
        float bend=Tool=="Curve" ? .8f*t*(1-t) : 0;
        return new(From.X+(To.X-From.X)*t-(To.Y-From.Y)*bend*.65f,
                   From.Y+(To.Y-From.Y)*t+(To.X-From.X)*bend*1.54f);
    }

    internal bool Hit(Vector2 point,float width,float height)
    {
        var a=From.Pixel(width,height);
        int count=Tool=="Curve"?24:1;
        for(int i=1;i<=count;i++)
        {
            var b=At((float)i/count).Pixel(width,height);
            var delta=b-a;
            float t=Math.Clamp(Vector2.Dot(point-a,delta)/Math.Max(.001f,delta.LengthSquared()),0,1);
            if(Vector2.DistanceSquared(point,a+delta*t)<=100)return true;
            a=b;
        }
        return false;
    }
}

internal sealed class PreparationPlan
{
    public Dictionary<string,Spot> Moves {get;set;}=new();
    public List<Drawing> Drawings {get;set;}=new();
    private readonly Stack<Action> _undo=new();
    internal bool CanUndo=>_undo.Count>0;
    internal void Undo(){if(_undo.TryPop(out var revert))revert();}
    internal void Move(string player,Spot spot)
    {
        bool moved=Moves.TryGetValue(player,out var old);
        _undo.Push(()=>{if(moved)Moves[player]=old;else Moves.Remove(player);});
        Moves[player]=spot;
    }
    internal void Add(Drawing drawing)
    {
        _undo.Push(()=>Drawings.RemoveAt(Drawings.Count-1));
        Drawings.Add(drawing);
    }
    internal void Erase(Vector2 point,float width,float height)
    {
        int i=Drawings.FindLastIndex(line=>line.Hit(point,width,height));
        if(i<0)return;
        var old=Drawings[i];
        _undo.Push(()=>Drawings.Insert(i,old));
        Drawings.RemoveAt(i);
    }
    internal void ResetFrame()
    {
        var moves=Moves;
        var drawings=Drawings;
        _undo.Push(()=>{Moves=moves;Drawings=drawings;});
        Moves=new();
        Drawings=new();
    }
    internal void ResetShape()
    {
        var previous=Moves;
        _undo.Push(()=>Moves=previous);
        Moves=new();
    }
    internal static string Key(string fixture,int phase,bool home,int zone=-1)=>
        $"board {fixture} {phase} {home}"+(zone<0?"":$" zone {zone}");
}

internal readonly record struct BoardPitch(float Length,float Width)
{
    internal const string Version="27.2.1.2536568";
    internal bool Valid=>Length is >=90 and <=120&&Width is >=45 and <=90;
    internal static float Metres(string text)=>text?.EndsWith("m",StringComparison.Ordinal)==true&&
        float.TryParse(text[..^1].Trim().Replace(',','.'),System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture,out var value)?value:float.NaN;
    // Empty canvas only. Projections always require verified stadium dimensions.
    internal static readonly BoardPitch Standard=new(100.58f,75);
    // Canvas coordinates include the goal and touchline margins. Keep saved
    // manual placements in this frame too, regardless of the display size.
    internal static Spot Plot(float x,float y)=>new(.025f+.95f*x,.035f+.93f*y);
    internal static (int phase,int lane) ZoneAt(Spot s,bool home)
    {
        int Third(float value)=>Math.Clamp((int)(3*(home?value:1-value)),0,2);
        return (Third((s.X-.025f)/.95f),Third((s.Y-.035f)/.93f));
    }
    internal const float Goal=7.32f,Penalty=11,Box=16.5f,Six=5.5f,Radius=9.15f;
    internal static float ArcLimit=>MathF.Acos((Box-Penalty)/Radius);
    internal static Spot ArcPoint(float t)
    {
        float a=(2*t-1)*ArcLimit;
        return new(Math.Max(Box,Penalty+Radius*MathF.Cos(a)),Radius*MathF.Sin(a));
    }
    internal Spot? Normalize(double? across,double? depth)=>
        across is double x&&depth is double y&&Math.Abs(x)<=Width/2&&Math.Abs(y)<=Length/2
        ?new Spot(.5f+(float)y/Length,.5f+(float)x/Width):null;
}

// FM requests use signed percentages of the half-pitch. Responses use
// metres from the centre, with positive Y towards the other goal.
internal readonly record struct Projection(bool Attack,int Phase,int Zone)
{
    internal float X=>Zone<0?0:(Zone-1)*(Attack?66:-66);
    internal float Y=>Phase<0?0:(Phase-1)*(Attack?66:-66);
    internal Spot Ball(bool home)
    {
        int direction=home?1:-1;
        return BoardPitch.Plot(.5f+direction*Y/200,.5f+direction*X/200);
    }
    internal bool Matches(double? x,double? y,BoardPitch size)=>x.HasValue&&y.HasValue&&
        Math.Abs(x.Value-X*size.Width/200)<.5&&Math.Abs(y.Value-Y*size.Length/200)<.5;
    internal static IEnumerable<Projection> Requests()
    {
        foreach(bool attack in new[]{true,false})
        for(int phase=0;phase<=2;phase++)
        foreach(int zone in new[]{0,1,2})yield return new(attack,phase,zone);
    }
}

internal sealed record PlayerTrait(string Text,string Hint);
internal sealed partial class BoardPlayer
{
    internal readonly int Index;
    internal string Id,Name,Number,Age,Nation,Natural,Attack,Defend,Source,Best;
    internal int AttackSide,DefendSide;
    internal int? Slot;
    internal string Surname;
    internal bool TraitsVisible;
    internal PlayerTrait[] Traits;
    internal PlayerTrait[] VisibleTraits=>TraitsVisible?Traits:null;
    internal string RoleLabel(bool attack)=>Badge(attack);
    private bool _slotConflict,_attackConflict,_defendConflict;
    internal void Bind(int? slot,bool attack,string mask,PreparationRole role,bool live=false)
    {
        if(slot is >=0&&(live||slot<=10))
        {
            if(Slot.HasValue&&slot!=Slot)_slotConflict=true;
            Slot=_slotConflict?null:slot;
        }
        var position=Mask(mask);
        var side=Side(mask);
        var previous=attack?Attack:Defend;
        bool conflict=_slotConflict||
            (position!=null&&previous!=null&&(previous!=position||side!=(attack?AttackSide:DefendSide)))||
            (role!=null&&Role(attack)!=null&&role!=Role(attack));
        if(attack)
        {
            _attackConflict|=conflict;
            if(position!=null){Attack=position;AttackSide=side;}
            AttackRole??=role;
        }
        else
        {
            _defendConflict|=conflict;
            if(position!=null){Defend=position;DefendSide=side;}
            DefendRole??=role;
        }
        if(_slotConflict||_attackConflict){Attack=null;AttackRole=null;}
        if(_slotConflict||_defendConflict){Defend=null;DefendRole=null;}
    }
    internal readonly Dictionary<Projection,Spot> Visualiser=new();
    internal bool Matches(bool attack,int slot,string mask,string role)=>
        slot==Slot&&Mask(mask)==Position(attack)&&Role(attack)!=null&&
        Side(mask)==(attack?AttackSide:DefendSide)&&PreparationRole.Find(attack,role)==Role(attack);
    internal void Project(Projection ball,int slot,string mask,string role,double? x,double? y,BoardPitch size)
    {
        if(!Matches(ball.Attack,slot,mask,role)||size.Normalize(x,y) is not Spot spot)return;
        Visualiser[ball]=spot;
        if(ball.Zone!=1)return;
        // Overview is the exact central ball query, never a mean of points.
        Visualiser[ball with{Zone=-1}]=spot;
        if(ball.Phase==1)Visualiser[new(ball.Attack,-1,-1)]=spot;
    }
    internal PreparationRole AttackRole,DefendRole;
    internal PreparationRole Role(bool attacking)=>attacking?AttackRole:DefendRole;
    internal string Badge(bool attacking)=>Role(attacking)?.Code??"—";
    internal string Caption=>Surname??Name?.Split(' ')[^1]??"—";
    private readonly Dictionary<bool,string> _roleConflicts=new();
    internal string RoleConflict(bool attack)=>_roleConflicts.GetValueOrDefault(attack);
    internal void CheckMenu(bool attack,IEnumerable<PreparationRole> options)
    {
        var roles=options.ToArray();
        if(Role(attack)==null||roles.Length==0||roles.Contains(null)||roles.Contains(Role(attack)))return;
        _roleConflicts[attack]=string.Join(", ",roles.Select(r=>r.Code));
    }
    internal string Assignment(bool attacking)=>(PitchSlot(attacking)??"—")+" · "+(Role(attacking)?.Name??"Role unavailable");
    internal readonly Dictionary<string,double?> Stats=new();
    internal void Observe(string field,double? count,double? value)=>Stats[field]=count>0?value:null;
    internal string Display(string field)=>Stats.GetValueOrDefault(field)?.ToString(field=="OverallAverageRating"?"0.00":"0")??"—";
    // PlayingDataFlags.PositionMask in FM27. Unknown or combined masks
    // must not silently become a central midfielder.
    internal static int Side(string raw)=>uint.TryParse(raw,out uint n)?(n&0x300000) switch{
        0x100000=>-1,0x200000=>1,_=>0}:0;
    internal static string Mask(string raw)
    {
        if(!uint.TryParse(raw,out var mask)||(mask&0x300000u)==0x300000u)return null;
        return (mask&~0x300000u) switch{
            1=>"GK",4=>"DR",8=>"DL",16=>"DC",32=>"WBR",64=>"WBL",128=>"DM",
            256=>"MR",512=>"ML",1024=>"MC",2048=>"AMR",4096=>"AML",8192=>"AMC",
            16384=>"ST",32768=>"STR",65536=>"STL",_=>null};
    }
    internal BoardPlayer(int index)=>Index=index;
    internal string Key=>Id??"index-"+Index;
    internal string Position(bool attacking)=>(attacking?Attack:Defend)??"—";
    internal string PitchSlot(bool attack)=>PitchSlot(attack?Attack:Defend,attack?AttackSide:DefendSide);
    internal static string PitchSlot(string position,int side)=>position==null?null:
        position+(side switch{1=>"-R",-1=>"-L",_=>""});
}

internal readonly record struct ProjectedSlot(int Index,int Slot,string Mask,string Role,double? X,double? Y);
internal readonly record struct ReportSlot(int Index,string Mask,string Role);
internal sealed record ReportShape(string Formation,ReportSlot[] Rows);
internal enum OpponentView { Report, Projected, Visualiser, Previous, Fixture, Match }

internal sealed record MatchSlot(int Index,int Selection,bool? Sub,string Mask,string Role)
{
    // PastMatchPlayerTacticData also includes substitutes. The selection
    // index and person identify a starter independently of list order.
    internal static ReportShape Starters(IEnumerable<MatchSlot> rows)
    {
        var slots=new ReportSlot[11];
        foreach(var row in rows)
        {
            if(row.Sub==true)continue;
            if(!row.Sub.HasValue||row.Selection is <0 or >10||slots[row.Selection].Index!=0||
                row.Index<=0||BoardPlayer.Mask(row.Mask)==null)return null;
            slots[row.Selection]=new(row.Index,row.Mask,row.Role);
        }
        return slots.All(r=>r.Index>0)&&slots.Select(r=>r.Index).Distinct().Count()==11?new(null,slots):null;
    }
}

internal sealed class TacticalReport
{
    internal string Formation,Summary,Style,Description;
    internal string[] InPossession,OutOfPossession;
}

internal sealed class TeamNews
{
    internal readonly Dictionary<int,BoardPlayer> Players=new();
    internal string[] Lines;
    // FM can embed several links in one sentence. Preserve the words
    // before and after each linked name.
    internal static string Clean(string raw)=>raw==null?null:System.Text.RegularExpressions.Regex
        .Replace(raw,"\u0001[^\u0001\u0002]*\u0002","").Replace("\u0001","").Trim();
    internal BoardPlayer Link(string line)
    {
        var links=Players.Values.Where(p=>p.Id!=null&&!string.IsNullOrEmpty(p.Name)&&
            line.Contains(p.Name,StringComparison.Ordinal)).Take(2).ToArray();
        return links.Length==1?links[0]:null;
    }
}

internal sealed partial class BoardTeam
{
    internal int Index;
    internal string Name="Team unavailable",Source="XI unavailable";
    internal string Formation,PreviousDate;
    internal bool StarterSlotsOnly;
    internal void WithoutDefensiveData()
    {
        StarterSlotsOnly=true;
        foreach(var p in Players)
        {
            p.Defend=null;
            p.DefendSide=0;
            p.DefendRole=null;
        }
    }
    internal int? RedCards;
    internal bool OnPitch;
    internal TeamNews News=new();
    internal TacticalReport Scout=new();
    internal readonly List<BoardPlayer> Players=new();

    // FM can retain the dismissed player's tactic row. Remove an extra row
    // only when the on-field list is complete and the card count explains it.
    internal static void FilterDismissals(HashSet<int> roster,int count,int? cards,Dictionary<int,BoardPlayer> tactic)
    {
        if(cards is not >0||count+cards!=11||roster.Count!=count||tactic.Count>11||
           !roster.IsSubsetOf(tactic.Keys))return;
        foreach(int id in tactic.Keys.Except(roster).ToArray())tactic.Remove(id);
    }

    internal static string MatchIssue(HashSet<int> onPitch,int expected,bool? pending,IEnumerable<BoardPlayer> players)
    {
        if(!pending.HasValue)return "FM has not confirmed the match state. Refresh to retry.";
        if(pending==true)return "Tactical changes pending. Refresh after FM applies them.";
        if(expected is <1 or >11||onPitch.Count!=expected||players.Count()!=expected||!onPitch.SetEquals(players.Select(p=>p.Index)))
            return "FM’s on-pitch list and tactic do not agree. Refresh after play resumes.";
        if(players.Any(p=>p.Slot is null or <0)||players.Select(p=>p.Slot).Distinct().Count()!=expected)
            return "FM has not confirmed the tactical slots. Refresh to retry.";
        return null;
    }

    // Reports have PersonReference and sided positions, but no selection
    // index. Join the two shapes by player. Never borrow the projection's XI.
    internal BoardTeam ReportTeam(ReportShape attack,ReportShape defend,
        string previousDate=null,List<int> participants=null)
    {
        static bool Complete(ReportShape state)=>state?.Rows?.Length==11&&
            state.Rows.All(r=>r.Index>0&&BoardPlayer.Mask(r.Mask)!=null)&&
            state.Rows.Select(r=>r.Index).Distinct().Count()==11&&
            state.Rows.Select(r=>BoardPlayer.PitchSlot(BoardPlayer.Mask(r.Mask),BoardPlayer.Side(r.Mask))).Distinct().Count()==11;
        if(!Complete(attack)||!Complete(defend))return null;
        var byId=defend.Rows.ToDictionary(r=>r.Index);
        if(previousDate!=null&&(participants==null||!byId.Keys.ToHashSet().SetEquals(participants.Take(11))))return null;
        var result=new BoardTeam{Index=Index,Name=Name,Formation=attack.Formation,PreviousDate=previousDate,
            Source=previousDate==null?"FM report · predicted":"Previous starters"};
        foreach(var ip in attack.Rows)
        {
            if(!byId.TryGetValue(ip.Index,out var oop))return null;
            var p=new BoardPlayer(ip.Index){Source=result.Source};
            p.Bind(null,true,ip.Mask,PreparationRole.Find(true,ip.Role));
            p.Bind(null,false,oop.Mask,PreparationRole.Find(false,oop.Role));
            result.Players.Add(p);
        }
        return result;
    }

    internal BoardTeam PreviousTeam(ReportShape attack,ReportShape defend,string date,List<int> participants)
    {
        if(date==null||participants==null)return null;
        var result=ReportTeam(attack,defend,date,participants);
        if(result==null)return null;
        for(int i=0;i<11;i++)
        {
            if(attack.Rows[i].Index!=defend.Rows[i].Index)return null;
            result.Players[i].Slot=i;
            result.Players[i].Source="Previous match · starting tactic";
        }
        result.Source="Previous match · starters";
        return result;
    }

    internal string Unavailable;
    internal void Choose(IEnumerable<BoardPlayer> selected,string source)
    {
        Players.Clear();
        Players.AddRange(selected);
        Source=Players.Count==0?"XI unavailable":Players.Count==11?source:"Partial selection";
    }
}

// One read of a single native tactic. A report has no selection indices,
// so establish its links by person AND both sided assignments first.
internal sealed class TacticFrame
{
    internal readonly Dictionary<string,string> Context=new(),Baseline=new();
    internal readonly Dictionary<int,BoardPlayer> XI=new();
    internal readonly Dictionary<Projection,List<ProjectedSlot>> Zones=new();
    internal string Issue;
    internal string Stamp=>string.Join("|",Context.OrderBy(x=>x.Key).Select(x=>x.Key+"="+x.Value));
    // Keep the native Visualiser lineup accessible even when it differs
    // from the expected XI. It cannot approve its own coordinates.
    internal BoardTeam VisualiserLineup(BoardTeam source)
    {
        var result=new BoardTeam{Index=source.Index,Name=source.Name,Source="FM Visualiser XI"};
        foreach(var z in Projection.Requests())
        {
            if(!Zones.TryGetValue(z,out var rows)||rows.Count!=11||rows.Select(r=>r.Index).Distinct().Count()!=11)
                return null;
            var sorted=rows.OrderBy(r=>r.Slot).ToArray();
            for(int slot=0;slot<11;slot++)
            {
                var row=sorted[slot];
                if(row.Index<=0||row.Slot!=slot)return null;
                if(result.Players.Count==slot)result.Players.Add(new(row.Index){Source=result.Source});
                var p=result.Players[slot];
                if(p.Index!=row.Index)return null;
                p.Bind(slot,z.Attack,row.Mask,PreparationRole.Find(z.Attack,row.Role));
                if(!p.Matches(z.Attack,slot,row.Mask,row.Role))return null;
            }
        }
        return result;
    }

    internal string ReportStyle;
    internal readonly HashSet<string> ReportOptions=new(),TeamOptions=new();
    internal bool MatchesReport()=>ReportStyle!=null&&ReportStyle==Context.GetValueOrDefault("TacticalStyle")&&
        ReportOptions.IsSubsetOf(TeamOptions);

    private bool BaselineVerified()=>Baseline.Count==30+17*XI.Count&&
        Baseline.All(pair=>pair.Value!=null&&Context.GetValueOrDefault(pair.Key)==pair.Value);

    internal bool Agrees(IEnumerable<BoardPlayer> players)
    {
        var list=players.ToArray();
        return list.Length==XI.Count&&list.Select(p=>p.Index).Distinct().Count()==XI.Count&&
            list.All(p=>XI.TryGetValue(p.Index,out var live)&&(!p.Slot.HasValue||p.Slot==live.Slot)&&
                new[]{true,false}.All(ip=>p.RoleConflict(ip)==null&&p.Role(ip)!=null&&p.Role(ip)==live.Role(ip)&&
                    p.PitchSlot(ip)!=null&&p.PitchSlot(ip)==live.PitchSlot(ip)));
    }

    internal string Publish(BoardTeam team,BoardPitch pitch,TacticFrame check)
    {
        foreach(var p in team.Players)p.Visualiser.Clear();
        if(!pitch.Valid)return "FM did not supply pitch dimensions.";
        if(Issue!=null||check?.Issue!=null)return Issue??check.Issue;
        if(check==null||Context.Count==0||Context.Values.Any(string.IsNullOrEmpty)||check.Stamp!=Stamp||!Agrees(check.XI.Values))
            return "Tactic changed during the read. Refresh.";
        if(team.OnPitch&&(!BaselineVerified()||!check.BaselineVerified()))
            return "Match instructions differ from FM’s confirmed tactic.";
        if(!Agrees(team.Players))return "XI or roles differ from FM’s active tactic.";
        if(XI.Count is <1 or >11||(!team.OnPitch&&XI.Count!=11)||
           XI.Values.Any(p=>p.Slot is null or <0||(!team.OnPitch&&p.Slot>10))||
           XI.Values.Select(p=>p.Slot).Distinct().Count()!=XI.Count)
            return "Incomplete selection in FM.";
        foreach(var z in Projection.Requests())
        {
            if(!Zones.TryGetValue(z,out var rows)||!check.Zones.TryGetValue(z,out var again)||
                rows.Count!=XI.Count||again.Count!=rows.Count||
                !rows.OrderBy(r=>r.Index).SequenceEqual(again.OrderBy(r=>r.Index)))
                return "Visualiser data incomplete or changed. Refresh.";
            int changed=rows.Count(r=>!XI.TryGetValue(r.Index,out var player)||player.Slot!=r.Slot);
            if(changed>0)return $"Visualiser returned a different XI ({changed} of {XI.Count} slots).";
            if(rows.Select(r=>r.Index).Distinct().Count()!=XI.Count||
               rows.Select(r=>r.Mask).Distinct().Count()!=XI.Count||
               rows.Any(r=>!XI.TryGetValue(r.Index,out var p)||!p.Matches(z.Attack,r.Slot,r.Mask,r.Role)||
                  pitch.Normalize(r.X,r.Y)==null))
                return "Visualiser does not match the active tactic.";
        }
        // Commit only after both complete reads agree, including all 18 grids.
        foreach(var p in team.Players)
        {
            p.Slot=XI[p.Index].Slot;
            foreach(var z in Projection.Requests())
            {
                var r=Zones[z].Single(r=>r.Index==p.Index);
                p.Project(z,r.Slot,r.Mask,r.Role,r.X,r.Y,pitch);
            }
        }
        return null;
    }
}

internal sealed class BoardFixture
{
    internal BoardPitch Pitch=BoardPitch.Standard;
    internal string Career,Date,Minute,Issue,Revision;
    internal int ManagerTeam;
    internal BoardTeam Home=new(),Away=new();
    internal readonly Dictionary<OpponentView,BoardFixture> Alternatives=new();
    internal OpponentView View=OpponentView.Projected;
    internal bool Live=>View is OpponentView.Match;
    internal OpponentView Default=>
        Alternatives.ContainsKey(OpponentView.Report)?OpponentView.Report:
        Alternatives.ContainsKey(OpponentView.Fixture)?OpponentView.Fixture:
        View;
    internal string PlanKey=>Key+(View switch{
        OpponentView.Report=>"/report",
        OpponentView.Previous=>"/previous/"+Opponent.PreviousDate,
        OpponentView.Visualiser=>"/visualiser",OpponentView.Fixture=>"/fixture",OpponentView.Match=>"/match",_=>""});
    internal BoardTeam Opponent=>Home.Index==ManagerTeam?Away:Home;
    internal void Compare(OpponentView view,BoardTeam team)
    {
        if(team==null||team.Index!=Opponent.Index||view==View)return;
        team.News=Opponent.News;
        team.Scout=Opponent.Scout;
        Alternatives[view]=new BoardFixture{Pitch=Pitch,Career=Career,Date=Date,ManagerTeam=ManagerTeam,View=view,Minute=Minute,
            Home=Home.Index==ManagerTeam?Home:team,Away=Away.Index==ManagerTeam?Away:team};
    }

    internal bool Valid=>!string.IsNullOrEmpty(Date)&&Home.Index>0&&Away.Index>0&&Home.Index!=Away.Index&&
                          (ManagerTeam==Home.Index||ManagerTeam==Away.Index);
    // Older manual edits and drawings are canvas fractions. Only FM
    // positions need rotation and mapping from the touchlines to the canvas.
    internal Dictionary<BoardPlayer,Spot> Anchors(bool home,int phase,int zone,PreparationPlan plan)
    {
        var anchors=new Dictionary<BoardPlayer,Spot>();
        foreach(var team in new[]{Home,Away})
        {
            var ball=new Projection((team==Home)==home,phase,zone);
            foreach(var p in team.Players)
            {
                if(plan.Moves.TryGetValue(p.Key,out var moved))anchors[p]=moved;
                else if(p.Visualiser.TryGetValue(ball,out var fm))
                {
                    var s=team==Home?fm:new Spot(1-fm.X,1-fm.Y);
                    anchors[p]=BoardPitch.Plot(s.X,s.Y);
                }
            }
        }
        return anchors;
    }

    // Centre the role on the FM point wherever possible. When a label has
    // to move, keep the actual point visible for a leader and for dragging.
    internal static Dictionary<BoardPlayer,Spot> Captions(Dictionary<BoardPlayer,Spot> anchors,float width,float height,bool names=true,bool roles=true)
    {
        var locations=new Dictionary<BoardPlayer,Spot>();
        var used=new List<Spot>();
        var detached=new List<BoardPlayer>();
        float h=MarkerHeight(width,names);
        foreach(var (p,anchor) in anchors)
        {
            var target=new Spot(anchor.X,anchor.Y+(names?h/4/height:0));
            bool clear=target.X*width>=MarkerWidth(width,names,roles)/2+1&&target.X*width<=width-MarkerWidth(width,names,roles)/2-1&&
                target.Y*height>=h/2+1&&target.Y*height<=height-h/2-1&&
                used.All(b=>Math.Abs(target.X-b.X)*width>=MarkerWidth(width,names,roles)+3||Math.Abs(target.Y-b.Y)*height>=h+3)&&
                anchors.All(other=>other.Key==p||Math.Abs(target.X-other.Value.X)*width>MarkerWidth(width,names,roles)/2+7||
                    Math.Abs(target.Y-other.Value.Y)*height>h/2+7);
            var caption=clear?target:Free(anchor,used,width,height,anchors.Values,names,roles);
            locations.Add(p,caption);
            used.Add(caption);
            if(!clear)detached.Add(p);
        }
        // Only detached labels may trade places. Their rectangles are
        // already clear of every pitch point, including their own.
        float Cost(BoardPlayer p,Spot s)
        {
            float x=(s.X-anchors[p].X)*width,y=(s.Y-anchors[p].Y)*height;
            return x*x+y*y;
        }
        for(int pass=0;pass<detached.Count;pass++)
        {
            bool changed=false;
            for(int i=0;i<detached.Count;i++)
            for(int j=i+1;j<detached.Count;j++)
            {
                var p=detached[i];var q=detached[j];
                var a=locations[p];var b=locations[q];
                if(Cost(p,b)+Cost(q,a)+1>=Cost(p,a)+Cost(q,b))continue;
                locations[p]=b;locations[q]=a;changed=true;
            }
            if(!changed)break;
        }
        return locations;
    }
    internal static float MarkerWidth(float width,bool names=true,bool roles=true)=>names?Math.Clamp(width*.095f,88,108):roles?79:34;
    internal static float MarkerHeight(float width,bool names=true)=>names?(width<1120?38:48):24;
    private static Spot Free(Spot requested,List<Spot> used,float width,float height,IEnumerable<Spot> anchors,bool names,bool roles)
    {
        float dx=(MarkerWidth(width,names,roles)+3)/width,dy=(MarkerHeight(width,names)+3)/height;
        float left=dx/2,top=dy/2;
        if(dx>=1||dy>=1)return requested;
        Spot Clamp(float x,float y)=>new(Math.Clamp(x,left,1-left),Math.Clamp(y,top,1-top));
        var target=Clamp(requested.X,requested.Y);
        bool Fits(Spot s)
        {
            foreach(var b in used)
                if(Math.Abs(s.X-b.X)<dx-.00001f&&Math.Abs(s.Y-b.Y)<dy-.00001f)return false;
            foreach(var a in anchors)
                if(Math.Abs(s.X-a.X)<=left+5/width&&Math.Abs(s.Y-a.Y)<=top+5/height)return false;
            return true;
        }
        if(Fits(target))return target;
        // Search in equal screen distances so a nearby horizontal gap beats
        // a long vertical leader. Stop as soon as the next ring is farther.
        float best=float.MaxValue;
        Spot result=target;
        for(int ring=1;ring<=Math.Ceiling(Math.Max(width,height)/10)&&ring*ring<=best;ring++)
        {
            for(int i=-ring;i<=ring;i++)
            for(int j=-ring;j<=ring;j++)
            {
                if(Math.Max(Math.Abs(i),Math.Abs(j))!=ring)continue;
                float score=i*i+j*j;
                if(score>=best)continue;
                var next=Clamp(target.X+i*10/width,target.Y+j*10/height);
                if(Fits(next)){best=score;result=next;}
            }
        }
        return result;
    }

    internal string Key=>$"{Career}/{ManagerTeam}/{Date}/{Home.Index}/{Away.Index}";
}

// All sizes are FM panel units. Screen pixels vary with FM's UI scale.
internal readonly record struct BoardLayout(bool Compact,bool Narrow,bool Short,int PanelWidth,bool Split)
{
    internal static BoardLayout For(float width,float height)=>
        new(width<1320,width<1060,height<750,width<1060?242:width<1320?258:width<1620?282:width<1900?294:330,width>=1650);
}
