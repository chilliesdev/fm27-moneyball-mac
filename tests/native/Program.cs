using System.Linq;
using System;
using System.IO;
using System.Text.Json;
using FM27MoneyballButton;

TabHighlightTests.Run();
PreparationTests.Run();
if(args.Length==1&&args[0]=="--preparation")return;
if(args.Length==2&&args[0]=="--scan-replay")
{
    using var file=new StreamReader(new System.IO.Compression.GZipStream(File.OpenRead(args[1]),System.IO.Compression.CompressionMode.Decompress));
    var header=JsonSerializer.Deserialize<JsonElement>(file.ReadLine());
    var identity=header[1].GetString();
    var replay=new DirectoryScan();
    int bound=DirectoryScan.LastIndex(args[1],identity,replay);
    var indices=new System.Collections.Generic.HashSet<int>();
    while(file.ReadLine() is string line)
    {
        using var block=JsonDocument.Parse(line);
        foreach(var row in block.RootElement.EnumerateArray())indices.Add(row[0].GetInt32());
    }
    if(bound!=indices.Max())throw new Exception("Missing last player");
    int seen=0,steps=0,firstBatch=0;
    var visited=new System.Collections.Generic.HashSet<int>();
    do
    {
        if(++steps>10000)throw new Exception("Discovery did not finish");
        while(replay.Next(out int index,out bool first))
        {
            if(first && (!visited.Add(index) || (visited.Count<=indices.Count && !indices.Contains(index))))
                throw new Exception("Duplicate or incorrectly prioritised probe");
            if(first&&visited.Count<=16000&&indices.Contains(index))firstBatch++;
            if(first&&index is >14019 and <=14848){replay.Miss(index,first);continue;}
            if(indices.Contains(index)){seen++;replay.High=Math.Max(index,replay.High);}
        }
    }while(!replay.Finished(false,bound,0));
    if(seen!=indices.Count || visited.Count!=replay.End || replay.Probes!=visited.Count)
        throw new Exception("Skipped player or gap during replay");
    Console.WriteLine($"PASS first 16,000 probes · {indices.Count(i=>i<=16000)} sequential vs {firstBatch} with prior IDs");
    Console.WriteLine($"PASS sparse directory replay · {seen} players through {bound}");
}
var fixtureFile=Path.GetTempFileName();
try
{
    const string career="creation|665|new|1=101,2=102,3=103";
    void WriteFixture(string body)
    {
        using var writer=new StreamWriter(new System.IO.Compression.GZipStream(File.Create(fixtureFile),System.IO.Compression.CompressionMode.Compress));
        writer.WriteLine(JsonSerializer.Serialize(new object[]{2,career.Replace("new","old"),2}));
        writer.WriteLine(body);
    }
    WriteFixture("[[337330,{}],[13,{}]]");
    if(DirectoryScan.LastIndex(fixtureFile,career)!=337330||
        DirectoryScan.LastIndex(fixtureFile,career.Replace("665","33"))!=0||
        DirectoryScan.LastIndex(fixtureFile,career.Replace("3=103","3=999"))!=0)
        throw new Exception("Unsafe scan bounds");
    var hints=new DirectoryScan();
    if(DirectoryScan.LastIndex(fixtureFile,career,hints)!=337330 ||
        !hints.Next(out int firstHint,out _) || firstHint!=337330 ||
        !hints.Next(out int nextHint,out _) || nextHint!=13 ||
        !hints.Next(out int gap,out _) || gap!=1)throw new Exception("Known references before gaps");
    WriteFixture("[[13,{}],[13,{}]]");
    var ignored=new DirectoryScan();
    if(DirectoryScan.LastIndex(fixtureFile,career,ignored)!=0 || !ignored.Next(out gap,out _) || gap!=1)
        throw new Exception("Duplicate hints trusted");
    WriteFixture("[[337330,{}]]");
    if(DirectoryScan.LastIndex(fixtureFile,career)!=0)throw new Exception("Truncated snapshot trusted");
    WriteFixture("broken");
    if(DirectoryScan.LastIndex(fixtureFile,career)!=0)throw new Exception("Damaged snapshot trusted");
}
finally{File.Delete(fixtureFile);}
// The interrupted scan had 328 players at 14,019. Fixture updates added
// another 94, but the managed XI itself contained person 81,438.
var discovery=new DirectoryScan{High=14019,End=14848,Cursor=14849};
discovery.Miss(14100,true);
if(discovery.Finished(true,81438,0)||discovery.Finished(false,81438,0)||
    !discovery.Next(out int missed,out bool initial)||missed!=14100||initial)
    throw new Exception("Missed reply was not retried");
