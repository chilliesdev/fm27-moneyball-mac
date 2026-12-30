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
    // Limit the quadratic bend, not individual samples. The maximum
    // displacement towards an edge is (sqrt(gap A) + sqrt(gap B))².
    private static float Bend(float a,float b,float amount,float lower,float upper)
    {
        static float Limit(float a,float b)
        {
            float sum=MathF.Sqrt(Math.Max(0,a))+MathF.Sqrt(Math.Max(0,b));
            return sum*sum;
        }
        return Math.Clamp(amount,-Limit(a-lower,b-lower),Limit(upper-a,upper-b));
    }
    internal Spot At(float t)
    {
        if(Tool=="Line")return new(From.X+(To.X-From.X)*t,From.Y+(To.Y-From.Y)*t);
        var a=BoardPitch.Clamp(From);
        var b=BoardPitch.Clamp(To);
        if(t<=0)return a;
        if(t>=1)return b;
        if(Tool!="Curve")return new(a.X+(b.X-a.X)*t,a.Y+(b.Y-a.Y)*t);
        float dx=b.X-a.X,dy=b.Y-a.Y,bend=t*(1-t);
        float x=Bend(a.X,b.X,-dy*.8f*.65f,BoardPitch.Left,BoardPitch.Right);
        float y=Bend(a.Y,b.Y,dx*.8f*1.54f,BoardPitch.Top,BoardPitch.Bottom);
        return BoardPitch.Clamp(new(a.X+dx*t+x*bend,a.Y+dy*t+y*bend));
    }

    internal Vector2 ArrowWing(float width,float height,int side)
    {
        var end=At(1).Pixel(width,height);
        var delta=end-At(.95f).Pixel(width,height);
        if(delta.LengthSquared()<.0001f)return end;
        var direction=Vector2.Normalize(delta);
        var wing=end-direction*15+new Vector2(-direction.Y,direction.X)*(side*8);
        return BoardPitch.Clamp(new(wing.X/width,wing.Y/height)).Pixel(width,height);
    }

    internal bool Hit(Vector2 point,float width,float height)
    {
        bool HitsSegment(Vector2 start,Vector2 end)
        {
            var delta=end-start;
            float t=Math.Clamp(Vector2.Dot(point-start,delta)/Math.Max(.001f,delta.LengthSquared()),0,1);
            return Vector2.DistanceSquared(point,start+delta*t)<=100;
        }
        var a=At(0).Pixel(width,height);
        int count=Tool=="Curve"?32:1;
        for(int i=1;i<=count;i++)
        {
            var b=At((float)i/count).Pixel(width,height);
            if(HitsSegment(a,b))return true;
            a=b;
        }
        return Tool!="Line"&&(HitsSegment(a,ArrowWing(width,height,-1))||HitsSegment(a,ArrowWing(width,height,1)));
    }
}

