using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage
{
    internal sealed partial class PreparationBoard
    {
        private bool _tactical;
        private bool _showDifferences;
        private void ShowLineups()
        {
            _collapsed=false;
            _selected=null;
            _tactical=false;
            _tool="Move";
            Render();
        }
        private void Select(BoardPlayer player,bool home)
        {
            if(player.Vacant)return;
            _tactical=false;_selected=player;_rosterHome=home;_collapsed=false;_tool="Move";Render();
        }
        private void Unplaced(VisualElement field,VisualElement pitch)
        {
            if(_fixture.OpposingConflict()||_fixture.Home.HasConflicts()||_fixture.Away.HasConflicts())return;
            var anchors=_fixture.Anchors(_home,_phase,_zone,Plan);
            var pending=new[]{_fixture.Home,_fixture.Away}.SelectMany(t=>t.Players)
                .Where(p=>!anchors.ContainsKey(p)).ToArray();
            if(pending.Length==0)return;
            var tray=Scroll(field);
            tray.style.flexGrow=0;
            tray.style.flexBasis=StyleKeyword.Auto;
            tray.style.maxHeight=Compact?86:108;
            var row=Row(tray,0,true);
            row.style.paddingTop=4;
            var label=Copy(row,$"{pending.Length} unplaced · Drag onto pitch",15,Amber,Compact?264:222,true);
            label.tooltip="FM has no verified position. Drag a name onto the pitch to place it manually.";
            foreach(var p in pending)
            {
                bool home=_fixture.Home.Players.Contains(p);
                var button=Control(row,(p.Number??"—")+"  "+p.Caption,()=>Select(p,home),p==_selected,
                    tip:p.Assignment(home==_home)+" · Drag onto pitch");
                Pad(button,9);
                button.style.height=Compact?39:34;
                button.style.borderLeftWidth=4;button.style.borderLeftColor=new StyleColor(home?Blue:Red);
                button.style.maxWidth=Compact?216:184;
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
                    Plan.Move(p,new((point.x-box.x)/box.width,(point.y-box.y)/box.height));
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
                var tabs=Strip(Row(host,_layout.ControlHeight+4));
                Grow(tabs);
                foreach(var side in new[]{_fixture.Home,_fixture.Away})
                {
                    var tab=Control(tabs,side.Name,()=>{_selected=null;_tool="Move";_rosterHome=side==_fixture.Home;Render();},team==side,segment:true);
                    Grow(tab);tab.style.fontSize=13;Pad(tab,3);
                }
            }
            {
                var box=new VisualElement();
                Pad(box,9,6);Edge(box);Fill(box,attack?new(.06f,.235f,.24f):new(.09f,.16f,.205f));
                box.style.flexShrink=0;host.Add(box);
                var top=Row(box,_layout.LineHeight+4);
                var block=new VisualElement();
                block.style.width=5;block.style.height=17;Border(block,0,Clear,2);
                Fill(block,home?Blue:Red);top.Add(block);
                var club=Copy(top,team.Name,Compact?14:18,Color.white,0,true);
                Font(club,SubtitleFont??_navSample);
                var phase=Copy(top,_engine?(attack?"IP roles":"OOP roles"):Phase(_phase,attack),Compact?12:13,attack?Mint:Color.white,Compact?144:105,true);
                phase.style.marginLeft=phase.style.marginRight=0;
                phase.style.unityTextAlign=TextAnchor.MiddleRight;
                phase.tooltip=(attack?"In Possession":"Out of Possession")+" · "+phase.text;
                var named=team.Players.Count(p=>!p.Vacant);
                Wrapped(box,team.OnPitch?"Match XI · "+named+" players":
                    team.Estimated?team.Source:team.Source+" · "+named+"/11",Color.white);
                if(_fixture.LineupIssueFor(team) is string issue)Wrapped(box,issue,Amber);
                if(team.RedCards is >0)Copy(Row(box,_layout.LineHeight),"Red cards · "+team.RedCards,13,Amber,0,true);
                if(team.StarterSlotsOnly)
                {
                    Copy(Row(box,_layout.LineHeight),"No defensive match data",12,Amber);
                    if(!attack)Control(box,"Show attacking slots",()=>{
                        _home=home;SavePhase();_tool="Move";Render();
                    });
                }
                if(team.PreviousDate!=null)Copy(Row(box,_layout.LineHeight),team.PreviousDate,13,Subtle);
                if(team.Formation!=null)Wrapped(box,team.Formation,Subtle);
                if(_editing)
                {
                    int count=team.Players.Count(Plan.Moved);
                    Copy(Row(box,_layout.LineHeight),$"Paused frame  ·  {count} moved",13,Mint);
                }
                else if(!_live)
                {
                    int unavailable=team.Players.Count(p=>!placed.ContainsKey(p));
                    int moved=team.Players.Count(p=>placed.ContainsKey(p)&&Plan.Moved(p));
                    int placedCount=team.Players.Count(p=>!p.Vacant&&placed.ContainsKey(p));
                    bool formation=_fixture.UsesFormation(team,new(attack,_phase,_zone));
                    // Keep each count with its label and let the last item
                    // wrap when the scrollbar takes space from the lineup.
                    var counts=Row(box,0,true);
                    counts.style.minHeight=_layout.LineHeight+3;
                    void Count(int number,string label,Color color)
                    {
                        var item=Copy(counts,$"{number} {label}",14,color,0,true);
                        item.style.flexGrow=0;
                        item.style.flexShrink=0;
                        item.style.flexBasis=StyleKeyword.Auto;
                        item.style.height=_layout.LineHeight;
                        item.style.marginRight=8;
                    }
                    Count(placedCount,formation?"in formation":"placed",Color.white);
                    Count(moved,"moved",moved>0?Mint:Color.white);
                    Count(unavailable,"unplaced",unavailable>0?Amber:Color.white);
                    if(team.Players.Any(Plan.NeedsPlacement))
                        Wrapped(box,"Older grid positions need confirmation. Place those players again.",Amber);
                    if(_fixture.OpposingConflict())Wrapped(box,"Positions blocked for this lineup.",Amber);
                    else if(team.Unavailable!=null||formation)
                    {
                        Wrapped(box,formation?"Formation view · Fixed shape":team.Comparison??"FM positions unavailable",Amber);
                        if(team.Estimated)Wrapped(box,"Estimated from the squad, recent starters and minutes.",Color.white);
                        else if(team.Unavailable!=null)Wrapped(box,team.Unavailable,Color.white);
                        if(team==_fixture.Opponent&&formation&&_fixture.View!=OpponentView.Visualiser&&
                           _prediction.Alternatives.TryGetValue(OpponentView.Visualiser,out var visualiser)&&
                           visualiser.CompleteXI&&
                           visualiser.Opponent.Players.All(p=>p.Visualiser.ContainsKey(new(attack,_phase,_zone))))
                            Control(box,"Show Visualiser XI",()=>SwitchLineup(visualiser),tip:"Use FM’s separate lineup and positions");
                        if(team.Differences.Count>0)
                        {
                            Control(box,_showDifferences?"Hide differences":team.HasSelectionSlots?"Show slot differences":"Compare lineups",()=>{
                                _showDifferences=!_showDifferences;ProfileCard();
                            });
                            if(_showDifferences)
                            {
                                Wrapped(box,team.DifferenceHeading,Amber).style.unityFontStyleAndWeight=FontStyle.Bold;
                                if(!team.HasSelectionSlots)
                                    Wrapped(box,"FM gives no lineup slot numbers. Slots below belong to the Visualiser.",Color.white);
                                foreach(var (label,change) in team.Differences)
                                {
                                    var entry=new VisualElement();
                                    entry.style.flexShrink=0;
                                    Pad(entry,0,5);Edge(entry);box.Add(entry);
                                    Wrapped(entry,label,Amber).style.unityFontStyleAndWeight=FontStyle.Bold;
                                    Wrapped(entry,change,Color.white);
                                }
                            }
                        }
                    }
                    else Wrapped(box,_fixture.Live?"Visualiser · match tactic":
                        team==_fixture.Opponent?"Visualiser · predicted":"Visualiser · next match",Mint);
                }
                int unknown=team.Players.Count(p=>p.Role(attack)==null);
                if(team.Players.Any(p=>p.RoleConflict(attack)!=null))
                    Copy(Row(box,_layout.LineHeight),"Amber role · slot conflict",13,Amber);
                if(unknown>0)Copy(Row(box,_layout.LineHeight),$"—  Role unavailable for {unknown}",13,Amber);
            }
            var panel=new VisualElement();Pad(panel,8,6);panel.style.flexShrink=0;host.Add(panel);
            if(!_fixture.Live&&team==_fixture.Opponent&&!_prediction.Alternatives.ContainsKey(OpponentView.Report))
                Wrapped(panel,"Opposition report unavailable",Amber);
            if(team==_fixture.Opponent&&_fixture.View==OpponentView.Visualiser)
                Wrapped(panel,"Separate FM lineup and roles",Mint);
            if(_selected!=null&&team.Players.Contains(_selected)){PlayerDetails(panel,_selected);return;}
            if(team==_fixture.Opponent)
            {
                var sectionRow=Row(panel,_layout.ControlHeight+4);
                var sections=Strip(sectionRow);Grow(sections);
                Grow(Control(sections,"Lineup",()=>{_tactical=false;ProfileCard();},!_tactical,segment:true));
                Grow(Control(sections,"Tactical data",()=>{_tactical=true;ProfileCard();},_tactical,segment:true));
                if(_tactical){ShowTactics(panel,team.Scout);return;}
            }
            var slots=team.FormationSlots(attack);
            void PlayerRow(BoardPlayer p,bool home,bool unavailable,int index)
            {
                bool active=Attack(home);
                if(p.Vacant)
                {
                    Copy(Row(panel,Compact?43:35),slots.GetValueOrDefault(p)+" · Open slot",13,Subtle);
                    return;
                }
                var button=Control(panel,"",()=>Select(p,home),tip:(p.Name??p.Caption)+" · "+p.Assignment(active));
                var s=button.style;
                s.marginLeft=s.marginRight=0;
                s.height=Compact?43:35;
                s.flexDirection=FlexDirection.Row;s.alignItems=Align.Center;
                Pad(button,3);Border(button,0,Clear,3);
                var normal=index%2==0?Tint:Clear;
                Fill(button,normal);
                button.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>Fill(button,normal)));
                var num=Copy(button,p.Number??"—",12,Color.white,Compact?32:26,true);
                num.style.unityTextAlign=TextAnchor.MiddleCenter;
                num.style.height=Compact?29:22;Fill(num,home?Blue:Red);Border(num,0,Clear,4);
                var name=Copy(button,p.Caption,15,!_live&&!_fixture.OpposingConflict()&&Plan.Moved(p)?Mint:Color.white);
                name.style.marginLeft=name.style.marginRight=1;
                var actual=p.PitchSlot(active);
                var slot=slots.GetValueOrDefault(p);
                bool estimated=slot!=actual&&(_live&&_lastConfirmed==null||!_engine&&_fixture.UsesFormation(team,new(active,_phase,_zone)));
                var pos=Copy(button,(unavailable?"! ":"")+(estimated?slot:actual??"—"),14,
                    unavailable||estimated?Amber:Color.white,Compact?66:unavailable?56:48);
                if(estimated)pos.tooltip="Estimated formation slot";
                pos.style.unityTextAlign=TextAnchor.MiddleRight;
                pos.style.marginLeft=pos.style.marginRight=1;
                var badge=Copy(button,p.RoleLabel(active),14,p.RoleConflict(active)!=null?Amber:Color.white,Compact?55:49,true);
                badge.tooltip=p.Assignment(active);
                badge.style.unityTextAlign=TextAnchor.MiddleCenter;
                badge.style.height=Compact?29:22;Fill(badge,BadgeColor(p.Position(active)));Border(badge,0,Clear,4);
            }
            var heading=Row(panel,_layout.LineHeight+6);
            var title=Copy(heading,_fixture.Live?"Players":"Starting XI",16,Color.white,0,true);Font(title,SubtitleFont??_navSample);
            Copy(heading,"Pos",12,Subtle,Compact?48:36);Copy(heading,"Role",12,Subtle,Compact?50:40);
            int index=0;
            foreach(var player in team.Players)PlayerRow(player,home,!_engine&&!placed.ContainsKey(player),index++);
            if(index==0)Copy(Row(panel,25),"Lineup unavailable",13,Subtle);
            if(!_engine&&team.Players.Any(p=>!placed.ContainsKey(p)))
                Wrapped(panel,"!  Drag an unplaced name onto pitch",Amber);
            if(!_engine&&team.Players.Any(p=>p.Number==null))Copy(Row(panel,_layout.LineHeight),"* Board number only",13,Subtle);
            if(!_fixture.Live)Availability(panel,team.News);
        }
        private Label Wrapped(VisualElement panel,string text,Color color)
        {
            var label=Copy(panel,text,14,color);
            label.style.flexGrow=0;label.style.flexShrink=0;label.style.flexBasis=StyleKeyword.Auto;
            label.style.alignSelf=Align.Stretch;
            label.style.whiteSpace=WhiteSpace.Normal;
            label.style.marginTop=label.style.marginBottom=Compact?4:3;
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
            var top=Row(panel,_layout.ControlHeight+4);
            Control(top,"Lineups",ShowLineups,icon:"Back");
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
            Copy(Row(panel,_layout.LineHeight),(home?_fixture.Home:_fixture.Away).Name,14,Color.white);
            Wrapped(panel,p.Source,Subtle);
            bool moved=!_fixture.OpposingConflict()&&Plan.Moved(p);
            var team=home?_fixture.Home:_fixture.Away;
            bool formation=_fixture.UsesFormation(team,key);
            string location=moved?"Manual move":formation?"Formation view · "+team.FormationSlots(active).GetValueOrDefault(p):
                p.Visualiser.ContainsKey(key)&&
                (team.Unavailable==null||team.Comparison!=null)?team.Comparison??"FM Visualiser":"Unavailable";
            if(_fixture.OpposingConflict())Wrapped(panel,"Position unavailable · Conflicting lineups",Amber);
            else if(_live)Wrapped(panel,_shown!=null?"Source · Match engine":_lastConfirmed!=null?
                "Last confirmed · "+_lastConfirmed.Clock:"Formation view · Waiting for FM",Mint);
            else if(_editing)Wrapped(panel,moved?"Position · Manual move":"Position · Paused frame",Mint);
            else if(location=="Unavailable")
                Wrapped(panel,"Drag from Unplaced onto pitch.",Amber);
            else Wrapped(panel,"Position · "+location,Mint);
            if(!_live&&!_fixture.OpposingConflict()&&!_fixture.Home.HasConflicts()&&!_fixture.Away.HasConflicts())
                Control(panel,_tool=="Place"?"Cancel placement":"Place on pitch",()=>{
                _tool=_tool=="Place"?"Move":"Place";
                Render();
            },_tool=="Place",tip:"Select a point on the pitch to move this player.");
            foreach(bool attacking in new[]{active,!active})
            {
                var box=new VisualElement();box.style.flexShrink=0;box.style.marginTop=5;
                Fill(box,attacking==active?SurfaceGreen:Tint);Border(box,0,Clear,5);
                Pad(box,4,3);panel.Add(box);
                Copy(Row(box,_layout.LineHeight),attacking?"In Possession":"Out of Possession",12,attacking==active?Mint:Subtle);
                var role=Wrapped(box,p.Assignment(attacking),Color.white);
                role.style.unityFontStyleAndWeight=FontStyle.Bold;
                role.tooltip=p.Assignment(attacking);
                if(p.RoleConflict(attacking) is string menu)
                {
                    Wrapped(box,"FM role conflicts with slot",Amber);
                    Wrapped(box,"Menu · "+menu,Subtle);
                }
            }
            void Pair(string label,string value)
            {
                var row=Row(panel,_layout.LineHeight+2);
                Copy(row,label,13,Subtle,Compact?101:76);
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
