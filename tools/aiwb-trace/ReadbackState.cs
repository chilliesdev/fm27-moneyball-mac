#nullable enable
namespace AiwbTrace;

// Never associate a late binding reply with a more recent tactic event.
internal sealed class ReadbackState
{
    private int serial;
    private int pending;
    private float next, expiry;
    private string? first;

    // FM adds a suffix to the game state binding. Keep child names exact
    // so that a manager's other team references cannot match MainTeam.
    internal static bool MatchesNode(string? name, string key) =>
        key == "GameStateCache" ? name?.StartsWith(key, StringComparison.Ordinal) == true : name == key;

    internal bool Due(int current, float now, out int request)
    {
        request = 0;
        if (current is < 1 or > 128) return false;
        if (current != serial)
        {
            serial = current;
            first = null;
            next = now + .25f;
            expiry = now + 5;
            pending = 0;
        }
        if (now < next || now >= expiry || pending != 0) return false;
        request = pending = serial * 2 + (first == null ? 0 : 1);
        return true;
    }

    internal string? Reply(int current, int request, float now, int team, (int Index, uint Slot, ulong Role)[] rows)
    {
        if (current != serial || request == 0 || request != pending || now >= expiry) return null;
        pending = 0;
        next = now + .35f;
        if (team <= 0 || rows?.Length != 11 || rows.Any(r => r.Index is < 0 or > 10 || r.Slot == 0 || r.Role == 0)
            || rows.Select(r => r.Index).Distinct().Count() != 11 || rows.Select(r => r.Slot).Distinct().Count() != 11)
        {
            expiry = 0;
            return "incomplete tactic";
        }
        var ordered = rows.OrderBy(r => r.Index).ToArray();
        var snapshot = team + "/" + string.Join(",", ordered.Select(r => $"{r.Slot}/{r.Role}"));
        if (first == null)
        {
            first = snapshot;
            return null;
        }
        expiry = 0;
        if (snapshot != first) return "tactic changed between reads";
        var backs = ordered.Where(r => r.Slot is 4 or 8 or 32 or 64)
            .Select(r => $"slot={r.Slot} IP={r.Role}").ToArray();
        return backs.Length == 0 ? "no back slots" : string.Join(", ", backs);
    }
}