internal sealed class PreparationPlan
{
    public Dictionary<string,Spot> Moves {get;set;}=new();
    public HashSet<string> ConfirmedMoves {get;set;}=new();
    public List<Drawing> Drawings {get;set;}=new();
    private readonly Stack<Action> _undo=new();
    // An FM index can be reused. Only the original object can carry an
    // unidentified move. It never enters the persistent plan.
    private Dictionary<BoardPlayer,Spot> _temporary=new();
    private HashSet<BoardPlayer> _roster=new();
    internal bool HasMoves=>Moves.Count>0||_temporary.Count>0;
    internal bool Resolve(IEnumerable<BoardPlayer> players)
    {
        _roster=players.ToHashSet();
        bool changed=false;
        foreach(var (player,point) in _temporary.ToArray())
        {
            if(!_roster.Contains(player)||_roster.Any(other=>other!=player&&
                (other.Index==player.Index||player.Id!=null&&other.Id==player.Id)))
            {
                _temporary.Remove(player);
                continue;
            }
            if(string.IsNullOrEmpty(player.Id))continue;
            _temporary.Remove(player);
            if(Moves.TryAdd(player.Id,point))
            {
                ConfirmedMoves.Add(player.Id);
                changed=true;
            }
        }
        return changed;
    }
    internal bool TryMove(BoardPlayer player,out Spot point)
    {
        if(player.Id==null)return _temporary.TryGetValue(player,out point);
        return Moves.TryGetValue(player.Id,out point)&&
            (ConfirmedMoves.Contains(player.Id)||!FormerGridPoint(point));
    }
    // Older plans mixed diagram seeds and individual placements in Moves.
    // Preserve the original values but require a fresh placement for any
    // point that may have come from that grid. Never use it as an anchor.
    private static bool FormerGridPoint(Spot point)
    {
        float line=(point.X-BoardPitch.Left)*7/.95f;
        float side=((point.Y-BoardPitch.Top)/.93f-.5f)/.18f;
        return line>.99f&&line<6.01f&&Math.Abs(side)<2.01f&&
            Math.Abs(line-MathF.Round(line))<.00001f&&Math.Abs(side-MathF.Round(side))<.00001f;
    }
    internal bool NeedsPlacement(BoardPlayer player)=>player.Id!=null&&Moves.ContainsKey(player.Id)&&!Moved(player);
    internal bool Moved(BoardPlayer player)=>TryMove(player,out _);
    private void SaveShape(bool includeDrawings=false)
    {
        var moves=new Dictionary<string,Spot>(Moves);
        var confirmed=new HashSet<string>(ConfirmedMoves);
        var temporary=new Dictionary<BoardPlayer,Spot>(_temporary);
        var drawings=Drawings;
        _undo.Push(()=>{
            Moves=moves;
            ConfirmedMoves=confirmed;
            _temporary=temporary;
            if(includeDrawings)Drawings=drawings;
            Resolve(_roster);
        });
    }
    internal bool CanUndo=>_undo.Count>0;
    internal void Undo(){if(_undo.TryPop(out var revert))revert();}
    internal void Move(BoardPlayer player,Spot spot)
    {
        SaveShape();
        if(player.Id==null)
        {
            _roster.Add(player);
            _temporary[player]=spot;
        }
        else
        {
            Moves[player.Id]=spot;
            ConfirmedMoves.Add(player.Id);
        }
    }
    internal void Add(Drawing drawing)
    {
        if(!IsDrawing(drawing.Tool))return;
        _undo.Push(()=>Drawings.RemoveAt(Drawings.Count-1));
        Drawings.Add(drawing);
    }
    internal static bool IsDrawing(string tool)=>tool is "Run" or "Pass" or "Line" or "Curve";
    internal static string ActiveTool(string tool,BoardPlayer selected)=>tool=="Place"&&selected==null?"Move":tool;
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
        SaveShape(true);
        Moves=new();
        ConfirmedMoves=new();
        _temporary=new();
        Drawings=new();
    }
    internal void ResetShape()
    {
        SaveShape();
        Moves=new();
        ConfirmedMoves=new();
        _temporary=new();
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
    internal const float Left=.025f,Right=.975f,Top=.035f,Bottom=.965f;
    internal static Spot Clamp(Spot s)=>new(Math.Clamp(s.X,Left,Right),Math.Clamp(s.Y,Top,Bottom));
    internal static Spot Plot(float x,float y)=>new(Left+.95f*x,Top+.93f*y);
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
    // Centres of the 24 neutral PitchIndicatorSlot rectangles measured
    // twice on FM's Positional FMTacticsPanel, in PositionID order.
    // These are UI slots, never ball-zone or role movement coordinates.
    internal static Spot? FormationSlot(string key)=>key switch
    {
        "GK"=>new(224.535f/450.13f,604.27f/660.27f),
        "DR"=>new(404.26f/450.13f,494.935f/660.27f),
        "DC-R"=>new(314.66f/450.13f,494.935f/660.27f),
        "DC"=>new(225.06f/450.13f,494.935f/660.27f),
        "DC-L"=>new(134.935f/450.13f,494.935f/660.27f),
        "DL"=>new(44.8f/450.13f,494.935f/660.27f),
        "WBR"=>new(404.26f/450.13f,385.065f/660.27f),
        "DM-R"=>new(314.66f/450.13f,385.065f/660.27f),
        "DM"=>new(225.06f/450.13f,385.065f/660.27f),
        "DM-L"=>new(134.935f/450.13f,385.065f/660.27f),
        "WBL"=>new(44.8f/450.13f,385.065f/660.27f),
        "MR"=>new(404.26f/450.13f,275.195f/660.27f),
        "MC-R"=>new(314.66f/450.13f,275.195f/660.27f),
        "MC"=>new(225.06f/450.13f,275.195f/660.27f),
        "MC-L"=>new(134.935f/450.13f,275.195f/660.27f),
        "ML"=>new(44.8f/450.13f,275.195f/660.27f),
        "AMR"=>new(404.26f/450.13f,165.335f/660.27f),
        "AMC-R"=>new(314.66f/450.13f,165.335f/660.27f),
        "AMC"=>new(225.06f/450.13f,165.335f/660.27f),
        "AMC-L"=>new(134.935f/450.13f,165.335f/660.27f),
        "AML"=>new(44.8f/450.13f,165.335f/660.27f),
        "ST-R"=>new(314.66f/450.13f,56.0f/660.27f),
        "ST"=>new(225.06f/450.13f,56.0f/660.27f),
        "ST-L"=>new(134.935f/450.13f,56.0f/660.27f),
        _=>null
    };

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
    internal bool IdentityConflict {get;private set;}
    internal void ObserveIdentity(string id)
    {
        if(IdentityConflict||string.IsNullOrEmpty(id))return;
        if(Id!=null&&Id!=id)
        {
            IdentityConflict=true;
            Id=null;
        }
        else Id=id;
    }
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
        if(slot.HasValue&&(slot<0||!live&&slot>10))_slotConflict=true;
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
        if(_slotConflict)Slot=null;
        if(_slotConflict||_attackConflict){Attack=null;AttackRole=null;}
        if(_slotConflict||_defendConflict){Defend=null;DefendRole=null;}
    }
    internal readonly Dictionary<Projection,Spot> Visualiser=new();
    internal bool Matches(bool attack,int slot,string mask,string role)=>slot==Slot&&MatchesRole(attack,mask,role);
    internal bool MatchesRole(bool attack,string mask,string role)=>
        Mask(mask)==Position(attack)&&Role(attack)!=null&&
        Side(mask)==(attack?AttackSide:DefendSide)&&PreparationRole.Find(attack,role)==Role(attack);
    internal void Project(Projection ball,int slot,string mask,string role,double? x,double? y,BoardPitch size)
    {
        if(!Matches(ball.Attack,slot,mask,role)||size.Normalize(x,y) is not Spot spot)return;
        ProjectPosition(ball,spot);
    }
    internal void ProjectPosition(Projection ball,Spot spot)
    {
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
    internal bool Vacant {get;init;}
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
    internal bool SlotConflict=>_slotConflict;
    internal string Position(bool attacking)=>(attacking?Attack:Defend)??"—";
    internal string PitchSlot(bool attack)=>PitchSlot(attack?Attack:Defend,attack?AttackSide:DefendSide);
    internal static string PitchSlot(string position,int side)=>position==null?null:
        position+(side switch{1=>"-R",-1=>"-L",_=>""});
}

