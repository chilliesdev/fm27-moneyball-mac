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
        var card=new BoardTeam{Source="FM report · predicted",Formation="4-3-3 DM Wide"};
        card.Players.AddRange(Enumerable.Range(1,11).Select(i=>new BoardPlayer(i)));
        Check(card.CardSummary()=="Predicted XI · 4-3-3 DM Wide","Report card lost its formation");
        card.Source="Selected XI";card.Formation=null;
        Check(card.CardSummary()=="Selected XI"&&BoardTeam.CardChanges(0,0)==null,"Redundant complete lineup counts");
        Check(BoardTeam.CardChanges(1,0)=="1 moved"&&BoardTeam.CardChanges(0,2)=="2 unplaced"&&
            BoardTeam.CardChanges(1,2)=="1 moved · 2 unplaced","Missing placement changes");
        card.Players.RemoveAt(10);
        Check(card.CardSummary()=="Selected XI · 10/11","Incomplete XI hidden");
        card.OnPitch=true;
        Check(card.CardSummary()=="Match XI · 10 players","Dismissal treated as an incomplete XI");
        card.OnPitch=false;card.Estimated=true;
        card.Players.Add(new(-1){Vacant=true});
        Check(card.CardSummary()=="Estimated XI · 10/11","Vacant slot counted as a player");
        Console.WriteLine("PASS compact team cards, partial and estimated lineups, dismissals and placement changes");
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
        var raw=new System.Collections.Generic.List<int>();
        var xi=Enumerable.Range(1,11).ToArray();
        Check(BoardTeam.ReadLineup(xi,raw,true)&&raw.SequenceEqual(xi),"Valid fixture XI rejected");
        foreach(var invalid in new[]{xi.Append(1),xi.Append(12),xi.Take(10).Append(1),xi.Append(0)})
            Check(!BoardTeam.ReadLineup(invalid,raw,true)&&raw.Count==0,"Malformed fixture silently became an XI");
        Check(BoardTeam.ReadLineup(xi.Append(12),raw,false)&&raw.Count==12,"Previous substitute rejected");
        Check(!BoardTeam.ReadLineup(xi.Append(1),raw,false)&&raw.Count==0,"Repeated participant accepted");
        var invalidTeam=new BoardTeam();
        invalidTeam.Choose(home.Append(home[0]),"Fixture XI");
        Check(invalidTeam.Players.Count==0&&invalidTeam.LineupIssue!=null,"Duplicate XI published");
        invalidTeam.Choose(home.Take(10).Append(new BoardPlayer(99){Id=home[0].Id}),"Fixture XI");
        Check(invalidTeam.Players.Count==0,"Duplicate unique ID published");
        Console.WriteLine("PASS raw fixture row counts, duplicate identities and previous substitutes");
        var provisional=new BoardPlayer(81);
        var known=new BoardPlayer(81){Id="9876"};
        var manual=new PreparationPlan();
        var spot=new Spot(.2f,.4f);
        manual.Move(provisional,spot);
        var resolved=new BoardFixture();
        resolved.Home.Players.Add(provisional);
        Check(resolved.Anchors(true,1,-1,manual)[provisional]==spot&&manual.Moves.Count==0,"Unknown move must be session-only");
        provisional.Id=known.Id;
        Check(resolved.Anchors(true,1,-1,manual)[provisional]==spot&&manual.Moved(known)&&
            manual.Moves[known.Id]==spot,"Same object did not retain its move");
        var savedMove=JsonSerializer.Deserialize<PreparationPlan>(JsonSerializer.Serialize(manual));
        Check(savedMove.Moves[known.Id]==spot&&!savedMove.CanUndo,"Saved identity or session undo changed");
        manual.Move(known,new(.8f,.6f));
        manual.Undo();
        Check(manual.Moves[known.Id]==spot,"Undo after resolution lost old move");
        manual.Undo();
        Check(manual.Moves.Count==0,"Undo left the promoted move behind");
        var pending=new BoardPlayer(81);
        var resetMove=new PreparationPlan();
        resetMove.Move(pending,spot);
        resetMove.ResetShape();
        pending.Id=known.Id;
        resetMove.Resolve(new[]{pending});
        resetMove.Undo();
        Check(resetMove.Moved(known)&&resetMove.Moves[known.Id]==spot,"Reset undo lost proven identity");
        resetMove.Undo();
        Check(!resetMove.HasMoves,"Reset undo sequence left a move");
        var conflict=new PreparationPlan();
        var unidentified=new BoardPlayer(81);
        conflict.Move(unidentified,spot);
        conflict.Move(known,new(.3f,.9f));
        unidentified.Id=known.Id;
        conflict.Resolve(new[]{unidentified});
        Check(conflict.Moves.Count==1&&conflict.Moves[known.Id]==new Spot(.3f,.9f),"Provisional move replaced known ID");
        var different=new BoardPlayer(81){Id="9999"};
        Check(!conflict.Moved(different)&&resolved.RetainSelection(different)==null&&
            resolved.RetainSelection(new BoardPlayer(98){Id=known.Id})==provisional,"Selection followed the wrong identity");
        var stale=new BoardPlayer(81);
        var reused=new PreparationPlan();
        reused.Move(stale,spot);
        reused.Resolve(new[]{known});
        Check(!reused.HasMoves&&!reused.Moved(known)&&resolved.RetainSelection(stale)==null,
            "Index-only move or selection followed a new player");
        reused.Moves["index-81"]=spot;
        reused.Resolve(new[]{different});
        Check(!reused.Moved(different)&&!reused.Moved(new BoardPlayer(81)),"Legacy index assigned to another player");
        reused.Move(different,new(.5f,.6f));
        reused.Resolve(new[]{new BoardPlayer(81)});
        Check(!reused.Moved(new BoardPlayer(81))&&reused.Moved(different),"Stale ID reused when UID unavailable");
        var old=JsonSerializer.Deserialize<PreparationPlan>("{\"Moves\":{\"9876\":{\"X\":0.5,\"Y\":0.5}}}");
        Check(old.Moved(known),"Manual centre point incorrectly classified as a former grid point");
        foreach(int line in Enumerable.Range(1,6))
        foreach(int side in Enumerable.Range(-2,5))
        foreach(bool reverse in new[]{false,true})
        {
            float x=line/7f,y=.5f+side*.18f;
            var grid=reverse?BoardPitch.Plot(1-x,1-y):BoardPitch.Plot(x,y);
            old.Moves[known.Id]=grid;
            Check(!old.Moved(known)&&old.NeedsPlacement(known)&&old.Moves[known.Id]==grid,
                "Unconfirmed grid point applied or removed");
            old.Move(known,grid);
            Check(old.Moved(known)&&!old.NeedsPlacement(known),"Explicit placement rejected");
            old.Undo();
            Check(!old.Moved(known)&&old.NeedsPlacement(known),"Undo authorised an old grid point");
        }
        old.Moves[known.Id]=spot;
        Check(old.Moved(known),"Non-grid manual move lost");
        var duplicate=new BoardTeam();
        duplicate.Choose(new[]{new BoardPlayer(1){Slot=0},new BoardPlayer(2){Slot=0}},"Fixture XI");
        Check(duplicate.Players.Count==0&&duplicate.LineupIssue!=null,"Duplicate selection slot accepted");
        var changedIdentity=new BoardPlayer(81);
        changedIdentity.ObserveIdentity("1");
        changedIdentity.ObserveIdentity("2");
        changedIdentity.ObserveIdentity("1");
        duplicate.Choose(new[]{changedIdentity},"Fixture XI");
        Check(changedIdentity.IdentityConflict&&changedIdentity.Id==null&&duplicate.Players.Count==0,
            "Conflicting identity reads were silently overwritten");
        var opposing=new BoardFixture();
        opposing.Home.Players.Add(known);
        opposing.Away.Players.Add(new BoardPlayer(82){Id=known.Id});
        Check(opposing.LineupIssueFor(opposing.Home)!=null&&opposing.LineupIssueFor(opposing.Away)!=null&&
            opposing.Anchors(true,0,-1,conflict).Count==0&&opposing.RetainSelection(known)==null,
            "Same ID on both sides produced positions");
        var variants=new BoardFixture{Home=game.Home,Away=game.Away,ManagerTeam=12,Date="2032-02-07"};
        var reportSide=new BoardTeam{Index=14};
        reportSide.Players.Add(new BoardPlayer(200){Id="r200"});
        var lastSide=new BoardTeam{Index=14};
        lastSide.Players.Add(new BoardPlayer(201){Id=home[0].Id});
        variants.Compare(OpponentView.Report,reportSide);
        variants.Compare(OpponentView.Previous,lastSide);
        var good=variants.Alternatives[OpponentView.Report];
        var badView=variants.Alternatives[OpponentView.Previous];
        var reportZone=new Projection(true,0,-1);
        home[0].Visualiser[reportZone]=spot;
        Check(badView.LineupIssueFor(badView.Home)!=null&&badView.Anchors(true,0,-1,new()).Count==0&&
            good.LineupIssueFor(good.Home)==null&&variants.LineupIssueFor(variants.Home)==null&&
            good.Anchors(true,0,-1,new())[home[0]]==BoardPitch.Plot(spot.X,spot.Y)&&
            variants.Anchors(true,0,-1,new())[home[0]]==BoardPitch.Plot(spot.X,spot.Y)&&
            good.RetainSelection(home[0])==home[0]&&badView.RetainSelection(home[0])==null,
            "Last XI conflict changed shared managed team or report");
        home[0].Visualiser.Clear();
        Console.WriteLine("PASS opposing conflict isolated to the affected alternative");
        Console.WriteLine("PASS proven identity, index reuse, undo, selection and opposing conflicts");
        var edges=new[]{new Spot(0,0),new Spot(1,0),new Spot(1,1),new Spot(0,1),
            new Spot(.04f,.6f),new Spot(.94f,.94f),new Spot(.4f,.4f)};
        foreach(var a in edges)
        foreach(var b in edges)
        {
            var curve=new Drawing("Curve",0,a,b);
            Check(curve.At(0)==BoardPitch.Clamp(a)&&curve.At(1)==BoardPitch.Clamp(b),"Curve endpoints");
            for(int t=0;t<=128;t++)
            {
                var point=curve.At(t/128f);
                Check(BoardPitch.Clamp(point)==point,"Curve left touchlines");
            }
            foreach(int side in new[]{-1,1})
            {
                var wing=curve.ArrowWing(800,500,side);
                Check(wing.X>=BoardPitch.Left*800-.01f&&wing.X<=BoardPitch.Right*800+.01f&&
                    wing.Y>=BoardPitch.Top*500-.01f&&wing.Y<=BoardPitch.Bottom*500+.01f,"Arrowhead left pitch");
            }
            Check(curve.Hit(curve.At(.5f).Pixel(800,500),800,500),"Erase missed visible curve");
        }
        Check(new Drawing("Curve",0,new(.2f,.5f),new(.8f,.5f)).At(.5f).Y>.6f,"Curve flattened in open space");
        Console.WriteLine("PASS bounded curves, arrowheads, reverse directions and erase geometry");
        foreach(string tool in new[]{"Pass","Run"})
        foreach(var a in edges)
        foreach(var b in edges)
        {
            var arrow=new Drawing(tool,1,a,b);
            foreach(int side in new[]{-1,1})
            {
                var wing=arrow.ArrowWing(420,290,side);
                Check(wing.X>=BoardPitch.Left*420-.01f&&wing.X<=BoardPitch.Right*420+.01f&&
                    wing.Y>=BoardPitch.Top*290-.01f&&wing.Y<=BoardPitch.Bottom*290+.01f,"Straight arrowhead left pitch");
            }
        }
        var placement=new PreparationPlan();
        placement.Add(new("Place",0,spot,spot));
        Check(PreparationPlan.ActiveTool("Place",known)=="Place"&&PreparationPlan.ActiveTool("Place",null)=="Move"&&
            !placement.CanUndo&&placement.Drawings.Count==0,"Placement became a drawing after leaving details");
        var tiny=home.Concat(away).ToDictionary(p=>p,p=>new Spot(.5f,.5f));
        var compact=BoardFixture.Captions(tiny,100,100,true,true,out var small);
        Check(compact.Count==0&&small.Notice(true,true,tiny.Count,compact.Count).Contains("Show lineups"),
            "No disclosure when all captions are hidden");
        Check(new MarkerLayout(88,26,true,false,false,8).Notice(true,true,22,22).Contains("Roles hidden")&&
            new MarkerLayout(76,26,false,true,false,8).Notice(true,true,22,22).Contains("Names hidden")&&
            small.Notice(false,false,0,0)==null,"Loss of enabled labels was silent");
        Console.WriteLine("PASS straight arrow bounds, placement cancellation and compact caption disclosure");
        foreach(string tool in new[]{"Pass","Run","Curve"})
        foreach(int side in new[]{-1,1})
        {
            var arrow=new Drawing(tool,1,new(.5f,.5f),new(.505f,.5f));
            var tip=arrow.ArrowWing(1000,500,side);
            Check(System.Numerics.Vector2.Distance(tip,arrow.From.Pixel(1000,500))>10&&
                System.Numerics.Vector2.Distance(tip,arrow.To.Pixel(1000,500))>10,"Short arrow tip fixture in shaft radius");
            var drawingPlan=new PreparationPlan();
            drawingPlan.Add(arrow);
            drawingPlan.Erase(tip,1000,500);
            Check(drawingPlan.Drawings.Count==0,"Visible arrow wing could not be erased");
            drawingPlan.Undo();
            Check(drawingPlan.Drawings.Single()==arrow,"Wing erasure undo failed");
            Check(!(arrow with{Tool="Line"}).Hit(tip,1000,500),"Line gained an invisible arrowhead");
        }
        Console.WriteLine("PASS short arrow wing erasure, line exclusion and undo");
        // Centre backs with a side flag must stay inside the full backs.
        home[2].AttackSide=home[2].DefendSide=1;
        home[3].AttackSide=home[3].DefendSide=-1;
        var diagram=game.Anchors(true,0,-1,new());
        Check(diagram.Count==11&&diagram.Keys.All(away.Contains)&&diagram.Values.Distinct().Count()==11&&
            diagram.Values.All(s=>s.X>.5f)&&game.FormationNotice(true,0,-1,new()).Contains("Estimated slots"),
            "Missing phase data must show a separate opponent formation");
        Check(away[1].Position(true)=="—"&&away[1].Position(false)=="—","Natural assigned as tactical slot");
        var squad=roles.Select((role,i)=>new BoardPlayer(120+i){Id="s"+i,Name="Player "+i,Best=role}).ToList();
        squad.Add(new(200){Id="reserve",Name="Reserve",Best="GK"});
        squad.Add(new(201){Id="injured",Name="Injured",Best="ST"});
        game.Away.News.Players.Add(201,squad[^1]);
        var estimate=game.Away.Estimate(squad,new[]{120,201});
        Check(estimate.Estimated&&estimate.Players.Count==11&&estimate.Players.Count(p=>p.Best=="GK")==1&&
            estimate.Players.All(p=>p.Index!=201&&!p.Vacant&&p.Visualiser.Count==0),"Estimated XI selected injured, duplicate or invented players");
        var missingNames=game.Away.Estimate(squad.Take(3),Array.Empty<int>());
        Check(missingNames.Players.Count(p=>p.Vacant)==8&&missingNames.FormationSlots(false).Values.Distinct().Count()==11&&
            !missingNames.HasConflicts()&&missingNames.Players.Where(p=>p.Vacant).All(p=>p.Id==null),"Open slot failed");
        var fallbackXI=new BoardFixture{ManagerTeam=12,Home=game.Home,Date=game.Date,Career=game.Career};
        fallbackXI.Away.Index=14;
        fallbackXI.Compare(OpponentView.Estimated,estimate);
        Check(fallbackXI.Default==OpponentView.Estimated,"No fallback XI");
        fallbackXI.Compare(OpponentView.Previous,game.Away);
        Check(fallbackXI.Default==OpponentView.Previous,"Last XI lost priority");
        fallbackXI.Compare(OpponentView.Visualiser,game.Away);
        Check(fallbackXI.Default==OpponentView.Visualiser,"Visualiser lost priority");
        fallbackXI.Away=game.Away;
        Check(fallbackXI.Default==OpponentView.Projected,"Projected XI lost priority");
        fallbackXI.Compare(OpponentView.Report,game.Away);
        Check(fallbackXI.Default==OpponentView.Report,"Report lost priority");
        fallbackXI.Compare(OpponentView.Fixture,game.Away);
        Check(fallbackXI.Default==OpponentView.Fixture,"Announced XI lost priority");
        var pendingLineup=new BoardFixture{ManagerTeam=12,Home=game.Home,Date=game.Date,Career=game.Career};
        pendingLineup.Away.Index=14;
        pendingLineup.Compare(OpponentView.Estimated,missingNames);
        Check(game.RetainWhileUpdating(pendingLineup)&&game.RetainWhileUpdating(new BoardFixture())&&
            !game.RetainWhileUpdating(fallbackXI),"Refresh lost a known lineup or blocked a better one");
        pendingLineup.Date="2032-02-08";
        Check(!game.RetainWhileUpdating(pendingLineup),"Previous opponent kept on a different fixture");
        Console.WriteLine("PASS opponent source priority, estimated XI, injuries and open slots");
        var plans=new System.Collections.Generic.Dictionary<string,PreparationPlan>();
        foreach(bool possession in new[]{true,false})
        {

            for(int phase=0;phase<3;phase++)
            {
                var plan=new PreparationPlan();
                plans.Add(PreparationPlan.Key(game.Key,phase,possession),plan);
                plan.Move(home[1],new(.2f,.3f));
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
        var editedPlayer=new BoardPlayer(1){Id="a"};
        edited.Move(editedPlayer,new(.2f,.5f));edited.Move(editedPlayer,new(.6f,.2f));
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
            Check(catalog.Length==(attack?51:39)&&catalog.Select(x=>x.Code).Distinct().Count()==catalog.Length,"Role catalog");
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
        // Udinese v Hull, 28:19. A tweak invalidated the phase grid but the
        // on-pitch XI retained its FM assignments in both states.
        var match=new BoardFixture{Date="2032-05-06",ManagerTeam=665};
        match.Home.Index=33;match.Home.Name="Udinese";
        match.Away.Index=665;match.Away.Name="Hull City";
        match.Away.OnPitch=true;match.Away.Unavailable="FM has a tactical tweak we cannot verify.";
        match.Home.Players.AddRange(away);
        string[] hullIp="1 4 2097168 1048592 8 128 1049600 4096 2098176 2048 16384".Split();
        string[] hullOop="1 4 2097168 1048592 8 1048704 8192 512 2097280 256 16384".Split();
        string[] hullRoles="GK 288230376151711744 CB BCB IFB DLP AP WFD MPM W TF".Split();
        for(int n=0;n<11;n++)
        {
            var man=new BoardPlayer(200+n);
            man.Bind(n,true,hullIp[n],PreparationRole.Find(true,hullRoles[n]),true);
            man.Bind(n,false,hullOop[n],PreparationRole.Find(false,oop[n]),true);
            match.Away.Players.Add(man);
        }
        var back=match.Away.Players[1];
        Check(back.Badge(true)=="AIWB"&&back.Badge(false)=="PFB"&&
            PreparationRole.Find(false,hullRoles[1])==null&&
            PreparationRole.Find(true,((1UL<<58)|(1UL<<22)).ToString())==back.Role(true),"AIWB duty or possession");
        foreach(bool ballHome in new[]{true,false})
        foreach(int phase in new[]{0,1,2})
        {
            var points=match.Anchors(ballHome,phase,1,new());
            Check(points.Count==22&&points[back]==BoardFixture.FormationPoint("DR",false)&&
                points[match.Away.Players[6]]==BoardFixture.FormationPoint(ballHome?"AMC":"MC-L",false)&&
                match.Away.Players.All(p=>p.Visualiser.Count==0)&&
                match.FormationNotice(ballHome,phase,1,new()).Contains("Both teams"),"Lost Hull match shape");
        }
        match.Away.LineupIssue="Conflicting selection";
        Check(!match.Anchors(false,1,1,new()).ContainsKey(back),"Conflicting XI accepted");
        match.Away.LineupIssue=null;
        back.Attack=null;
        Check(!match.Anchors(false,1,1,new()).ContainsKey(back),"Missing Hull slot invented");
        back.Attack="DR";
        match.Away.Unavailable=null;
        foreach(var p in match.Away.Players)p.ProjectPosition(new(true,1,1),new(.61f,.32f));
        Check(!match.UsesFormation(match.Away,new(true,1,1)),"Formation replaced valid movement");
        Console.WriteLine("PASS Udinese v Hull match XI, AIWB and active tweak fallback");
        var drag=new BoardDrag(140,170);
        Check(!drag.Started(141,172)&&drag.Started(144,170),"Click threshold");
        Check(drag.Destination(new(.5f,.5f),240,120,1000,500)==new Spot(.6f,.4f),"Offset drag");
        Check(drag.Destination(new(.5f,.5f),-550,950,1000,500)==new Spot(0,1),"Drag outside pitch");
        Console.WriteLine("PASS pointer drag threshold, grab offset and pitch bounds");
        var move=new PreparationPlan();
        move.Move(home[8],new(.75f,.35f));
        move.Add(new("Line",0,new(.2f,.3f),new(.7f,.5f)));
        var userOnly=game.Anchors(true,2,-1,move);
        Check(userOnly.Count==12&&userOnly[home[8]]==new Spot(.75f,.35f),"Manual override without projection");
        foreach(var (w,h) in new[]{(780,410),(1010,540),(1320,680),(2100,1100)})
        foreach(bool possession in new[]{true,false})
        for(int phase=-1;phase<=2;phase++)
        for(int zone=-1;zone<3;zone++)
        {
            var points=home.Concat(away).ToDictionary(p=>p,p=>new Spot(.45f+.07f*phase,.45f+.09f*zone));
            var before=points.ToArray();
            var board=BoardFixture.Captions(points,w,h,true,true,out var marker);
            Check(board.Count==22&&before.SequenceEqual(points),"Manual or native anchor moved");
            foreach(var (p,a) in board)
            foreach(var (q,b) in board)
                if(p!=q)Check(Math.Abs(a.X-b.X)*w>=marker.Width||Math.Abs(a.Y-b.Y)*h>=marker.Height,"Badge overlap");
        }
        foreach(var (width,height) in new[]{(746,540),(834,575),(849,575),(1000,648),(1024,640),(1200,714),(1440,900),(1920,1080)})
        {
            var layout=BoardLayout.For(width,height);
            Check(layout.Narrow==(width<=1024)&&layout.Compact==(width<=1440)&&layout.Short==(height<=714),"Responsive controls");
            if(layout.Narrow)Check(layout.ControlHeight>=36&&layout.LineHeight>=27,"Tiny compact controls");
            Check(layout.Split==(width>=1650),"Wide layout");
            int h=height-(layout.Narrow?220:200),w=Math.Min(width-(layout.Split?2:1)*layout.PanelWidth-50,(int)(1.31*h));
            foreach(bool names in new[]{false,true})
            foreach(bool showRoles in new[]{false,true})
            {
                var stack=home.Concat(away).ToDictionary(p=>p,p=>new Spot(.5f,.5f));
                var boxes=BoardFixture.Captions(stack,w,h,names,showRoles,out var marker);
                Check(boxes.Count==22,"Label toggle removed players");
                foreach(var (p,a) in boxes)
                foreach(var (q,b) in boxes)
                        if(p!=q)Check(Math.Abs(a.X-b.X)*w>=marker.Width+marker.Gap-.02||
                        Math.Abs(a.Y-b.Y)*h>=marker.Height+marker.Gap-.02,"Toggle caused overlap");
            }
            var solo=new System.Collections.Generic.Dictionary<BoardPlayer,Spot>{{home[0],new(.5f,.5f)}};
            var normal=BoardFixture.Captions(solo,w,h,true,true,out var single)[home[0]];
            Check(normal.X==.5f&&Math.Abs((normal.Y-.5f)*h-single.Offset)<.001,"Role not centred at the FM point");
            var random=new Random(777);
            for(int trial=0;trial<50;trial++)
            {
                var anchors=home.Concat(away).ToDictionary(p=>p,p=>new Spot(random.NextSingle(),random.NextSingle()));
                anchors[home[0]]=new(0,0);anchors[away[0]]=new(1,1);
                var labels=BoardFixture.Captions(anchors,w,h,true,true,out var marker);
                Check(labels.Count==22,"Missing compact player labels");
                foreach(var (p,a) in labels)
                {
                    float hw=marker.Width/2;
                    Check(Math.Min(a.X,1-a.X)*w>=hw&&Math.Min(a.Y,1-a.Y)*h>=marker.Height/2,"Marker outside pitch");
                    foreach(var (q,b) in labels)
                    {
                        if(p==q)continue;
                        Check(Math.Abs(a.X-b.X)*w>=2*hw+marker.Gap-.02||
                            Math.Abs(a.Y-b.Y)*h>=marker.Height+marker.Gap-.02,"Random badge overlap");
                        var point=anchors[q];
                        Check(Math.Abs(a.X-point.X)*w>=hw+5||Math.Abs(a.Y-point.Y)*h>=marker.Height/2+5,"Covered another anchor");
                    }
                }
            }
        }
        foreach(var (w,h) in new[]{(375,248),(426,290)})
        {
            var dense=home.Concat(away).Select((p,i)=>(p,i)).ToDictionary(item=>item.p,
                item=>new Spot(.71f+(item.i%4)*.046f,.21f+(item.i%6)*.102f));
            var board=BoardFixture.Captions(dense,w,h,true,true,out var marker);
            Check(board.Count==22&&marker.Gap>=8,"Final Third lost a marker");
            foreach(var (p,a) in board)
            foreach(var (q,b) in board)
                if(p!=q)Check(Math.Abs(a.X-b.X)*w>=marker.Width+marker.Gap-.02||
                    Math.Abs(a.Y-b.Y)*h>=marker.Height+marker.Gap-.02,"Dense Final Third markers touch");
        }
        var refresh=new PreparationRefresh();
        Check(!refresh.Set(true,1,background:true)&&refresh.Pending&&!refresh.Visible,
            "A background check must block editing immediately without flashing");
        Check(!refresh.Tick(1.49f)&&!refresh.Set(false,1.49f)&&!refresh.Tick(2)&&!refresh.Pending,
            "A fast check triggered a repaint after completion");
        Check(!refresh.Set(true,3,background:true)&&!refresh.Set(true,3.4f,background:true)&&
            refresh.Tick(3.5f)&&refresh.Visible&&!refresh.Tick(4)&&!refresh.Set(true,5,background:true),
            "Repeated checks reset the delay or kept repainting the icon");
        Check(refresh.Set(false,6)&&!refresh.Visible&&!refresh.Pending&&!refresh.Set(false,6),
            "The refresh indicator did not clear exactly once");
        Check(refresh.Set(true,7)&&refresh.Visible&&refresh.Set(false,8),
            "Manual refresh must give immediate feedback");
        Check(!refresh.Set(true,9,background:true)&&refresh.Set(true,9.1f)&&refresh.Visible,
            "A retained lineup or manual refresh must override the background delay");
        Console.WriteLine("PASS refresh indicator timing, immediate edit guard and repaint only on visibility changes");
        foreach(var stage in Enum.GetValues<PreparationStage>())
        foreach(int elapsed in new[]{6,11,15})
        {
            var label=new PreparationProgress(stage,3).Text(elapsed);
            Check(label.Contains(elapsed+"s")&&label.Contains("3 pending")&&!label.Contains("Retry"),"Premature retry");
        }
        Console.WriteLine("PASS eight viewport sizes, 400 mixed layouts, dense Final Third, touchlines, role centres and loading stages");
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
        Check(reset.Count==12&&Math.Abs(reset[home[8]].X-(.025f+.95f*.88f))<.0001f,"Reset missing FM point");
        Check(game.Anchors(false,2,-1,move).Keys.All(away.Contains),"In-possession point leaked to other possession");
        Check(game.Anchors(true,2,2,move).Keys.All(away.Contains),"Missing zone received a position");
        Check(PreparationPlan.Key("test",0,true)=="board test 0 True"&&
            PreparationPlan.Key("test",0,true,2)!=PreparationPlan.Key("test",0,true),"Zone key changed old plans");
        Console.WriteLine("PASS 90 role flags, possession badges, pitch zones, native projections and 128 label layouts");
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
        if(!firstRead.MatchesFixture(firstRead.XI.Keys.Reverse())||firstRead.MatchesFixture(firstRead.XI.Keys.Skip(1).Append(991))||
            firstRead.MatchesFixture(firstRead.XI.Keys.Skip(1).Append(701)))
            throw new Exception("Fixture and tactic membership conflict");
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
        var unlinked=Read();
        var repeat=Read();
        foreach(var frame in new[]{unlinked,repeat})
        {
            frame.Context["NextOppositionTacticIsValid"]=null;
            frame.Context["Tactic"]="Team.Tactic";
            frame.Context["TacticalPositionsCombined"]="11";
            foreach(var rows in frame.Zones.Values)
                for(int i=0;i<rows.Count;i++)
                    rows[i]=rows[i] with{Slot=(rows[i].Slot+1)%11};
        }
        foreach(var frame in new[]{unlinked,repeat})
        {
            frame.Context["NextOppositionInstructionsTeam"]=null;
            if(frame.CheckContext().Length!=2||frame.Issue!=null)
                throw new Exception("Feed rejected a missing opposition link as a tactic failure");
        }
        unlinked.PublishLineup(visual,pitch,repeat,true,false);
        if(visual.Unavailable==null||visual.Comparison!="FM Visualiser · separate tactic")
            throw new Exception("Unlinked points published as verified fixture positions");
        if(visual.Comparison==null||!visual.SlotDifferences.Contains("1 → 2")||
           visual.Players.Any(p=>!p.Visualiser.ContainsKey(target)||p.Slot!=p.Index-700))
            throw new Exception("A stable separate Visualiser must preserve the team's slots");
        var disclosed=new BoardFixture{Home=team,Away=visual};
        var displayPlan=new PreparationPlan();
        team.Unavailable="Home tactic unavailable";
        CheckNotice(disclosed,displayPlan,"Away · FM Visualiser · separate tactic");
        disclosed.Home=visual;
        disclosed.Away=team;
        CheckNotice(disclosed,displayPlan,"Home · FM Visualiser · separate tactic");
        var otherComparison=new BoardTeam{Index=901};
        otherComparison.Players.AddRange(Read().XI.Values);
        unlinked.PublishLineup(otherComparison,pitch,repeat,true,false);
        foreach(var p in otherComparison.Players)p.Id="away-"+p.Index;
        // Separate identities on opposite teams, even when testing the
        // same verified coordinates. Never share the player instances.
        var otherSide=new BoardTeam{Index=901,Comparison=otherComparison.Comparison,Unavailable=otherComparison.Unavailable};
        foreach(var p in otherComparison.Players)
        {
            var separate=new BoardPlayer(p.Index+1000){Id=p.Id,Slot=p.Slot};
            foreach(var (key,value) in p.Visualiser)separate.Visualiser[key]=value;
            otherSide.Players.Add(separate);
        }
        disclosed.Away=otherSide;
        CheckNotice(disclosed,displayPlan,"Both teams · FM Visualiser · separate tactic");
        foreach(var player in visual.Players)displayPlan.Move(player,new(.4f,.5f));
        CheckNotice(disclosed,displayPlan,"Away · FM Visualiser · separate tactic");
        foreach(var player in otherSide.Players)displayPlan.Move(player,new(.6f,.5f));
        if(disclosed.ComparisonNotice(true,2,1,displayPlan)!=null)
            throw new Exception("Manual-only board labelled as a comparison");
        displayPlan.Undo();
        CheckNotice(disclosed,displayPlan,"Away · FM Visualiser · separate tactic");
        displayPlan.ResetShape();
        CheckNotice(disclosed,displayPlan,"Both teams · FM Visualiser · separate tactic");
        otherSide.Players[0].Id="shared";
        visual.Players[0].Id="shared";
        if(disclosed.ComparisonNotice(true,2,1,displayPlan)!=null||disclosed.Anchors(true,2,1,displayPlan).Count!=0)
            throw new Exception("Conflict displayed comparison positions");
        visual.Players[0].Id=null;
        team.Unavailable=null;
        Console.WriteLine("PASS comparison disclosure by visible side, manual override, undo, reset and conflict");
        void CheckNotice(BoardFixture board,PreparationPlan edits,string expectedNotice)
        {
            foreach(bool home in new[]{true,false})
            foreach(int lane in new[]{-1,0,1,2})
            {
                if(board.ComparisonNotice(home,2,lane,edits)!=expectedNotice||
                   board.Anchors(home,2,lane,edits).Count==0)
                    throw new Exception("Visible comparison lost its source disclosure");
            }
        }
        foreach(string missing in new[]{"NextMatchOpponent","Team","Tactic","TacticalPositionsCombined","Mentality","MatchTeamHasPendingChanges"})
        {
            var blocked=Read();var blockedCheck=Read();
            foreach(var f in new[]{blocked,blockedCheck})
            {
                f.Context["NextOppositionTacticIsValid"]=null;
                f.Context["Tactic"]="Team.Tactic";
                f.Context["TacticalPositionsCombined"]="11";
                f.Context[missing]=null;
                f.CheckContext();
            }
            var probe=new BoardTeam();
            probe.Players.AddRange(Read().XI.Values);
            blocked.PublishLineup(probe,pitch,blockedCheck,true,false);
            if(blocked.Issue==null||probe.Comparison!=null||probe.Unavailable==null||probe.Players.Any(p=>p.Visualiser.Count!=0))
                throw new Exception("Incomplete feed accepted "+missing);
        }
        Console.WriteLine("PASS production context classification and separate comparison boundaries");
        foreach(var frame in new[]{unlinked,repeat})
        {
            var rows=frame.Zones[target];
            (rows[0],rows[1])=(rows[0] with{Slot=rows[1].Slot},rows[1] with{Slot=rows[0].Slot});
        }
        unlinked.CompareVisualiser(visual,pitch,repeat);
        if(visual.Comparison==null||visual.Players.Any(p=>p.Visualiser.ContainsKey(target)||
            p.Visualiser.Keys.Count(z=>z.Zone>=0)!=17))
            throw new Exception("Inconsistent slot mapping leaked or removed valid zones");
        foreach(var frame in new[]{unlinked,repeat})
        {
            var rows=frame.Zones[target];
            (rows[0],rows[1])=(rows[0] with{Slot=rows[1].Slot},rows[1] with{Slot=rows[0].Slot});
        }
        Console.WriteLine("PASS fixture membership and stable player-slot mapping across all grids");
        repeat.Zones[target][0]=repeat.Zones[target][0] with{X=15};
        visual.Unavailable=unlinked.Publish(visual,pitch,repeat);
        unlinked.CompareVisualiser(visual,pitch,repeat);
        if(visual.Comparison==null||visual.Players.Any(p=>p.Visualiser.ContainsKey(target)||
            p.Visualiser.Keys.Count(z=>z.Zone>=0)!=17))
            throw new Exception("Changed zone accepted or unaffected zone discarded");
        var named=Read();
        var confirmed=Read();
        foreach(int slot in new[]{0,5,10})
        {
            visual.Players[slot].Name="Lineup "+(slot+1);
            int other=900+slot;
            named.People[other]=new BoardPlayer(other){Name="Visualiser "+(slot+1)};
            foreach(var frame in new[]{named,confirmed})
            foreach(var rows in frame.Zones.Values)
            {
                int i=rows.FindIndex(r=>r.Slot==slot);
                rows[i]=rows[i] with{Index=other};
            }
        }
        visual.Unavailable=named.Publish(visual,pitch,confirmed);
        named.CompareVisualiser(visual,pitch,confirmed);
        foreach(int slot in new[]{1,6,11})
            if(!visual.SlotDifferences.Contains($"Slot {slot} · Lineup {slot} → Visualiser {slot}"))
                throw new Exception("Missing name in slot comparison");
        if(visual.Comparison!=null||visual.Players.Any(p=>p.Visualiser.Count!=0))
            throw new Exception("Naming a mismatch authorised unverified coordinates");
        // Leicester: the Visualiser supplies a separate XI with different
        // players and roles. Only that XI may use the repeated grid.
        foreach(var frame in new[]{named,confirmed})
        {
            frame.Context["Tactic"]="Team.Tactic";
            frame.Context["TacticalPositionsCombined"]="11";
            foreach(var (zone,rows) in frame.Zones)
            {
                if(!zone.Attack)continue;
                int defender=rows.FindIndex(r=>r.Slot==2);
                rows[defender]=rows[defender] with{Role="CB"};
            }
        }
        var separateXI=named.VisualiserLineup(team);
        named.PublishLineup(separateXI,pitch,confirmed,true,false);
        if(separateXI.Comparison==null||separateXI.Players[0].Index!=900||
           separateXI.Players[2].Badge(true)!="CB"||
           separateXI.Players.Any(p=>Projection.Requests().Any(z=>!p.Visualiser.ContainsKey(z))))
            throw new Exception("The separate Visualiser XI lost its own verified positions");
        named.PublishLineup(visual,pitch,confirmed,true,false);
        if(visual.Comparison!=null||visual.Players.Any(p=>p.Visualiser.Count!=0))
            throw new Exception("A separate XI supplied positions to a different lineup");
        var sample=confirmed.Zones[target];
        sample[0]=sample[0] with{X=sample[0].X+1};
        named.PublishLineup(separateXI,pitch,confirmed,true,false);
        if(separateXI.Comparison==null||separateXI.Players.Any(p=>p.Visualiser.ContainsKey(target)||
            p.Visualiser.Keys.Count(z=>z.Zone>=0)!=17))
            throw new Exception("A changed Visualiser grid affected other zones or retained stale positions");
        var view=new BoardFixture{ManagerTeam=1,Date="2032-05-02",Home=separateXI,View=OpponentView.Visualiser};
        view.Away.Index=1;
        var positions=view.Anchors(false,2,1,new());
        if(positions.Count!=11||positions[separateXI.Players[0]]!=BoardFixture.FormationPoint("GK",true)||
           !view.FormationNotice(false,2,1,new()).Contains("FM slots")||view.ComparisonNotice(false,2,1,new())!=null||
           view.FormationNotice(false,2,0,new())!=null||view.Anchors(false,2,0,new()).Count!=11)
            throw new Exception("Bad grid did not fall back to a labelled formation");
        sample[0]=named.Zones[target][0];
        Console.WriteLine("PASS separate Visualiser XI, direct positions and changed grid rejection");
        named.People.Remove(900);
        visual.Players[0].Slot=null;
        named.CompareVisualiser(visual,pitch,confirmed);
        if(!visual.SlotDifferences.Contains("Name unavailable · Slot 1 · GK"))
            throw new Exception("Report position or missing name mishandled");
        visual.Players[0].Slot=0;
        Console.WriteLine("PASS named slot differences and unavailable identities");
        // The report has no selection indices. The same players occupy ST
        // in possession and ST-L out of possession in the Newcastle preview.
        var predicted=new BoardTeam();
        predicted.Players.AddRange(Read().XI.Values);
        foreach(var player in predicted.Players)player.Slot=null;
        predicted.Players[10].Name="Yamoussa Fofana";
        named.People[910].Name="Dušan Vlahović";
        predicted.Unavailable=named.Publish(predicted,pitch,confirmed);
        named.CompareVisualiser(predicted,pitch,confirmed);
        var forward=predicted.Differences.Single(d=>d.Change.Contains("Slot 11"));
        if(forward!=("Visualiser only","Dušan Vlahović · Slot 11 · ST / ST-L")||
           !predicted.Differences.Contains(("Lineup only","Yamoussa Fofana"))||
           predicted.Comparison!=null||predicted.Players.Any(p=>p.Visualiser.Count!=0))
            throw new Exception("Repeated striker change or unverified positions");
        // Keep different players separate even when their names match.
        foreach(var frame in new[]{named,confirmed})
        foreach(var zone in frame.Zones.Where(z=>!z.Key.Attack))
        {
            var rows=zone.Value;
            int i=rows.FindIndex(r=>r.Slot==10);
            rows[i]=rows[i] with{Index=911};
        }
        named.People[911]=new BoardPlayer(911){Name="Dušan Vlahović"};
        named.CompareVisualiser(predicted,pitch,confirmed);
        if(predicted.Differences.Count(d=>d.Change.Contains("Slot 11"))!=2)
            throw new Exception("Two different Visualiser players merged");
        Console.WriteLine("PASS slot 11 ST / ST-L grouping by player identity");
        // Slavia's report has no selection numbers. The two report positions
        // belong to different players, both of whom also appear in the Visualiser.
        var slavia=new BoardTeam();
        slavia.Players.AddRange(Read().XI.Values);
        foreach(var p in slavia.Players)p.Slot=null;
        slavia.Players[5].Name="Timothy Ouma";
        slavia.Players[6].Name="Filip Kubala";
        slavia.Players[6].Defend="MC";slavia.Players[6].DefendSide=1;
        var projected=Read();
        var repeated=Read();
        projected.People[900]=new BoardPlayer(900){Name="Zidane Iqbal"};
        foreach(var frame in new[]{projected,repeated})
        foreach(var (zone,rows) in frame.Zones)
        {
            int a=rows.FindIndex(r=>r.Slot==5),b=rows.FindIndex(r=>r.Slot==6),c=rows.FindIndex(r=>r.Slot==7);
            rows[a]=rows[a] with{Index=900,Mask=zone.Attack?"2097280":"2098176"};
            rows[b]=rows[b] with{Index=705,Mask=zone.Attack?"1048704":"1049600"};
            rows[c]=rows[c] with{Index=706};
        }
        slavia.Unavailable=projected.Publish(slavia,pitch,repeated);
        projected.CompareVisualiser(slavia,pitch,repeated);
        if(slavia.Differences.Single(d=>d.Change.Contains("Iqbal"))!=("Visualiser only","Zidane Iqbal · Slot 6 · DM-R / MC-R")||
           slavia.Differences.Any(d=>d.Label=="Lineup only"&&d.Change is "Timothy Ouma" or "Filip Kubala")||
           slavia.Players.Any(p=>p.Visualiser.Count!=0))
            throw new Exception("Slavia report inferred a replacement from a position. "+slavia.SlotDifferences);
        Console.WriteLine("PASS separate Slavia XIs without inferred replacements");
        var slaviaFixture=new BoardFixture{Career="Hull",Date="2032-03-18",ManagerTeam=1,View=OpponentView.Report};
        slaviaFixture.Home.Index=1;
        slaviaFixture.Away=slavia;
        slavia.Index=474;
        var newcastle=new BoardFixture{Career="Hull",Date="2032-03-21",ManagerTeam=1,View=OpponentView.Report};
        newcastle.Home.Index=1;
        newcastle.Away=predicted;
        predicted.Index=2;
        var beforeMatch=new PreparationPlan();
        beforeMatch.Move(slavia.Players[5],new(.3f,.4f));
        beforeMatch.Add(new("Pass",1,new(.1f,.2f),new(.6f,.5f)));
        var savedPlans=new System.Collections.Generic.Dictionary<string,PreparationPlan>{
            [PreparationPlan.Key(slaviaFixture.PlanKey,0,true)]=beforeMatch};
        if(savedPlans.ContainsKey(PreparationPlan.Key(newcastle.PlanKey,0,true))||
           newcastle.Opponent.Players.Count!=11||newcastle.Opponent.Comparison!=null||
           !newcastle.Opponent.Differences.Any(d=>d.Change.Contains("Slot 11 · ST")))
            throw new Exception("Slavia edits or identity leaked into Newcastle");
        Console.WriteLine("PASS 18 March Slavia to 21 March Newcastle isolated preview");
        var fallback=new BoardFixture{Home=visual,Away=team,ManagerTeam=1,Date="2032-05-02"};
        visual.Index=1;
        team.Unavailable="Different XI";
        var plan=new PreparationPlan();
        foreach(bool home in new[]{true,false})
        foreach(int phase in new[]{0,1,2})
            if(fallback.Anchors(home,phase,-1,plan).Count!=11||team.Players.Any(p=>p.Visualiser.Count>0))
                throw new Exception("Formation slots counted as FM phase positions");
        plan.Move(visual.Players[0],new(.3f,.7f));
        var manual=fallback.Anchors(true,0,-1,plan);
        if(manual.Count!=12||manual[visual.Players[0]]!=new Spot(.3f,.7f))throw new Exception("Manual placement lost");
        plan.Undo();
        if(fallback.Anchors(true,0,-1,plan).Count!=11)throw new Exception("Undo lost the formation");
        Console.WriteLine("PASS formation fallback, manual placement and undo");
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
        board.Edits.Move(actor,new(.8f,.2f));
        board.Edits.Add(line);
        board.Quarantine();
        if(board.Verified||board.Edits!=null||board.Positions().Count!=0)
            throw new Exception("Unverified pause exposed actionable edits");
        if(!board.Reverify(repeated)||!board.Edits.CanUndo||board.Edits.Drawings.Single()!=line||
            board.Positions()[actor]!=new Spot(.8f,.2f))
            throw new Exception("Exact recheck lost quarantined edits or undo");
        if(LivePitch.NeedsSample(false,false)||!LivePitch.NeedsSample(false,true)||!LivePitch.NeedsSample(true,false))
            throw new Exception("Preview sampled without retaining a pause or skipped active verification");
        foreach(var changedFrame in new[]{paused with{Paused=false},paused with{Ball=new(0,0)},paused with{Slice=487}})
        {
            var quarantine=PausedPitch.Capture(paused,repeated,null);
            quarantine.Quarantine();
            if(quarantine.Reverify(changedFrame)||quarantine.Edits!=null)throw new Exception("Different frame reopened quarantine");
        }
        Console.WriteLine("PASS pause quarantine, exact recovery and preview sampling gate");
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
        var revised=new BoardFixture{View=OpponentView.Match,Date=fixture.Date,ManagerTeam=1,Revision="new roles"};
        var revisedPoints=new System.Collections.Generic.Dictionary<BoardPlayer,Spot>();
        foreach(var (old,team) in new[]{(fixture.Home,revised.Home),(fixture.Away,revised.Away)})
        {
            team.Index=old.Index;team.OnPitch=true;team.RedCards=old.RedCards;
            foreach(var p in old.Players)
            {
                var next=new BoardPlayer(p.Index){Id=p.Id,Attack="DM"};
                team.Players.Add(next);
                revisedPoints[next]=paused.Points[p];
            }
        }
        var reread=paused with{Points=revisedPoints};
        var last=paused.ForDisplay(fixture,revised);
        if(last==null||last.Clock!=paused.Clock||last.Points[revised.Away.Players[3]]!=paused.Points[actor]||
           paused.ForDisplay(fixture,new BoardFixture())!=null||PausedPitch.Capture(last,null,null)!=null)
            throw new Exception("Last frame retained an incorrect player, fixture or edit permission");
        var recovery=PausedPitch.Capture(paused,repeated,null);
        recovery.Edits.Add(line);
        var missingFixture=new BoardFixture{View=OpponentView.Match,Issue="Incomplete roster"};
        if(recovery.Refresh(fixture,missingFixture,null)||!recovery.AwaitingFixture||recovery.Edits!=null||
           recovery.Positions().Count!=0||!recovery.Reverify(repeated)||recovery.Verified||
           PausedPitch.Capture(paused,repeated,recovery)!=null)
            throw new Exception("Incomplete fixture unlocked edits on the cached engine frame");
        if(!recovery.Refresh(fixture,revised,reread)||!recovery.Verified||recovery.AwaitingFixture||
           recovery.Edits.Drawings.Single()!=line||!recovery.Edits.CanUndo)
            throw new Exception("Verified replacement fixture lost paused drawing or undo");
        foreach(bool narrow in new[]{false,true})
        foreach(var (fixturePending,reason) in new[]{
            (false,"Checking FM lineups"),(true,"Incomplete roster"),(true,"FM lineup check timed out.")})
        {
            var retained=PausedPitch.Capture(paused,repeated,null);
            retained.Edits.Add(line);
            LivePitch visible=paused;
            string hint=LivePitch.FrameHint(narrow,visible,true,true);
            int updates=0;
            void DisplayQuarantine(LivePitch frame,string status)
            {
                updates++;
                if(retained.Verified||retained.Edits!=null||retained.AwaitingFixture!=fixturePending||
                    frame!=null||status!=reason)
                    throw new Exception("Quarantine published a stale frame or lost its reason");
                visible=frame;
                hint=LivePitch.FrameHint(narrow,frame,false,true);
            }
            retained.Quarantine(fixturePending,DisplayQuarantine,reason);
            if(updates!=1||visible!=null||!hint.Contains("Checking")||hint.Contains("move players")||
                !retained.Frame.SamePause(paused)||retained.Positions().Count!=0)
                throw new Exception("Quarantine left the old Live display or discarded its pause");
            if(!retained.Reverify(repeated)||retained.Verified==fixturePending)
                throw new Exception("Cached frame bypassed fixture verification or blocked roster recovery");
            if(fixturePending&&!retained.Refresh(fixture,revised,reread))
                throw new Exception("Verified fixture did not recover the quarantined frame");
            if(!retained.Verified||retained.AwaitingFixture||!retained.Edits.CanUndo||
                retained.Edits.Drawings.Single()!=line||retained.Positions().Count!=22||
                !LivePitch.FrameHint(narrow,retained.Frame,true,true).Contains("move players"))
                throw new Exception("Recovery lost guidance, positions, edits or undo");
        }
        Console.WriteLine("PASS Live quarantine clears roster and fixture displays immediately in both layouts and recovers only after verification");
        foreach(bool narrow in new[]{false,true})
        {
            var retained=PausedPitch.Capture(paused,repeated,null);
            retained.Edits.Add(line);
            LivePitch cachedSample=null,visible=paused;
            string status=null,hint=null;
            int updates=0;
            void DisplaySample(LivePitch frame,string reason)
            {
                updates++;
                visible=frame;
                status=reason;
                hint=LivePitch.FrameHint(narrow,frame,retained.Verified,true);
            }
            retained.Quarantine(true,DisplaySample,missingFixture.Issue);
            string warning=hint;
            for(int sample=0;sample<2;sample++)
            {
                if(!retained.Reverify(repeated)||retained.Verified||!retained.AwaitingFixture)
                    throw new Exception("Matching engine read bypassed fixture recovery");
                LivePitch.ApplySample(retained,repeated,"Engine sample",ref cachedSample,DisplaySample);
                if(cachedSample!=null||visible!=null||updates!=1||status!=missingFixture.Issue||
                    hint!=warning||!hint.Contains("Checking")||retained.Edits!=null)
                    throw new Exception("A matching sample replaced the quarantine display");
            }
            if(!retained.Refresh(fixture,revised,reread)||!retained.Reverify(reread)||!retained.Verified)
                throw new Exception("Verified fixture did not restore the retained pause");
            LivePitch.ApplySample(retained,reread,"Verified",ref cachedSample,DisplaySample);
            if(cachedSample!=reread||visible!=reread||updates!=2||status!="Verified"||
                !hint.Contains("move players")||visible.Points.Count!=22||visible.Ball!=paused.Ball||
                retained.Edits.Drawings.Single()!=line||!retained.Edits.CanUndo)
                throw new Exception("Verified Live sample failed to restore pitch, guidance or undo");
            retained.Edits.Undo();
            if(retained.Edits.Drawings.Count!=0||retained.Edits.CanUndo)
                throw new Exception("Recovered drawing could not be undone");
            retained.Quarantine();
            if(!retained.Reverify(reread)||!retained.Verified)
                throw new Exception("Roster-only quarantine required a fixture refresh");
            LivePitch.ApplySample(retained,reread,"Roster verified",ref cachedSample,DisplaySample);
            if(updates!=3||cachedSample!=reread||status!="Roster verified")
                throw new Exception("Roster-only recovery suppressed a verified sample");
        }
        Console.WriteLine("PASS Live samples preserve the fixture warning until verified recovery, including undo and roster-only recovery");
        foreach(bool initialNarrow in new[]{false,true})
        {
            var pending=PausedPitch.Capture(paused,repeated,null);
            pending.Edits.Add(line);
            var compact=BoardLayout.For(1024,640);
            var desktop=BoardLayout.For(1600,900);
            var layout=initialNarrow?compact:desktop;
            LivePitch cached=null,visible=null;
            string message=null,footer=null;
            int calls=0;
            void DisplayRebuild(LivePitch frame,string reason)
            {
                calls++;
                visible=frame;
                message=reason;
                footer=LivePitch.FrameHint(layout.Narrow,frame,pending.Verified,true);
            }
            void Rebuild(BoardLayout size,string trigger,string expected)
            {
                layout=size;
                cached=null;
                visible=null;
                message="Checking live frame…";
                footer="Checking playback status…";
                int prior=calls;
                pending.RestoreWarning(DisplayRebuild);
                if(calls!=prior+1||visible!=null||message!=expected||
                    footer!=LivePitch.FrameHint(size.Narrow,null,false,true))
                    throw new Exception("Live warning or layout guidance lost after "+trigger);
                if(!pending.Reverify(repeated)||pending.Verified||!pending.AwaitingFixture)
                    throw new Exception("Rebuild unlocked a pending fixture");
                LivePitch.ApplySample(pending,repeated,"Engine sample",ref cached,DisplayRebuild);
                if(calls!=prior+1||cached!=null||visible!=null||message!=expected||pending.Edits!=null)
                    throw new Exception("Pending sample replaced the rebuilt warning");
            }
            pending.Quarantine(true,DisplayRebuild,missingFixture.Issue);
            Rebuild(layout,"Names",missingFixture.Issue);
            Rebuild(layout,"Roles",missingFixture.Issue);
            Rebuild(initialNarrow?desktop:compact,"resize",missingFixture.Issue);
            pending.Quarantine(false,DisplayRebuild,"Checking FM lineups");
            Rebuild(layout,"roster retry",missingFixture.Issue);
            pending.Quarantine(true,DisplayRebuild,"FM lineup check timed out.");
            Rebuild(initialNarrow?compact:desktop,"return resize","FM lineup check timed out.");
            if(!pending.Refresh(fixture,revised,reread)||!pending.Reverify(reread))
                throw new Exception("Fixture recovery failed after rebuild");
            int beforeRecovery=calls;
            pending.RestoreWarning(DisplayRebuild);
            if(calls!=beforeRecovery)throw new Exception("Verified fixture replayed the old warning");
            LivePitch.ApplySample(pending,reread,"Verified",ref cached,DisplayRebuild);
            if(calls!=beforeRecovery+1||cached!=reread||visible!=reread||message!="Verified"||
                !footer.Contains("move players")||!pending.Edits.CanUndo||pending.Edits.Drawings.Single()!=line)
                throw new Exception("Rebuild lost verified display or drawing history");
            pending.Quarantine(false,DisplayRebuild,"Checking ball position");
            pending.RestoreWarning(DisplayRebuild);
            if(message!="Checking ball position"||visible!=null||!pending.Reverify(reread))
                throw new Exception("Roster warning did not replace the old fixture warning");
            int afterRoster=calls;
            pending.RestoreWarning(DisplayRebuild);
            if(calls!=afterRoster)throw new Exception("Verified roster replayed the warning");

            // Model Show's two early returns: invalid structure, then a valid
            // fixture whose engine roster replies have yet to arrive.
            if(missingFixture.Valid||!revised.Valid||!revised.Live||revised.Key!=fixture.Key)
                throw new Exception("Warning precedence requires a valid replacement for the same match");
            pending=PausedPitch.Capture(paused,repeated,null);
            pending.Edits.Add(line);
            pending.Quarantine(true,DisplayRebuild,missingFixture.Issue);
            if(message!=missingFixture.Issue||visible!=null||pending.Verified||pending.Edits!=null)
                throw new Exception("Invalid fixture did not quarantine Live");
            const string checking="Checking FM lineups";
            pending.Quarantine(true,DisplayRebuild,checking);
            if(message!=checking||visible!=null||pending.Verified||pending.Edits!=null||
                pending.Positions().Count!=0||!pending.AwaitingFixture||footer.Contains("move players"))
                throw new Exception("Pending roster did not replace the resolved structural warning");
            Rebuild(layout,"pending roster",checking);
            Rebuild(initialNarrow?desktop:compact,"pending roster resize",checking);
            if(!pending.Refresh(fixture,revised,reread)||!pending.Verified||pending.AwaitingFixture)
                throw new Exception("Verified refresh failed after pending roster");
            int verifiedCalls=calls;
            pending.RestoreWarning(DisplayRebuild);
            if(calls!=verifiedCalls)throw new Exception("Refresh retained a resolved warning");
            LivePitch.ApplySample(pending,reread,"Verified",ref cached,DisplayRebuild);
            if(calls!=verifiedCalls+1||message!="Verified"||visible!=reread||cached!=reread||
                !footer.Contains("move players")||pending.Edits.Drawings.Single()!=line||!pending.Edits.CanUndo)
                throw new Exception("Verified refresh lost the pitch, edit guidance or undo");
        }
        Console.WriteLine("PASS Live rebuilds retain the current warning across Names, Roles and layout changes until verified recovery");
        Console.WriteLine("PASS Valid fixture with pending roster replaces the structural warning until verified refresh");
        var gesture=new BoardGesture();
        var held=PausedPitch.Capture(paused,repeated,null);
        if(!gesture.Begin())throw new Exception("Drag could not start");
        held.Quarantine();
        if(!held.Reverify(repeated)||!gesture.Pressed||!gesture.InProgress)
            throw new Exception("Roster renewal cancelled the active drag");
        held.Quarantine();
        gesture.Release(()=>held.Edits.Add(line),held.Verified,canDefer:true);
        if(gesture.Pressed||!gesture.InProgress||gesture.Begin()||held.Edits!=null)
            throw new Exception("Release applied before verification");
        if(!held.Refresh(fixture,revised,reread,false)||!held.Frame.SamePause(paused))
            throw new Exception("Background revision replaced a busy pitch");
        gesture.Resume();
        gesture.Resume();
        if(gesture.InProgress||held.Edits.Drawings.Single()!=line||!held.Edits.CanUndo)
            throw new Exception("Deferred completion lost or duplicated");
        gesture.Begin();
        gesture.Release(()=>held.Edits.Add(line),false,canDefer:true);
        gesture.Cancel();
        gesture.Resume();
        if(held.Edits.Drawings.Count!=1||gesture.InProgress)throw new Exception("Cancelled release committed");
        int cancels=0;
        void CancelReader()=>cancels++;
        LivePitch.ReleaseIfIdle(true,false,CancelReader);
        LivePitch.ReleaseIfIdle(false,true,CancelReader);
        if(cancels!=0)throw new Exception("Active reader cancelled");
        LivePitch.ReleaseIfIdle(false,false,CancelReader);
        if(cancels!=1)throw new Exception("Preview retained watches after losing the pause");
        Console.WriteLine("PASS incomplete fixture quarantine, delayed drag release, cancellation and Preview cleanup");
        var previewPlan=new PreparationPlan();
        var previewGesture=new BoardGesture();
        var previewOrigin=new Spot(.3f,.7f);
        var previewDestination=new BoardDrag(200,200).Destination(previewOrigin,300,250,1000,500);
        LivePitch shown=paused;
        string displayReason=null;
        int displayCalls=0,editorExits=0;
        void LeaveEditor(){editorExits++;previewGesture.Cancel();}
        void Display(LivePitch next,string status){displayCalls++;shown=next;displayReason=status;}
        void Expire(BoardMode mode,string reason)=>LivePitch.ExpirePause(mode,CancelReader,LeaveEditor,Display,reason);
        if(!previewGesture.Begin())throw new Exception("Preview drag did not begin");
        Expire(BoardMode.Preview,"Resumed");
        if(!previewGesture.Pressed||cancels!=2||editorExits!=0||displayCalls!=0)
            throw new Exception("Pause expiry cancelled a Preview drag or changed the display");
        previewGesture.Release(()=>previewPlan.Move(actor,previewDestination),true,false);
        if(previewGesture.InProgress||previewPlan.Moves[actor.Id]!=previewDestination||!previewGesture.Begin())
            throw new Exception("Preview could not complete drag or accept the next press");
        Expire(BoardMode.Preview,"Pending substitution");
        previewGesture.Release(()=>previewPlan.Add(line),true,false);
        if(previewPlan.Drawings.Single()!=line||cancels!=3||!previewGesture.Begin())
            throw new Exception("Preview drawing lost or locked after expiry");
        Expire(BoardMode.Preview,"Changed slice");
        previewGesture.Cancel();
        previewGesture.Release(()=>previewPlan.Add(line),true,false);
        if(previewPlan.Drawings.Count!=1||!previewGesture.Begin())
            throw new Exception("Capture loss did not cancel or recover after pause expiry");
        previewGesture.Release(()=>previewPlan.Add(line),false,canDefer:true);
        Expire(BoardMode.Board,"Resumed");
        previewGesture.Resume();
        if(editorExits!=1||previewGesture.InProgress||previewPlan.Drawings.Count!=1)
            throw new Exception("Editable pause committed a deferred release after expiry");
        foreach(string reason in new[]{"Replay","Pending substitution","New slice"})
        {
            shown=paused;
            int before=displayCalls;
            Expire(BoardMode.Live,reason);
            if(shown!=null||displayReason!=reason||displayCalls!=before+1||editorExits!=1||cancels!=4)
                throw new Exception("Live retained a stale frame after "+reason);
        }
        Console.WriteLine("PASS Preview gestures survive pause expiry and Live clears immediately");
        foreach(bool narrow in new[]{false,true})
        {
            string instruction=LivePitch.FrameHint(narrow,paused,true,true);
            if(!instruction.Contains(narrow?"Select Board":"Select Tactics board"))
                throw new Exception("Verified frame lost its edit instruction");
            foreach(bool? playing in new bool?[]{true,false,null})
            {
                string hint=instruction;
                LivePitch.ExpirePause(BoardMode.Live,CancelReader,LeaveEditor,
                    (frame,status)=>hint=LivePitch.FrameHint(narrow,frame,false,playing),"Frame expired");
                if(hint.Contains("move players")||!hint.Contains(playing switch{
                    true=>"Paused",false=>"Match running",_=>"Checking playback"}))
                    throw new Exception("Stale edit instruction after Live expiry: "+hint);
            }
        }
        Console.WriteLine("PASS Live expiry replaces edit guidance in both layouts before the next sample");
        foreach(bool captureFirst in new[]{true,false})
        {
            var drag=new BoardGesture();
            Spot position=previewOrigin;
            int commits=0,rollbacks=0;
            void Commit()=>commits++;
            if(!drag.Begin(()=>{position=previewOrigin;rollbacks++;}))
                throw new Exception("Preview press rejected");
            position=previewDestination;
            if(captureFirst)drag.Cancel();
            drag.Release(Commit,editable:false,canDefer:false);
            if(drag.InProgress||rollbacks!=1||position!=previewOrigin||commits!=0)
                throw new Exception("Dialog left a Preview gesture pending or committed it");
            drag.Cancel();
            drag.Resume();
            if(!drag.Begin())throw new Exception("Preview stayed locked after dialog");
            drag.Release(Commit,true,false);
            drag.Resume();
            if(commits!=1||rollbacks!=1||drag.InProgress)
                throw new Exception("Dialog recovery lost or duplicated the next gesture");
        }
        Console.WriteLine("PASS Dialog before Preview release or capture loss rolls back once and permits the next drag");
        var refreshed=PausedPitch.Capture(paused,repeated,null);
        refreshed.Edits.Move(actor,new(.8f,.2f));
        refreshed.Edits.Add(line);
        if(!refreshed.Refresh(fixture,revised,reread)||refreshed.Positions()[revised.Away.Players[3]]!=new Spot(.8f,.2f)||
            refreshed.Edits.Drawings.Single()!=line||!refreshed.Edits.CanUndo)
            throw new Exception("Same paused frame lost edits on background revision");
        refreshed.Edits.Undo();
        if(refreshed.Edits.Drawings.Count!=0||!refreshed.Edits.CanUndo)throw new Exception("Refresh broke undo");
        foreach(var stale in new[]{null,reread with{Paused=false},reread with{Slice=487},reread with{HomeRight=false},
            reread with{Ball=new(0,0)},reread with{Match="other"}})
            if(refreshed.Refresh(revised,revised,stale))throw new Exception("Reused edits on a different frame");
        var changed=reread with{Points=new(revisedPoints)};
        changed.Points[revised.Away.Players[3]]=new(0,0);
        if(refreshed.Refresh(revised,revised,changed))throw new Exception("Changed engine point accepted");
        revised.Away.Players[3].Id="different";
        if(paused.ForDisplay(fixture,revised)!=null)throw new Exception("A previous frame survived a player change");
        if(PausedPitch.Capture(paused,repeated,null).Refresh(fixture,revised,reread))
            throw new Exception("Changed identity accepted");
        revised.Away.Players[3].Id=actor.Id;
        revised.Away.RedCards=1;
        if(PausedPitch.Capture(paused,repeated,null).Refresh(fixture,revised,reread))
            throw new Exception("Changed cards accepted");
        if(!LivePitch.RecheckRoster(true,false,false,.01f)||!LivePitch.RecheckRoster(true,true,false,1f)||
           LivePitch.RecheckRoster(true,true,false,.9f)||LivePitch.RecheckRoster(false,false,false,5f)||
           LivePitch.RecheckRoster(true,true,true,.1f)||!LivePitch.RecheckRoster(true,true,true,.36f))
            throw new Exception("Roster verification timing");
        Console.WriteLine("PASS paused revision rebind, stale frame rejection and roster refresh timing");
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