discovery.Miss(missed,initial);
if(discovery.Next(out _,out _))throw new Exception("Unbounded discovery retry");
int attempts=0;
while(discovery.End<81438)
{
    discovery.Cursor=discovery.End+1;
    if(discovery.Finished(false,81438,0)||++attempts>300)
        throw new Exception("Scan stopped before known squad member");
}
discovery.High=81438;
discovery.Cursor=discovery.End+1;
if(discovery.Finished(false,81438,0))throw new Exception("Stopped after live reply");
for(int pass=0;pass<20;pass++)
{
    discovery.Cursor=discovery.End+1;
    if(discovery.Finished(false,81438,83000))
    {
        if(discovery.End<83000+4*DirectoryScan.Page)throw new Exception("Insufficient discovery coverage");
        break;
    }
    if(pass==19)throw new Exception("Directory never finished");
}
Console.WriteLine("PASS interrupted directory scan, late responses, sparse pages and finite end");
var cycle=new RefreshCycle();
const string day1="2031-11-26",day2="2031-11-27",day3="2031-11-28";
const string cachedDay1="Last updated   ·   26 Nov 2031";
if(cycle.Observe(false,day1)!=null || cycle.Staging || cycle.BeginPublish(true,day1))
    throw new Exception("First scan must stay progressive");
cycle.Observe(true,day1);
var retryBudget = new FrameBudget();
var pendingRows = Enumerable.Range(1,14).ToDictionary(i=>i,i=>new PlayerRecord{Index=i,Described=true});
var queue=new System.Collections.Generic.Queue<int>();
foreach(var count in new[]{14,12,9,9,9,9,1})
{
    queue.Clear();
    foreach(var row in pendingRows.Values)row.Complete=row.Index>count;
    PlayerDirectory.QueueIncomplete(pendingRows,queue);
    if(queue.Count!=count || retryBudget.RetryDelay(queue.Count,false)==0 ||
       cycle.Observe(queue.Count==0,day2)!=cachedDay1 || !cycle.Staging || cycle.BeginPublish(queue.Count==0,day2))
        throw new Exception("An incomplete pass replaced the last available data");
}
pendingRows[1].Complete=true;
queue.Clear();
PlayerDirectory.QueueIncomplete(pendingRows,queue);
if(queue.Count!=0 || retryBudget.RetryDelay(queue.Count,false)!=0)
    throw new Exception("Retry continued after the last successful read");
if(cycle.BeginPublish(true,day2,readingProfiles:true) || !cycle.Staging)
    throw new Exception("Delayed roster or profile reads must postpone publication");
if(!cycle.BeginPublish(true,day2) || cycle.Observe(true,day2)!=cachedDay1)
    throw new Exception("Must wait for worker publication");
cycle.Finish(false);
if(cycle.Observe(true,day2)!=cachedDay1 || !cycle.BeginPublish(true,day2))
    throw new Exception("Publication failure lost the previous version or blocked retry");
cycle.Observe(false,day3);
cycle.Finish(true);
if(cycle.Observe(false,day3)!="Last updated   ·   27 Nov 2031" || !cycle.BeginPublish(true,day3))
    throw new Exception("Overlapping Continue lost the next pass");
cycle.Finish(true);
if(cycle.Observe(true,day3)!=null || cycle.BeginPublish(true,day3))
    throw new Exception("A complete pass must publish only once");
Console.WriteLine("PASS stable Continue date, repeated incomplete records, retry and overlapping updates");

var statsRead=new System.Collections.Generic.Dictionary<string,object>{{"Minutes",900},{"Goals",null}};
if(PlayerDirectory.CompleteStats(statsRead,1,false) || PlayerDirectory.CompleteStats(statsRead,0,true) ||
   PlayerDirectory.CompleteStats(new(),0,false) || !PlayerDirectory.CompleteStats(statsRead,0,false))
    throw new Exception("Timeout or field error accepted as complete statistics");
Console.WriteLine("PASS incomplete statistic responses cannot overwrite the published row");

var bio=new System.Collections.Generic.Dictionary<string,object>{{"Name","Player"}};
if(!PlayerDirectory.MissingDivisionName(bio,1,true) || PlayerDirectory.MissingDivisionName(bio,1,false) ||
   PlayerDirectory.MissingDivisionName(bio,2,true))
    throw new Exception("Only a confirmed null division can explain a missing division name");
