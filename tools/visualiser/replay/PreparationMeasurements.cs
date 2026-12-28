using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace FM27MoneyballButton;

// Captured in FM27's tactical visualiser. A track is nine raw (across,
// depth) metre pairs, Y then X in [-66,0,66]. Each layout contains eleven
// track indices and both tactical shapes in TeamSelectionIndex order.
internal static class PreparationMeasurements
{
    internal const string Version="27.2.1.2536568";
    internal static readonly BoardPitch Pitch=new(100.58f,75);
    // Centres of the 24 neutral PitchIndicatorSlot rectangles measured
    // twice on FM's Positional FMTacticsPanel, in PositionID order.
    // These are UI slots, never ball-zone or role movement coordinates.
    internal static Spot? Slot(string key)=>key switch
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

    private static readonly Lazy<Catalogue> Data=new(Load);

    // The sorted set of sided positions is the active formation. Selection
    // order, player IDs and the other possession state can all change.
    private sealed class Catalogue
    {
        internal readonly Dictionary<(bool,string),Spot[][]> Layouts=new();
        private readonly Dictionary<(bool,string,string,string),Spot?[]> _defaults=new();

        internal void Add(bool attack,string context,Spot[][] tracks,int[] disputed=null)
        {
            if(tracks!=null)Layouts.Add((attack,context),tracks);
            var both=context.Split();
            var labels=both.Skip(attack?0:11).Take(11).ToArray();
            var links=Key(Enumerable.Range(0,11).Select(i=>both[i].Split('/')[0]+">"+both[i+11].Split('/')[0]));
            var shape=Key(labels.Select(s=>s.Split('/')[0]));
            var roles=Key(labels);
            for(int i=0;i<11;i++)
            foreach(var group in new[]{roles,shape})
            foreach(var pairing in new[]{links,""})
            {
                var key=(attack,group,pairing,labels[i]);
                if(disputed!=null)
                {
                    // Rejected layouts supply no coordinates. A known dispute
                    // must also veto a less specific match in this zone.
                    if(!_defaults.TryGetValue(key,out var saved))continue;
                    for(int j=0;j<9;j++)
                        if((disputed[i]&(1<<j))!=0)saved[j]=null;
                }
                else if(!_defaults.TryGetValue(key,out var points))
                    _defaults.Add(key,tracks[i].Select(s=>(Spot?)s).ToArray());
                else
                    for(int j=0;j<9;j++)
                        if(points[j]!=tracks[i][j])points[j]=null;
            }
        }
        internal static string Key(IEnumerable<string> labels)=>string.Join(" ",labels.OrderBy(s=>s,StringComparer.Ordinal));
        // A matching link between shapes disambiguates some otherwise
        // conflicting readings. Never fall through a disputed zone.
        internal Spot?[] Find(bool attack,string roles,string shape,string links,string label)=>
            _defaults.GetValueOrDefault((attack,roles,links,label))??
            _defaults.GetValueOrDefault((attack,roles,"",label))??
            _defaults.GetValueOrDefault((attack,shape,links,label))??
            _defaults.GetValueOrDefault((attack,shape,"",label));
    }

    private static Catalogue Load()
    {
        var layouts=new Catalogue();
        var tracks=new List<Spot[]>();
        using var stream=typeof(PreparationMeasurements).Assembly.GetManifestResourceStream("PreparationZones.tsv");
        if(stream==null)return layouts;
        using var reader=new StreamReader(stream);
        while(reader.ReadLine() is string line)
        {
            var fields=line.Split('\t');
            if(fields[0]=="XY")
            {
                var points=new Spot[9];
                for(int i=0;i<9;i++)
                {
                    var pair=fields[i+1].Split(',');
                    float x=float.Parse(pair[0],CultureInfo.InvariantCulture);
                    float y=float.Parse(pair[1],CultureInfo.InvariantCulture);
                    points[i]=Pitch.Normalize(x,y)??throw new InvalidDataException("Outside pitch");
                }
                tracks.Add(points);
            }
            else
            {
                if(fields[0] is not ("IP" or "OOP")||fields.Length!=13)throw new InvalidDataException("Invalid layout");
                layouts.Add(fields[0]=="IP",fields[1],fields.Skip(2).Select(id=>tracks[int.Parse(id)]).ToArray());
            }
        }
        using var conflicts=typeof(PreparationMeasurements).Assembly.GetManifestResourceStream("PreparationConflicts.tsv");
        if(conflicts==null)return new Catalogue();
        using var blocked=new StreamReader(conflicts);
        while(blocked.ReadLine() is string row)
        {
            var fields=row.Split('\t');
            if(fields[0] is not ("IP" or "OOP")||fields.Length!=13)throw new InvalidDataException("Invalid conflicts");
            layouts.Add(fields[0]=="IP",fields[1],null,fields.Skip(2).Select(int.Parse).ToArray());
        }
        return layouts;
    }

