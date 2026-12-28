// Offline replay only. Reproduce the historical audit under its original rules.
namespace FM27MoneyballButton;
internal sealed partial class BoardPlayer
{
    internal readonly HashSet<Projection> Measured=new();
    internal readonly HashSet<Projection> Recorded=new();
    internal void Place(Projection ball,Spot spot,bool measured,bool recorded=false)
    {
        Put(ball);
        void Put(Projection key)
        {
            if(measured&&Visualiser.ContainsKey(key)&&(recorded||!Recorded.Contains(key)))return;
            Visualiser[key]=spot;
            if(measured)Measured.Add(key);else Measured.Remove(key);
            if(recorded)Recorded.Add(key);else Recorded.Remove(key);
        }
        if(ball.Zone==1)
        {
            Put(ball with{Zone=-1});
            if(ball.Phase==1)Put(new(ball.Attack,-1,-1));
        }
    }
}
internal sealed partial class BoardTeam
{
    // A visualiser XI has its own player identities and role links. Never
    // use these rows to repair a contradictory prediction or fill a gap.
    internal BoardTeam VisualiserTeam(BoardPitch pitch,Dictionary<Projection,List<ProjectedSlot>> grids)
    {
        var result=new BoardTeam{Index=Index,Name=Name,Source="FM visualiser XI"};
        foreach(var ball in Projection.Requests())
        {
            if(!grids.TryGetValue(ball,out var rows)||rows.Count!=11||
               rows.Select(r=>r.Index).Distinct().Count()!=11)return null;
            var sorted=rows.OrderBy(r=>r.Slot).ToArray();
            for(int i=0;i<11;i++)
            {
                var r=sorted[i];
                var role=PreparationRole.Find(ball.Attack,r.Role);
                if(r.Slot!=i||r.Index<=0||role==null||BoardPlayer.Mask(r.Mask)==null)return null;
                if(result.Players.Count==i)
                    result.Players.Add(new BoardPlayer(r.Index){Source=result.Source});
                var player=result.Players[i];
                if(player.Index!=r.Index)return null;
                player.Bind(i,ball.Attack,r.Mask,role);
            }
            if(!result.Apply(ball,pitch,rows)||result.Players.Any(p=>!p.Visualiser.ContainsKey(ball)))return null;
        }
        return result;
    }

    // Selection index identifies a player within one XI. A different XI
    // can assign the same pitch slot to another player and selection index.
    internal bool Apply(Projection ball,BoardPitch size,List<ProjectedSlot> rows)
    {
        bool attack=ball.Attack;
        var byPosition=new Dictionary<string,ProjectedSlot>();
        var indices=new HashSet<int>();
        foreach(var row in rows)
        {
            var position=BoardPlayer.PitchSlot(BoardPlayer.Mask(row.Mask),BoardPlayer.Side(row.Mask));
            if(position==null||row.Slot<0||(!OnPitch&&row.Slot>10)||!indices.Add(row.Slot)||!byPosition.TryAdd(position,row))
                return false;
        }
        var shape=Players.Select(p=>p.PitchSlot(attack)).ToHashSet();
        bool complete=(Players.Count==11||OnPitch&&Players.Count is >0 and <11)&&shape.Count==Players.Count&&shape.SetEquals(byPosition.Keys);
        if(!complete&&rows.Count>=11)return false;
        bool valid=true;
        foreach(var p in Players)
        {
            var slot=p.PitchSlot(attack);
            if(slot==null||!byPosition.TryGetValue(slot,out var row))continue;
            bool same=row.Index==p.Index&&row.Slot==p.Slot;
            if(!same&&!complete)continue;
            if(p.RoleConflict(attack)!=null||p.Role(attack)==null||PreparationRole.Find(attack,row.Role)!=p.Role(attack))continue;
            if(size.Normalize(row.X,row.Y) is Spot point)p.Place(ball,point,!same);
            else valid=false;
        }
        return valid;
    }

}
