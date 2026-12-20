using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace FM27MoneyballButton;

// Only plain managed objects cross from the worker thread into Unity.
internal sealed class PlayerRecord
{
    internal int Index, Club;
    internal bool Described;
    internal bool Identified {get;set;}
    internal bool Complete {get;set;}
    internal bool Pending {get;set;}
    internal bool Urgent {get;set;}
    internal int Apps {get;set;}
    internal double? Minutes {get;set;}
    internal string Id;
    internal double? Rating;
    internal bool Matches(int apps,double? minutes,double? rating,bool checkRating) =>
        Apps==apps && Minutes==minutes && (!checkRating || SameRating(rating));
    private bool SameRating(double? rating)
    {
        if(!Rating.HasValue||!rating.HasValue)return Rating==rating;
        // Python rounds the exact represented double. Math.Round(x,2)
        // first multiplies by 100, which can create an artificial tie.
        var culture=System.Globalization.CultureInfo.InvariantCulture;
        return Rating.Value.ToString("F2",culture)==rating.Value.ToString("F2",culture);
    }
}

internal sealed class PlayerDirectory
{
    internal string Previous;
    internal bool Rollback, Fixtures;
    internal FixtureCalendar Calendar;
    internal readonly HashSet<int> Clubs=new();
    internal readonly Dictionary<int,string> LeagueSamples=new();
    internal readonly Dictionary<int,PlayerRecord> Records = new();
    internal readonly Queue<int> GenderChecks=new();
    internal readonly List<int> Roster = new();

    internal static float ReadInterval(float frame) => Math.Clamp(frame,0f,.1f);

    // A null field is an observation. A missing callback is an unfinished read.
    internal static bool CompleteStats(Dictionary<string,object> data,int outstanding,bool failed) =>
        !failed && outstanding==0 && data.ContainsKey("Minutes");

    // FM can omit the nested name when it explicitly returns no division.
    // A timeout alone says nothing about a player's league.
    internal static bool MissingDivisionName(Dictionary<string,object> data,int outstanding,bool noDivision) =>
        noDivision && outstanding==1 && !data.ContainsKey("Division.Name");

    internal static void QueueIncomplete(Dictionary<int,PlayerRecord> records,Queue<int> repairs)
    {
        foreach(var (index,row) in records)
            if(!row.Complete || !row.Described)repairs.Enqueue(index);
    }

    internal static PlayerDirectory Decode(JsonElement response)
    {
        var result = new PlayerDirectory { Previous=response.Str("previous"),Rollback=response.Str("rollback")=="True" };
        result.Fixtures=response.Str("fixtures")=="True"&&!result.Rollback;
        foreach(var pair in response.Pairs("leagueSamples"))result.LeagueSamples.TryAdd(pair.Value.GetInt32(),pair.Name);
        foreach(var pair in response.Items("divisionSamples"))result.LeagueSamples.TryAdd(pair[0].GetInt32(),pair[1].GetString());
        foreach(var index in response.Items("genderChecks"))result.GenderChecks.Enqueue(index.GetInt32());
        foreach(var fields in response.Items("directory"))
        {
            var index = fields[0].GetInt32();
            result.Records.Add(index,new PlayerRecord {
                Index=index, Id=fields[1].GetString(), Club=fields[2].GetInt32(), Described=true
            });
            if(fields.GetArrayLength()==6)
            {
                var row=result.Records[index];
                result.Clubs.Add(row.Club);
                row.Identified=row.Complete=result.Fixtures;
                row.Apps=fields[3].ValueKind==JsonValueKind.Number?fields[3].GetInt32():-1;
                row.Minutes=fields[4].ValueKind==JsonValueKind.Number?fields[4].GetDouble():null;
                row.Rating=fields[5].ValueKind==JsonValueKind.Number?fields[5].GetDouble():null;
            }
            result.Roster.Add(index);
        }
        if(result.Fixtures)result.Calendar=FixtureCalendar.Load(ScoutWorker.CalendarPath,result.Previous);
        return result;
    }
}