internal readonly record struct ProjectedSlot(int Index,int Slot,string Mask,string Role,double? X,double? Y);
internal readonly record struct ReportSlot(int Index,string Mask,string Role);
internal sealed record ReportShape(string Formation,ReportSlot[] Rows);
internal enum OpponentView { Report, Projected, Visualiser, Previous, Fixture, Match, Estimated }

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
    internal bool IsVisualiserXI {get;init;}
    internal bool Estimated;
    internal TeamNews News=new();
    internal TacticalReport Scout=new();
    internal readonly List<BoardPlayer> Players=new();
    internal string LineupIssue;

    internal string CardSummary()
    {
        int named=Players.Count(p=>!p.Vacant);
        string source=OnPitch?$"Match XI · {named} players":Estimated?"Estimated XI":Source switch
        {
            "FM report · predicted"=>"Predicted XI",
            "FM projected XI"=>"Projected XI",
            "FM Visualiser XI"=>"Visualiser XI",
            "Previous match · starters" or "Previous starters"=>"Last XI",
            _=>Source
        };
        if(!OnPitch&&named<11)source+=$" · {named}/11";
        return string.IsNullOrWhiteSpace(Formation)?source:source+" · "+Formation;
    }

    internal static string CardChanges(int moved,int unplaced)
    {
        if(moved==0)return unplaced==0?null:$"{unplaced} unplaced";
        return unplaced==0?$"{moved} moved":$"{moved} moved · {unplaced} unplaced";
    }

    // Count the original FM rows. A fixture XI has no substitute rows;
    // the previous-match participant list can legitimately include them.
    internal static bool ReadLineup(IEnumerable<int> rows,List<int> players,bool fixture)
    {
        players.Clear();
        foreach(int index in rows)
        {
            if(index<=0||players.Contains(index)||(fixture&&players.Count>=11))
            {
                players.Clear();
                return false;
            }
            players.Add(index);
        }
        return !fixture||players.Count==11;
    }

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
    internal string Comparison;
    internal readonly List<(string Label,string Change)> Differences=new();
    internal bool HasSelectionSlots=>Players.All(p=>p.Slot.HasValue);
    internal string DifferenceHeading=>HasSelectionSlots?"Lineup → Visualiser":"Lineup and Visualiser";
    internal string SlotDifferences=>Differences.Count==0?null:DifferenceHeading+"\n"+
        string.Join("\n",Differences.Select(d=>$"{d.Label} · {d.Change}"));

    internal void Choose(IEnumerable<BoardPlayer> selected,string source)
    {
        Players.Clear();
        Players.AddRange(selected);
        RejectConflicts();
        Source=Players.Count==0?"XI unavailable":Players.Count==11?source:"Partial selection";
    }
    internal bool HasConflicts()=>Players.Count>11||Players.Any(p=>p.Index<=0&&!p.Vacant||p.IdentityConflict||p.SlotConflict||p.Slot<0||
            !OnPitch&&p.Slot>10)||Players.Select(p=>p.Index).Distinct().Count()!=Players.Count||
        Players.Where(p=>p.Id!=null).GroupBy(p=>p.Id).Any(g=>g.Count()>1)||
        Players.Where(p=>p.Slot.HasValue).GroupBy(p=>p.Slot).Any(g=>g.Count()>1);

    internal void RejectConflicts()
    {
        if(HasConflicts())
        {
            Players.Clear();
            LineupIssue="FM supplied conflicting lineup rows.";
            Source="XI unavailable";
        }
    }

    // Use the opponent's own FM assignments first. Missing positions use
    // the player's best position and, as a last resort, an open diagram slot.
    // These display slots never alter the FM roles or enter the phase grid.
    private static readonly string[] Diagram={"GK","DR","DC-R","DC-L","DL","DM-R","DM-L","AMR","AMC","AML","ST"};
    internal Dictionary<BoardPlayer,string> FormationSlots(bool attack)
    {
        var result=new Dictionary<BoardPlayer,string>();
        var used=new HashSet<string>();
        void Assign(BoardPlayer player,string slot)
        {
            if(BoardPitch.FormationSlot(slot)!=null&&used.Add(slot))result[player]=slot;
        }
        foreach(var p in Players)Assign(p,p.PitchSlot(attack));
        foreach(var p in Players.Where(p=>!result.ContainsKey(p)))
        {
            var position=p.PitchSlot(!attack)??p.Best;
            if(position==null)continue;
            foreach(var slot in new[]{position,position+"-R",position+"-L"})
            {
                Assign(p,slot);
                if(result.ContainsKey(p))break;
            }
        }
        foreach(var p in Players.Where(p=>!result.ContainsKey(p)))
            Assign(p,Diagram.FirstOrDefault(s=>!used.Contains(s)));
        return result;
    }

    internal BoardTeam Estimate(IEnumerable<BoardPlayer> candidates,IEnumerable<int> recent,int count=11)
    {
        count=Math.Clamp(count,1,11);
        var result=new BoardTeam{Index=Index,Name=Name,Estimated=true,Source="Estimated XI"};
        var starters=recent.Take(11).ToHashSet();
        var squad=candidates.Where(p=>p.Index>0&&!p.IdentityConflict&&
                !string.IsNullOrWhiteSpace(p.Name)&&!News.Players.ContainsKey(p.Index))
            .OrderByDescending(p=>starters.Contains(p.Index))
            .ThenByDescending(p=>p.Stats.GetValueOrDefault("Minutes"))
            .ThenBy(p=>p.Index).DistinctBy(p=>p.Index).DistinctBy(p=>p.Id??"index-"+p.Index).ToList();
        // Prefer a balanced XI. The ranking breaks ties within each slot.
        // Never put a second known goalkeeper in an outfield slot.
        foreach(var slot in Diagram.Take(count))
        {
            var position=slot.Split('-')[0];
            var player=squad.FirstOrDefault(p=>p.Best==position);
            if(player==null)continue;
            result.Players.Add(player);
            squad.Remove(player);
        }
        result.Players.AddRange(squad.Where(p=>p.Best!="GK").Take(count-result.Players.Count));
        for(int i=0;i<result.Players.Count;i++)
        {
            var p=result.Players[i];
            var pick=new BoardPlayer(p.Index){Id=p.Id,Name=p.Name,Surname=p.Surname,Number=p.Number,
                Best=p.Best,Natural=p.Natural,Age=p.Age,Nation=p.Nation,Source=result.Source};
            foreach(var (field,value) in p.Stats)pick.Stats[field]=value;
            result.Players[i]=pick;
        }
        int named=result.Players.Count;
        if(named<count)
        {
            result.Source=named==0?"Formation · open slots":"Estimated XI · "+named+" named";
            for(int i=named;i<count;i++)
                result.Players.Add(new(-1-i){Vacant=true,Name="Open slot",Surname="Open",Source="No player supplied"});
        }
        return result;
    }
}

