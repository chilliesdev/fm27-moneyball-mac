using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage
{
    internal sealed partial class PreparationBoard
    {
        private bool _tactical;
        private void Select(BoardPlayer player,bool home)
        {
            _tactical=false;_selected=player;_rosterHome=home;_collapsed=false;_tool="Move";Render();
        }
        private void Unplaced(VisualElement field,VisualElement pitch)
        {
            var anchors=_fixture.Anchors(_home,_phase,_zone,Plan);
            var pending=new[]{_fixture.Home,_fixture.Away}.SelectMany(t=>t.Players)
                .Where(p=>!anchors.ContainsKey(p)).ToArray();
            if(pending.Length==0)return;
            var row=Row(field,0,true);
            row.style.paddingTop=4;
            var label=Copy(row,"Unplaced",13,Amber,74,true);
            label.tooltip="FM has no verified position. Drag a name onto the pitch to place it manually.";
            foreach(var p in pending)
            {
                bool home=_fixture.Home.Players.Contains(p);
                var button=Control(row,(p.Number??"—")+"  "+p.Caption,()=>Select(p,home),p==_selected,
                    tip:p.Assignment(home==_home)+" · Drag onto pitch");
                button.style.fontSize=12;Pad(button,5);
                button.style.borderLeftWidth=4;button.style.borderLeftColor=new StyleColor(home?Blue:Red);
                button.style.maxWidth=139;
                // A click opens details. Only a drag from this chip may create a placement.
                BoardDrag? start=null;
                button.RegisterCallback((EventCallback<PointerDownEvent>)(e=>{
                    if(e.button==0)start=new BoardDrag(e.position.x,e.position.y);
                }),TrickleDown.TrickleDown);
                button.RegisterCallback((EventCallback<PointerUpEvent>)(e=>{
                    var drag=start;start=null;
                    Vector2 point=e.position;
                    var box=pitch.worldBound;
                    if(e.button!=0||drag==null||!drag.Value.Started(point.x,point.y)||!box.Contains(point))return;
                    Plan.Move(p.Key,new((point.x-box.x)/box.width,(point.y-box.y)/box.height));
                    Changed();Select(p,home);
                }),TrickleDown.TrickleDown);
            }
        }
        private void ProfileCard()
        {
            _side.style.display=_collapsed?DisplayStyle.None:DisplayStyle.Flex;
            if(_left!=null)_left.style.display=_side.style.display;
            if(_layout.Split)Lineup(_leftProfile,true);
            Lineup(_profile,!_layout.Split&&_rosterHome);
        }
        private void Lineup(VisualElement host,bool home)
        {
            host.Clear();
            ((ScrollView)host).scrollOffset=Vector2.zero;
            var placed=_engine?null:_fixture.Anchors(_home,_phase,_zone,Plan);
            var team=home?_fixture.Home:_fixture.Away;
            bool attack=Attack(home);
            if(!_layout.Split)
            {
                var tabs=Strip(Row(host,35));
                Grow(tabs);
                foreach(var side in new[]{_fixture.Home,_fixture.Away})
                {
                    var tab=Control(tabs,side.Name,()=>{_selected=null;_rosterHome=side==_fixture.Home;Render();},team==side,segment:true);
                    Grow(tab);tab.style.fontSize=13;Pad(tab,3);
                }
            }
            {
                var box=new VisualElement();
                Pad(box,9,6);Edge(box);Fill(box,attack?new(.06f,.235f,.24f):new(.09f,.16f,.205f));
                box.style.flexShrink=0;host.Add(box);
                var top=Row(box,24);
                var block=new VisualElement();
                block.style.width=5;block.style.height=17;Border(block,0,Clear,2);
                Fill(block,home?Blue:Red);top.Add(block);
                var club=Copy(top,team.Name,Compact?14:18,Color.white,0,true);
                Font(club,SubtitleFont??_navSample);
                var phase=Copy(top,_engine?(attack?"IP roles":"OOP roles"):Phase(_phase,attack),Compact?12:13,attack?Mint:Color.white,Compact?83:88,true);
                phase.style.marginLeft=phase.style.marginRight=0;
                phase.style.unityTextAlign=TextAnchor.MiddleRight;
                phase.tooltip=attack?"In Possession":"Out of Possession";
                Copy(Row(box,20),team.OnPitch?team.Players.Count+" on field · match roles":
                    team.Source+" · "+team.Players.Count+"/11",13,Subtle);
                if(team.RedCards is >0)Copy(Row(box,20),"Red cards · "+team.RedCards,13,Amber,0,true);
                if(team.StarterSlotsOnly)
                {
                    Copy(Row(box,19),"No defensive match data",12,Amber);
                    if(!attack)Control(box,"Show attacking slots",()=>{
                        _home=home;ChoosePhase();_tool="Move";Render();
                    });
                }
                if(team.PreviousDate!=null)Copy(Row(box,19),team.PreviousDate,13,Subtle);
                if(team.Formation!=null)Copy(Row(box,19),team.Formation,13,Subtle);
                if(_editing)
                {
                    int count=team.Players.Count(p=>Plan.Moves.ContainsKey(p.Key));
                    Copy(Row(box,20),$"Paused frame  ·  {count} moved",13,Mint);
                }
                else if(!_live)
                {
                    int unavailable=team.Players.Count(p=>!placed.ContainsKey(p));
                    int moved=team.Players.Count(p=>Plan.Moves.ContainsKey(p.Key));
                    int projected=team.Players.Count-unavailable-moved;
                    var counts=Row(box,21);
                    Copy(counts,projected+" FM",12,Color.white,62,true);
                    Copy(counts,$"{moved} moved",12,moved>0?Mint:Subtle,66);
                    Copy(counts,$"{unavailable} unplaced",12,unavailable>0?Amber:Subtle);
                    if(team.Unavailable!=null)Wrapped(box,team.Unavailable,Amber);
                    else Copy(Row(box,20),_fixture.Live?"Visualiser · match tactic":
                        team==_fixture.Opponent?"Visualiser · predicted":"Visualiser · next match",13,Mint);
                }
                int unknown=team.Players.Count(p=>p.Role(attack)==null);
                if(team.Players.Any(p=>p.RoleConflict(attack)!=null))
                    Copy(Row(box,20),"Amber role · slot conflict",13,Amber);
                if(unknown>0)Copy(Row(box,20),$"—  Role unavailable for {unknown}",13,Amber);
            }
            var panel=new VisualElement();Pad(panel,8,6);panel.style.flexShrink=0;host.Add(panel);
            if(!_fixture.Live&&team==_fixture.Opponent&&!_prediction.Alternatives.ContainsKey(OpponentView.Report))
                Copy(Row(panel,22),"Opposition report unavailable",13,Amber);
            if(team==_fixture.Opponent&&_fixture.View==OpponentView.Visualiser)
                Copy(Row(panel,22),"Separate FM lineup and roles",13,Mint);
            if(_selected!=null&&team.Players.Contains(_selected)){PlayerDetails(panel,_selected);return;}
            if(team==_fixture.Opponent)
            {
                var sectionRow=Row(panel,35);
                var sections=Strip(sectionRow);Grow(sections);
                Grow(Control(sections,"Lineup",()=>{_tactical=false;ProfileCard();},!_tactical,segment:true));
                Grow(Control(sections,"Tactical data",()=>{_tactical=true;ProfileCard();},_tactical,segment:true));
                if(_tactical){ShowTactics(panel,team.Scout);return;}
            }
            void PlayerRow(BoardPlayer p,bool home,bool unavailable,int index)
            {
                bool active=Attack(home);
                var button=Control(panel,"",()=>Select(p,home),tip:p.Assignment(active));
                var s=button.style;
                s.marginLeft=s.marginRight=0;
                s.height=_layout.Short?26:31;
                s.flexDirection=FlexDirection.Row;s.alignItems=Align.Center;
                Pad(button,3);Border(button,0,Clear,3);
                var normal=index%2==0?Tint:Clear;
                Fill(button,normal);
                button.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>Fill(button,normal)));
                var num=Copy(button,p.Number??"—",12,Color.white,23,true);
                num.style.unityTextAlign=TextAnchor.MiddleCenter;
                num.style.height=19;Fill(num,home?Blue:Red);Border(num,0,Clear,4);
                var name=Copy(button,p.Caption,Compact&&p.Caption.Length>=10?12:13,!_live&&Plan.Moves.ContainsKey(p.Key)?Mint:Color.white);
                name.style.marginLeft=name.style.marginRight=1;
                var pos=Copy(button,(unavailable?"! ":"")+(p.PitchSlot(active)??"—"),12,unavailable?Amber:Subtle,unavailable?49:39);
                pos.style.unityTextAlign=TextAnchor.MiddleRight;
                pos.style.marginLeft=pos.style.marginRight=1;
                var badge=Copy(button,p.RoleLabel(active),12,p.RoleConflict(active)!=null?Amber:Color.white,42,true);
                badge.style.unityTextAlign=TextAnchor.MiddleCenter;
                badge.style.height=20;Fill(badge,BadgeColor(p.Position(active)));Border(badge,0,Clear,4);
            }
            var heading=Row(panel,31);
            var title=Copy(heading,_fixture.Live?"On pitch":"Starting XI",16,Color.white,0,true);Font(title,SubtitleFont??_navSample);
            Copy(heading,"Pos",12,Subtle,36);Copy(heading,"Role",12,Subtle,40);
            int index=0;
            foreach(var player in team.Players)PlayerRow(player,home,!_engine&&!placed.ContainsKey(player),index++);
            if(index==0)Copy(Row(panel,25),"Lineup unavailable",13,Subtle);
            if(!_engine&&team.Players.Any(p=>!placed.ContainsKey(p)))
                Copy(Row(panel,25),"!  Drag an unplaced name onto pitch",12,Amber);
            if(!_engine&&team.Players.Any(p=>p.Number==null))Copy(Row(panel,22),"* Board number only",13,Subtle);
            if(!_fixture.Live)Availability(panel,team.News);
        }
        private static Label Wrapped(VisualElement panel,string text,Color color)
        {
            var label=Copy(panel,text,13,color);
            label.style.flexGrow=0;label.style.flexBasis=StyleKeyword.Auto;
            label.style.whiteSpace=WhiteSpace.Normal;
            label.style.marginTop=label.style.marginBottom=3;
            return label;
        }
        private void ShowTactics(VisualElement panel,TacticalReport data)
        {
            void Heading(string text)
            {
                var row=Row(panel,31);Edge(row);
                var label=Copy(row,text,15,Color.white,0,true);
                Font(label,SubtitleFont??_navSample);
            }
            void Instructions(string title,string[] list)
            {
                Heading(title);
                if(list==null){Wrapped(panel,"Unavailable",Subtle);return;}
                if(list.Length==0)Wrapped(panel,"No instructions listed",Subtle);
                foreach(string item in list)
                {
                    var line=Wrapped(panel,item??"Instruction unavailable",Color.white);
                    Fill(line,Tint);Pad(line,7,5);Border(line,0,Clear,4);
                }
            }
            if(_fixture.Live)Wrapped(panel,"Pre-match report · expected tactics",Amber);
            Heading("Expected formation");
            Wrapped(panel,data.Formation??"Unavailable",Mint);
            if(data.Summary!=null)Wrapped(panel,data.Summary,Subtle);
            Heading("Expected tactical style");
            Wrapped(panel,data.Style??"Unavailable",Mint);
            if(data.Description!=null)Wrapped(panel,data.Description,Subtle);
            Instructions("In Possession",data.InPossession);
            Instructions("Out of Possession",data.OutOfPossession);
        }
        private void Availability(VisualElement panel,TeamNews news)
        {
            var row=Row(panel,36);Edge(row);
            var label=Copy(row,"Absentees & doubts",16,Color.white,0,true);
            Font(label,SubtitleFont??_navSample);
            if(news.Lines==null){Wrapped(panel,"Fixture news unavailable",Subtle);return;}
            if(news.Lines.Length==0)Wrapped(panel,"No absences reported by FM.",Subtle);
            foreach(string text in news.Lines)
            {
                var player=news.Link(text);
                var line=Wrapped(panel,text,Amber);
                if(player==null||_profileAction==null)continue;
                line.pickingMode=PickingMode.Position;
                line.tooltip="Open "+player.Name+"’s profile";
                line.RegisterCallback((EventCallback<ClickEvent>)(_=>_profileAction(player)));
            }
        }
        private void PlayerDetails(VisualElement panel,BoardPlayer p)
        {
            bool home=_fixture.Home.Players.Contains(p);
            bool active=Attack(home);
            var key=new Projection(active,_phase,_zone);
            var top=Row(panel,36);
            Control(top,"Lineups",()=>{_selected=null;Render();},icon:"Back");
            Space(top);
            var open=Control(top,"Open profile",()=>_profileAction(p),true,tip:"Open in FM27. Use Back to return.");
            open.SetEnabled(p.Id!=null&&_profileAction!=null);
            if(_profileAction==null)open.style.display=DisplayStyle.None;
            var heading=Row(panel,37);
            var num=Copy(heading,p.Number??"—",16,Color.white,33,true);
            num.style.unityTextAlign=TextAnchor.MiddleCenter;num.style.height=28;
            Fill(num,home?Blue:Red);Border(num,0,Clear,5);
            var full=Copy(heading,p.Name??"Name unavailable",Compact?14:16,Color.white,0,true);
            full.tooltip=p.Name??"Name unavailable";
            Copy(Row(panel,22),(home?_fixture.Home:_fixture.Away).Name,14,Color.white);
            Copy(Row(panel,20),p.Source,13,Subtle);
            bool moved=Plan.Moves.ContainsKey(p.Key);
            string location=moved?"Manual move":p.Visualiser.ContainsKey(key)?"Live FM Visualiser":"Unavailable";
            if(_live)Copy(Row(panel,23),"Source · Match engine",13,Mint);
            else if(_editing)Copy(Row(panel,23),moved?"Position · Manual move":"Position · Paused frame",13,Mint);
            else if(location=="Unavailable")
                Copy(Row(panel,25),"Drag from Unplaced onto pitch.",13,Amber);
            else Copy(Row(panel,23),"Position · "+location,13,Mint);
            foreach(bool attacking in new[]{active,!active})
            {
                var box=new VisualElement();box.style.flexShrink=0;box.style.marginTop=5;
                Fill(box,attacking==active?SurfaceGreen:Tint);Border(box,0,Clear,5);
                Pad(box,4,3);panel.Add(box);
                Copy(Row(box,19),attacking?"In Possession":"Out of Possession",12,attacking==active?Mint:Subtle);
                var role=Copy(Row(box,23),p.Assignment(attacking),13,Color.white,0,true);
                role.tooltip=p.Assignment(attacking);
                if(p.RoleConflict(attacking) is string menu)
                {
                    Copy(Row(box,20),"FM role conflicts with slot",13,Amber);
                    Copy(Row(box,20),"Menu · "+menu,12,Subtle);
                }
            }
            void Pair(string label,string value)
            {
                var row=Row(panel,24);
                Copy(row,label,13,Subtle,76);
                var v=Copy(row,value??"—",14,Color.white);v.tooltip=value??"—";
            }
            var traits=Row(panel,30);Edge(traits);
            Copy(traits,"Player traits",15,Color.white,0,true);
            if(p.VisibleTraits==null)Wrapped(panel,"Unavailable",Subtle);
            else if(p.VisibleTraits.Length==0)Wrapped(panel,"None",Subtle);
            else foreach(var trait in p.VisibleTraits)
            {
                var line=Wrapped(panel,trait.Text,Color.white);
                line.pickingMode=PickingMode.Position;line.tooltip=trait.Hint??trait.Text;
            }
            Pair("Age",p.Age);Pair("Nation",p.Nation);Pair("Natural",p.Natural);
            var season=Row(panel,32);Edge(season);
            Copy(season,"Club season",15,Color.white,0,true);
            Pair("Minutes",p.Display("Minutes"));Pair("Goals",p.Display("OverallGoals"));
            Pair("Assists",p.Display("OverallAssists"));Pair("Avg. rating",p.Display("OverallAverageRating"));
        }
    }
}
