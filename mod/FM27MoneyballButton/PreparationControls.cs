using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage
{
    internal sealed partial class PreparationBoard
    {
        private static readonly Color Night=new(.053f,.086f,.126f),Slate=new(.081f,.14f,.18f),
            SurfaceGreen=new(.025f,.31f,.275f),Sea=new(.045f,.42f,.37f),Mint=new(.43f,.95f,.81f),
            Hairline=new(1,1,1,.21f),Subtle=new(.86f,.91f,.93f),Amber=new(1,.79f,.35f);
        private static readonly Color Tint=new(1,1,1,.075f);
        private bool _loading,_rosterHome,_collapsed;
        private BoardLayout _layout;
        private VisualElement _menu,_side,_left,_leftProfile;
        private Button _reset;
        private Button _captionNotice;
        private Label _comparisonNotice;
        private string _warning;
        private bool Compact=>_layout.Compact;
        private bool Narrow=>_layout.Narrow;

        private static void Pad(VisualElement v,float x,float y=0)
        {
            v.style.paddingLeft=v.style.paddingRight=x;
            v.style.paddingTop=v.style.paddingBottom=y;
        }
        private static void Fill(VisualElement v,Color c)=>v.style.backgroundColor=new StyleColor(c);
        private Label Copy(VisualElement host,string text,int size,Color color,float width=0,bool bold=false)
        {
            var v=Text(host,text,size,color,width);
            v.style.marginTop=v.style.marginBottom=0;
            if(bold)v.style.unityFontStyleAndWeight=FontStyle.Bold;
            return v;
        }
        private static void Break(VisualElement row,float margin=9)
        {
            var divider=new VisualElement();
            divider.style.width=1;divider.style.height=20;
            divider.style.marginLeft=divider.style.marginRight=margin;
            Fill(divider,Hairline);row.Add(divider);
        }
        private static void Edge(VisualElement v)
        {
            v.style.borderBottomWidth=1;
            v.style.borderBottomColor=new StyleColor(Hairline);
        }
        private static VisualElement Strip(VisualElement host)
        {
            var row=Row(host,0);
            row.style.overflow=Overflow.Hidden;
            Fill(row,new(0,0,0,.16f));
            Border(row,1,Hairline,5);
            return row;
        }
        private Button Control(VisualElement host,string label,Action action,bool active=false,
                               string icon=null,string tip=null,bool segment=false)
        {
            var b=Button(label,()=>{
                HideToolHint();
                if(!_editing||_pause?.Verified==true||action==_close||action==_reload)action();
            },false,_layout.ControlHeight,true);
            host.Add(b);
            var s=b.style;
            s.marginTop=s.marginBottom=0;
            s.marginLeft=s.marginRight=segment?0:2;
            s.fontSize=14;
            s.paddingLeft=s.paddingRight=Compact?6:10;
            var resting=active?Sea:segment?Clear:Tint;
            Border(b,segment?0:1,active?Mint:Hairline,segment?0:5);
            if(segment&&host.childCount>1){s.borderLeftWidth=1;s.borderLeftColor=new StyleColor(Hairline);}
            Fill(b,resting);
            s.color=new StyleColor(Color.white);
            if(icon!=null)
            {
                s.width=_layout.ControlHeight+4;
                Pad(b,0);
                Glyph(b,icon);
                b.name="moneyball-"+icon;
            }
            if(icon==null&&(label.Length==0||tip==null))b.tooltip=tip??label;
            else
            {
                // FM runtime panels do not always display Unity tooltips.
                b.tooltip="";
                b.RegisterCallback((EventCallback<MouseEnterEvent>)(_=>{
                    HideToolHint();
                    _hovered=b;_help=tip??icon;_helpDue=Time.unscaledTime+.32f;
                }));
                b.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>{
                    if(_hovered==b)HideToolHint();
                }));
            }
            b.RegisterCallback((EventCallback<MouseEnterEvent>)(_=>Fill(b,active?new(.1f,.58f,.51f):new(1,1,1,.18f))));
            b.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>Fill(b,resting)));
            return b;
        }
        private Button _hovered;
        private Label _toolHint;
        private string _help;
        private float _helpDue;
        private void HideToolHint()
        {
            _hovered=null;
            _toolHint?.RemoveFromHierarchy();
            _toolHint=null;
        }
        private void ShowToolHint()
        {
            if(_hovered==null)return;
            if(_hovered.panel==null||_verificationNotice!=null){HideToolHint();return;}
            if(_toolHint!=null||Time.unscaledTime<_helpDue)return;
            var box=_root.WorldToLocal(_hovered.worldBound);
            var hint=_toolHint=new Label(_help){pickingMode=PickingMode.Ignore,enableRichText=false};
            Font(hint,BodyFont);
            var s=hint.style;
            s.position=Position.Absolute;
            s.color=new StyleColor(Color.white);s.fontSize=14;s.whiteSpace=WhiteSpace.Normal;
            s.maxWidth=Math.Min(300,_root.layout.width-16);
            if(box.center.x<_root.layout.width/2)s.left=Math.Max(8,box.xMin);
            else s.right=Math.Max(8,_root.layout.width-box.xMax);
            if(box.center.y<_root.layout.height/2)s.top=box.yMax+5;
            else s.bottom=_root.layout.height-box.yMin+5;
            Pad(hint,10,6);Fill(hint,Night);Border(hint,1,Hairline,5);
            _root.Add(hint);
        }
        private void Glyph(VisualElement host,string icon)
        {
            var v=new VisualElement{pickingMode=PickingMode.Ignore};
            v.style.position=Position.Absolute;
            v.style.left=new StyleLength(Length.Percent(50));v.style.marginLeft=-9;
            v.style.width=v.style.height=18;
            v.style.top=new StyleLength(Length.Percent(50));v.style.marginTop=-9;
            host.Add(v);
            if(icon=="Refresh")_refreshGlyph=v;
            v.generateVisualContent=(Action<MeshGenerationContext>)(ctx=>{
                var p=ctx.painter2D;var c=Color.white;
                void L(float x,float y,float u,float w)=>PathLine(p,c,1.5f,new(x,y),new(u,w));
                void Arrow(){L(9,4,15,3);L(15,3,15,9);}
                switch(icon)
                {
                    case "Pass":L(2,16,15,3);Arrow();break;
                    case "Run":L(2,16,5,13);L(7,11,10,8);L(12,6,15,3);Arrow();break;
                    case "Line":L(2,16,16,2);break;
                    case "Curve":Arc(p,new(15,16),13,180,270,1.5f,c);L(11,1,15,3);L(15,3,12,7);break;
                    case "Erase":L(2,11,11,2);L(11,2,16,7);L(16,7,7,16);L(7,16,2,11);L(6,7,11,12);L(7,16,17,16);break;
                    case "Undo":L(2,6,11,6);L(2,6,6,2);L(2,6,6,10);Arc(p,new(11,11),5,-90,90,1.5f,c);L(11,16,6,16);break;
                    case "Refresh":
                        Arc(p,new(9,9),6.5f,198,342,1.5f,c);
                        L(11,6,15.2f,7);L(15.2f,7,16,2.8f);
                        Arc(p,new(9,9),6.5f,18,162,1.5f,c);
                        L(7,12,2.8f,11);L(2.8f,11,2,15.2f);
                        if(_refresh.Visible)Dot(p,new(9,9),2.7f,Amber);
                        break;
                    case "Close":L(3,3,15,15);L(15,3,3,15);break;
                    case "Back":L(2,9,16,9);L(2,9,8,3);L(2,9,8,15);break;
                    case "Info":
                        Arc(p,new(9,9),7.25f,0,360,1.5f,c);
                        Dot(p,new(9,5.5f),1.1f,c);L(9,8,9,13);break;
                    case "Profile":
                        Arc(p,new(9,5),3,0,360,1.5f,c);
                        Arc(p,new(9,16),6,180,360,1.5f,c);break;
                    case "Names":
                        L(1,3,17,3);L(1,15,17,15);L(1,3,1,15);L(17,3,17,15);
                        Dot(p,new(5,7),1.6f,c);L(3,11,7,11);L(9,7,15,7);L(9,11,13,11);break;
                    case "Roles":
                        L(9,4,9,9);L(4,9,14,9);L(4,9,4,14);L(14,9,14,14);
                        Dot(p,new(9,4),2.3f,c);Dot(p,new(4,14),2.3f,c);Dot(p,new(14,14),2.3f,c);break;
                    case "Move":L(3,1,4,15);L(3,1,15,9);L(15,9,9,10);L(9,10,13,16);L(4,15,9,10);break;
                    case "Zones":
                        for(int i=1;i<=16;i+=5){L(i,1,i,16);L(1,i,16,i);}
                        Dot(p,new(8.5f,8.5f),2.6f,Mint);break;
                    case "Panel":
                    case "Pitch":
                        L(1,2,17,2);L(1,16,17,16);L(1,2,1,16);L(17,2,17,16);
                        if(icon=="Panel")L(11,2,11,16);
                        else {L(9,2,9,16);Arc(p,new(9,9),3,0,360,1.25f,c);}
                        break;
                }
            });
        }
        private (string Name,string Detail) Describe(OpponentView view)=>view switch
        {
            OpponentView.Report=>("Opposition Report","FM’s predicted starters against your team"),
            OpponentView.Fixture=>("Fixture XI","Lineup from this fixture"),
            OpponentView.Visualiser=>("Visualiser XI","Use the players and roles from FM’s Visualiser"),
            OpponentView.Previous=>("Last XI","Previous starters, excluding substitutes"),
            OpponentView.Estimated=>("Estimated XI","Squad selection · open slots if names are missing"),
            _=>("Projected XI","FM’s separate projected lineup")
        };
        private void HideMenu(){_menu?.RemoveFromHierarchy();_menu=null;}
        private void SwitchLineup(BoardFixture target)
        {
            _fixture=target;
            _selected=target.RetainSelection(_selected);
            _tool="Move";
            _rosterHome=_selected==null?_fixture.Home==_fixture.Opponent:_fixture.Home.Players.Contains(_selected);
            Render();
        }
        private void SelectLineup(Button source)
        {
            HideMenu();
            _menu=new VisualElement();Cover(_menu);_root.Add(_menu);
            var dismiss=new VisualElement();Cover(dismiss);_menu.Add(dismiss);
            dismiss.RegisterCallback((EventCallback<MouseDownEvent>)(e=>{e.StopImmediatePropagation();HideMenu();}));
            var list=new VisualElement();
            list.style.position=Position.Absolute;
            var bounds=_root.WorldToLocal(source.worldBound);
            list.style.right=Math.Max(8,_root.layout.width-bounds.xMax);
            list.style.top=bounds.yMax+4;
            list.style.width=Compact?400:330;Fill(list,Night);Border(list,1,Hairline,7);Pad(list,6,6);
            _menu.Add(list);
            Copy(Row(list,28),"Opponent lineup",14,Subtle,0,true);
            var options=Scroll(list);
            options.style.maxHeight=Math.Max(110,_root.layout.height-bounds.yMax-62);
            options.style.flexGrow=0;options.style.flexBasis=StyleKeyword.Auto;
            foreach(var view in new[]{OpponentView.Fixture,OpponentView.Report,
                OpponentView.Projected,OpponentView.Visualiser,OpponentView.Previous,OpponentView.Estimated})
            {
                var target=_prediction.Lineup(view);
                if(target==null&&view!=OpponentView.Report)continue;
                var (title,detail)=Describe(view);
                var option=Control(options,"",()=>SwitchLineup(target),target==_fixture,tip:detail);
                option.style.height=Compact?62:51;option.style.marginTop=3;
                option.style.flexDirection=FlexDirection.Column;
                option.style.alignItems=Align.Stretch;
                Copy(Row(option,_layout.LineHeight),title,15,Color.white,0,true);
                bool available=target?.CompleteXI==true;
                Copy(Row(option,_layout.LineHeight),available?detail:"Unavailable for this fixture",13,Color.white);
                option.SetEnabled(available);
            }
        }
        private Label _liveStatus;
        private void FitPitch(VisualElement pitch,Rect bounds)
        {
            float ratio=PitchSize.Length*.93f/(PitchSize.Width*.95f);
            float width=Math.Min(bounds.width,bounds.height*ratio);
            pitch.style.width=width;pitch.style.height=width/ratio;
        }
        private void Render()
        {
            if(_editing&&_pause?.Verified!=true)return;
            HideToolHint();
            _gesture.Cancel();
            _gestureAnchor=false;
            _verificationNotice=null;
            _tool=PreparationPlan.ActiveTool(_tool,_selected);
            _captionNotice=null;
            _comparisonNotice=null;
            _shown=null;_applyLive=null;_refitNames=null;HideMenu();_root.Clear();
            var head=Row(_root,_layout.Short?44:46);
            Fill(head,new(.08f,.36f,.33f));Border(head,1,Hairline,7);
            Pad(head,Compact?6:12);
            if(_reader!=null&&_fixture.Valid)
            {
                var views=Strip(head);
                Control(views,"Live pitch",()=>SwitchMode(BoardMode.Live),_live,segment:true);
                _editFrame=Control(views,Narrow?"Board":"Tactics board",()=>SwitchMode(BoardMode.Board),_editing,
                    tip:"Pause Live pitch to edit the current frame. Edits last for this pause.",segment:true);
                _editFrame.SetEnabled(!_live&&_pause?.Verified==true);
                Control(views,Narrow?"Preview":"Phase preview",()=>SwitchMode(BoardMode.Preview),!_engine,tip:"Phase preview",segment:true);
            }
            else
            {
                var logo=new VisualElement();logo.style.width=22;logo.style.height=26;head.Add(logo);
                Glyph(logo,"Pitch");
                var title=Copy(head,"Match Preparation",Compact?18:20,Color.white,0,true);
                title.style.flexGrow=0;title.style.flexShrink=0;title.style.flexBasis=StyleKeyword.Auto;
                Font(title,SubtitleFont??_navSample);
            }
            if(!_fixture.Valid)
            {
                Copy(head,_fixture.Issue??(_fixture.View==OpponentView.Match?"Current match unavailable.":"Next fixture unavailable in FM27."),15,Subtle);
                Control(head,"",_reload,icon:"Refresh",tip:"Retry reading tactics from FM");
                Control(head,"",_close,icon:"Close",tip:"Close Match Preparation (Esc)");
                return;
            }
            if(!_plans.ContainsKey(Key))
            {
                PreparationPlan saved=null;
                if(!string.IsNullOrEmpty(_fixture.Career)&&ScoutState.Saved.TryGetValue(Key,out string json))
                    try{saved=JsonSerializer.Deserialize<PreparationPlan>(json);}catch(JsonException){ }
                _plans[Key]=saved??new();
            }
            if(!_engine&&Plan.Resolve(_fixture.Home.Players.Concat(_fixture.Away.Players)))StorePlan();
            if(!Narrow)Break(head,5);
            var summary=Narrow?Row(_root,_layout.LineHeight):Row(head,0);
            if(!Narrow)Grow(summary);
            void Club(BoardTeam team,Color color)
            {
                var swatch=new VisualElement();
                swatch.style.width=swatch.style.height=12;Border(swatch,1,Hairline,6);
                Fill(swatch,color);summary.Add(swatch);
                var text=Copy(summary,team.Name,16,Color.white,0,true);
                text.tooltip=team.Name;
                text.style.flexGrow=0;text.style.flexBasis=StyleKeyword.Auto;
                text.style.flexShrink=1;
            }
            Club(_fixture.Home,Blue);Copy(summary,"v",14,Subtle,17);Club(_fixture.Away,Red);
            string date=DateTime.TryParseExact(_fixture.Date,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,out var d)?d.ToString("d MMM yyyy"):_fixture.Date;
            if(Narrow)Space(head);
            else if(_reader==null||!Compact)Copy(summary,"  "+date,14,Subtle);
            var labels=Strip(head);
            Control(labels,"",()=>{_names=!_names;Render();},_names,"Names",_names?"Hide player names":"Show player names",true);
            Control(labels,"",()=>{_roles=!_roles;Render();},_roles,"Roles",_roles?"Hide player roles":"Show player roles",true);
            Break(head,Compact?4:12);
            if(_fixture.Live)
            {
                _matchClock=Copy(head,_editing?"Paused  "+_pause.Frame.Clock:_live?"Live pitch":"Match XI · "+(_fixture.Minute??"Live"),14,Mint,Compact?165:_live?116:144,true);
            }
            else
            {
                if(!Compact)Copy(head,"Opponent XI",13,Subtle,85);
                Button source=null;
                var sourceName=Describe(_fixture.View).Name;
                source=Control(head,sourceName+"  ▾",()=>SelectLineup(source),tip:"Choose opponent lineup");
                source.style.paddingRight=30;
                source.style.width=Compact?206:200;
            }
            Break(head,5);
            Control(head,"",_reload,icon:"Refresh",tip:_pause!=null?"Refresh from FM and clear paused edits":"Refresh from FM. An amber dot means a refresh is in progress.");
            Control(head,"",_close,icon:"Close",tip:"Close Match Preparation (Esc)");
            if(!_engine)
            {
                _comparisonNotice=Copy(_root,"",15,Amber,0,true);
                _comparisonNotice.style.flexGrow=0;
                _comparisonNotice.style.flexShrink=0;
                _comparisonNotice.style.flexBasis=StyleKeyword.Auto;
                _comparisonNotice.style.minHeight=_layout.LineHeight;
                _comparisonNotice.style.whiteSpace=WhiteSpace.Normal;
                _comparisonNotice.style.unityTextAlign=TextAnchor.MiddleCenter;
                UpdateComparisonNotice();
            }
            var arena=Row(_root,0);Grow(arena);arena.style.minHeight=0;
            arena.style.marginTop=_layout.Short?5:8;
            VisualElement Flank(bool left)
            {
                var side=new VisualElement();side.style.width=_layout.PanelWidth;
                if(left)side.style.marginRight=8;else side.style.marginLeft=Compact?5:8;
                side.style.alignSelf=Align.Stretch;side.style.overflow=Overflow.Hidden;
                Border(side,1,Hairline,8);Fill(side,Slate);arena.Add(side);
                return side;
            }
            _left=_layout.Split?Flank(true):null;
            _leftProfile=_left==null?null:Scroll(_left);
            var field=new VisualElement();Grow(field);field.style.alignSelf=Align.Stretch;
            Border(field,1,Hairline,8);Fill(field,SurfaceGreen);Pad(field,Compact?5:8);arena.Add(field);
            var bar=Row(field,0,true);
            bar.style.minHeight=_layout.ControlHeight+8;
            bar.style.alignContent=Align.Center;
            if(_engine)
            {
                _liveStatus=Copy(bar,_editing?Direction(_pause.Frame):"Checking live frame…",14,Mint,0,true);
                if(Narrow)
                {
                    _liveStatus.style.flexBasis=Length.Percent(100);
                    _liveStatus.style.height=_layout.LineHeight;
                    _liveStatus.style.marginLeft=_liveStatus.style.marginRight=0;
                }
                if(!Narrow)Copy(bar,"Roles",13,Subtle,Compact?56:46);
                var roles=Strip(bar);
                Control(roles,"In possession",()=>{_roleIp=true;Render();},_roleIp,segment:true);
                Control(roles,"Out of possession",()=>{_roleIp=false;Render();},!_roleIp,segment:true);
            }
            else
            {
                var mode=Strip(bar);
                void Switch(bool ours){_home=(_fixture.Home.Index==_fixture.ManagerTeam)==ours;SavePhase();Render();}
                Control(mode,"In Possession",()=>Switch(true),Ours,segment:true);
                Control(mode,"Out of Possession",()=>Switch(false),!Ours,segment:true);
                if(!Narrow)Break(bar,Compact?5:10);
                var phases=Strip(Narrow?Row(field,40):bar);
                if(Narrow)Grow(phases);
                foreach(int i in Enumerable.Range(-1,4))
                {
                    var phase=Control(phases,Phase(i,Ours),()=>{_phase=i;_zone=-1;_tool="Move";SavePhase();Render();},_phase==i,
                        tip:i<0?"All thirds":Phase(i,true)+"  ·  "+Phase(i,false),segment:true);
                    if(Narrow)
                    {
                        Grow(phase);
                        phase.style.paddingLeft=phase.style.paddingRight=2;
                        if(i==1)phase.style.flexGrow=1.2f;
                    }
                }
                Space(bar);
                Control(bar,"",()=>{_tool=_tool=="Zones"?"Move":"Zones";Render();},
                    _tool=="Zones"||_zone>=0,"Zones",_tool=="Zones"?"Cancel zone selection":"Choose a ball zone on the pitch");
                if(_zone>=0)Control(bar,"",()=>{_zone=-1;_tool="Move";SavePhase();Render();},
                    icon:"Pitch",tip:"Return to the whole third");
            }
            Control(bar,"",()=>{_collapsed=!_collapsed;Render();},!_collapsed,"Panel",_collapsed?"Show lineups":"Hide lineups");
            var surround=new VisualElement();Grow(surround);surround.style.minHeight=0;
            surround.style.alignItems=Align.Center;surround.style.justifyContent=Justify.Center;
            Fill(surround,new(.04f,.195f,.15f));field.Add(surround);
            var pitch=new VisualElement();pitch.style.overflow=Overflow.Hidden;surround.Add(pitch);
            _captionNotice=Control(field,"",ShowLineups,
                tip:"Show both lineups and player details.");
            _captionNotice.style.display=DisplayStyle.None;
            _captionNotice.style.color=new StyleColor(Amber);
            _captionNotice.style.alignSelf=Align.Stretch;
            surround.RegisterCallback((EventCallback<GeometryChangedEvent>)(e=>FitPitch(pitch,e.newRect)));
            Pitch(pitch);
            if(_live)
            {
                var footer=Row(field,_layout.Short?39:46);
                _frameHint=Copy(footer,"Checking playback status…",14,Color.white);
                _frameHint.style.whiteSpace=WhiteSpace.Normal;
                // Pitch and footer must both exist before the Live callback runs.
                if(_pause?.Verified==false)_pause.RestoreWarning(_applyLive);
                else _applyLive(_shown,"Checking FM lineups");
                Copy(Row(_root,27),"Select a player for details",15,Color.white);
            }
            else
            {
                if(!_editing)Unplaced(field,pitch);
                Tools(field);
            }
            _side=Flank(false);
            _profile=Scroll(_side);
            ProfileCard();
        }
        internal void Notice(string warning)
        {
            _warning=warning;
            if(_hint!=null){_hint.text=warning;_hint.style.color=new StyleColor(Amber);}
        }
        private void UpdateComparisonNotice()
        {
            if(_comparisonNotice==null)return;
            string text=_fixture.FormationNotice(_home,_phase,_zone,Plan)??
                _fixture.ComparisonNotice(_home,_phase,_zone,Plan);
            _comparisonNotice.tooltip=text;
            _comparisonNotice.text=text??"";
            _comparisonNotice.style.display=text==null?DisplayStyle.None:DisplayStyle.Flex;
        }
        private void Tools(VisualElement field)
        {
            var tools=Row(field,0,true);
            tools.style.minHeight=_layout.ControlHeight+8;
            tools.style.alignContent=Align.Center;
            var modes=Strip(tools);
            foreach(string tool in new[]{"Move","Pass","Run","Curve","Line"})
            {
                string tip=tool switch{"Pass"=>"Draw a solid pass arrow","Run"=>"Draw a dashed run arrow","Curve"=>"Draw a curved arrow",
                    "Line"=>"Draw a straight line",_=>"Select or move a player"};
                Control(modes,"",()=>{_tool=tool;Render();},_tool==tool,tool,tip,true);
            }
            Break(tools,Compact?4:9);
            foreach(int i in Enumerable.Range(0,Inks.Length))
            {
                var swatch=Control(tools,"",()=>{_ink=i;Render();},tip:new[]{"White","Yellow","Cyan","Pink"}[i]);
                swatch.style.width=swatch.style.height=Compact?22:25;Pad(swatch,0);
                Border(swatch,2,i==_ink?Color.white:Clear,14);
                var dot=new VisualElement{pickingMode=PickingMode.Ignore};
                dot.style.width=dot.style.height=Compact?14:17;
                dot.style.position=Position.Absolute;
                dot.style.left=dot.style.top=2;
                Border(dot,0,Clear,10);Fill(dot,Inks[i]);swatch.Add(dot);
            }
            Break(tools,Compact?4:9);
            Control(tools,"",()=>{_tool="Erase";Render();},_tool=="Erase","Erase","Erase a drawing");
            Space(tools);
            _undo=Control(tools,"",()=>{Plan.Undo();Render();Changed();},icon:"Undo",
                tip:"Undo the last edit in this plan");
            _undo.SetEnabled(Plan.CanUndo);
            _reset=Control(tools,_editing?"Reset frame":"Reset shape",()=>{
                if(_editing)Plan.ResetFrame();else Plan.ResetShape();
                Render();Changed();
            },tip:_editing?"Restore the paused frame and remove drawings.":"Restore the starting positions. Keep drawings.");
            _reset.SetEnabled(CanReset);
            var line=Row(_root,Compact?0:_layout.Short?24:27);
            if(Compact)line.style.minHeight=32;
            var fallback=new[]{_fixture.Home,_fixture.Away}.FirstOrDefault(t=>t.Unavailable!=null&&t.Comparison==null&&
                !_fixture.UsesFormation(t,new((t==_fixture.Home)==_home,_phase,_zone)));
            string guide=_tool switch{
                "Place"=>"Select a point for "+_selected?.Caption+" · Choose Move to cancel.",
                "Move" when _editing=>"Drag a player or draw on this frame. Edits clear when play resumes.",
                "Move" when fallback!=null=>fallback.Name+" · FM positions unavailable"+
                    (Narrow?"":" · See lineup for details"),
                "Move"=>_zone<0?"Select a player to see their profile. Drag to move.":
                    "Ball zone · "+new[]{"Left","Centre","Right"}[_zone]+"  ·  "+Phase(_phase,true),
                "Zones"=>"Select a ball zone on the pitch. Both teams adjust.",
                "Erase"=>"Select a drawing to erase it.",
                _=>_tool+" · Drag or select two points to draw."};
            _hint=Copy(line,_editing?guide:_warning??guide,14,_warning!=null||!_editing&&fallback!=null?Amber:Color.white);
            if(Compact)_hint.style.whiteSpace=WhiteSpace.Normal;
            if(Narrow)Copy(line,_fixture.Date,15,Color.white,114);
            var status=Copy(line,string.IsNullOrEmpty(_fixture.Career)?"Session only":"Tactics unchanged",15,Color.white,Compact?195:178,true);
            status.style.unityTextAlign=TextAnchor.MiddleRight;
        }
    }
}