// Private pipes only. No HTTP listener, browser, or shared temporary query files.
internal sealed class ScoutWorker : IDisposable
{
    private Process _child;
    private Task<JsonElement> _job;
    private bool _disposed;
    private PlayerDirectory _restored;
    internal void Restore(string identity) => Query(new {view="Restore",snapshot=Snapshot,identity,fingerprints=true,fixtures=true});
    internal void Checkpoint(string identity,int count) => Query(new {view="Checkpoint",snapshot=Snapshot,identity,count});
    internal static string CalendarPath=>Path.Combine(Plugin.DirectoryPath,"moneyball.fixtures");
    private static string Snapshot => Path.Combine(Plugin.DirectoryPath,"moneyball.world.gz");
    internal bool Busy => _job != null;

    private Process Start()
    {
        var config = File.ReadAllLines(Path.Combine(Plugin.DirectoryPath,"moneyball.config.txt"))
            .Where(line=>line.Contains('=')).Select(line=>line.Split('=',2))
            .ToDictionary(p=>p[0],p=>p[1]);
        var info = new ProcessStartInfo(config["python"]) {
            ArgumentList = {"-u",config["worker"]},
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        info.Environment.Remove("DYLD_INSERT_LIBRARIES");
        info.Environment.Remove("DYLD_LIBRARY_PATH");
        info.Environment["PYTHONUTF8"] = "1";
        var child = Process.Start(info);
        child.ErrorDataReceived += (_,e)=>{ if(e.Data!=null) Plugin.Logger.LogWarning(e.Data); };
        child.BeginErrorReadLine();
        return child;
    }

    internal void Query(object request)
    {
        if (Busy || _disposed) return;

        _job = Task.Run(async ()=>{
            if (_disposed)return default;
            if (_child == null)_child = Start();
            if (_child.HasExited)throw new IOException("Moneyball worker stopped.");
            await _child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request));
            var response = await _child.StandardOutput.ReadLineAsync();
            if(response==null) throw new IOException("Moneyball worker stopped.");
            var result=JsonSerializer.Deserialize<JsonElement>(response);
            if(result.TryGetProperty("directory",out _))
            {
                _restored=PlayerDirectory.Decode(result);
                // Do not hold the large JSON document on the game thread.
                return JsonSerializer.SerializeToElement(new {ack=true,restored=_restored.Roster.Count});
            }
            return result;
        });
    }

    internal bool Receive(out JsonElement data)
    {
        data=default;
        if(_job?.IsCompleted!=true) return false;
        var job=_job;
        _job=null;
        data=job.GetAwaiter().GetResult();
        return true;
    }

    internal PlayerDirectory TakeDirectory()
    {
        var directory=_restored;
        _restored=null;
        return directory;
    }

    public void Dispose()
    {
        _disposed=true;
        void Close()
        {
            try{_child?.StandardInput.Close();}
            catch(IOException){ }
            finally{_child?.Dispose();}
        }
        if(_job?.IsCompleted==false)_job.ContinueWith(_=>Close());
        else Close();
    }
}

internal static class Fields
{
    internal static JsonElement Field(this JsonElement el,string key) =>
        el.ValueKind==JsonValueKind.Object && el.TryGetProperty(key,out var prop) ? prop : default;
    internal static string Str(this JsonElement el,string key,string fallback="") =>
        el.Field(key).ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? fallback : el.Field(key).ToString();
    internal static float? Num(this JsonElement el,string key) =>
        el.Field(key).ValueKind==JsonValueKind.Number ? el.Field(key).GetSingle() : null;
    internal static IEnumerable<JsonElement> Items(this JsonElement el,string key) =>
        el.Field(key).ValueKind==JsonValueKind.Array ? el.Field(key).EnumerateArray() : Enumerable.Empty<JsonElement>();
    internal static IEnumerable<JsonProperty> Pairs(this JsonElement el,string key) =>
        el.Field(key).ValueKind==JsonValueKind.Object ? el.Field(key).EnumerateObject() : Enumerable.Empty<JsonProperty>();
    internal static string Display(this JsonElement row,string key,bool currency=true)
    {
        var n=row.Num(key);
        if(key=="group") return row.Str(key,"—").Replace('_','/');
        if(n==null) return row.Str(key,"—") is "" ? "—" : row.Str(key,"—");
        if(currency && key is ("value" or "wage" or "release_clause" or "relegation_clause" or "non_promotion_clause"))
            return n>=1000000 ? $"£{n/1000000:0.##}M" : n>=1000 ? $"£{n/1000:0.#}K" : $"£{n:0}";
        return n.Value.ToString(key is "avg_rating" or "AverageRating" ? "0.00" : "0.###");
    }
}
