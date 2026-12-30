using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace FM27MoneyballButton;

// Bit indices in FM27 27.2.1 InPossessionRole and OutOfPossessionRole.
// Labels only. Coordinates always come from the live FM Visualiser or a manual move.
internal sealed record PreparationRole(string Code,string Name)
{
    private static readonly Dictionary<int,PreparationRole> Attack=new()
    {
        [0]=new("GK","Goalkeeper"),
        [12]=new("BPG","Ball-Playing Goalkeeper"),
        [53]=new("NNG","No-Nonsense Goalkeeper"),
        [2]=new("FB","Full-Back"),
        [3]=new("WB","Wing-Back"),
        [36]=new("NNFB","No-Nonsense Full-Back"),
        [38]=new("AWB","Advanced Wing-Back"),
        [44]=new("IWB","Inside Wing-Back"),
        [52]=new("IFB","Inside Full-Back"),
        [55]=new("PWB","Playmaking Wing-Back"),
        // FM27 AIWB uses bit 58 in the full IP word. 51 is its packed save index.
        [58]=new("AIWB","Advanced Inverted Wing-Back"),
        [1]=new("CB","Centre-Back"),
        [14]=new("ACB","Advanced Centre-Back"),
        [24]=new("BCB","Ball-Playing Centre-Back"),
        [29]=new("NNCB","No-Nonsense Centre-Back"),
        [51]=new("WCB","Wide Centre-Back"),
        [54]=new("OCB","Overlapping Centre-Back"),
        [57]=new("MPM","Midfield Playmaker"),
        [4]=new("DM","Defensive Midfielder"),
        [5]=new("CM","Central Midfielder"),
        [15]=new("DLP","Deep-Lying Playmaker"),
        [16]=new("BBM","Box-to-Box Midfielder"),
        [28]=new("BWM","Ball-Winning Midfielder"),
        [33]=new("A","Anchor"),
        [35]=new("HB","Half-Back"),
        [37]=new("EG","Enganche"),
        [39]=new("REG","Regista"),
        [46]=new("BBP","Box-to-Box Playmaker"),
        [47]=new("MEZ","Mezzala"),
        [50]=new("VOL","Segundo Volante"),
        [6]=new("WM","Wide Midfielder"),
        [7]=new("W","Winger"),
        [9]=new("AM","Attacking Midfielder"),
        [56]=new("CHM","Channel Midfielder"),
        [17]=new("AP","Advanced Playmaker"),
        [27]=new("IF","Inside Forward"),
        [49]=new("IW","Inside Winger"),
        [30]=new("DW","Defensive Winger"),
        [32]=new("FR","Free Role"),
        [42]=new("WTF","Wide Target Forward"),
        [43]=new("PW","Playmaking Winger"),
        [45]=new("WFD","Wide Forward"),
        [48]=new("WCM","Wide Central Midfielder"),
        [10]=new("DLF","Deep-Lying Forward"),
        [11]=new("CFD","Centre Forward"),
        [18]=new("TF","Target Forward"),
        [19]=new("P","Poacher"),
        [20]=new("CF","Complete Forward"),
        [31]=new("CHF","Channel Forward"),
        [40]=new("F9","False Nine"),
        [41]=new("SS","Second Striker")
    };
    private static readonly Dictionary<int,PreparationRole> Defend=new()
    {
        [0]=new("GK","Goalkeeper"),
        [1]=new("SK","Sweeper Keeper"),
        [2]=new("LK","Line Keeper"),
        [3]=new("CB","Centre-Back"),
        [4]=new("SCB","Stopping Centre-Back"),
        [5]=new("CCB","Covering Centre-Back"),
        [6]=new("WCB","Wide Centre-Back"),
        [7]=new("SWCB","Stopping Wide Centre-Back"),
        [8]=new("CWCB","Covering Wide Centre-Back"),
        [9]=new("FB","Full-Back"),
        [10]=new("PFB","Pressing Full-Back"),
        [11]=new("HFB","Holding Full-Back"),
        [12]=new("WB","Wing-Back"),
        [13]=new("PWB","Pressing Wing-Back"),
        [14]=new("HWB","Holding Wing-Back"),
        [15]=new("DM","Defensive Midfielder"),
        [16]=new("DDM","Dropping Defensive Midfielder"),
        [17]=new("PDM","Pressing Defensive Midfielder"),
        [18]=new("SDM","Screening Defensive Midfielder"),
        [19]=new("WDM","Wide Cover Defensive Midfielder"),
        [20]=new("CM","Central Midfielder"),
        [27]=new("PCM","Pressing Central Midfielder"),
        [28]=new("SCM","Screening Central Midfielder"),
        [29]=new("WCM","Wide Cover Central Midfielder"),
        [30]=new("AM","Attacking Midfielder"),
        [31]=new("TAM","Tracking Attacking Midfielder"),
        [32]=new("CAM","Central Outlet Attacking Midfielder"),
        [33]=new("SAM","Splitting Outlet Attacking Midfielder"),
        [35]=new("WMF","Wide Midfielder"),
        [36]=new("TWM","Tracking Wide Midfielder"),
        [37]=new("WOM","Wide Outlet Wide Midfielder"),
        [38]=new("W","Winger"),
        [39]=new("TW","Tracking Winger"),
        [40]=new("IOW","Inside Outlet Winger"),
        [41]=new("WOW","Wide Outlet Winger"),
        [42]=new("CFD","Centre Forward"),
        [43]=new("TCF","Tracking Centre Forward"),
        [44]=new("CCF","Central Outlet Centre Forward"),
        [45]=new("SCF","Splitting Outlet Centre Forward")
    };
    internal static IEnumerable<PreparationRole> All(bool attacking)=>(attacking?Attack:Defend).Values;
    internal static PreparationRole Find(bool attacking,string raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return null;
        if(!ulong.TryParse(raw,out ulong mask))
            return All(attacking).FirstOrDefault(r=>string.Equals(r.Code,raw,StringComparison.OrdinalIgnoreCase)
                ||string.Equals(r.Name,raw,StringComparison.OrdinalIgnoreCase));
        const ulong duties=(7UL<<21)|(3UL<<25)|(1UL<<34);
        mask&=~duties;
        if(!BitOperations.IsPow2(mask))return null;
        return (attacking?Attack:Defend).GetValueOrDefault(BitOperations.TrailingZeroCount(mask));
    }
}
