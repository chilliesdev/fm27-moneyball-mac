using System;
using System.Linq;
using System.Text.Json;
using FM27MoneyballButton;

internal static class PreparationTests
{
    internal static void Run()
    {
        Engine();
        void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}
        foreach(var viewpoint in Projection.Requests())
        {
            var ball=viewpoint.Ball(viewpoint.Attack);
            var same=(viewpoint with{Attack=!viewpoint.Attack}).Ball(!viewpoint.Attack);
            Check(ball==same&&BoardPitch.ZoneAt(ball,true)==(viewpoint.Phase,viewpoint.Zone),"Two teams see different ball zones");
            Check(BoardPitch.ZoneAt(viewpoint.Ball(!viewpoint.Attack),false)==(viewpoint.Phase,viewpoint.Zone),"Away rotation failed");
        }
        for(int i=0;i<=32;i++)
        {
            var pt=BoardPitch.ArcPoint(i/32f);
            Check(pt.X>=BoardPitch.Box&&Math.Abs(Math.Pow(pt.X-BoardPitch.Penalty,2)+pt.Y*pt.Y-Math.Pow(9.15,2))<.001,"Arc enters area");
            if(i==0||i==32)Check(Math.Abs(pt.X-BoardPitch.Box)<.0001,"Disconnected penalty arc");
        }
        var traitPlayer=new BoardPlayer(92){Traits=new[]{new PlayerTrait("Visible","Hint")}};
        Check(traitPlayer.VisibleTraits==null,"Hidden traits disclosed");
        traitPlayer.TraitsVisible=true;
        Check(traitPlayer.VisibleTraits.Single().Hint=="Hint","Trait details lost");
        traitPlayer.Traits=Array.Empty<PlayerTrait>();
        Check(traitPlayer.VisibleTraits.Length==0,"Known empty traits marked unavailable");
        Check(TeamNews.Clean("Out · \u0001link\u0002John\u0001 and \u0001hint\u0002Joe\u0001 (injury)")=="Out · John and Joe (injury)","Fixture links damaged");
        var news=new TeamNews();
        Check(news.Lines==null,"Missing fixture news treated as no absences");
        news.Lines=Array.Empty<string>();Check(news.Lines.Length==0,"Empty fixture news lost");
        news.Players.Add(1,new(1){Id="101",Name="John"});
        news.Players.Add(2,new(2){Id="102",Name="Joe"});
        Check(news.Link("John out")?.Index==1&&news.Link("John and Joe")==null,"Ambiguous profile link");
        var starters=Enumerable.Range(0,11).Select(i=>new MatchSlot(301+i,i,false,"1","1")).Reverse().ToList();
        starters.Insert(0,new(334,1,true,null,null));
        Check(MatchSlot.Starters(starters)?.Rows[1].Index==302,"Substitute replaced a starter");
        Check(MatchSlot.Starters(starters.SkipLast(1))==null&&MatchSlot.Starters(starters.Append(starters[1]))==null&&
              MatchSlot.Starters(starters.Append(starters[0] with{Sub=null}))==null,"Invalid starters accepted");
        var game=new BoardFixture{Career="test",ManagerTeam=12,Date="2032-02-07"};
        Check(!game.Valid,"Missing teams accepted");
        game.Home.Index=12;game.Away.Index=14;
        Check(game.Valid,"Fixture rejected");
        Check(BoardPlayer.Mask(null)==null&&BoardPlayer.Mask("0")==null&&BoardPlayer.Mask("12")==null&&
              BoardPlayer.Mask("1048592")=="DC"&&BoardPlayer.Mask("1")=="GK","Position mask");
        string[] roles="GK DR DC DC DL DM MC MC AMR AML ST".Split();
        var home=roles.Select((role,i)=>new BoardPlayer(i+1){Attack=role,Defend=role,Id=$"p{i}"}).ToArray();
        var away=roles.Select((role,i)=>new BoardPlayer(i+20){Best=role}).ToArray();
        game.Home.Choose(home,"Selected");
        game.Away.Choose(away,"Projected");
        Check(game.Away.Source=="Projected"&&game.Home.Source=="Selected","Lineup labels");
        // Centre backs with a side flag must stay inside the full backs.
        home[2].AttackSide=home[2].DefendSide=1;
        home[3].AttackSide=home[3].DefendSide=-1;
        Check(game.Anchors(true,0,-1,new()).Count==0,"Default without a visualiser result");
        Check(away[1].Position(true)=="—"&&away[1].Position(false)=="—","Natural assigned as tactical slot");
        var plans=new System.Collections.Generic.Dictionary<string,PreparationPlan>();
        foreach(bool possession in new[]{true,false})
        {

            for(int phase=0;phase<3;phase++)
            {
                var plan=new PreparationPlan();
                plans.Add(PreparationPlan.Key(game.Key,phase,possession),plan);
                plan.Move("p1",new(.2f,.3f));
                foreach(var tool in new[]{"Pass","Run","Curve","Line"})
                    plan.Add(new(tool,1,new(.1f,.1f),new(.7f,.7f)));
                var stored=JsonSerializer.Deserialize<PreparationPlan>(JsonSerializer.Serialize(plan));
                Check(stored.Moves["p1"]==new Spot(.2f,.3f)&&stored.Drawings.SequenceEqual(plan.Drawings),"Persistence");
                plan.ResetShape();Check(plan.Moves.Count==0&&plan.Drawings.Count==4,"Reset");
                plan.Undo();Check(plan.Moves.Count==1,"Undo reset");
                plan.Erase(plan.Drawings[2].At(.5f).Pixel(1200,800),1200,800);
                Check(plan.Drawings.Count==3&&plan.Drawings.All(d=>d.Tool!="Curve"),"Erase curve");
                plan.Undo();Check(plan.Drawings[2].Tool=="Curve","Undo erase");
            }
        }
        Check(plans.Count==6&&!plans.ContainsKey(PreparationPlan.Key("other",0,true)),"Shared state");
        var sample=game.Home.Players[1];
        sample.Defend="MR";
        Check(sample.Position(false)=="MR"&&sample.Position(true)=="DR","Defensive shape ignored");
        var partial=new BoardTeam();
        partial.Choose(home.Take(10),"Selected");
        Check(partial.Players.Count==10&&partial.Source=="Partial selection","Invented replacement");
        var edited=new PreparationPlan();
        edited.Move("a",new(.2f,.5f));edited.Move("a",new(.6f,.2f));
        edited.Undo();
        Check(edited.Moves["a"]==new Spot(.2f,.5f),"Move undo");
        edited.Undo();Check(edited.Moves.Count==0,"Undo left stale move");
        edited.Add(new("Pass",0,new(0,0),new(1,1)));
        edited.Add(new("Run",1,new(0,0),new(1,1)));
        edited.Erase(new(500,300),1000,600);
        Check(edited.Drawings.Single().Tool=="Pass","Erase must select top layer");
        edited.Undo();edited.Undo();
        Check(edited.Drawings.Single().Tool=="Pass","Undo over erase");
        var missing=new BoardTeam();
        missing.Choose(Array.Empty<BoardPlayer>(),"");
        Check(missing.Source=="XI unavailable"&&missing.Players.Count==0,"Invented missing lineup");
        var unknown=new BoardPlayer(50){Name="Example",Number=null,Natural=null,Age=null,Nation=null};
        missing.Choose(new[]{unknown},"");
        Check(unknown.Position(true)=="—"&&unknown.Number==null,"Missing position or number");
        unknown.Observe("Minutes",null,0);
        unknown.Observe("OverallGoals",2,0);
        unknown.Observe("OverallAssists",2,3);
        unknown.Observe("OverallAverageRating",0,7.5);
        Check(unknown.Display("Minutes")=="—"&&unknown.Display("OverallGoals")=="0"&&
              unknown.Display("OverallAssists")=="3"&&unknown.Display("OverallAverageRating")=="—","Missing observations");
        Check(PreparationRole.Find(true,null)==null&&PreparationRole.Find(true,"0")==null&&
            PreparationRole.Find(true,"3")==null&&PreparationRole.Find(true,"2097152")==null,"Invalid role mask");
        Check(PreparationRole.Find(true,"2").Code=="CB"&&PreparationRole.Find(false,"2").Code=="SK"&&
            PreparationRole.Find(true,((1UL<<57)|(1UL<<22)).ToString()).Code=="MPM","Role namespace or duty bits");
        foreach(bool attack in new[]{true,false})
        {
            var catalog=PreparationRole.All(attack).ToArray();
            Check(catalog.Length==(attack?50:39)&&catalog.Select(x=>x.Code).Distinct().Count()==catalog.Length,"Role catalog");
            foreach(var role in catalog)
            {
                Check(PreparationRole.Find(attack,role.Code)==role,"Badge lookup");
            }
        }
        var clash=new BoardPlayer(100);
        clash.Bind(5,true,"128",PreparationRole.Find(true,"DM"));
        clash.Bind(5,false,"128",PreparationRole.Find(false,"PDM"));
        clash.Bind(5,true,"128",PreparationRole.Find(true,"DLP"));
        clash.Bind(5,true,null,PreparationRole.Find(true,"DLP"));
        Check(clash.Badge(true)=="—"&&clash.Badge(false)=="PDM","Conflicting role accepted");
        clash.Bind(6,false,"128",PreparationRole.Find(false,"PDM"));
        Check(clash.Slot==null&&clash.Badge(false)=="—","Conflicting selection index accepted");
        var ip="GK WB CB BCB IFB DM AP MPM IF WFD TF".Split();
        var oop="GK PFB CB CB PFB PDM AM PDM TW TW CFD".Split();
        // Snapshot of all role pairs in a live FM27 27.2.1 tactic,
        // with team selection slots preserved across different UI sort orders.
        var ipMasks="1 8 2 16777216 4503599627370496 16 131072 144115188075855872 134217728 35184372088832 262144".Split();
        var oopMasks="1 1024 8 8 1024 131072 1073741824 131072 549755813888 549755813888 4398046511104".Split();
        int[] slots={0,1,2,3,4,5,6,8,9,7,10};
        for(int i=0;i<11;i++)
        {
            var p=home[i];
            p.Slot=slots[i];
            p.AttackRole=PreparationRole.Find(true,ipMasks[i]);p.DefendRole=PreparationRole.Find(false,oopMasks[i]);
            p.Defend=i==6?"AMC":i==7?"DM":p.Attack;
            Check(p.Badge(true)==ip[i]&&p.Badge(false)==oop[i]&&away[i].Badge(false)=="—","Active role");
        }
        home[1].Surname="Van Der Brempt";
        Check(home[1].Caption=="Van Der Brempt","Compound surname");
        home[6].AttackSide=-1;home[7].AttackSide=1;
        home[5].DefendSide=-1;home[7].DefendSide=1;
        LiveOnly();
        var drag=new BoardDrag(140,170);
        Check(!drag.Started(141,172)&&drag.Started(144,170),"Click threshold");
        Check(drag.Destination(new(.5f,.5f),240,120,1000,500)==new Spot(.6f,.4f),"Offset drag");
        Check(drag.Destination(new(.5f,.5f),-550,950,1000,500)==new Spot(0,1),"Drag outside pitch");
        Console.WriteLine("PASS pointer drag threshold, grab offset and pitch bounds");
        var move=new PreparationPlan();
        move.Move(home[8].Key,new(.75f,.35f));
        move.Add(new("Line",0,new(.2f,.3f),new(.7f,.5f)));
        var userOnly=game.Anchors(true,2,-1,move);
        Check(userOnly.Count==1&&userOnly[home[8]]==new Spot(.75f,.35f),"Manual override without projection");
        foreach(var (w,h) in new[]{(780,410),(1010,540),(1320,680),(2100,1100)})
        foreach(bool possession in new[]{true,false})
        for(int phase=-1;phase<=2;phase++)
        for(int zone=-1;zone<3;zone++)
        {
            var points=home.Concat(away).ToDictionary(p=>p,p=>new Spot(.45f+.07f*phase,.45f+.09f*zone));
            var before=points.ToArray();
            var board=BoardFixture.Captions(points,w,h);
            Check(board.Count==22&&before.SequenceEqual(points),"Manual or native anchor moved");
            foreach(var (p,a) in board)
            foreach(var (q,b) in board)
                if(p!=q)Check(Math.Abs(a.X-b.X)*w>=BoardFixture.MarkerWidth(w)||Math.Abs(a.Y-b.Y)*h>=BoardFixture.MarkerHeight(w),"Badge overlap");
        }
        foreach(var (width,height) in new[]{(1000,648),(1200,714),(1440,900),(1920,1080)})
        {
            var layout=BoardLayout.For(width,height);
            Check(layout.Narrow==(width==1000)&&layout.Compact==(width<=1200)&&layout.Short==(height<=714),"Responsive controls");
            Check(layout.Split==(width>=1650),"Wide layout");
            int h=height-200,w=Math.Min(width-(layout.Split?2:1)*layout.PanelWidth-50,(int)(1.31*h));
            foreach(bool names in new[]{false,true})
            foreach(bool showRoles in new[]{false,true})
            {
                var stack=home.Concat(away).ToDictionary(p=>p,p=>new Spot(.5f,.5f));
                var boxes=BoardFixture.Captions(stack,w,h,names,showRoles);
                Check(boxes.Count==22,"Label toggle removed players");
                foreach(var (p,a) in boxes)
                foreach(var (q,b) in boxes)
                    if(p!=q)Check(Math.Abs(a.X-b.X)*w>=BoardFixture.MarkerWidth(w,names,showRoles)||
                        Math.Abs(a.Y-b.Y)*h>=BoardFixture.MarkerHeight(w,names),"Toggle caused overlap");
            }
            var solo=new System.Collections.Generic.Dictionary<BoardPlayer,Spot>{{home[0],new(.5f,.5f)}};
            var normal=BoardFixture.Captions(solo,w,h)[home[0]];
            Check(normal.X==.5f&&Math.Abs((normal.Y-.5f)*h-BoardFixture.MarkerHeight(w)/4)<.001,"Role not centred at the FM point");
            var random=new Random(777);
            for(int trial=0;trial<50;trial++)
            {
                var anchors=home.Concat(away).ToDictionary(p=>p,p=>new Spot(random.NextSingle(),random.NextSingle()));
                anchors[home[0]]=new(0,0);anchors[away[0]]=new(1,1);
                var labels=BoardFixture.Captions(anchors,w,h);
                foreach(var (p,a) in labels)
                {
                    float hw=BoardFixture.MarkerWidth(w)/2;
                    Check(Math.Min(a.X,1-a.X)*w>=hw&&Math.Min(a.Y,1-a.Y)*h>=BoardFixture.MarkerHeight(w)/2,"Marker outside pitch");
                    foreach(var (q,b) in labels)
                    {
                        if(p==q)continue;
                        Check(Math.Abs(a.X-b.X)*w>=2*hw||Math.Abs(a.Y-b.Y)*h>=BoardFixture.MarkerHeight(w),"Random badge overlap");
                        var point=anchors[q];
                        Check(Math.Abs(a.X-point.X)*w>=hw+5||Math.Abs(a.Y-point.Y)*h>=BoardFixture.MarkerHeight(w)/2+5,"Covered another anchor");
                    }
                }
            }
        }
        Console.WriteLine("PASS four viewport sizes, 200 mixed layouts, touchlines and exact role centres");
        Spot Point(int i,int phase,int zone=-1)=>home[i].Visualiser[new(true,phase,zone)];
        var pitch=new BoardPitch(105,68);
        var projection=new Projection(true,2,1);
        Check(!projection.Matches(null,35,pitch)&&!projection.Matches(0,0,pitch)&&projection.Matches(0,34.65,pitch)&&
            new Projection(false,2,2).Matches(-22.44,-34.65,pitch),"Ball area filter");
        var widePitch=new BoardPitch(100.58f,75);
        Check(new Projection(true,2,2).Matches(24.75,33.19,widePitch)&&
            new Projection(false,2,1).Matches(0,-33.19,widePitch),"Native FM signed percentages");
        home[2].Project(projection,2,"1048592","2097154",10,20,pitch);
        Check(home[2].Visualiser.Count==0,"Opposite side centre back");
        home[8].Project(projection,7,"2048","142606336",10,40,pitch);
        home[8].Project(projection,9,"4096","142606336",10,40,pitch);
        home[8].Project(projection,9,"2048","4194312",10,40,pitch);
        home[8].Project(projection,9,"2048","142606336",null,40,pitch);
        home[8].Project(projection,9,"2048","142606336",35,40,pitch);
        Check(home[8].Visualiser.Count==0,"Bad projection accepted");
        home[8].Project(projection,9,"2048","142606336",10.88,39.9,pitch);
        Check(home[8].Visualiser.Count==2&&Math.Abs(Point(8,2).X-.88f)<.001f&&
            Math.Abs(Point(8,2).Y-.66f)<.001f,"Wrong projection axes or role");
        home[0].Project(new(true,1,1),0,"1","2097153",0,-46.675,pitch);
        Check(Point(0,-1).Y==.5f&&Point(0,-1).X<.06f,"Zero slot, zero axis or overview lost");
        Check(Point(8,2,1)==Point(8,2)&&!home[8].Visualiser.ContainsKey(new(true,2,0)),"FM projection precedence");
        move.ResetShape();
        Check(move.Moves.Count==0&&move.Drawings.Count==1&&home[8].Badge(true)=="IF","Reset lost drawings or role");
        var reset=game.Anchors(true,2,-1,move);
        Check(reset.Count==1&&Math.Abs(reset[home[8]].X-(.025f+.95f*.88f))<.0001f,"Reset missing FM point");
        Check(game.Anchors(false,2,-1,move).Count==0,"In-possession point leaked to other possession");
        Check(game.Anchors(true,2,2,move).Count==0,"Missing zone received a position");
        Check(PreparationPlan.Key("test",0,true)=="board test 0 True"&&
            PreparationPlan.Key("test",0,true,2)!=PreparationPlan.Key("test",0,true),"Zone key changed old plans");
        Console.WriteLine("PASS 89 role flags, possession badges, pitch zones, native projections and 128 label layouts");
        Console.WriteLine("PASS live match preparation, phases, predictions, movement, drawings and storage");
    }

    private static void LiveOnly()
    {
        // Live prediction. The visualiser has different IDs, assignments and order.
        string[] attack="1 4 2097168 1048592 8 2097280 1048704 2048 8192 4096 16384".Split();
        string[] defend="1 4 2097168 1048592 8 2097280 1048704 256 512 2113536 1064960".Split();
        string[] ip="GK FB CB CB FB DM DM W AM W DLF".Split();
        string[] oop="GK FB CB CB FB WMF CM CM WMF CFD CFD".Split();
        string[] projectedIp="GK IFB BCB BCB IWB BBP DLP W CHM W CHF".Split();
        string[] projectedOop="GK PFB CB CB HFB DM DM WMF WMF TCF CFD".Split();
        var team=new BoardTeam{Index=900};
        for(int i=0;i<11;i++)
        {
            var player=new BoardPlayer(1200+i);
            player.Bind(i,true,attack[i],PreparationRole.Find(true,ip[i]));
            player.Bind(i,false,defend[i],PreparationRole.Find(false,oop[i]));
            team.Players.Add(player);
        }
        // Per-selection calls and the combined row give the same raw masks.
        var dm="32768 65536 131072 262144 524288".Split();
        var wide="34359738368 68719476736 137438953472".Split();
        foreach(var i in new[]{5,6,7})
        {
            var p=team.Players[i];
            if(p.Role(false)!=PreparationRole.Find(false,i==5?"34359738368":"1048576"))
                throw new Exception("Prediction role mask changed");
            p.CheckMenu(false,(i==7?wide:dm).Select(x=>PreparationRole.Find(false,x)));
            if(p.RoleConflict(true)!=null||p.RoleConflict(false)!=(i==7?"WMF, TWM, WOM":"DM, DDM, PDM, SDM, WDM"))
                throw new Exception("Role conflict on wrong slot or state");
        }

        var pitch=new BoardPitch(105,68);
        if(BoardPitch.Metres("105m")!=105||!float.IsNaN(BoardPitch.Metres("115yd"))||
            !float.IsNaN(BoardPitch.Metres(null))||new BoardPitch(0,68).Valid)throw new Exception("Unsafe venue dimensions");
        TacticFrame Read(int count=11)
        {
            var frame=new TacticFrame();
            frame.Context.Add("Mentality","4");
            frame.Context.Add("PI/10/0","0");
            for(int i=0;i<30+17*count;i++)
                frame.Context["Instruction/"+i]=frame.Baseline["Instruction/"+i]=i.ToString();
            for(int i=0;i<count;i++)
            {
                var p=new BoardPlayer(700+i);
                int j=i switch{8=>9,9=>8,_=>i};
                p.Bind(i,true,attack[i],PreparationRole.Find(true,projectedIp[i]));
                p.Bind(i,false,defend[j],PreparationRole.Find(false,projectedOop[j]));
                frame.XI.Add(p.Index,p);
            }
            foreach(var z in Projection.Requests())
            {
                frame.Zones[z]=Enumerable.Range(0,count).Select(i=>{
                    int j=i switch{8=>9,9=>8,_=>i};
                    return new ProjectedSlot(700+i,i,z.Attack?attack[i]:defend[j],
                        z.Attack?projectedIp[i]:projectedOop[j],i,z.Y/2);
                }).Reverse().ToList();
            }
            return frame;
        }
        var visual=new BoardTeam{Index=team.Index};
        visual.Players.AddRange(Read().XI.Values);
        var firstRead=Read();
        var listed=firstRead.VisualiserLineup(team);
        if(listed==null||listed.Players.Any(p=>p.Visualiser.Count!=0)||listed.Players[0].Index!=700)
            throw new Exception("A Visualiser list cannot approve its own points");
        var style=Read();
        if(style.MatchesReport())throw new Exception("Missing report style");
        style.ReportStyle=style.Context["TacticalStyle"]="10";
        style.ReportOptions.Add("12345");
        if(style.MatchesReport())throw new Exception("Missing report instruction");
        style.TeamOptions.Add("12345");
        if(!style.MatchesReport())throw new Exception("Matching report instruction");
        var check=Read();
        foreach(var list in check.Zones.Values)list.Reverse();
        if(firstRead.Publish(visual,pitch,check)!=null||visual.Players.Any(p=>
            Projection.Requests().Any(z=>!p.Visualiser.ContainsKey(z)))||visual.Players[8].PitchSlot(false)!="ST-R"||
            visual.Players[7].Badge(false)!="WMF"||team.Players[7].Badge(false)!="CM")
            throw new Exception("Visualiser and prediction mixed");
        var fixture=new BoardFixture{ManagerTeam=1,Home=team,Date="2032-02-07"};
        fixture.Away.Index=1;
        team.Scout=new TacticalReport{Formation="4-4-2",Summary="Home",Style="Wing Play",Description="Wide",
            InPossession=new[]{"More Direct Passing"},OutOfPossession=new[]{"Trap Outside"}};
        fixture.Compare(OpponentView.Visualiser,visual);
        var comparison=fixture.Alternatives[OpponentView.Visualiser];
        if(comparison.Opponent.Scout!=team.Scout||
           comparison.Opponent.Scout.OutOfPossession.Single()!="Trap Outside"||comparison.Away.Scout.Style!=null||
           comparison.Opponent.Formation==team.Scout.Formation)
            throw new Exception("Scouting information mixed with active lineup");
        Console.WriteLine("PASS separate tactical report");
        if(fixture.Opponent!=team||comparison.Opponent!=visual||comparison.Away!=fixture.Away||
            fixture.Default!=OpponentView.Projected||fixture.PlanKey!=fixture.Key||comparison.PlanKey!=fixture.Key+"/visualiser")
            throw new Exception("Opponent source switch changed the prediction");
        var expectedIp="GK IFB BCB BCB IWB BBP DLP WFD AP W CHF".Split();
        var expectedOop="GK PFB CB CB HFB DM DDM WMF CFD WMF CFD".Split();
        ReportShape shape=new("4-2-3-1 DM AM Wide",Enumerable.Range(0,11)
            .Select(i=>new ReportSlot(3000+i,attack[i],expectedIp[i])).ToArray());
        ReportShape defense=new(shape.Formation,Enumerable.Range(0,11)
            .Select(i=>new ReportSlot(3000+i,defend[i switch{8=>9,9=>8,_=>i}],expectedOop[i])).Reverse().ToArray());
        var report=team.ReportTeam(shape,defense);
        var all=Enumerable.Range(3000,16).ToList();
        // Match data corrects the conflicting last-tactic summary as one
        // whole source. Every role below comes from the match, including
        // the two full-backs, both DMs and the tracking centre-forward.
        var lastIp="GK IFB BCB BCB IWB BBP DLP WFD CHM W CHF".Split();
        var lastOop="GK PFB CB CB HFB DM DM WMF TCF WMF CFD".Split();
        ReportShape Past(bool possession)
        {
            var rows=Enumerable.Range(0,11).Select(i=>new MatchSlot(3000+i,i,false,
                possession?attack[i]:defend[i switch{8=>9,9=>8,_=>i}],
                possession?lastIp[i]:lastOop[i]));
            return MatchSlot.Starters(rows.Reverse().Append(new(3011,1,true,null,null)));
        }
        var actual=team.PreviousTeam(Past(true),Past(false),"2032-01-31",all);
        if(actual==null||actual.Players[8].Badge(false)!="TCF"||actual.Players[8].PitchSlot(false)!="ST-R"||
            team.PreviousTeam(Past(true),defense,"2032-01-31",all)!=null||
            team.PreviousTeam(Past(true),Past(false),"2032-01-31",all.Skip(1).ToList())!=null)
            throw new Exception("Past match lost starter identities or roles");
        var previous=team.ReportTeam(shape,defense,"2032-01-31",all);
        if(report==null||report.Formation!=shape.Formation||report.Players[8].PitchSlot(false)!="ST-R"||
           report.Players[8].Badge(false)!="CFD"||report.Players.Any(p=>p.Slot!=null)||
           previous==null||previous.Players.Any(p=>p.Index>=3011)||team.ReportTeam(shape,null)!=null||
           team.ReportTeam(shape,defense,"2032-01-31",all.Skip(1).ToList())!=null)
            throw new Exception("Report identity or starter validation failed");
        var first=defense.Rows[0];
        foreach(var bad in new[]{first with{Index=3001},first with{Index=9999},first with{Mask="1"},first with{Mask="0"}})
        {
            defense.Rows[0]=bad;
            if(team.ReportTeam(shape,defense)!=null)throw new Exception("Invalid XI accepted");
        }
        defense.Rows[0]=first;
        fixture.Compare(OpponentView.Report,report);
        fixture.Compare(OpponentView.Previous,previous);
        if(fixture.Default!=OpponentView.Report||fixture.Alternatives.Values.Append(fixture).Select(f=>f.PlanKey).Distinct().Count()!=4)
            throw new Exception("Report default or separate board plans lost");

        if(firstRead.Publish(team,pitch,check)==null||firstRead.Publish(report,pitch,check)==null||
           firstRead.Publish(previous,pitch,check)==null)throw new Exception("Cross-lineup transfer");
        var verifiedReport=new BoardTeam();
        verifiedReport.Players.AddRange(Read().XI.Values);
        foreach(var p in verifiedReport.Players)p.Slot=null;
        if(firstRead.Publish(verifiedReport,pitch,check)!=null||verifiedReport.Players.Any(p=>p.Slot!=p.Index-700))
            throw new Exception("Person and both verified assignments must be sufficient");
        var target=new Projection(false,2,1);
        void Reject(Action<TacticFrame> damage,bool both=false)
        {
            var a=Read();var b=Read();
            damage(b);
            if(both)damage(a);
            if(a.Publish(visual,pitch,b)==null||visual.Players.Any(p=>p.Visualiser.Count!=0))
                throw new Exception("Stale or disputed position survived");
        }
        Reject(f=>f.Context["Mentality"]="5");
        Reject(f=>f.Context["PI/10/0"]="27");
        Reject(f=>f.Context["TacticWidth"]="id");
        Reject(f=>f.Issue="unverified");
        Reject(f=>f.Zones.Remove(target),true);
        Reject(f=>f.Zones[target][0]=f.Zones[target][0] with{X=1.01});
        Reject(f=>f.Zones[target][0]=f.Zones[target][1],true);
        Reject(f=>f.Zones[target][0]=f.Zones[target][0] with{Index=10000},true);
        Reject(f=>f.Zones[target][0]=f.Zones[target][0] with{Slot=8},true);
        Reject(f=>f.Zones[target][0]=f.Zones[target][0] with{Role="TW"},true);
        Reject(f=>f.Zones[target][0]=f.Zones[target][0] with{Mask="2113536"},true);
        Reject(f=>f.Zones[target][0]=f.Zones[target][0] with{X=null},true);
        Reject(f=>f.Zones[target][0]=f.Zones[target][0] with{Y=54},true);
        visual.OnPitch=true;
        Reject(f=>f.Baseline["Instruction/15"]="changed",true);
        Reject(f=>f.Context["Instruction/16"]=null,true);
        Reject(f=>f.Baseline.Clear(),true);
        var ten=new BoardTeam{OnPitch=true,RedCards=1};
        ten.Players.AddRange(Read(10).XI.Values);
        if(Read(10).Publish(ten,pitch,Read(10))!=null||ten.Players.Sum(p=>p.Visualiser.Keys.Count(z=>z.Zone>=0))!=180||
            firstRead.Publish(ten,pitch,check)==null)throw new Exception("Player count after dismissal");
        if(typeof(TacticFrame).Assembly.GetManifestResourceNames().Any(x=>x.EndsWith(".tsv")))
            throw new Exception("Recorded data embedded");
        Console.WriteLine("PASS 198 direct points, 180 after dismissal, independent XI checks, stale and conflicting frames blocked");
        if(team.Players[5].Badge(false)!="WMF"||team.Players[5].RoleConflict(false)==null)
            throw new Exception("Projected conflict lost");
        Console.WriteLine("PASS raw projected assignments retained alongside separate report and Visualiser lineups");
        var current=new BoardTeam{OnPitch=true};
        var sub=new BoardPlayer(12000);
        sub.Bind(19,true,attack[8],PreparationRole.Find(true,ip[8]),true);
        current.Players.AddRange(team.Players.Select((p,i)=>i==8?sub:p));
        var onField=current.Players.Select(p=>p.Index).ToHashSet();
        string Issue(bool? pending)=>BoardTeam.MatchIssue(onField,11,pending,current.Players);
        if(Issue(false)!=null||Issue(true)==null||Issue(null)==null||
           BoardTeam.MatchIssue(team.Players.Select(p=>p.Index).ToHashSet(),11,false,current.Players)==null)
            throw new Exception("Pending or unconfirmed substitution accepted");
        current.Players.RemoveAt(0);
        onField=current.Players.Select(p=>p.Index).ToHashSet();
        if(BoardTeam.MatchIssue(onField,10,false,current.Players)!=null||Issue(false)==null)
            throw new Exception("Short-handed side incorrectly counted");
        Console.WriteLine("PASS pending changes, substitute and on-pitch membership");
    }

    private static void Engine()
    {
        var fixture=new BoardFixture{View=OpponentView.Match,Date="2030-01-01",ManagerTeam=1};
        fixture.Home.Index=1;fixture.Away.Index=2;
        var sides=new[]{fixture.Home,fixture.Away};
        var cards=new[]{0,0};
        var rows=Enumerable.Range(1,24).Select(i=>new LivePitch.Dot(i,i<=12?0:1,i.ToString(),i%12==0,
            new Spot(i/25f,.25f))).ToArray();
        foreach(var row in rows.Where(r=>!r.Bench))
        {
            var team=sides[row.Side];
            team.OnPitch=true;
            team.RedCards=0;
            team.Players.Add(new(row.Entity+100){Id=row.Id});
        }
        var roster=sides.Select(team=>team.Players.Select(p=>p.Index).ToHashSet()).ToArray();
        LivePitch Sample(bool right=true)=>LivePitch.Join(fixture,roster,cards,new(105,68),new(0,.4f),right,"0:00",rows);
        void Reject(string why){if(Sample()!=null)throw new Exception("Engine accepted "+why);}
        var first=Sample();
        if(first?.Points.Count!=22||first.Ball!=BoardPitch.Plot(0,.4f)||
           first.Points[sides[1].Players[0]]!=BoardPitch.Plot(13/25f,.25f)||Sample(false).HomeRight)
            throw new Exception("World coordinates, side or ball changed");
        var paused=first with{Match="fixture/FirstHalf",Paused=true,Slice=486};
        var repeated=paused with{Points=new(paused.Points)};
        var board=PausedPitch.Capture(paused,repeated,null);
        if(board==null||board.Frame.Points==paused.Points||!board.Frame.SamePause(paused)||
           !board.Positions().SequenceEqual(paused.Points))throw new Exception("Frame capture changed pitch");
        var actor=sides[1].Players[3];
        var baseline=paused.Points[actor];
        var line=new Drawing("Run",1,new(.1f,.1f),new(.65f,.1f));
        board.Edits.Move(actor.Key,new(.8f,.2f));
        board.Edits.Add(line);
        if(PausedPitch.Capture(repeated,paused,board)!=board||board.Positions()[actor]!=new Spot(.8f,.2f)||
           paused.Points[actor]!=baseline||board.Frame.Ball!=paused.Ball)
            throw new Exception("Switch lost edits or changed live data");
        board.Edits.ResetFrame();
        if(!board.Positions().SequenceEqual(paused.Points)||board.Edits.Drawings.Count!=0)
            throw new Exception("Paused reset did not restore engine positions");
        board.Edits.Undo();
        if(board.Edits.Drawings.Single()!=line||board.Positions()[actor]!=new Spot(.8f,.2f))
            throw new Exception("Undo reset lost a paused edit");
        board.Edits.Erase(new(200,50),1000,500);
        if(board.Edits.Drawings.Count!=0)throw new Exception("Erase paused drawing");
        board.Edits.Undo();board.Edits.Undo();board.Edits.Undo();
        if(board.Edits.CanUndo||!board.Positions().SequenceEqual(paused.Points))
            throw new Exception("Undo did not reach exact frame");
        var newSlice=paused with{Slice=487};
        var changedActor=paused with{Points=new(paused.Points)};
        changedActor.Points[actor]=baseline with{X=MathF.BitIncrement(baseline.X)};
        var replaced=paused with{Points=new(paused.Points)};
        replaced.Points.Remove(actor);replaced.Points.Add(new BoardPlayer(10101),baseline);
        foreach(var stale in new[]{null,first,paused with{Paused=false},newSlice,changedActor,replaced,
            paused with{Match="different"},paused with{Size=new(104,68)},paused with{HomeRight=false},
            paused with{Clock="0:01"},paused with{Ball=new(0,0)}})
            if(PausedPitch.Capture(paused,stale,board)!=null||PausedPitch.Capture(stale,paused,board)!=null)
                throw new Exception("Accepted an unverified or changed frame");
        board.Edits.Add(line);
        var fresh=PausedPitch.Capture(newSlice,newSlice,board);
        if(fresh==null||fresh==board||fresh.Edits.CanUndo||fresh.Edits.Drawings.Count!=0)
            throw new Exception("New pause reused old drawings");
        Console.WriteLine("PASS exact paused frame, same-pause edits, reset and undo, player swaps, stale frame and new-pause isolation");
        var original=rows[0];
        rows[0]=original with{Side=1};Reject("swapped side");
        rows[0]=original with{Position=new(float.NaN,0)};Reject("missing coordinate");
        rows[0]=original with{Entity=2};Reject("duplicate entity");
        rows[0]=original with{Id="2"};Reject("duplicate player");
        rows[0]=original with{Bench=true};Reject("premature substitution");
        rows[11]=rows[11] with{Bench=false};
        Reject("stale roster");
        roster[0].Remove(101);roster[0].Add(112);
        Reject("stale tactic");
        var replacement=new BoardPlayer(112){Id="12"};
        sides[0].Players[0]=replacement;
        if(Sample()?.Points[replacement]!=BoardPitch.Plot(12/25f,.25f))throw new Exception("Wrong substitute point");
        foreach(int side in new[]{1,0,1})
        {
            var team=sides[side];
            var off=team.Players[3];
            team.RedCards=++cards[side];
            Reject("dismissal before roster update");
            roster[side].Remove(off.Index);
            Reject("stale dismissed player in tactic");
            var tactic=team.Players.ToDictionary(p=>p.Index);
            BoardTeam.FilterDismissals(roster[side],roster[side].Count,null,tactic);
            if(!tactic.ContainsKey(off.Index))throw new Exception("Missing red card assumed");
            BoardTeam.FilterDismissals(roster[side],roster[side].Count,team.RedCards,tactic);
            if(!roster[side].SetEquals(tactic.Keys))throw new Exception("Stale tactical row after dismissal");
            team.Players.Remove(off);
            var after=Sample();
            if(after?.Points.Count!=22-cards.Sum()||after.Points.ContainsKey(off))
                throw new Exception("Dismissed entity still visible");
            int at=int.Parse(off.Id)-1;
            rows[at]=rows[at] with{Bench=true};
            if(Sample()?.Points.Count!=after.Points.Count)throw new Exception("Dismissal with inactive entity");
        }
        if(!LivePitch.Current(0,0,0,0,false,false)||LivePitch.Current(-1,-1,-1,-1,false,false)||
           LivePitch.Current(4,5,4,4,false,false)||LivePitch.Current(4,4,3,4,false,false)||
           LivePitch.Current(4,4,4,3,false,false)||LivePitch.Current(4,4,4,4,true,false)||
           LivePitch.Current(4,4,4,4,false,true))throw new Exception("Invalid playback gate");
        fixture.View=OpponentView.Report;Reject("pre-match source");
        Console.WriteLine("PASS live engine 22, sub, away red 21, home red 20, second away red 19, stale frames, replay, identity and direction");
    }
}
