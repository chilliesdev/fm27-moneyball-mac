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
        private (string Fixture,bool Home)? _details;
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
                button.style.borderLeftWidth=4;button.style.borderLeftColor=new StyleColor(TeamColor(home));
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
                Fill(block,TeamColor(home));top.Add(block);
                var club=Copy(top,team.Name,Compact?14:18,Color.white,0,true);
                Font(club,SubtitleFont??_navSample);
                var phase=Copy(top,_engine?(attack?"IP roles":"OOP roles"):Phase(_phase,attack),Compact?12:13,attack?Mint:Color.white,Compact?144:105,true);
                phase.style.marginLeft=phase.style.marginRight=0;
                phase.style.unityTextAlign=TextAnchor.MiddleRight;
                phase.tooltip=(attack?"In Possession":"Out of Possession")+" · "+phase.text;
                bool conflict=_fixture.OpposingConflict();
                bool canExpand=!_engine&&!conflict;
                var key=(_fixture.PlanKey,home);
                bool expanded=canExpand&&_details==key;
                var summary=Row(box,0);
                var source=Copy(summary,team.CardSummary(),14,Subtle);
                source.style.whiteSpace=WhiteSpace.Normal;
                source.style.flexBasis=StyleKeyword.Auto;
                source.style.flexShrink=1;
                if(canExpand)
                {
                    string help=expanded?"Hide lineup details":team.Differences.Count>0?
                        "See differences from FM’s Visualiser without changing the lineup.":"Show lineup details";
                    var info=Control(summary,"",()=>{
                        _details=expanded?null:key;
                        ProfileCard();
                    },expanded,"Info",help);
                    info.style.width=info.style.height=Compact?30:26;
                    Border(info,0,Clear,5);
                }
                if(_fixture.LineupIssueFor(team) is string issue)Wrapped(box,issue,Amber);
                if(team.RedCards is >0)Copy(Row(box,_layout.LineHeight),"Red cards · "+team.RedCards,13,Amber,0,true);
                if(team.StarterSlotsOnly)
                {
                    Copy(Row(box,_layout.LineHeight),"No defensive match data",12,Amber);
                    if(!attack)Control(box,"Show attacking slots",()=>{
                        _home=home;SavePhase();_tool="Move";Render();
                    });
                }
                bool formation=!_engine&&_fixture.UsesFormation(team,new(attack,_phase,_zone));
                if(!_live&&!conflict)
                {
                    int moved=team.Players.Count(p=>!p.Vacant&&(_editing||placed.ContainsKey(p))&&Plan.Moved(p));
                    int unavailable=_editing?0:team.Players.Count(p=>!p.Vacant&&!placed.ContainsKey(p));
                    if(BoardTeam.CardChanges(moved,unavailable) is string changes)
                        Wrapped(box,changes,unavailable>0?Amber:Mint);
                    if(!_editing&&team.Players.Any(Plan.NeedsPlacement))
                        Wrapped(box,"Older grid positions need confirmation. Place those players again.",Amber);
                    // Fixed formations and separate tactics already have a pitch banner.
                    if(!_editing&&!formation&&team.Comparison==null&&team.Unavailable!=null&&team.Unavailable!=team.LineupIssue)
                        Wrapped(box,team.Unavailable,Amber);
                }
                if(expanded)LineupDetails(box,team,formation,placed);
                int unknown=team.Players.Count(p=>p.Role(attack)==null);
                if(team.Players.Any(p=>p.RoleConflict(attack)!=null))
                    Copy(Row(box,_layout.LineHeight),"Amber role · slot conflict",13,Amber);
                if(unknown>0)Copy(Row(box,_layout.LineHeight),$"—  Role unavailable for {unknown}",13,Amber);
            }
            var panel=new VisualElement();Pad(panel,8,6);panel.style.flexShrink=0;host.Add(panel);
            if(!_fixture.Live&&team==_fixture.Opponent&&!_prediction.Alternatives.ContainsKey(OpponentView.Report))
                Wrapped(panel,"Opposition report unavailable",Amber);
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
            void PlayerRow(BoardPlayer p,bool unavailable)
            {
                bool active=attack;
                if(p.Vacant)
                {
                    Copy(Row(panel,Compact?43:35),slots.GetValueOrDefault(p)+" · Open slot",13,Subtle);
                    return;
                }
                var button=Control(panel,"",()=>Select(p,home),tip:(p.Name??p.Caption)+" · "+p.Assignment(active));
                var s=button.style;
                s.marginLeft=s.marginRight=0;
                s.height=Compact?43:35;s.marginBottom=1;
                s.flexDirection=FlexDirection.Row;s.alignItems=Align.Center;
                Pad(button,3);Border(button,0,Clear,3);
                var normal=TeamColor(home);normal.a=.16f;
                var hover=TeamColor(home);hover.a=.36f;
                Fill(button,normal);
                button.RegisterCallback((EventCallback<MouseEnterEvent>)(_=>Fill(button,hover)));
                button.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>Fill(button,normal)));
                var num=Copy(button,p.Number??"—",12,Color.white,Compact?32:26,true);
                num.style.unityTextAlign=TextAnchor.MiddleCenter;
                num.style.height=Compact?29:22;Fill(num,TeamColor(home));Border(num,0,Clear,4);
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
                badge.style.height=Compact?29:22;Fill(badge,TeamColor(home));Border(badge,0,Clear,4);
            }
            var heading=Row(panel,_layout.LineHeight+6);
            var title=Copy(heading,_fixture.Live?"Players":"Starting XI",16,Color.white,0,true);Font(title,SubtitleFont??_navSample);
            Copy(heading,"Pos",12,Subtle,Compact?48:36);Copy(heading,"Role",12,Subtle,Compact?50:40);
            foreach(var player in team.Players)PlayerRow(player,!_engine&&!placed.ContainsKey(player));
            if(team.Players.Count==0)Copy(Row(panel,25),"Lineup unavailable",13,Subtle);
            if(!_engine&&team.Players.Any(p=>!placed.ContainsKey(p)))
                Wrapped(panel,"!  Drag an unplaced name onto pitch",Amber);
            if(!_engine&&team.Players.Any(p=>p.Number==null))Copy(Row(panel,_layout.LineHeight),"* Board number only",13,Subtle);
            if(!_fixture.Live)Availability(panel,team.News);
        }
        private void LineupDetails(VisualElement box,BoardTeam team,bool formation,
                                   Dictionary<BoardPlayer,Spot> placed)
        {
            var details=new VisualElement();
            details.style.flexShrink=0;
            Pad(details,5,3);Fill(details,new(0,0,0,.14f));Border(details,0,Clear,4);box.Add(details);
            if(team.PreviousDate!=null)Wrapped(details,team.PreviousDate,Subtle);
            if(team.Estimated)Wrapped(details,"Estimated from the squad, recent starters and minutes.",Subtle);

            int count=team.Players.Count(p=>!p.Vacant&&placed.ContainsKey(p));
            Wrapped(details,$"{count} on pitch · {team.Source}",Color.white);
            if(formation)Wrapped(details,"This formation stays fixed as the ball moves.",Amber);
            else if(team.Comparison!=null)Wrapped(details,team.Comparison,Amber);
            else if(team.Unavailable==null)Wrapped(details,_fixture.Live?"Match tactic":
                team==_fixture.Opponent?"Predicted tactic":"Next match tactic",Mint);
            if((formation||team.Comparison!=null)&&team.Unavailable!=null&&team.Unavailable!=team.LineupIssue)
                Wrapped(details,team.Unavailable,Subtle);
            if(formation&&_fixture.View!=OpponentView.Visualiser&&_prediction.Lineup(OpponentView.Visualiser)?.CompleteXI==true)
                Wrapped(details,"To switch lineups, choose Visualiser XI from the opponent menu.",Subtle);
            if(team.Differences.Count==0)return;
            Wrapped(details,"Differences from FM’s Visualiser",Color.white).style.unityFontStyleAndWeight=FontStyle.Bold;
            if(!team.HasSelectionSlots)Wrapped(details,"Slot numbers refer to the Visualiser only.",Subtle);
            foreach(var (label,change) in team.Differences)
            {
                var entry=new VisualElement();
                entry.style.flexShrink=0;Pad(entry,0,4);Edge(entry);details.Add(entry);
                Wrapped(entry,label,Amber).style.unityFontStyleAndWeight=FontStyle.Bold;
                Wrapped(entry,change,Color.white);
            }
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
            Control(top,"",ShowLineups,icon:"Back",tip:"Back to lineups");
            var team=home?_fixture.Home:_fixture.Away;
            var club=Copy(top,team.Name,14,Color.white);
            club.style.unityTextAlign=TextAnchor.MiddleCenter;
            var open=Control(top,"",()=>_profileAction(p),icon:"Profile",tip:"Open player profile in FM. Use Back to return.");
            open.SetEnabled(p.Id!=null&&_profileAction!=null);
            if(_profileAction==null)open.style.display=DisplayStyle.None;
            var heading=Row(panel,37);
            var num=Copy(heading,p.Number??"—",16,Color.white,33,true);
            num.style.unityTextAlign=TextAnchor.MiddleCenter;num.style.height=28;
            Fill(num,TeamColor(home));Border(num,0,Clear,5);
            var full=Copy(heading,p.Name??"Name unavailable",Compact?14:16,Color.white,0,true);
            full.tooltip=p.Name??"Name unavailable";
            Wrapped(panel,p.Source,Subtle);
            bool moved=!_fixture.OpposingConflict()&&Plan.Moved(p);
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
