using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace FM27MoneyballButton;

// A compact local copy of completed FM binding responses. Loading it does not
// admit any player to a ranking. Only a successful live check can do that.
internal sealed class WorldCache
{
    private const string Version="MB27.5.1";
    private readonly string _path;
    private readonly string[] _keys;
    private readonly string _schema;
    internal sealed record Snapshot(int Club,int Apps,double[] Values);
    private readonly Dictionary<string,Snapshot> _next=new();
    private readonly Task<Dictionary<string,Snapshot>> _load;
    private Task _saving;
    private int _changed;
    internal bool CheckpointDue=>_changed>=4096;

    internal WorldCache(string[] keys,string career,string path=null)
    {
        _keys=keys;
        _path=path??Path.Combine(Plugin.DirectoryPath,"moneyball.live");
        _schema=Version+" "+career+" "+string.Join(" ",keys);
        _load=Task.Run(Load);
    }
    private Dictionary<string,Snapshot> Load()
    {
        var result=new Dictionary<string,Snapshot>();
        try
        {
            if(!File.Exists(_path))return result;
            using var input=new BinaryReader(File.OpenRead(_path),Encoding.UTF8);
            if(input.ReadString()!=_schema)return result;
            int count=input.ReadInt32();
            if(count<0 || count>1000000)return result;
            for(int i=0;i<count;i++)
            {
                string id=input.ReadInt32().ToString();
                int club=input.ReadInt32(),apps=input.ReadInt32();
                var data=new double[_keys.Length];
                for(int j=0;j<data.Length;j++)data[j]=input.ReadDouble();
                result.Add(id,new Snapshot(club,apps,data));
            }
        }
        catch(Exception e)
        {
            Plugin.Logger.LogWarning("Ignoring unreadable live cache. "+e.Message);
            result.Clear();
        }
        return result;
    }
    internal int CachedCount=>_load.IsCompletedSuccessfully?_load.Result.Count:0;
    internal bool CanCheck(string id)=>_load.IsCompletedSuccessfully&&_load.Result.ContainsKey(id);

    // Skip the five verification fields when the cheaper live check
    // already proved that the cache is stale.
    internal bool CanCheck(string id,int club,int apps,double? minutes)
    {
        if(!CanCheck(id)||!minutes.HasValue)return false;
        var entry=_load.Result[id];
        return entry.Club==club && entry.Apps==apps && minutes==entry.Values[Array.IndexOf(_keys,"Minutes")];
    }

    internal bool TryRead(string id,int club,int apps,double? minutes,Dictionary<string,object> checks)
    {
        if(!CanCheck(id,club,apps,minutes))return false;
        var entry=_load.Result[id];
        foreach(var pair in checks)
        {
            int j=Array.IndexOf(_keys,pair.Key);
            if(j<0||!entry.Values[j].Equals(pair.Value is double d?d:double.NaN))return false;
        }
        for(int i=0;i<_keys.Length;i++)
        {
            double d=entry.Values[i];
            checks[_keys[i]]=!double.IsFinite(d)?null:_keys[i]=="IsGoalkeeper"?(d>0).ToString():d;
        }
        return true;
    }
    internal void Store(string id,int club,int apps,Dictionary<string,object> stats)
    {
        var data=new double[_keys.Length];
        for(int i=0;i<_keys.Length;i++)
        {
            object value=stats.GetValueOrDefault(_keys[i]);
            data[i]=value switch{double d=>d,"True"=>1,"False"=>0,_=>double.NaN};
        }
        _next[id]=new Snapshot(club,apps,data);
        _changed++;
    }
    internal Task Loaded=>_load;
    internal Task Saving=>_saving??Task.CompletedTask;
    internal void Save()
    {
        if(_changed==0||_saving?.IsCompleted==false)return;
        // A delta pass contributes only changed players. Retain the other
        // snapshots for a later cold start. Never modify the load task result
        // concurrently with the writer.
        if(!_load.IsCompletedSuccessfully)return;
        foreach(var (id,entry) in _next)_load.Result[id]=entry;
        _next.Clear();
        // Only this method merges changes. While the writer runs, new
        // observations go to _next and the loaded table stays read-only.
        var rows=_load.Result;
        _changed=0;
        _saving=Task.Run(()=>{
            try
            {
                string tmp=_path+"."+Guid.NewGuid().ToString("N")+".tmp";
                using(var writer=new BinaryWriter(File.Create(tmp),Encoding.UTF8))
                {
                    writer.Write(_schema);writer.Write(rows.Count);
                    foreach(var (id,entry) in rows)
                    {
                        writer.Write(int.Parse(id));writer.Write(entry.Club);writer.Write(entry.Apps);
                        foreach(double value in entry.Values)writer.Write(value);
                    }
                }
                File.Move(tmp,_path,true);
            }
            catch(Exception e){Plugin.Logger.LogWarning("Cannot cache live stats. "+e.Message);}
        });
    }
}