    internal static string Context(BoardPlayer[] players)
    {
        if(players.Length!=11)return null;
        var labels=new List<string>();
        foreach(bool attack in new[]{true,false})
        for(int i=0;i<11;i++)
        {
            var p=players[i];
            if(p.Slot!=i||p.Role(attack)==null||p.Position(attack)=="—")return null;
            labels.Add(p.PitchSlot(attack)+"/"+p.Badge(attack));
        }
        return string.Join(" ",labels);
    }

    // A capture is keyed by the two linked formations. An unresolved
    // defensive role can qualify only for the attacking projection. A
    // missing defensive shape has its own key and never matches a known one.
    private sealed record Capture(bool Paired,Dictionary<string,Spot?[]> Tracks);
    private static readonly Lazy<Dictionary<(BoardPitch,string),Capture>> Captures=new(LoadCaptures);

    private static string CaptureLink(BoardPlayer p)=>Link(p,p.RoleConflict(false)!=null);
    private static string Link(BoardPlayer p,bool conflict)=>
        p.PitchSlot(true)+"/"+p.Badge(true)+">"+p.PitchSlot(false)+"/"+
        (conflict?"!":"")+p.Badge(false);

    // Selection order is significant. For reports without indices retain
    // the order of the IP rows from FM, before any presentation sorting.
    private static string CaptureKey(BoardTeam team)
    {
        if(team.Players.All(p=>p.Slot==null))
            return string.Join(" ",team.Players.Select(CaptureLink));
        if(!team.Players.Select(p=>p.Slot).OrderBy(i=>i).SequenceEqual(Enumerable.Range(0,11).Select(i=>(int?)i)))
            return "";
        return string.Join(" ",team.Players.OrderBy(p=>p.Slot).Select(CaptureLink));
    }

    private static Dictionary<(BoardPitch,string),Capture> LoadCaptures()
    {
        var result=new Dictionary<(BoardPitch,string),Capture>();
        Read("PreparationPairs.tsv",true);
        Read("PreparationCaptures.tsv",false);
        return result;

        void Read(string name,bool original)
        {
            using var data=typeof(PreparationMeasurements).Assembly.GetManifestResourceStream(name);
            if(data==null)return;
            using var reader=new StreamReader(data);
            while(!reader.EndOfStream)
            {
                var meta=original?new[]{Version,"100.58","PAIR"}:reader.ReadLine().Split('\t');
                if(meta.Length!=3||meta[0]!=Version||meta[1] is not ("100.58" or "105")||
                   meta[2] is not ("PAIR" or "IP" or "IP-LINKS"))throw new InvalidDataException("Invalid capture context");
                var pitch=new BoardPitch(float.Parse(meta[1],CultureInfo.InvariantCulture),75);
                var tracks=new Dictionary<string,Spot?[]>();
                var order=new string[11];
                var ip=new HashSet<string>();var oop=new HashSet<string>();
                bool paired=meta[2]=="PAIR",linked=meta[2]!="IP";
                for(int i=0;i<11;i++)
                {
                    var f=reader.ReadLine()?.Split('\t');
                    if(f?.Length!=22)throw new InvalidDataException("Incomplete capture");
                    var p=new BoardPlayer(i);
                    p.Bind(i,true,f[0],PreparationRole.Find(true,f[1]));
                    bool conflict=f[3].StartsWith("!",StringComparison.Ordinal);
                    if(linked)p.Bind(i,false,f[2],PreparationRole.Find(false,conflict?f[3][1..]:f[3]));
                    if(p.Attack==null||p.AttackRole==null||!ip.Add(p.PitchSlot(true))||
                       (linked&&(p.Defend==null||!oop.Add(p.PitchSlot(false))))||
                       (!linked&&(f[2]!="0"||f[3]!="0"))||
                       (linked&&p.DefendRole==null)||(conflict&&paired))
                        throw new InvalidDataException("Invalid measured link");
                    var points=new Spot?[18];
                    for(int j=0;j<18;j++)
                    {
                        if(f[4+j]=="-")continue;
                        var xy=f[4+j].Split(',');
                        if((!paired&&j>=9)||xy.Length!=2)throw new InvalidDataException("Unexpected zone");
                        points[j]=pitch.Normalize(double.Parse(xy[0],CultureInfo.InvariantCulture),
                            double.Parse(xy[1],CultureInfo.InvariantCulture))??throw new InvalidDataException("Outside pitch");
                    }
                    order[i]=Link(p,conflict);
                    tracks.Add(order[i],points);
                }
                result.Add((pitch,string.Join(" ",order)),new(paired,tracks));
            }
        }
    }