bio["Division.Name"]=null;
if(PlayerDirectory.MissingDivisionName(bio,1,true))
    throw new Exception("Another missing field was mistaken for a missing division name");
Console.WriteLine("PASS league name timeout requires explicit null division");

var budget=new FrameBudget();
double Smooth(int frames, double frame=1.0/30)
{
    double ms=0;
    for(int i=0;i<frames;i++) ms=budget.Next(frame,true,false);
    return ms;
}
var steady=Smooth(100);
var slow=budget.Next(.075,true,false);
if(steady is <3 or >3.11 || slow>1.45 || Smooth(8)>slow || Smooth(100)!=steady)
    throw new Exception("Scan must back off after a stall and recover gradually");
if(budget.Next(.033,false,false)>1.35 || budget.Next(.033,true,true)>.45 ||
   Smooth(120,1.0/60)>1.6 || Smooth(120,.1)<=0)
    throw new Exception("Background work must respect frame rate and profile priority");
Console.WriteLine("PASS scan and update pacing");
if(FrameBudget.FieldLimit(.1,57)!=57 || FrameBudget.FieldLimit(1,57)!=92 ||
   FrameBudget.FieldLimit(1.45,57)!=114 || FrameBudget.FieldLimit(steady,57)!=228 ||
   FrameBudget.FieldLimit(slow,57)>114)
    throw new Exception("Limit queued callbacks during recovery and stable discovery");
Console.WriteLine("PASS callback limit");
var slice=Smooth(150);
budget.Finish(slice,20);
if(Smooth(1)!=0 || Smooth(1)!=0 || Smooth(1)!=slice)
    throw new Exception("Oversized reads must yield without stalling permanently");
Console.WriteLine("PASS oversize batch recovery");
foreach(int delay in new[]{15,30,60,120,240,240})
    if(budget.RetryDelay(1,false)!=delay)throw new Exception("Repeated requests must back off");
if(budget.RetryDelay(1,true)!=15 || budget.RetryDelay(0,false)!=0 || budget.RetryDelay(1,false)!=15)
    throw new Exception("Clock change or successful retry must reset the delay");
Console.WriteLine("PASS bounded retry intervals");

var metric=JsonSerializer.Deserialize<JsonElement>("""{"value":1.068,"wage":23000,"assists":0,"goals":null}""");
if(metric.Display("value",currency:false)!="1.068" || metric.Display("wage")!="£23K" ||
   metric.Display("assists")!="0" || metric.Display("goals")!="—")
    throw new Exception("Metric and currency formatting failed");
var state = new ScoutState();
state.Options = JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string,object>>(
    """{"dynamic":true,"agePeer":false,"zoom":2,"club":["Hull City"],"weights":{"goals_p90":-2}}""");
if(!state.On("dynamic") || state.On("agePeer") || state.Read("zoom",1f)!=2 || state.List("club")[0]!="Hull City")
    throw new Exception("View restoration failed");
state.Toggle("club","Hull City");
if(state.List("club").Count!=0)throw new Exception("Filter toggle failed");
Console.WriteLine("PASS view restoration and filter toggling");

state.Options["bounds"]=new System.Collections.Generic.Dictionary<string,double?[]> {["age"]=new double?[]{null,25}};
state.View="Scatter";state.Page=5;
state.Edit("Filters");
state.Read("bounds",new System.Collections.Generic.Dictionary<string,double?[]>())["age"][1]=19;
state.Group="ST";state.Finish(false);
if(state.Group!="Squad"||state.View!="Scatter"||state.Page!=5||
    state.Read("bounds",new System.Collections.Generic.Dictionary<string,double?[]>())["age"][1]!=25)
    throw new Exception("Cancelled edit changed results");
state.Edit("Scoring");state.Group="ST";state.Finish(true);
if(state.Group!="ST"||state.View!="Scatter"||state.Page!=0)throw new Exception("Incorrect editor return");
foreach(var (input,expected) in new (string,double?)[]{("0",0),("15M",15000000),("£30k",30000),("",null)})
    if(!ScoutState.TryLimit(input,out var result)||result!=expected)throw new Exception("Numeric limit failed");
