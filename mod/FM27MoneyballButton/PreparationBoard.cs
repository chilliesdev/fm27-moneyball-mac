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
        private static readonly Color Blue=new(.12f,.36f,.86f),Red=new(.82f,.14f,.19f);
        private static readonly Color[] Inks={Color.white,new(1,.84f,.13f),new(.17f,1,.94f),new(1,.46f,.75f)};
        private readonly VisualElement _root=new(){name="moneyball-preparation"};
        private VisualElement _dialogs;
        private VisualElement _pendingDialogFocus;
        private bool _suspended;
        private bool DialogOpen=>_dialogs?.childCount>0;
        private readonly Action _close,_reload;
        private readonly Action<BoardPlayer> _profileAction;
        private bool _names=true,_roles=true;
        private readonly ScoutState _settings=new();
        private readonly Dictionary<string,PreparationPlan> _plans=new();
        private BoardFixture _prediction;
        private BoardFixture _fixture;
        private BoardPlayer _selected;
        private int _phase,_ink,_zone=-1;
        private bool _home;
        private string _tool="Move";
        private VisualElement _profile;
        private Label _hint,_matchClock;
        private readonly LiveFeed.LivePitchReader _reader;
        private enum Mode { Live, Board, Preview }
        private Mode _mode;
        private bool _live=>_mode==Mode.Live;
        private bool _editing=>_mode==Mode.Board;
        private bool _engine=>_mode!=Mode.Preview;
        private bool _roleIp=true;
        private Button _editFrame;
        private Label _frameHint;
        private LivePitch _shown;
        private PausedPitch _pause;
        private void SwitchMode(Mode next)
        {
            if(_mode==next)return;
            if(next==Mode.Board)
            {
                var current=_reader.Read(_fixture,null,out _);
                _pause=PausedPitch.Capture(_live?_shown:_pause?.Frame,current,_pause);
                if(_pause==null)
                {
                    _mode=Mode.Live;
                    Render();
                    return;
                }
            }
            _mode=next;
            _tool="Move";
            Render();
        }
        private string Direction(LivePitch frame)=>frame.HomeRight?
            _fixture.Home.Name+"  →     ←  "+_fixture.Away.Name:
            _fixture.Away.Name+"  →     ←  "+_fixture.Home.Name;
        private bool CanReset=>Plan.Moves.Count>0||(_editing&&Plan.Drawings.Count>0);

        private Action<LivePitch,string> _applyLive;
        private BoardPitch _engineSize;
        private BoardPitch PitchSize=>_engine&&_engineSize.Valid?_engineSize:_fixture.Pitch;
        private bool Attack(bool home)=>_engine?_roleIp:home==_home;
        internal void TickLive()=>SampleLive(true);
        private void RosterReady()=>SampleLive(false);
        private void SampleLive(bool request)
        {
            if(_reader==null||_loading||!Attached||_suspended||DialogOpen||_fixture?.Valid!=true||
                (!_live&&_pause==null))return;
            var frame=_reader.Read(_fixture,request?RosterReady:null,out var reason);
            if(_pause!=null&&!_pause.Frame.SamePause(frame))
            {
                _pause=null;
                if(_editing){SwitchMode(Mode.Live);return;}
                _editFrame?.SetEnabled(false);
            }
            if(!_live||_applyLive==null)return;
            if((_shown?.CanFreeze==true)!=(frame?.CanFreeze==true))
            {
                _editFrame.SetEnabled(frame?.CanFreeze==true);
                _frameHint.text=frame?.CanFreeze==true?"Paused  ·  Select Tactics board to move players and draw.":
                    "Pause the match to use Tactics board.";
            }
            _shown=frame;
            _applyLive(frame,reason);
        }
        private void StopLive()
        {
            _applyLive=null;
            _shown=null;_pause=null;
            if(_editing)_mode=Mode.Live;
            _reader?.Cancel();
        }
        internal void UpdateMinute(string time)
        {
            if(_engine||_fixture?.Live!=true||_matchClock==null)return;
            _fixture.Minute=time;
            _matchClock.text="On pitch · "+(time??"Live");
        }
        private Button _undo;
        private string Key=>PreparationPlan.Key(_fixture.PlanKey,_phase,_home,_zone);
        private PreparationPlan Plan=>_editing?_pause.Edits:_plans[Key];

        internal PreparationBoard(VisualElement host,Action close,Action reload,Action<BoardPlayer> profile,float inset,LiveFeed.LivePitchReader reader=null)
        {
            _reader=reader;_mode=reader!=null?Mode.Live:Mode.Preview;
            _close=close;_reload=reload;_profileAction=profile;
            Cover(_root);
            _root.style.backgroundColor=new StyleColor(Night);
            // Override Unity's disabled opacity. Only FM's backdrop should
            // dim the board, or the underlying tactics screen bleeds through.
            _root.style.opacity=1;
            _root.style.paddingLeft=_root.style.paddingRight=12;
            _root.style.paddingTop=_root.style.paddingBottom=10;
            _root.focusable=true;
            _root.RegisterCallback((EventCallback<GeometryChangedEvent>)(e=>{
                if(_suspended||e.newRect.width<=0||e.newRect.height<=0)return;
                var size=BoardLayout.For(e.newRect.width,e.newRect.height);
                if(_layout==size)return;
                _layout=size;
                if(!_loading&&_fixture!=null)Render();
            }));
            _root.RegisterCallback((EventCallback<KeyDownEvent>)(e=>{
                if(_suspended||DialogOpen)return;
                if(e.keyCode==KeyCode.Escape){e.StopImmediatePropagation();if(_menu!=null)HideMenu();else _close();}
            }));
            Loading();Attach(host,inset);
        }
        internal void Attach(VisualElement host,float inset)
        {
            _root.style.top=float.IsFinite(inset)&&inset>0?inset:0;
            // FM draws its entire layer stack in one document. A sibling of
            // the document covers even the quit confirmation on its first frame.
            var document=host.Q<VisualElement>("MainUIDocument-container");
            _dialogs=null;
            int index=-1;
            // Only direct children are layers. Content panels also contain
            // elements named Overlay.
            for(int i=0;document!=null&&i<document.childCount;i++)
            {
                var layer=document.ElementAt(i);
                if(layer.name=="Overlay")index=i;
                if(layer.name!="ModalDialog")continue;
                _dialogs=layer;
                if(index<0)index=i;
                break;
            }
            if(_dialogs==null)
            {
                Plugin.Logger.LogWarning("Match Preparation cannot find FM's modal layer.");
                return;
            }
            document.Insert(index,_root);
            _suspended=false;
            _root.SetEnabled(true);
            if(!YieldToDialog())_root.Focus();
            if(!_loading&&_fixture!=null)Render();
        }
        internal bool YieldToDialog()
        {
            if(!Attached)return false;
            bool blocked=DialogOpen;
            if(blocked==_suspended)
            {
                // FM builds the controls after attaching the dialog. Let FM
                // select its own focus first. Never auto-select a primary action.
                if(blocked&&_pendingDialogFocus!=null)
                {
                    var dialog=_pendingDialogFocus;
                    if(_root.focusController.focusedElement!=null||dialog.parent?.Pointer!=_dialogs.Pointer)
                        _pendingDialogFocus=null;
                    else if(dialog.worldBound.width>0&&dialog.worldBound.height>0)
                    {
                        // Save before quitting has three choices. Its No
                        // button discards progress. Prefer Cancel there.
                        var cancel=dialog.Q<Button>("buttons-button-tertiary-default")
                            ??dialog.Q<Button>("buttons-button-secondary-default")
                            ??dialog.Q<Button>("button-secondary-label");
                        if(cancel?.canGrabFocus==true)cancel.Focus();
                        _pendingDialogFocus=null;
                    }
                }
                return blocked;
            }
            _suspended=blocked;
            if(blocked)
            {
                var panel=_root.panel;
                var capture=PointerCaptureHelper.GetCapturingElement(panel,PointerId.mousePointerId)?.TryCast<VisualElement>();
                if(capture!=null&&_root.Contains(capture))
                {
                    PointerCaptureHelper.ReleasePointer(panel,PointerId.mousePointerId);
                    PointerCaptureHelper.ProcessPointerCapture(panel,PointerId.mousePointerId);
                }
                var focus=_root.focusController.focusedElement?.TryCast<VisualElement>();
                if(focus!=null&&(focus.Pointer==_root.Pointer||_root.Contains(focus)))focus.Blur();
                // FM's modal layer supplies the backdrop. Keep the populated
                // board and its menu in the layout while yielding input.
                _root.SetEnabled(false);
                _pendingDialogFocus=_dialogs.ElementAt(_dialogs.childCount-1);
            }
            else
            {
                _pendingDialogFocus=null;
                _root.SetEnabled(true);
                _root.Focus();
            }
            return blocked;
        }
        internal bool Attached=>_root.panel!=null;
        internal void Close(){StopLive();_root.RemoveFromHierarchy();}
        internal void Loading()
        {
            StopLive();_loading=true;HideMenu();_root.Clear();
            var row=Row(_root,54);
            Text(row,"Reading tactics from FM27…",18,Color.white);
            Control(row,"Close",_close);
        }
        internal void Show(BoardFixture fixture)
        {
            StopLive();_loading=false;
            var view=fixture.Default;
            if(_prediction?.Key!=fixture.Key)_rosterHome=fixture.ManagerTeam!=fixture.Home.Index;
            if(_prediction?.Key!=fixture.Key)_home=fixture.Home.Index==fixture.ManagerTeam;
            else if(_fixture.View==fixture.View||fixture.Alternatives.ContainsKey(_fixture.View))view=_fixture.View;
            _fixture=fixture.Alternatives.GetValueOrDefault(view)??fixture;
            if(_prediction?.Key!=fixture.Key)ChoosePhase();
            _selected=_prediction?.Key==fixture.Key&&_selected!=null
                ?_fixture.Home.Players.Concat(_fixture.Away.Players).FirstOrDefault(p=>p.Index==_selected.Index):null;
            _prediction=fixture;
            Render();
        }
        private void ChoosePhase()
        {
            _phase=0;
            _zone=-1;
        }
        private void Changed()
        {
            _undo.SetEnabled(Plan.CanUndo);_reset.SetEnabled(CanReset);
            if(_editing)return;
            if(string.IsNullOrEmpty(_fixture.Career))
            {
                Notice("Edits last until you close this board.");
                return;
            }
            try{_settings.Save(Key,JsonSerializer.Serialize(Plan));}
            catch(Exception e){Notice("Cannot store changes on this Mac.");Plugin.Logger.LogWarning(e.Message);}
        }
        private bool Ours=>_home==(_fixture.Home.Index==_fixture.ManagerTeam);
        private static string Phase(int phase,bool attacking)=>phase<0?"Overview":
            (attacking?new[]{"Build-up","Progression","Final Third"}:new[]{"High Press","Mid Block","Low Block"})[phase];
        private static Color BadgeColor(string position)=>position switch
        {
            "GK"=>new(.25f,.24f,.36f),
            "DL" or "DR" or "DC"=>new(.015f,.445f,.435f),
            "DM" or "WBL" or "WBR"=>new(.06f,.43f,.25f),
            "ML" or "MR" or "MC"=>new(.04f,.22f,.46f),
            "AML" or "AMR" or "AMC"=>new(.37f,.07f,.48f),
            "ST" or "STR" or "STL"=>new(.55f,.07f,.35f),
            _=>new(.23f,.25f,.29f)
        };
        private void Pitch(VisualElement pitch)
        {
            var labels=new Dictionary<BoardPlayer,(Label number,Label role,Label name)>();
            var positions=_live?new Dictionary<BoardPlayer,Spot>():_editing?_pause.Positions():_fixture.Anchors(_home,_phase,_zone,Plan);
            var captions=new Dictionary<BoardPlayer,Spot>();
            foreach(var team in new[]{_fixture.Home,_fixture.Away})
            foreach(var player in team.Players)
            {
                if(!_live&&!positions.ContainsKey(player))continue;
                bool home=team==_fixture.Home,attack=Attack(home);
                var number=PlotLabel(pitch,player.Number??(_engine?"—":(team.Players.IndexOf(player)+1)+"*"),Color.white,13);
                number.style.backgroundColor=new StyleColor(home?Blue:Red);
                Border(number,1,Hairline,6);
                number.style.borderBottomLeftRadius=number.style.borderBottomRightRadius=number.style.borderTopRightRadius=0;
                number.style.unityFontStyleAndWeight=FontStyle.Bold;
                var role=PlotLabel(pitch,player.RoleLabel(attack),player.RoleConflict(attack)!=null?Amber:Color.white,14);
                role.style.backgroundColor=new StyleColor(BadgeColor(player.Position(attack)));
                Border(role,1,Hairline,6);
                role.style.borderBottomLeftRadius=role.style.borderBottomRightRadius=role.style.borderTopLeftRadius=0;
                role.style.unityFontStyleAndWeight=FontStyle.Bold;
                var name=PlotLabel(pitch,player.Caption,Color.white,14);
                Fill(name,new(.015f,.03f,.04f,.94f));
                Border(name,1,Hairline,6);
                name.style.borderTopLeftRadius=name.style.borderTopRightRadius=0;
                if(!_roles)
                {
                    role.style.display=DisplayStyle.None;
                    number.style.borderTopRightRadius=6;
                }
                if(!_names)
                {
                    name.style.display=DisplayStyle.None;
                    number.style.borderBottomLeftRadius=role.style.borderBottomRightRadius=6;
                    if(!_roles)number.style.borderBottomRightRadius=6;
                }
                if(_live)number.style.display=role.style.display=name.style.display=DisplayStyle.None;
                labels[player]=(number,role,name);
            }
            float Width()=>pitch.contentRect.width;
            float Height()=>pitch.contentRect.height;
            Vector2 Pixel(Spot s)=>new(s.X*Width(),s.Y*Height());
            Spot Fraction(Vector2 v)=>new(Math.Clamp(v.x/Width(),0,1),Math.Clamp(v.y/Height(),0,1));
            float LabelWidth()=>BoardFixture.MarkerWidth(Width(),_names,_roles);
            float labelSize=0;
            void Layout()
            {
                if(Width()<100||Height()<100)return;
                captions=BoardFixture.Captions(positions,Width(),Height(),_names,_roles);
                float width=LabelWidth();
                foreach(var (p,(number,role,name)) in labels)
                {
                    if(!captions.TryGetValue(p,out var pos))continue;
                    var pt=Pixel(pos);
                    float tab=_roles?(width<=90?29:34):width,half=BoardFixture.MarkerHeight(Width(),_names)/2;
                    void PositionLabel(Label label,float x,float y,float w)
                    {
                        label.style.left=x;label.style.top=y;
                        label.style.width=w;label.style.height=_names?half:2*half;
                    }
                    float left=pt.x-width/2;
                    PositionLabel(number,left,pt.y-half,tab);
                    PositionLabel(role,left+tab,pt.y-half,width-tab);
                    PositionLabel(name,left,pt.y,width);
                    if(_names&&labelSize!=width)
                    {
                        name.style.fontSize=14;
                        float measured=name.MeasureTextSize(p.Caption,0,VisualElement.MeasureMode.Undefined,
                            0,VisualElement.MeasureMode.Undefined).x;
                        if(measured>width-6)name.style.fontSize=Math.Max(10,14*(width-7)/measured);
                    }
                    Fill(name,p==_selected?new(.14f,.11f,.02f):new(.015f,.03f,.04f,.94f));
                    var edge=new StyleColor(p==_selected?Inks[1]:Hairline);
                    foreach(var label in new[]{name,number,role})
                        label.style.borderLeftColor=label.style.borderRightColor=label.style.borderTopColor=label.style.borderBottomColor=edge;
                    number.style.color=new StyleColor(p==_selected?Inks[1]:Color.white);
                    name.style.color=new StyleColor(p==_selected?Inks[1]:Color.white);
                }
                if(captions.Count!=0)labelSize=width;
                pitch.MarkDirtyRepaint();
            }
            pitch.RegisterCallback((EventCallback<GeometryChangedEvent>)(_=>Layout()));
            Drawing preview=null;
            Spot? anchor=null;
            pitch.style.backgroundColor=new StyleColor(new Color(.04f,.245f,.19f));
            pitch.generateVisualContent=(Action<MeshGenerationContext>)(ctx=>{
                float w=Width(),h=Height();
                if(w<100||h<100)return;
                var pen=ctx.painter2D;
                Grass(pen,w,h);
                if(!_engine&&_zone>=0)
                {
                    var ball=Pixel(new Projection(true,_phase,_zone).Ball(_home));
                    Dot(pen,ball,8,new(.01f,.1f,.1f));
                    Dot(pen,ball,6,Color.white);
                    Dot(pen,ball,3,new(.01f,.1f,.1f));
                }
                if(!_live)foreach(var drawing in Plan.Drawings)Stroke(pen,drawing,Pixel);
                if(preview!=null)Stroke(pen,preview,Pixel);
                if(anchor is Spot point)Dot(pen,Pixel(point),5,Inks[_ink]);
                foreach(var (player,location) in captions)
                {
                    var at=Pixel(positions[player]);
                    var color=_fixture.Home.Players.Contains(player)?Blue:Red;
                    var badge=Pixel(location);
                    if((badge-at-new Vector2(0,_names?BoardFixture.MarkerHeight(w)/4:0)).sqrMagnitude<.05f)continue;
                    PathLine(pen,new(1,1,1,.7f),1.25f,at,badge);
                    Dot(pen,at,6,player==_selected?Inks[1]:Color.white);
                    Dot(pen,at,4.5f,color);
                }
            });
            BoardPlayer Hit(Vector2 pt)=>
                positions.Keys.FirstOrDefault(p=>(Pixel(positions[p])-pt).sqrMagnitude<=81)
                        ??captions.Keys.FirstOrDefault(p=>{
                        var delta=Pixel(captions[p])-pt;
                        return Math.Abs(delta.x)<=LabelWidth()/2&&Math.Abs(delta.y)<=BoardFixture.MarkerHeight(Width(),_names)/2;
                    });
            if(_engine)
            {
                var overlay=new VisualElement{pickingMode=PickingMode.Ignore};
                Cover(overlay);pitch.Add(overlay);
                Spot? ball=_editing?_pause.Frame.Ball:null;
                overlay.generateVisualContent=(Action<MeshGenerationContext>)(ctx=>{
                    if(ball is not Spot at)return;
                    var pen=ctx.painter2D;
                    Dot(pen,Pixel(at),9,Night);
                    Dot(pen,Pixel(at),7,Inks[1]);
                    Dot(pen,Pixel(at),4,Color.white);
                    Dot(pen,Pixel(at),2,Night);
                });
                if(_live)
                {
                    pitch.RegisterCallback((EventCallback<PointerDownEvent>)(e=>{
                        if(e.button!=0)return;
                        e.StopPropagation();
                        var player=Hit(e.localPosition);
                        if(player!=null)Select(player,_fixture.Home.Players.Contains(player));
                    }));
                    _applyLive=(frame,reason)=>{
                        _matchClock.text=frame==null?"Live pitch":"Engine  "+frame.Clock;
                        _liveStatus.text=frame==null?reason:Direction(frame);
                        _liveStatus.style.color=new StyleColor(frame==null?Amber:Mint);
                        if(frame==null&&ball==null)return;
                        if(frame!=null&&_engineSize!=frame.Size)
                        {
                            _engineSize=frame.Size;
                            FitPitch(pitch,pitch.parent.contentRect);
                        }
                        if(frame==null||ball==null)
                        {
                            foreach(var (number,role,name) in labels.Values)
                            {
                                number.style.display=frame!=null?DisplayStyle.Flex:DisplayStyle.None;
                                role.style.display=frame!=null&&_roles?DisplayStyle.Flex:DisplayStyle.None;
                                name.style.display=frame!=null&&_names?DisplayStyle.Flex:DisplayStyle.None;
                            }
                        }
                        else if(ball==frame.Ball&&positions.All(x=>frame.Points[x.Key]==x.Value))return;
                        ball=frame?.Ball;
                        positions=frame?.Points??new();
                        Layout();overlay.MarkDirtyRepaint();
                    };
                    return;
                }
            }
            // Pointer events from a detached pitch must never mutate a
            // different plan after a mode change or a resumed match.
            var gesturePlan=Plan;
            bool Editable()=>pitch.panel!=null&&!_suspended&&!DialogOpen&&!_live&&ReferenceEquals(Plan,gesturePlan);
            Vector2? start=null;
            BoardPlayer dragged=null;
            Spot origin=default;
            void Drag(Vector2 pt)
            {
                if(start is not Vector2 from)return;
                var gesture=new BoardDrag(from.x,from.y);
                if(!gesture.Started(pt.x,pt.y))
                {
                    if(dragged!=null){positions[dragged]=origin;Layout();}
                    preview=null;pitch.MarkDirtyRepaint();
                    return;
                }
                if(dragged!=null)
                {
                    var s=gesture.Destination(origin,pt.x,pt.y,Width(),Height());
                    positions[dragged]=s;
                    Layout();
                }
                else if(_tool!="Move")
                {
                    preview=new(_tool,_ink,Fraction(from),Fraction(pt));
                    pitch.MarkDirtyRepaint();
                }
            }
            pitch.RegisterCallback((EventCallback<PointerDownEvent>)(e=>{
                if(e.button!=0||start!=null||!Editable())return;
                Vector2 pt=e.localPosition;
                if(_tool=="Zones")
                {
                    (_phase,_zone)=BoardPitch.ZoneAt(Fraction(pt),_home);
                    _tool="Move";
                    e.StopPropagation();Render();return;
                }
                if(_tool=="Erase")
                {
                    Plan.Erase(new(pt.x,pt.y),Width(),Height());Changed();pitch.MarkDirtyRepaint();return;
                }
                if(_tool=="Move")
                {
                    dragged=Hit(pt);
                    if(dragged==null)return;
                    origin=positions[dragged];
                }
                else if(anchor is Spot first){pt=Pixel(first);anchor=null;}
                start=pt;
                PointerCaptureHelper.CapturePointer(pitch.Cast<IEventHandler>(),e.pointerId);
                e.StopPropagation();
            }));
            pitch.RegisterCallback((EventCallback<PointerCaptureOutEvent>)(_=>{
                if(start==null)return;
                if(dragged!=null)positions[dragged]=origin;
                preview=null;start=null;dragged=null;
                Layout();
            }));
            pitch.RegisterCallback((EventCallback<PointerMoveEvent>)(e=>Drag(e.localPosition)));
            pitch.RegisterCallback((EventCallback<PointerUpEvent>)(e=>{
                if(e.button!=0||start==null||!Editable())return;
                Drag(e.localPosition);
                if(dragged!=null)
                {
                    if(origin!=positions[dragged]){Plan.Move(dragged.Key,positions[dragged]);Changed();}
                    _selected=dragged;_rosterHome=_fixture.Home.Players.Contains(dragged);
                    if(origin==positions[dragged])_collapsed=false;
                    ProfileCard();Layout();
                }
                else if(preview!=null){Plan.Add(preview);Changed();}
                else anchor=Fraction(start.Value);
                preview=null;start=null;dragged=null;
                PointerCaptureHelper.ReleasePointer(pitch.Cast<IEventHandler>(),e.pointerId);
                pitch.MarkDirtyRepaint();
                e.StopPropagation();
            }));
        }

        private static void Stroke(Painter2D pen,Drawing drawing,Func<Spot,Vector2> pixel)
        {
            var color=Inks[drawing.Ink];
            var a=pixel(drawing.From);var b=pixel(drawing.To);
            if(drawing.Tool=="Run")
            {
                var unit=(b-a).normalized;
                float length=(b-a).magnitude;
                for(float t=0;t<length;t+=16)PathLine(pen,color,3,a+unit*t,a+unit*Math.Min(t+9,length));
            }
            else if(drawing.Tool=="Curve")
            {
                pen.strokeColor=color;pen.lineWidth=3;pen.BeginPath();pen.MoveTo(a);
                for(int i=1;i<=32;i++)pen.LineTo(pixel(drawing.At(i/32f)));
                pen.Stroke();
            }
            else PathLine(pen,color,3,a,b);
            if(drawing.Tool=="Line")return;
            var direction=(b-pixel(drawing.At(.95f))).normalized;
            var normal=new Vector2(-direction.y,direction.x);
            foreach(int side in new[]{-1,1})PathLine(pen,color,3,b,b-direction*15+normal*(side*8));
        }

        private void Grass(Painter2D pen,float w,float h)
        {
            Color white=new(.9f,1,.95f,.86f);
            for(int i=0;i<12;i+=2)
            {
                float x=w*(i+.5f)/12;
                PathLine(pen,new(1,1,1,.04f),w/12,new(x,0),new(x,h));
            }
            var size=PitchSize;
            Vector2 Field(float x,float y)
            {
                var point=BoardPitch.Plot(x,y);
                return new(point.X*w,point.Y*h);
            }
            int third=_home?_phase:2-_phase;
            int lane=_zone<0?-1:_home?_zone:2-_zone;
            if(!_engine&&_phase>=0)
            {
                float y=lane<0?0:lane/3f,x=(third+.5f)/3;
                PathLine(pen,new(.25f,.82f,.45f,_zone>=0?.24f:.115f),.95f*w/3,
                    Field(x,y),Field(x,lane<0?1:y+1f/3));
            }
            for(int i=1;!_engine&&i<=2;i++)
            {
                var grid=new Color(.73f,1,.8f,_tool=="Zones"?.8f:.12f);
                PathLine(pen,grid,1,Field(i/3f,0),Field(i/3f,1));
                if(_tool=="Zones")PathLine(pen,grid,1,Field(0,i/3f),Field(1,i/3f));
                else if(_phase>=0)PathLine(pen,grid,1,Field(third/3f,i/3f),Field((third+1)/3f,i/3f));
            }
            // Draw every marking in pitch metres. Scale the two axes together
            // with the FM coordinates, including the ends of the penalty arc.
            float length=size.Length,half=size.Width/2;
            Vector2 Metres(float x,float y)=>Field(x/length,.5f+y/size.Width);
            void Line(float x,float y,float u,float v)=>PathLine(pen,white,1.2f,Metres(x,y),Metres(u,v));
            void ArcLine(int steps,Func<float,Vector2> sample)
            {
                pen.strokeColor=white;pen.lineWidth=1.2f;pen.BeginPath();pen.MoveTo(sample(0));
                for(int i=1;i<=steps;i++)pen.LineTo(sample((float)i/steps));
                pen.Stroke();
            }
            Line(0,-half,length,-half);Line(0,half,length,half);
            Line(length/2,-half,length/2,half);
            ArcLine(96,t=>Metres(length/2+BoardPitch.Radius*MathF.Cos(t*2*MathF.PI),BoardPitch.Radius*MathF.Sin(t*2*MathF.PI)));
            Dot(pen,Metres(length/2,0),3,white);
            foreach(int end in new[]{0,1})
            {
                float X(float x)=>end==0?x:length-x;
                Line(X(0),-half,X(0),half);
                foreach(int sign in new[]{-1,1})
                    ArcLine(12,t=>Metres(X(MathF.Cos(t*MathF.PI/2)),sign*(half-MathF.Sin(t*MathF.PI/2))));
                void Area(float depth,float span)
                {
                    Line(X(0),-span,X(depth),-span);Line(X(depth),-span,X(depth),span);
                    Line(X(depth),span,X(0),span);
                }
                Area(BoardPitch.Box,BoardPitch.Box+BoardPitch.Goal/2);
                Area(BoardPitch.Six,BoardPitch.Six+BoardPitch.Goal/2);
                Area(-1.8f,BoardPitch.Goal/2);
                Dot(pen,Metres(X(BoardPitch.Penalty),0),3,white);
                ArcLine(32,t=>{var s=BoardPitch.ArcPoint(t);return Metres(X(s.X),s.Y);});
            }
        }
    }
}