    // A complete pair replaces the need for the general catalogue.
    // A one-state capture can never populate the other possession state.
    internal static bool FillCapture(BoardTeam team,BoardPitch pitch,string version,HashSet<Projection> conflicts)=>
        FillCapture(team,pitch,version,conflicts,out _);

    internal static bool FillCapture(BoardTeam team,BoardPitch pitch,string version,HashSet<Projection> conflicts,
        out bool capturedAttack)
    {
        capturedAttack=false;
        if(version!=Version||team.Players.Count!=11||team.Players.Select(p=>p.Index).Distinct().Count()!=11||
           team.Players.Any(p=>p.Index<=0||p.AttackRole==null||p.RoleConflict(true)!=null)||
           !Captures.Value.TryGetValue((pitch,CaptureKey(team)),out var capture))
            return false;
        if(capture.Paired&&conflicts.Count>0)return false;
        if(!capture.Paired&&!team.StarterSlotsOnly&&!team.Players.Any(p=>p.RoleConflict(false)!=null))return false;
        capturedAttack=true;
        foreach(var p in team.Players)
        foreach(bool attack in new[]{true,false})
        {
            if(!attack&&!capture.Paired)continue;
            if(conflicts.Any(z=>z.Attack==attack))continue;
            var track=capture.Tracks[CaptureLink(p)];
            Spot? At(Projection z)=>track[(attack?0:9)+(int)((z.Y/66+1)*3+z.X/66+1)];
            var zones=Projection.Requests().Where(z=>z.Attack==attack).ToArray();
            if(zones.Any(z=>At(z) is Spot saved&&p.Visualiser.TryGetValue(z,out var existing)&&existing!=saved))continue;
            foreach(var z in zones)if(At(z) is Spot point)p.Place(z,point,true,recorded:true);
        }
        return capture.Paired;
    }

    internal static void Fill(BoardTeam team,BoardPitch pitch,string version,string style,string width,
        HashSet<Projection> conflicts,bool skipAttack=false)
    {
        if(version!=Version||pitch!=Pitch)return;
        var players=team.Players.OrderBy(p=>p.Slot).ToArray();
        if(players.Length!=11)return;
        var context=style=="10"&&width=="1111652208"?Context(players):null;
        var links=Catalogue.Key(players.Select(p=>p.PitchSlot(true)+">"+p.PitchSlot(false)));
        foreach(bool attack in new[]{true,false})
        {
            if(attack&&skipAttack)continue;
            var slots=players.Select(p=>p.PitchSlot(attack)).ToArray();
            if(slots.Contains(null)||slots.Distinct().Count()!=11)continue;
            var labels=players.Select(p=>p.PitchSlot(attack)+"/"+p.Badge(attack)).ToArray();
            var shape=Catalogue.Key(slots);
            var roles=Catalogue.Key(labels);
            Data.Value.Layouts.TryGetValue((attack,context),out var exact);
            var zones=Projection.Requests().Where(z=>z.Attack==attack).ToArray();
            for(int i=0;i<players.Length;i++)
            {
                var player=players[i];
                if(player.Role(attack)==null||player.RoleConflict(attack)!=null)continue;
                var defaults=exact==null?Data.Value.Find(attack,roles,shape,links,labels[i]):null;
                if(defaults==null&&exact==null)continue;
                Spot? At(Projection z)
                {
                    int j=(int)((z.Y/66+1)*3+z.X/66+1);
                    return exact==null?defaults[j]:exact[i][j];
                }
                // One disagreement invalidates this role's track, not its neighbours.
                if(zones.Any(z=>player.Visualiser.TryGetValue(z,out var live)&&
                    At(z) is Spot saved&&live!=saved))continue;
                foreach(var z in zones)
                    if(!conflicts.Contains(z)&&At(z) is Spot point)player.Place(z,point,true,recorded:true);
            }
        }
    }
}