if(ScoutState.TryLimit("abc",out _)||ScoutState.TryLimit("-1",out _))throw new Exception("Invalid bounds");
Console.WriteLine("PASS apply, cancel and filter amounts");
state.Options["club"]=new[]{"Hull","City"}.ToList();
state.RestrictClubs(new[]{"Hull","Town"});
if(!state.List("club").SequenceEqual(new[]{"Hull"}))throw new Exception("Club restriction failed");
state.RestrictClubs(Array.Empty<string>());
if(state.Options.ContainsKey("club")||ScoutState.ValidRange("avg_rating",0,11)||
    ScoutState.ValidRange("age",23.2,25)||ScoutState.ValidRange("score",99,101)||
    ScoutState.ValidRange("age",25,23)||!ScoutState.ValidRange("avg_rating",6.85,8))
    throw new Exception("Invalid range or stale club");
Console.WriteLine("PASS club scope and rating range");
state.Page=4;state.Scroll=118;state.Visit();
state.View="Report";state.Image="42";state.Visit();state.View="Statistics";
if(!state.Travel(false)||state.View!="Report"||!state.Travel(false)||state.View!="Scatter"||
   state.Scroll!=118||state.Page!=4||state.Image!=""||!state.Travel(true)||state.Image!="42")
    throw new Exception("History lost location");
state.Visit();state.View="Progression";
if(state.CanForward||state.Travel(true))throw new Exception("Stale history");
Console.WriteLine("PASS report history and scroll restoration");

state.Options["gender"]="Women";state.Options["leagueGroup"]="Europe";state.Options["competition"]="Cup";
state.ClearFilters(Array.Empty<string>());
if(state.Get("gender")!=""||state.Get("leagueGroup")!=""||state.Get("competition")!="Cup")
    throw new Exception("Clear filters must keep the competition and reset the player population");
var migration=PlayerDirectory.Decode(JsonSerializer.Deserialize<JsonElement>(
    """{"genderChecks":[22,45],"divisionSamples":[[22,"Premier League"],[45,"Premier League"]]}"""));
if(migration.GenderChecks.Dequeue()!=22||migration.GenderChecks.Count!=1||migration.LeagueSamples[22]!="Premier League"||migration.LeagueSamples.Count!=2)
    throw new Exception("Missing gender or division checks");
Console.WriteLine("PASS gender migration, division lookup and filter reset");

var restored=PlayerDirectory.Decode(JsonSerializer.Deserialize<JsonElement>(
    """{"directory":[[7,"321",22],[10,"456",0]]}"""));
if(restored.Roster.Count!=2 || restored.Roster[1]!=10 || restored.Records[7].Club!=22 ||
   restored.Records[10].Id!="456" || restored.Records[7].Complete || !restored.Records[10].Described)
    throw new Exception("Invalid provisional directory");
Console.WriteLine("PASS restored directory requires live checks");

if(PlayerDirectory.ReadInterval(3f)>.1f || PlayerDirectory.ReadInterval(.033f)!=.033f)
    throw new Exception("A long frame expired pending reads");
var retries=new System.Collections.Generic.Queue<int>();
restored.Records[7].Complete=true;
PlayerDirectory.QueueIncomplete(restored.Records,retries);
if(retries.Count!=1 || retries.Dequeue()!=10)throw new Exception("A failed read rescanned the whole directory");
restored.Records[10].Complete=true;
PlayerDirectory.QueueIncomplete(restored.Records,retries);
if(retries.Count!=0)throw new Exception("A repaired record was queued again");
restored.Records[7].Described=false;
PlayerDirectory.QueueIncomplete(restored.Records,retries);
if(retries.Count!=1 || retries.Dequeue()!=7)throw new Exception("An incomplete profile was skipped");
Console.WriteLine("PASS stalled frame handling and targeted retries");

var check=PlayerDirectory.Decode(JsonSerializer.Deserialize<JsonElement>(
    """{"directory":[[13,"33",22,11,990,7.25],[14,"34",0,0,null,null]]}"""));
var known=check.Records[13];
if(!known.Matches(11,990,7.25,true)||known.Matches(12,990,7.25,true)||
    known.Matches(11,989,7.25,true)||known.Matches(11,990,7.13,true)||
    known.Matches(11,990,null,true)||!check.Records[14].Matches(0,null,null,false)||
    check.Records[14].Matches(1,0,null,false))
    throw new Exception("Changes to appearances, minutes or rating were missed");
known.Rating=6.67;
if(!known.Matches(11,990,6.675,true)||known.Matches(11,990,6.676,true))
    throw new Exception("Rating round-trip changed the fingerprint");
