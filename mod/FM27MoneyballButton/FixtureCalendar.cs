using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FM27MoneyballButton;

// Immutable inputs only. Read and write the calendar away from Unity.
internal sealed class FixtureCalendar
{
    internal readonly Dictionary<int,int> Teams=new();
    internal readonly FixtureIndex Index=new();
    private const string Version="MB calendar 1";

    internal static FixtureCalendar Load(string path,string identity)
    {
        if(!File.Exists(path)||string.IsNullOrEmpty(identity))return null;
        try
        {
            using var file=new BinaryReader(File.OpenRead(path));
            if(file.ReadString()!=Version||file.ReadString()!=identity)return null;
            int count=file.ReadInt32();
            if(count<=0||count>500000)return null;
            var result=new FixtureCalendar();
            for(int i=0;i<count;i++)
            {
                int team=file.ReadInt32(),club=file.ReadInt32();
                var next=new DateTime(file.ReadInt64());
                if(team<=0||club<0||!result.Teams.TryAdd(team,club))return null;
                result.Index.Schedule(team,next);
                result.Index.Complete(team,file.ReadUInt32());
            }
            return result;
        }
        catch(Exception ex) when(ex is IOException or ArgumentException or FormatException)
        {
            Plugin.Logger.LogWarning("Rebuilding fixture calendar. "+ex.Message);
            return null;
        }
    }

    internal static Task Store(string path,string identity,(int team,int club,long next,uint last)[] entries)
    {
        return Task.Run(()=>{
            try
            {
                string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                using(var file=new BinaryWriter(File.Create(temp)))
                {
                    file.Write(Version);file.Write(identity);file.Write(entries.Length);
                    foreach(var entry in entries)
                    {
                        file.Write(entry.team);file.Write(entry.club);file.Write(entry.next);file.Write(entry.last);
                    }
                }
                File.Move(temp,path,true);
            }
            catch(Exception ex){Plugin.Logger.LogWarning("Cannot store fixture calendar. "+ex.Message);}
        });
    }
}
