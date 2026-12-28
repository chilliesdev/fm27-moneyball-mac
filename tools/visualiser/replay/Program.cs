// Replay reports and prior starters against archived, complete standard-size FM frames.
// A conflicting or missing frame aborts the comparison.
using FM27MoneyballButton;
using System.Globalization;
CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
var pitch=PreparationMeasurements.Pitch;
var frames=File.ReadLines(args[1]).Select(s=>s.Split('\t'))
    .Where(f=>f[0]=="Projected"&&f[5]=="100.58"&&f[6]=="75").ToLookup(f=>f[1]);
using var writer=new StreamWriter(args[2]);
foreach(string line in File.ReadLines(args[0]))
{
    var cols=line.Split('\t');
    var id=cols[0];
    var previous=cols.Length==3&&cols[2]=="Previous";
    if(cols.Length!=2&&!previous)throw new Exception("Unknown source");
    BoardTeam Team()
    {
        var team=new BoardTeam{Index=int.Parse(id)};
        foreach(var assignment in cols[1].Split())
        {
            var f=assignment.Split('/');
            var p=new BoardPlayer(int.Parse(f[0]));
            int? selection=previous?team.Players.Count:null;
            p.Bind(selection,true,f[1],PreparationRole.Find(true,f[2]));
            p.Bind(selection,false,f[3],PreparationRole.Find(false,f[4]));
            team.Players.Add(p);
        }
        return team;
    }
    var zones=frames[id].ToDictionary(f=>new Projection(bool.Parse(f[2]),int.Parse(f[3]),int.Parse(f[4])),
        f=>f[7].Split().Select(v=>{
            var r=v.Split('/');
            return new ProjectedSlot(int.Parse(r[0]),int.Parse(r[1]),r[2],r[3],double.Parse(r[4]),double.Parse(r[5]));
        }).ToList());
    var visual=Team().VisualiserTeam(pitch,zones);
    if(zones.Count!=18||visual==null)throw new Exception("Incomplete original frames");
    foreach(bool catalog in new[]{false,true})
    {
        var team=Team();
        var conflicts=new HashSet<Projection>();
        foreach(var z in Projection.Requests())
        {
            if(team.Apply(z,pitch,zones[z]))continue;
            // As in PreparationFeed.ApplyPositions, only a separately verified
            // different formation can use the ordered capture here.
            if(!previous||team.Players.Select(p=>p.PitchSlot(z.Attack)).ToHashSet()
                .SetEquals(visual.Players.Select(p=>p.PitchSlot(z.Attack))))
                throw new Exception("Incompatible original projection");
            conflicts.Add(z);
        }
        var version=PreparationMeasurements.Version;
        if(!catalog||!PreparationMeasurements.FillCapture(team,pitch,version,new()))
            PreparationMeasurements.Fill(team,pitch,version,null,null,conflicts);
        string Mark(BoardPlayer p)=>string.Concat(Projection.Requests().Select(z=>!p.Visualiser.ContainsKey(z)?'-':
            p.Recorded.Contains(z)?'R':p.Measured.Contains(z)?'S':'P'));
        writer.WriteLine(id+"\t"+catalog+"\t"+string.Join(" ",team.Players.Select(Mark)));
    }
}