Console.WriteLine("PASS changed player detection");
string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".live");
var keys=new[]{"Minutes","OverallGoals","OverallAssists","PressuresAttempted","IsGoalkeeper"};
try
{
    var cache=new WorldCache(keys,"Hull",path);
    await cache.Loaded;
    cache.Store("42",123,11,new(){{"Minutes",905d},{"OverallGoals",0d},{"OverallAssists",3d},{"IsGoalkeeper","False"}});
    cache.Save();
    await cache.Saving;
    var next=new WorldCache(keys,"Hull",path);
    await next.Loaded;
    if(next.CanCheck("42",123,11,906)||next.CanCheck("42",123,12,905)||
       next.CanCheck("42",12,11,905)||next.CanCheck("42",123,11,null)||!next.CanCheck("42",123,11,905))
        throw new Exception("Requested extra checks for an invalidated cache row");
    if(next.TryRead("42",123,11,906,new())||next.TryRead("42",123,12,905,new())||
       next.TryRead("42",12,11,905,new())||next.TryRead("42",123,11,905,new(){{"OverallGoals",1d}})||
       next.TryRead("42",123,11,905,new(){{"OverallGoals",null}}))
        throw new Exception("Cache accepted changed match or club");
    var checks=new System.Collections.Generic.Dictionary<string,object>{{"OverallGoals",0d}};
    if(!next.TryRead("42",123,11,905,checks)||!checks["OverallGoals"].Equals(0d)||
       !checks["OverallAssists"].Equals(3d)||checks["PressuresAttempted"]!=null)
        throw new Exception("Cache changed missing, zero or observed value");
    next.Store("43",123,11,new(){{"Minutes",910d},{"OverallGoals",1d}});
    next.Save();
    await next.Saving;
    var combined=new WorldCache(keys,"Hull",path);
    await combined.Loaded;
    if(!combined.CanCheck("42")||!combined.CanCheck("43"))
        throw new Exception("Delta checkpoint discarded earlier players");
    for(int i=0;i<4096;i++)
        combined.Store((1000+i).ToString(),123,11,new(){{"Minutes",905d},{"OverallGoals",0d}});
    if(!combined.CheckpointDue)throw new Exception("Partial scan never saved");
    combined.Save();
    await combined.Saving;
    var resumed=new WorldCache(keys,"Hull",path);
    await resumed.Loaded;
    if(combined.CheckpointDue||resumed.CachedCount!=4098||!resumed.CanCheck("5095",123,11,905)||
       resumed.TryRead("5095",123,11,905,new(){{"OverallGoals",3d}}))
        throw new Exception("Partial stats were lost or reused without verification");
    var different=new WorldCache(keys,"Elsewhere",path);
    await different.Loaded;
    if(different.CanCheck("42"))throw new Exception("Cache leaked between careers");
    Console.WriteLine("PASS live cache and match validation");
}
finally { if(File.Exists(path))File.Delete(path); }

var filters=new ScoutState();
if(filters.Read("bounds",new System.Collections.Generic.Dictionary<string,double?[]>())["minutes"][0]!=900)
    throw new Exception("Expected 900 minute default");
filters.Options["x"]="age";filters.Options["y"]="score";filters.Options["zoom"]=5;
filters.Edit("Filters");filters.Group="GK";filters.Finish(false);
if(filters.Get("x")!="age")throw new Exception("Cancelled filter lost chart");
filters.Group="CB";
if(filters.Get("x")!=""||filters.Get("y")!=""||filters.Get("zoom")!="")
    throw new Exception("Chart did not reset across positions");
if(ScoutState.LimitLabel("value",15000000)!="£15,000,000"||ScoutState.LimitLabel("wage",0)!="£0"||
    ScoutState.LimitLabel("age",19)!="19"||!ScoutState.TryLimit("£15,000,000",out var amount)||amount!=15000000)
    throw new Exception("Currency or age label failed");
Console.WriteLine("PASS chart reset, default filters and numeric formatting");
filters.Zoom(2,.75f,.25f,.5f,.5f);
filters.Zoom(3,.5f,.5f,.5f,.5f);
filters.UndoZoom();
if(filters.Read("zoom",1f)!=2||filters.Read("panX",0f)!=.5f||filters.Read("panY",1f)!=0)
    throw new Exception("Zoom undo lost the selected region");
filters.Options["hiddenSeries"]=new[]{"0"};
filters.Group="ST";
if(filters.List("hiddenSeries").Count!=0||filters.Options.ContainsKey("zoomHistory"))
    throw new Exception("Zoom or legend carried into a new position");
