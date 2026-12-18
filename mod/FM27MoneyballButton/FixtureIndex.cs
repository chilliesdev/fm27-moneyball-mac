using System;
using System.Collections.Generic;

namespace FM27MoneyballButton;

// FM can return the same fixture through both teams, several times on a
// match day. Keep candidates separate from players with changed totals.
internal sealed class FixtureIndex
{
    internal readonly Dictionary<int, DateTime> Next = new();
    private readonly Dictionary<int, uint> _last = new();
    internal readonly HashSet<int> Candidates = new();
    internal static bool NewSeason(DateTime before,DateTime after) =>
        before.AddMonths(-6).Year!=after.AddMonths(-6).Year;
    internal bool Due(int team, DateTime start, DateTime end) =>
        !Next.TryGetValue(team,out var date) || (date==default ? start!=end : date<=end);
    internal uint Previous(int team)=>_last.GetValueOrDefault(team);
    internal bool Seen(int team,uint stamp) => _last.TryGetValue(team,out var prior) && prior==stamp;
    internal void Complete(int team,uint stamp) => _last[team]=stamp;
    internal void Schedule(int team,DateTime date) => Next[team]=date;
}