// One read of a single native tactic. A report has no selection indices,
// so establish its links by person AND both sided assignments first.
internal sealed class TacticFrame
{
    internal readonly Dictionary<string,string> Context=new(),Baseline=new();
    internal readonly Dictionary<int,BoardPlayer> XI=new();
    internal readonly Dictionary<int,BoardPlayer> People=new();
    internal readonly Dictionary<Projection,List<ProjectedSlot>> Zones=new();
    internal string Issue;
    internal string Stamp=>string.Join("|",Context.OrderBy(x=>x.Key).Select(x=>x.Key+"="+x.Value));
    private static bool SeparateLink(string key)=>key is "NextOppositionInstructionsTeam" or "NextOppositionTacticIsValid";
    // A missing fixture link blocks automatic placement. Keep it distinct
    // from a failed tactic read, which must also block the comparison.
    internal string[] CheckContext()
    {
        var missing=Context.Where(pair=>string.IsNullOrEmpty(pair.Value)).Select(pair=>pair.Key).ToArray();
        var failure=missing.FirstOrDefault(key=>!SeparateLink(key));
        if(failure!=null)Issue??=failure switch{
            "State/True" or "State/False" or "TacticalPositionsCombined"=>"FM has not verified both sets of roles.",
            "Tactic" or "Team" or "IsDuringMatch"=>"No verified FM tactic for this match.",
            "NextMatchOpponent"=>"FM has not linked this tactic to the fixture.",
            "MatchTeamHasPendingChanges"=>"Waiting for FM to apply changes.",
            _=>"FM could not verify the tactical instructions."
        };
        return missing;
    }
    // Build the native lineup from the first read. Publishing its positions
    // still requires a second, independent read of the complete grid.
    internal BoardTeam VisualiserLineup(BoardTeam source)
    {
        var result=new BoardTeam{Index=source.Index,Name=source.Name,Source="FM Visualiser XI",IsVisualiserXI=true};
        foreach(bool attack in new[]{true,false})
        {
            // Lineup membership is independent of the ball location. Use the
            // most frequent complete assignment, rejecting an ambiguous tie.
            var shapes=Zones.Where(z=>z.Key.Attack==attack&&z.Value.Count==11&&
                    z.Value.Select(r=>r.Index).Distinct().Count()==11)
                .Select(z=>z.Value.OrderBy(r=>r.Slot).ToArray())
                .GroupBy(rows=>string.Join("|",rows.Select(r=>$"{r.Index}/{r.Slot}/{r.Mask}/{r.Role}")))
                .OrderByDescending(g=>g.Count()).Take(2).ToArray();
            if(shapes.Length==0||shapes.Length==2&&shapes[0].Count()==shapes[1].Count())return null;
            var sorted=shapes[0].First();
            for(int slot=0;slot<11;slot++)
            {
                var row=sorted[slot];
                if(row.Index<=0||row.Slot!=slot)return null;
                if(result.Players.Count==slot)result.Players.Add(new(row.Index){Source=result.Source});
                var p=result.Players[slot];
                if(p.Index!=row.Index)return null;
                p.Bind(slot,attack,row.Mask,PreparationRole.Find(attack,row.Role));
                if(!p.Matches(attack,slot,row.Mask,row.Role))return null;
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

    internal bool MatchesFixture(IEnumerable<int> lineup)
    {
        var rows=lineup.ToArray();
        return rows.Length==11&&rows.Distinct().Count()==11&&XI.Count==11&&rows.All(XI.ContainsKey)&&
            XI.Values.All(p=>!p.SlotConflict&&p.Slot is >=0 and <=10)&&
            XI.Values.Select(p=>p.Slot).Distinct().Count()==11;
    }

    // Use one publication path for the FM feed and the model regressions.
    internal void PublishLineup(BoardTeam team,BoardPitch pitch,TacticFrame check,bool opponent,bool report)
    {
        team.Unavailable=Publish(team,pitch,check);
        if(team.Unavailable==null&&report&&(!MatchesReport()||!check.MatchesReport()||
            !ReportOptions.SetEquals(check.ReportOptions)))
        {
            team.Unavailable="FM has not verified the report instructions.";
            foreach(var p in team.Players)p.Visualiser.Clear();
        }
        if(opponent)CompareVisualiser(team,pitch,check);
    }

    internal string Publish(BoardTeam team,BoardPitch pitch,TacticFrame check)
    {
        team.Comparison=null;
        team.Differences.Clear();
        foreach(var p in team.Players)p.Visualiser.Clear();
        if(!pitch.Valid)return "FM did not supply pitch dimensions.";
        if(team.LineupIssue!=null||team.HasConflicts())return team.LineupIssue??"Conflicting FM lineup.";
        if(Issue!=null||check?.Issue!=null)return Issue??check.Issue;
        if(check==null||Context.Count==0||check.Stamp!=Stamp||!Agrees(check.XI.Values))
            return "Tactic changed during the read. Refresh.";
        if(Context.Any(x=>string.IsNullOrEmpty(x.Value)&&!SeparateLink(x.Key)))
            return "FM could not verify the tactical instructions.";
        if(Context.Values.Any(string.IsNullOrEmpty))return "FM has not linked this tactic to the fixture.";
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
            if(changed>0)return $"Visualiser differs in {changed} of {XI.Count} slots.";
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

    // Both reads must agree on the full grid. Only the separate Visualiser
    // XI can use its own assignments when the active tactic differs.
    internal void CompareVisualiser(BoardTeam team,BoardPitch pitch,TacticFrame check)
    {
        if(team.Unavailable==null)return;
        team.Comparison=null;
        team.Differences.Clear();
        foreach(var p in team.Players)p.Visualiser.Clear();
        if(!pitch.Valid||check==null||team.Players.Count==0||team.HasConflicts())return;
        var players=team.Players.ToDictionary(p=>p.Index);
        var slots=team.Players.Where(p=>p.Slot.HasValue).ToLookup(p=>p.Slot.Value);
        static string Name(BoardPlayer player)=>player?.Name??player?.Surname??"Name unavailable";
        var changes=new Dictionary<(int Slot,BoardPlayer Lineup,int Visualiser),HashSet<string>>();
        var seen=new HashSet<int>();
        bool complete=true;
        var differences=new HashSet<(string Label,string Change)>();
        var points=new List<(BoardPlayer Player,Projection Zone,ProjectedSlot Row)>();
        bool ownGrid=team.IsVisualiserXI&&!team.OnPitch;
        bool validContext=team.LineupIssue==null&&Agrees(check.XI.Values)&&XI.Count==players.Count&&
            (team.OnPitch||players.Count==11)&&XI.Values.All(p=>p.Slot>=0&&!p.SlotConflict)&&
            XI.Values.Select(p=>p.Slot).Distinct().Count()==XI.Count;
        // A separate tactic can use a different slot order. Reject the
        // disputed zone, keeping the stable order from the other grids.
        var gridSlots=Zones.Values.SelectMany(rows=>rows).GroupBy(row=>row.Index)
            .ToDictionary(g=>g.Key,g=>{
                var choices=g.GroupBy(r=>r.Slot).OrderByDescending(s=>s.Count()).Take(2).ToArray();
                return choices.Length==2&&choices[0].Count()==choices[1].Count()?-1:choices[0].Key;
            });
        foreach(var z in Projection.Requests())
        {
            if(!Zones.TryGetValue(z,out var rows)||!check.Zones.TryGetValue(z,out var again)||
                rows.Count!=players.Count||rows.Select(r=>r.Index).Distinct().Count()!=rows.Count||
                rows.Select(r=>r.Slot).Distinct().Count()!=rows.Count||
                rows.Select(r=>r.Mask).Distinct().Count()!=rows.Count||
                !rows.OrderBy(r=>r.Index).SequenceEqual(again.OrderBy(r=>r.Index)))
            {
                complete=false;
                continue;
            }
            bool valid=true;
            foreach(var row in rows)
            {
                seen.Add(row.Index);
                if(row.Slot<0||!team.OnPitch&&row.Slot>10)
                    valid=complete=false;
                else if(!ownGrid&&gridSlots[row.Index]!=row.Slot)
                    valid=complete=false;
                if(!players.TryGetValue(row.Index,out var p))
                {
                    // A position in a report is not a selection index. The same
                    // Visualiser player can share a position with two different
                    // report players across possession states.
                    var occupants=slots[row.Slot].ToArray();
                    var key=(row.Slot,occupants.Length==1?occupants[0]:null,row.Index);
                    if(!changes.TryGetValue(key,out var positions))changes[key]=positions=new();
                    var position=BoardPlayer.PitchSlot(BoardPlayer.Mask(row.Mask),BoardPlayer.Side(row.Mask));
                    if(position!=null&&occupants.Length!=1)positions.Add(position);
                    valid=false;
                    continue;
                }
                if(ownGrid&&p.Slot!=row.Slot)valid=false;
                if(p.Slot is int current&&current!=row.Slot)
                    differences.Add((p.Caption,$"{current+1} → {row.Slot+1}"));
                if(!p.MatchesRole(z.Attack,row.Mask,row.Role))
                {
                    string phase=z.Attack?"In possession":"Out of possession";
                    string position=BoardPlayer.PitchSlot(BoardPlayer.Mask(row.Mask),BoardPlayer.Side(row.Mask));
                    differences.Add(($"{p.Caption} · {phase}",$"{p.Assignment(z.Attack)} → {position} {PreparationRole.Find(z.Attack,row.Role)?.Code}"));
                    valid=false;
                }
                if(p.RoleConflict(z.Attack)!=null||pitch.Normalize(row.X,row.Y)==null)valid=false;
                if(!ownGrid&&(!XI.TryGetValue(row.Index,out var native)||
                   !native.MatchesRole(z.Attack,row.Mask,row.Role)))valid=false;
            }
            if(valid)foreach(var row in rows)points.Add((players[row.Index],z,row));
        }
        team.Differences.Clear();
        if(complete&&seen.Count==players.Count)
            foreach(var p in team.Players.Where(p=>p.Slot==null&&!seen.Contains(p.Index)))
                team.Differences.Add(("Lineup only",Name(p)));
        foreach(var (key,positions) in changes.OrderBy(pair=>pair.Key.Slot))
        {
            string label=$"Slot {key.Slot+1}";
            if(positions.Count>0)label+=" · "+string.Join(" / ",positions);
            string projected=Name(People.GetValueOrDefault(key.Visualiser)??XI.GetValueOrDefault(key.Visualiser));
            if(key.Lineup==null)
                team.Differences.Add((complete&&seen.Count==players.Count?"Visualiser only":"Visualiser",projected+" · "+label));
            else
                team.Differences.Add((label,$"{Name(key.Lineup)} → {projected}"));
        }
        team.Differences.AddRange(differences);
        if(!validContext||points.Count==0||Issue!=null||check.Issue!=null||Stamp!=check.Stamp||
           !Context.ContainsKey("Tactic")||!Context.ContainsKey("TacticalPositionsCombined")||
           Context.Any(x=>string.IsNullOrEmpty(x.Value)&&!SeparateLink(x.Key))||
           team.OnPitch&&(!BaselineVerified()||!check.BaselineVerified()))return;
        team.Comparison=points.Count==players.Count*18?"FM Visualiser · separate tactic":"FM Visualiser · verified zones";
        foreach(var (player,zone,row) in points)
            player.ProjectPosition(zone,pitch.Normalize(row.X,row.Y).Value);
    }
}

// Keep refresh safety checks immediate. Delay only the visual cue so fast
// background reads finish without flashing the toolbar.
internal struct PreparationRefresh
{
    internal bool Pending {get;private set;}
    internal bool Visible {get;private set;}
    private float _due;

    // Return true only when the icon needs repainting.
    internal bool Set(bool pending,float now,bool background=false)
    {
        if(pending&&!Pending)_due=now+.5f;
        Pending=pending;
        if(pending&&background)return Tick(now);
        if(Visible==pending)return false;
        Visible=pending;
        return true;
    }

    internal bool Tick(float now)
    {
        if(!Pending||Visible||now<_due)return false;
        Visible=true;
        return true;
    }
}

internal enum PreparationStage { Fixture, Teams, Profiles, Stats, Confirm }

internal readonly record struct PreparationProgress(PreparationStage Stage,int Pending)
{
    internal string Text(int seconds)
    {
        string name=Stage switch{
            PreparationStage.Fixture=>"Checking fixture",
            PreparationStage.Teams=>"Reading lineups",
            PreparationStage.Profiles=>"Reading tactics",
            PreparationStage.Stats=>"Reading players",
            _=>"Verifying tactics"};
        return $"{name} · {seconds}s"+(Pending>0?$" · {Pending} pending":"");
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
    internal OpponentView Default
    {
        get
        {
            if(Live)return View;
            foreach(var view in new[]{OpponentView.Fixture,OpponentView.Report,OpponentView.Projected,
                OpponentView.Visualiser,OpponentView.Previous,OpponentView.Estimated})
            {
                var candidate=Lineup(view);
                if(candidate?.CompleteXI==true)return view;
            }
            return View;
        }
    }
    internal string PlanKey=>Key+(View switch{
        OpponentView.Report=>"/report",
        OpponentView.Previous=>"/previous/"+Opponent.PreviousDate,
        OpponentView.Visualiser=>"/visualiser",OpponentView.Fixture=>"/fixture",OpponentView.Match=>"/match",
        OpponentView.Estimated=>"/estimated",_=>""});
    internal BoardTeam Opponent=>Home.Index==ManagerTeam?Away:Home;
    internal bool CompleteXI=>Opponent.Players.Count==11&&!PositionsBlocked;
    internal BoardFixture Lineup(OpponentView view)=>view==View?this:Alternatives.GetValueOrDefault(view);
    internal bool RetainWhileUpdating(BoardFixture incoming)
    {
        if(!Valid||incoming==null)return false;
        if(!incoming.Valid)return string.IsNullOrEmpty(incoming.Date)||incoming.Date==Date;
        if(incoming.Key!=Key||incoming.Live!=Live)return false;
        if(Live)return Opponent.OnPitch&&!incoming.Opponent.OnPitch;
        var next=incoming.Lineup(incoming.Default)?.Opponent;
        return !Opponent.Estimated&&Opponent.Players.Count==11&&
            (next==null||next.Estimated||next.Players.Count<11);
    }
    internal bool OpposingConflict()=>Home.Players.Any(a=>Away.Players.Any(b=>
        a.Index==b.Index||a.Id!=null&&a.Id==b.Id));
    // The managed team is shared by all alternatives. An opposing conflict
    // belongs to the pair, so never clear a shared team's verified points.
    internal string LineupIssueFor(BoardTeam team)=>OpposingConflict()
        ?"FM lists the same player on both sides.":team.LineupIssue;
    internal BoardPlayer RetainSelection(BoardPlayer selected)
    {
        if(selected==null||selected.Vacant||selected.IdentityConflict||OpposingConflict()||Home.HasConflicts()||Away.HasConflicts())return null;
        var matches=Home.Players.Concat(Away.Players).Where(p=>selected.Id!=null
            ?p.Id==selected.Id:ReferenceEquals(p,selected)).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }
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
    private bool PositionsBlocked=>OpposingConflict()||Home.HasConflicts()||Away.HasConflicts();
    private Projection Viewpoint(BoardTeam team,bool home,int phase,int zone)=>new((team==Home)==home,phase,zone);
    internal bool UsesFormation(BoardTeam team,Projection viewpoint)
    {
        if(!Valid||team.Players.Count==0||PositionsBlocked)return false;
        if((team.Unavailable==null||team.Comparison!=null)&&
            team.Players.All(p=>p.Visualiser.ContainsKey(viewpoint)))return false;
        if(team==Opponent)return true;
        // A match tweak can invalidate the projection without invalidating the
        // on-pitch XI. Never invent or borrow a position for the managed team.
        if(team.Index!=ManagerTeam||!team.OnPitch||team.LineupIssue!=null)return false;
        var slots=new HashSet<string>();
        return team.Players.All(p=>!p.Vacant&&p.Slot.HasValue&&
            p.PitchSlot(viewpoint.Attack) is string slot&&BoardPitch.FormationSlot(slot)!=null&&slots.Add(slot));
    }
    internal static Spot FormationPoint(string slot,bool home)
    {
        var point=BoardPitch.FormationSlot(slot).Value;
        // FM's vertical diagram occupies the team's half of the board.
        return home?BoardPitch.Plot((1-point.Y)/2,point.X):BoardPitch.Plot((1+point.Y)/2,1-point.X);
    }
    internal Dictionary<BoardPlayer,Spot> FormationPoints(bool attack)
    {
        var result=new Dictionary<BoardPlayer,Spot>();
        if(PositionsBlocked)return result;
        foreach(var team in new[]{Home,Away})
            foreach(var (player,slot) in team.FormationSlots(attack))
                result[player]=FormationPoint(slot,team==Home);
        return result;
    }
    internal string FormationNotice(bool home,int phase,int zone,PreparationPlan plan)
    {
        bool Fixed(BoardTeam t)=>UsesFormation(t,Viewpoint(t,home,phase,zone))&&!t.Players.All(plan.Moved);
        bool left=Fixed(Home),right=Fixed(Away);
        if(!left&&!right)return null;
        var team=left&&right?Opponent:left?Home:Away;
        var ball=Viewpoint(team,home,phase,zone);
        var slots=team.FormationSlots(ball.Attack);
        bool estimated=team.Players.Any(p=>slots.GetValueOrDefault(p)!=p.PitchSlot(ball.Attack));
        if(left&&right)return "Both teams · Formation view · "+
            (estimated||team.Estimated?team.Name+" estimated · ":"FM slots · ")+"Fixed shape";
        return team.Name+" · "+(team.Estimated?team.Source+" · ":"")+"Formation view · "+
            (estimated?"Estimated slots":"FM slots")+" · Fixed shape";
    }
    internal string ComparisonNotice(bool home,int phase,int zone,PreparationPlan plan)
    {
        if(PositionsBlocked)return null;
        bool Visible(BoardTeam team)
        {
            if(team.Comparison==null)return false;
            var viewpoint=Viewpoint(team,home,phase,zone);
            if(UsesFormation(team,viewpoint))return false;
            return team.Players.Any(p=>!plan.Moved(p)&&p.Visualiser.ContainsKey(viewpoint));
        }
        bool left=Visible(Home),right=Visible(Away);
        if(!left&&!right)return null;
        string side=left&&right?"Both teams":left?"Home":"Away";
        return side+" · FM Visualiser · separate tactic";
    }
    // Older manual edits and drawings are canvas fractions. Only FM
    // positions need rotation and mapping from the touchlines to the canvas.
    internal Dictionary<BoardPlayer,Spot> Anchors(bool home,int phase,int zone,PreparationPlan plan)
    {
        var anchors=new Dictionary<BoardPlayer,Spot>();
        if(PositionsBlocked)return anchors;
        plan.Resolve(Home.Players.Concat(Away.Players));
        foreach(var team in new[]{Home,Away})
        {
            var ball=Viewpoint(team,home,phase,zone);
            var slots=UsesFormation(team,ball)?team.FormationSlots(ball.Attack):null;
            foreach(var p in team.Players)
            {
                if(plan.TryMove(p,out var moved))anchors[p]=moved;
                else if(slots!=null&&slots.TryGetValue(p,out var slot))
                    anchors[p]=FormationPoint(slot,team==Home);
                else if((team.Unavailable==null||team.Comparison!=null)&&p.Visualiser.TryGetValue(ball,out var fm))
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
    internal static Dictionary<BoardPlayer,Spot> Captions(Dictionary<BoardPlayer,Spot> anchors,float width,float height,
        bool names,bool roles,out MarkerLayout marker)
    {
        // Leave room for the tag borders and pixel rounding after UI scaling.
        float gap=width<600?8:5;
        marker=new(names?Math.Clamp(width*.105f,102,116):roles?88:38,names?(width<600?52:48):28,names,roles,names,gap);
        var result=PlaceLabels(anchors,width,height,marker);
        if(result!=null)return result;
        // Keep text legible when a cluster leaves too little room for
        // stacked labels. The full name and role stay in the lineup.
        if(names&&roles)
        {
            marker=new(126,26,true,true,false,gap);
            result=PlaceLabels(anchors,width,height,marker);
            if(result!=null)return result;
        }
        marker=new(names?88:76,26,names,!names&&roles,false,gap);
        result=PlaceLabels(anchors,width,height,marker);
        if(result!=null)return result;
        marker=new(38,26,false,false,false,gap);
        return PlaceLabels(anchors,width,height,marker)??new();
    }

    private static Dictionary<BoardPlayer,Spot> PlaceLabels(Dictionary<BoardPlayer,Spot> anchors,float width,float height,MarkerLayout marker)
    {
        var locations=new Dictionary<BoardPlayer,Spot>();
        var used=new List<Spot>();
        var detached=new List<BoardPlayer>();
        float w=marker.Width,h=marker.Height;
        foreach(var (p,anchor) in anchors)
        {
            var target=new Spot(anchor.X,anchor.Y+marker.Offset/height);
            bool clear=target.X*width>=w/2+1&&target.X*width<=width-w/2-1&&
                target.Y*height>=h/2+1&&target.Y*height<=height-h/2-1&&
                used.All(b=>Math.Abs(target.X-b.X)*width>=w+marker.Gap||Math.Abs(target.Y-b.Y)*height>=h+marker.Gap)&&
                anchors.All(other=>other.Key==p||Math.Abs(target.X-other.Value.X)*width>w/2+9||
                    Math.Abs(target.Y-other.Value.Y)*height>h/2+9);
            var caption=clear?target:Free(anchor,used,width,height,anchors.Values,marker);
            if(caption==null)return null;
            locations.Add(p,caption.Value);
            used.Add(caption.Value);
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
    private static Spot? Free(Spot requested,List<Spot> used,float width,float height,IEnumerable<Spot> anchors,MarkerLayout marker)
    {
        float dx=(marker.Width+marker.Gap)/width,dy=(marker.Height+marker.Gap)/height;
        float left=dx/2,top=dy/2;
        if(dx>=1||dy>=1)return null;
        Spot Clamp(float x,float y)=>new(Math.Clamp(x,left,1-left),Math.Clamp(y,top,1-top));
        var target=Clamp(requested.X,requested.Y);
        bool Fits(Spot s)
        {
            foreach(var b in used)
                if(Math.Abs(s.X-b.X)<dx-.00001f&&Math.Abs(s.Y-b.Y)<dy-.00001f)return false;
            foreach(var a in anchors)
                if(Math.Abs(s.X-a.X)<=left+9/width&&Math.Abs(s.Y-a.Y)<=top+9/height)return false;
            return true;
        }
        if(Fits(target))return target;
        // Search in equal screen distances so a nearby horizontal gap beats
        // a long vertical leader. Stop as soon as the next ring is farther.
        float best=float.MaxValue;
        Spot? result=null;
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

internal readonly record struct MarkerLayout(float Width,float Height,bool Names,bool Roles,bool Stacked,float Gap)
{
    internal float Offset=>Stacked?Height/4:0;
    internal string Notice(bool names,bool roles,int placed,int captions)
    {
        if(placed==0)return null;
        if(captions<placed)return "Pitch labels hidden · Show lineups";
        if(names&&!Names&&roles&&!Roles)return "Names and roles hidden · Show lineups";
        if(names&&!Names)return "Names hidden · Show lineups";
        if(roles&&!Roles)return "Roles hidden · Show lineups";
        return null;
    }
}

// All sizes are FM panel units. Screen pixels vary with FM's UI scale.
internal readonly record struct BoardLayout(bool Compact,bool Narrow,bool Short,int PanelWidth,bool Split)
{
    internal int ControlHeight=>Narrow?36:Compact?34:Short?30:32;
    internal int LineHeight=>Narrow?27:Compact?25:22;
    internal static BoardLayout For(float width,float height)=>
        new(width<1460,width<1060,height<750,width<800?275:width<1460?306:width<1900?300:330,width>=1650);
}