Console.WriteLine("PASS box zoom, undo and legend reset");
var today = new DateTime(2031,11,26);
if(FixtureIndex.NewSeason(today,today.AddMonths(2))||!FixtureIndex.NewSeason(today,new DateTime(2032,7,1)))
    throw new Exception("Season rollover triggered at the wrong date");
var cal=new FixtureIndex();
cal.Schedule(123,today);cal.Schedule(456,today.AddDays(1));cal.Schedule(789,default);
if(!cal.Due(123,today,today)||cal.Due(456,today,today)||cal.Due(789,today,today)||
   !cal.Due(456,today,today.AddDays(1))||!cal.Due(789,today,today.AddDays(1)))
    throw new Exception("Wrong fixture due");
cal.Complete(123,4567);
if(!cal.Seen(123,4567)||cal.Seen(123,4568)||!cal.Candidates.Add(6)||cal.Candidates.Add(6))
    throw new Exception("Duplicate match or player");
Console.WriteLine("PASS due fixtures and duplicate lineups");
string diary=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".fixtures");
try
{
    await FixtureCalendar.Store(diary,"Hull",new[]{(123,11,today.Ticks,4567u)});
    var cached=FixtureCalendar.Load(diary,"Hull");
    if(cached.Teams[123]!=11||!cached.Index.Seen(123,4567)||cached.Index.Next[123]!=today||
        FixtureCalendar.Load(diary,"Other")!=null)throw new Exception("Mismatched fixture calendar");
    File.WriteAllBytes(diary,new byte[]{1,2});
    if(FixtureCalendar.Load(diary,"Hull")!=null)throw new Exception("Partial fixture calendar");
    Console.WriteLine("PASS saved calendar, career identity and truncation");
}
finally { if(File.Exists(diary))File.Delete(diary); }

var viewState=new ScoutState {Group="CM",View="Scatter"};
viewState.SortBy("age",false);
viewState.SortBy("name",true);
viewState.SortBy("score",true);
viewState.SortBy("score",true);
if(!viewState.List("then").SequenceEqual(new[]{"+name","+score"}))throw new Exception("Sort order");
viewState.Options["notes"]="private";
viewState.Options["pin"]="123";
viewState.Options["weights"]=new System.Collections.Generic.Dictionary<string,double>{{"goals",-.7}};
viewState.Edit("Views");
var snapshot=viewState.Snapshot();
if(snapshot.Contains("private")||snapshot.Contains("pin"))throw new Exception("Saved view captured personal data");
viewState.RestoreView(snapshot);
if(viewState.Group!="CM"||viewState.View!="Scatter"||viewState.Read("weights",new System.Collections.Generic.Dictionary<string,double>())["goals"]!=-.7)
    throw new Exception("Scatter view or decimal weight lost");
viewState.SortBy("club",false);
if(viewState.List("then").Count!=0)throw new Exception("Stale sort");
Console.WriteLine("PASS multi-sort, decimal weights and saved graph");
try
{
    var shortlistState=new ScoutState();
    shortlistState.Sync();
    shortlistState.ChangeShortlist("42",JsonSerializer.Deserialize<JsonElement>("""{"name":"Alex","img_id":"42","score":65,"minutes":180}"""));
    shortlistState.ChangeShortlist(null);
    if(shortlistState.List("shortlist").Count!=0)throw new Exception("Shortlist clear");
    shortlistState.UndoShortlist();
    if(!shortlistState.List("shortlist").Contains("42")||
        shortlistState.Read("snapshots",new System.Collections.Generic.Dictionary<string,JsonElement>())["42"].Num("score")!=65)
        throw new Exception("Snapshot undo");
    shortlistState.Pin("42","CM");
    if(shortlistState.Get("pinGroup")!="CM")throw new Exception("Pin lost");
    shortlistState.Pin(null,null);
    if(shortlistState.Get("pin")!="")throw new Exception("Unpin failed");
    Console.WriteLine("PASS shortlist snapshots, undo and comparison pins");
}
finally{Directory.Delete(Plugin.DirectoryPath,true);}

namespace FM27MoneyballButton
{
    internal static class Plugin
    {
        internal static readonly string DirectoryPath = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"mb-native-"+Guid.NewGuid())).FullName;
        internal static class Logger { internal static void LogWarning(string message)=>Console.WriteLine(message); }
    }
}
