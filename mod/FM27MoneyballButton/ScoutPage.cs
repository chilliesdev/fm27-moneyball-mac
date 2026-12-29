using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UIElements;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Image = UnityEngine.UIElements.Image;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage : IDisposable
{
    private static bool Light;
    private static Color Base=>Light?new(.945f,.95f,.97f):new(.057f,.061f,.078f);
    private static Color Surface=>Light?new(.86f,.89f,.93f):new(.11f,.115f,.135f);
    private static Color Line=>Light?new(.58f,.62f,.7f):new(.31f,.32f,.36f);
    private static Color Muted=>Light?new(.27f,.32f,.4f):new(.75f,.76f,.8f);
    private static Color Accent=>Light?new(.39f,.12f,.66f):new(.92f,.54f,1f);
    private static Color Active=>Light?new(.81f,.72f,1):new(.42f,.04f,.78f);
    private static Color Bright=>Light?new(.015f,.39f,.25f):new(.29f,.9f,.67f);
    private static Color White=>Light?new(.08f,.09f,.14f):Color.white;
    private static Color Panel=>Light?Color.white:new(.18f,.19f,.22f);
    private static readonly Color Clear=Color.clear;
    private static TextElement _navSample;
    internal readonly ScoutState State;
    internal Action OpenPreparation;
    private Dictionary<string,object> Opt=>State.Options;
    private readonly VisualElement _page=new(){name="moneyball-stats"};
    private readonly VisualElement _navigation;
    private readonly List<(VisualElement element,StyleFloat opacity)> _covered=new();
    private readonly VisualElement _surface=new();
    private readonly Dictionary<string,Vector2> _scrollPositions=new();
    private readonly Dictionary<string,ScrollView> _lists=new();
    private string _notice;
    private bool Compact=>_page.worldBound.width<1460;
    private TextField _search;
    internal void Notify(string text)
    {
        _notice=text;
        if(_info!=null)_info.text=text;
    }
    internal bool OwnsNavigation(VisualElement target)=>_navigation!=null && target!=null &&
        (_navigation.Pointer==target.Pointer || _navigation.Contains(target));
    private readonly Action _request,_close;
    private readonly Action<string> _profile;
    private readonly bool _embedded;
    private JsonElement _data;
    private VisualElement _popup;
    private Vector2 _menuPosition;
    private float _menuWidth;
    private Label _info,_status;
    internal void Progress(string message)
    {
        if(_status!=null&&_status.text!=message)_status.text=message;
    }
    internal bool Editing=>_hintSource!=null || _popup!=null || State.View is "Filters" or "Scoring" or "Views" || _typing || Time.unscaledTime<_interactingUntil;
    private float _interactingUntil;
    private bool _typing;

    internal ScoutPage(VisualElement slot,ScoutState state,Action request,Action close,Action<string> profile,bool embedded,VisualElement secondary)
    {
        Light=ScoutState.Saved.GetValueOrDefault("light")=="1";
        State=state;
        State.Sync();
        if(!embedded&&state.Image==""&&state.View=="Rankings"&&!Opt.ContainsKey("columns"))RestoreColumns(State.Group);
        _request=request;
        _close=close;
        _profile=profile;
        _offset=new Vector2(0,state.Scroll);
        _lastTable=state.Group+state.Page;
        _embedded=embedded;
        // Use the game's second navigation row and leave its shortcuts accessible.
        var tabs=secondary?.Q<VisualElement>("SecondaryNavigationBarTabs");
        if(!embedded && tabs!=null && tabs.worldBound.xMax-secondary.worldBound.xMin>800)
        {
            _navigation=Row(secondary,0);
            Cover(_navigation);
            _navigation.style.right=Math.Max(0,secondary.worldBound.xMax-tabs.worldBound.xMax);
            // Retain the actual game gradient and the shortcuts to the right.
            foreach(var item in new[]{tabs,secondary.Q<VisualElement>("PhoneSwitch")?.parent})
            {
                if(item==null)continue;
                _covered.Add((item,item.style.opacity));
                item.style.opacity=0;
            }
            _navigation.style.paddingLeft=12;
            _navigation.style.overflow=Overflow.Hidden;
        }
        Cover(_surface);
        _surface.style.backgroundColor=new StyleColor(Base);
        _surface.style.overflow=Overflow.Hidden;
        slot.Add(_surface);
        if(!embedded)
        {
            var address=slot.panel?.visualTree?.Q<VisualElement>("background_image")?.TryCast<SI.UI.Image>()?.m_imageAddressableID;
            if(!string.IsNullOrEmpty(address))
            {
                var wallpaper=new SI.UI.Image{pickingMode=PickingMode.Ignore,scaleMode=ScaleMode.ScaleAndCrop};
                Cover(wallpaper);
                _surface.Add(wallpaper);
                wallpaper.SetImage(address,null);
                wallpaper.RegisterCallback((EventCallback<DetachFromPanelEvent>)(_=>wallpaper.ClearImage()));
            }
        }
        Cover(_page);
        _page.style.backgroundColor=new StyleColor(embedded?Base:new Color(.035f,.038f,.052f,.39f));
        _page.style.paddingTop=9;
        _page.style.paddingBottom=18;
        _page.style.paddingLeft=_page.style.paddingRight=embedded?12:36;
        _page.style.overflow=Overflow.Hidden;
        _page.focusable=true;
        // Let the click finish before replacing a table with new live results.
        _page.RegisterCallback((EventCallback<PointerDownEvent>)(e=>{
            HideHint();
            _interactingUntil=Time.unscaledTime+.6f;
            _shiftSort=e.shiftKey||UnityEngine.InputSystem.Keyboard.current?.shiftKey.isPressed==true;
            _menuPosition=e.localPosition;
            var item=e.target.TryCast<VisualElement>();
            if(_suggestions!=null && item!=null && !_suggestions.Contains(item) && !_search.Contains(item))
                HideSuggestions();
            while(item!=null&&item.Pointer!=_page.Pointer)
            {
                if(item.TryCast<Button>()!=null)
                {
                    _menuWidth=item.worldBound.width;
                    _menuPosition=item.worldBound.min-_page.worldBound.min+new Vector2(0,item.worldBound.height);
                    break;
                }
                item=item.parent;
            }
        }),TrickleDown.TrickleDown);
        _page.RegisterCallback((EventCallback<KeyDownEvent>)(e=>{
            if(e.keyCode==KeyCode.Escape)
            {
                e.StopPropagation();
                if(_popup!=null)Dismiss();
                else if(State.View is "Filters" or "Views" or "Scoring")Finish(false);
                else if(_typing)Dismiss();
                else if(!Travel(false))_close();
                return;
            }
            if(_search!=null && _popup==null && (e.ctrlKey||e.commandKey) && e.keyCode==KeyCode.F)
            {
                e.StopPropagation();_search.Focus();_search.SelectAll();return;
            }
            if(_popup!=null||_typing)return;
            if(e.character=='?'||e.shiftKey&&e.keyCode==KeyCode.Slash){e.StopPropagation();Help();return;}
            if(e.keyCode==KeyCode.Slash&&_search!=null){e.StopPropagation();_search.Focus();_search.SelectAll();return;}
            if(State.Image!=""&&!_embedded&&_data.Num("rowNumber")!=null&&e.keyCode is KeyCode.LeftArrow or KeyCode.RightArrow)
            {e.StopPropagation();StepPlayer(e.keyCode==KeyCode.RightArrow);return;}
            if((State.View=="Rankings"||State.View=="Scatter"&&State.On("split"))&&e.keyCode is KeyCode.PageDown or KeyCode.PageUp)
            {
                var next=Math.Clamp(State.Page+(e.keyCode==KeyCode.PageDown?1:-1),0,
                    Math.Max(0,(int)((_data.Num("count")??0)-1)/30));
                if(next!=State.Page){State.Page=next;Refresh();}
                e.StopPropagation();
            }
        }));
        _surface.Add(_page);
        _page.Focus();
        Text(Row(_page,56),"Reading FM27 player statistics…",17,Muted);
    }

    private static void FitView(VisualElement host,VisualElement content,ref Viewport current)
    {
        if(host.panel==null||host.layout.width<=0||host.layout.height<=0)return;
        var panel=host.panel.visualTree.worldBound;
        var next=Viewport.For(panel.width,host.layout.width,host.layout.height,Screen.width);
        if(current==next)return;
        current=next;
        var s=content.style;
        s.transformOrigin=new TransformOrigin(0,0,0);
        s.scale=new Scale(new Vector3(next.Scale,next.Scale,1));
        s.width=next.Width;
        s.height=next.Height;
        s.right=s.bottom=StyleKeyword.Auto;
    }

    private static void Cover(VisualElement v)
    {
        v.style.position=Position.Absolute;
        v.style.left=v.style.right=v.style.top=v.style.bottom=0;
    }
    private static void Border(VisualElement v,float width,Color color,float radius=4)
    {
        var s=v.style;
        s.borderBottomWidth=s.borderLeftWidth=s.borderRightWidth=s.borderTopWidth=width;
        s.borderBottomLeftRadius=s.borderBottomRightRadius=s.borderTopLeftRadius=s.borderTopRightRadius=radius;
        s.borderBottomColor=s.borderLeftColor=s.borderRightColor=s.borderTopColor=new StyleColor(color);
    }
    private static void Grow(VisualElement v,float weight=1)
    {
        v.style.flexGrow=weight;
        v.style.flexBasis=0;
        v.style.minWidth=0;
    }
    private static VisualElement Row(VisualElement host,float height,bool wrap=false)
    {
        var v=new VisualElement();
        v.style.flexDirection=FlexDirection.Row;
        v.style.alignItems=Align.Center;
        if(wrap) v.style.flexWrap=Wrap.Wrap;
        if(height>0) v.style.height=height;
        v.style.flexShrink=0;
        host.Add(v);
        return v;
    }
    private static VisualElement Box(VisualElement host,float weight=1)
    {
        var box=new VisualElement();
        Grow(box,weight);
        Border(box,1,Line,7);
        box.style.alignSelf=Align.Stretch;
        box.style.marginLeft=box.style.marginRight=4;
        box.style.paddingLeft=box.style.paddingRight=12;
        box.style.paddingTop=box.style.paddingBottom=7;
        box.style.backgroundColor=new StyleColor(Light?Color.white:new Color(.049f,.052f,.067f,.91f));
        box.style.overflow=Overflow.Hidden;
        host.Add(box);
        return box;
    }
    private static void Truncate(TextElement v)
    {
        v.enableRichText=false;
        v.style.overflow=Overflow.Hidden;
        v.style.textOverflow=TextOverflow.Ellipsis;
        v.style.whiteSpace=WhiteSpace.NoWrap;
    }
    private static Label Text(VisualElement host,string value,float size,Color color,float width=0)
    {
        var v=new Label(value){pickingMode=PickingMode.Ignore};
        Truncate(v);
        Font(v,BodyFont);
        v.style.fontSize=size;
        v.style.color=new StyleColor(color);
        v.style.unityTextAlign=TextAnchor.MiddleLeft;
        v.style.marginLeft=v.style.marginRight=4;
        if(width>0) v.style.width=width; else Grow(v);
        host.Add(v);
        return v;
    }
    private static Label Title(VisualElement host,string title)
    {
        var label=Text(Row(host,31),title,16,Accent);
        if(_navSample!=null) label.style.unityFontDefinition=new StyleFontDefinition(_navSample.resolvedStyle.unityFontDefinition);
        return label;
    }
    private static Button Button(string text,Action click,bool selected=false,float height=31,bool flat=false)
    {
        var b=new Button((Action)(()=>{try{click();}catch(Exception e){Plugin.Logger.LogError(e);}}))
            {text=text,focusable=false,tooltip=text};
        Clickable(b);
        Truncate(b);
        Font(b,BodyFont);
        var s=b.style;
        if(text.EndsWith("▾")||text.EndsWith("⌄"))
        {
            var caption=text[..^1].TrimEnd();
            b.text="";
            b.tooltip=caption;
            var textLabel=new Label(caption){pickingMode=PickingMode.Ignore};
            Truncate(textLabel);
            textLabel.style.flexShrink=1;
            Font(textLabel,BodyFont);
            textLabel.style.fontSize=15;
            textLabel.style.color=new StyleColor(White);
            textLabel.style.unityTextAlign=TextAnchor.MiddleLeft;
            textLabel.style.height=height-4;
            b.Add(textLabel);
            var v=new VisualElement{pickingMode=PickingMode.Ignore};
            v.style.position=Position.Absolute;v.style.width=12;v.style.height=10;
            v.style.right=8;v.style.top=(height-12)/2;
            v.generateVisualContent=(Action<MeshGenerationContext>)(ctx=>{
                PathLine(ctx.painter2D,White,1.5f,new(1,2),new(6,7));
                PathLine(ctx.painter2D,White,1.5f,new(6,7),new(11,2));
            });
            b.Add(v);
        }
        s.fontSize=15;
        s.unityTextAlign=TextAnchor.MiddleCenter;
        s.height=height;
        s.marginLeft=s.marginRight=3;
        s.marginTop=s.marginBottom=1;
        s.paddingLeft=s.paddingRight=flat?4:10;
        if(b.text!=text){s.paddingRight=31;s.flexDirection=FlexDirection.Row;s.alignItems=Align.Center;s.justifyContent=Justify.FlexStart;}
        s.paddingTop=s.paddingBottom=0;
        s.flexShrink=0;
        Border(b,flat?0:1,selected?Accent:Line,3);
        var normal=flat?Clear:selected?Active:Panel;
        s.backgroundColor=new StyleColor(normal);
        s.color=new StyleColor(White);
        b.RegisterCallback((EventCallback<MouseEnterEvent>)(_=>s.backgroundColor=new StyleColor(selected?Active:Light?new Color(.8f,.81f,.95f):flat?new Color(1,1,1,.11f):new Color(.43f,.29f,.65f,.65f))));
        b.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>s.backgroundColor=new StyleColor(normal)));
        return b;
    }
    private static Button Add(VisualElement host,string text,Action click,bool selected=false)
    {
        var b=Button(text,click,selected);
        host.Add(b);
        return b;
    }
    internal static Button Nav(string label,Action click,bool main)
    {
        var b=Button(label,click,false,main?31:24,true);
        var s=b.style;
        s.alignSelf=Align.Center;
        Border(b,0,Clear,0);
        // Reserve equal space above and below so the active underline
        // never shifts the baseline relative to FM's own buttons.
        s.borderTopWidth=s.borderBottomWidth=main?3:2;
        s.fontSize=14;
        s.marginTop=s.marginBottom=0;
        s.marginLeft=s.marginRight=2;
        s.paddingLeft=s.paddingRight=main?4:7;
        if(!main)SecondaryStyle(b,false);
        return b;
    }
    internal static void SecondaryStyle(Button tab,bool selected)
    {
        tab.style.color=new StyleColor(selected?Color.white:new Color(.81f,.82f,.86f));
        tab.style.borderBottomColor=new StyleColor(selected?Color.white:Clear);
    }
    internal static void MatchNav(Button tab,TextElement sample,bool active)
    {
        _navSample=sample;
        var r=sample.resolvedStyle;
        tab.style.unityFontDefinition=new StyleFontDefinition(r.unityFontDefinition);
        tab.style.fontSize=r.fontSize;
        tab.style.color=new StyleColor(r.color);
        tab.style.borderBottomColor=new StyleColor(active?r.color:Clear);
    }
    private static ScrollView Scroll(VisualElement host)
    {
        // FM panels can lack Unity’s default text settings for wheel events.
        var list=new ScrollView(ScrollViewMode.Vertical){mouseWheelScrollSize=24};
        list.style.flexGrow=1;
        list.style.minHeight=0;
        var scroller=list.verticalScroller;
        list.horizontalScrollerVisibility=ScrollerVisibility.Hidden;
        list.verticalScrollerVisibility=ScrollerVisibility.Auto;
        scroller.style.marginLeft=3;
        scroller.style.width=scroller.style.minWidth=scroller.style.maxWidth=5;
        scroller.style.overflow=Overflow.Hidden;
        scroller.style.backgroundColor=new StyleColor(Base);
        scroller.lowButton.style.display=scroller.highButton.style.display=DisplayStyle.None;
        var slider=scroller.slider;
        foreach(var part in new VisualElement[]{scroller,slider,slider.Q<VisualElement>("unity-drag-container"),
            slider.Q<VisualElement>("unity-tracker"),slider.Q<VisualElement>("unity-dragger-border"),
            slider.Q<VisualElement>("unity-dragger")})
        {
            if(part==null)continue;
            part.style.backgroundColor=new StyleColor(Clear);
            part.style.backgroundImage=new StyleBackground(StyleKeyword.None);
            part.style.paddingLeft=part.style.paddingRight=0;
            part.style.marginLeft=part==scroller?3:0;part.style.marginRight=0;
            part.style.minWidth=0;part.style.width=part.style.maxWidth=5;
            Border(part,0,Clear);
        }
        var thumb=scroller.Q<VisualElement>("unity-dragger");
        if(thumb!=null)
        {
            thumb.style.backgroundColor=new StyleColor(Light?Muted:new Color(1,1,1,.34f));
            thumb.style.left=0;
            Border(thumb,0,Clear,4);
        }
        host.Add(list);
        return list;
    }

    private ScrollView Remember(VisualElement host,string key)
    {
        var list=Scroll(host);
        _lists[key]=list;
        if(_scrollPositions.TryGetValue(key,out var saved)&&saved.y>0)
            list.contentContainer.RegisterCallback((EventCallback<GeometryChangedEvent>)(_=>{
                if(saved.y>0){list.scrollOffset=saved;saved=Vector2.zero;}
            }));
        return list;
    }
    private string _lastTable;
    private Vector2 _offset;
    private ScrollView _table;
    private void Reset()
    {
        if(_table!=null){_offset=_table.scrollOffset;_table=null;}
        foreach(var (key,list) in _lists)_scrollPositions[key]=list.scrollOffset;
        _lists.Clear();
        _images.Clear();
        _currencyFields.Clear();_inputs.Clear();_afterInput=null;_suggestions=null;_searchPending=false;
        _picker=null;_pickerRender=null;_search=null;_metricSearch=null;_filterMetrics=null;
        _info=_status=null;_pointRequest=null;_pointReady=null;
        HideHint();_fades.Clear();
        _page.Clear();
        _navigation?.Clear();
        _popup=null;
        _typing=false;
    }
    public void Dispose()
    {
        ReportKeys(false);
        State.Finish(false);
        StoreScroll();
        Reset();
        foreach(var (v,opacity) in _covered)if(v.panel!=null)v.style.opacity=opacity;
        _navigation?.RemoveFromHierarchy();
        _surface.RemoveFromHierarchy();
    }
    internal void Message(string message)
    {
        Reset();
        var r=Row(_page,58);
        Text(r,message,17,Muted);

        if(State.Get("season")!="")Add(r,"Current season",()=>{Opt.Remove("season");Refresh();});
        if(State.Get("competition")!="")Add(r,"All competitions",()=>{Opt.Remove("competition");Refresh();});
        Add(r,"Retry",Refresh);
        Add(r,"Close",_close);
    }
    private void Refresh()
    {
        _typing=false;
        Dismiss();
        if(_info!=null)_info.text="Updating…";
        _request();
    }
    private void Edit(string view)
    {
        _added.Clear();
        if(view=="Scoring")
        {
            _metricQuery=_presetName="";_draftChanged=false;
            _originalRole=State.Get("role","Overall")=="Custom"?"Overall":State.Get("role","Overall");
        }
        State.Edit(view);Refresh();
    }
    private void RestoreColumns(string group)
    {
        if(ScoutState.Saved.TryGetValue("columns "+group,out var columns))
            Opt["columns"]=JsonSerializer.Deserialize<List<string>>(columns);
        else Opt.Remove("columns");
        _columnStart=0;
    }
    private void Finish(bool apply)
    {
        if(apply&&State.View=="Views")
            State.Save("columns "+State.Group,Opt.ContainsKey("columns")?JsonSerializer.Serialize(State.List("columns")):null);
        State.Finish(apply);if(apply)_lastTable=null;Refresh();
    }
    private void StoreScroll()
    {
        if(_table!=null)State.Scroll=_table.scrollOffset.y;
    }
    private void Visit()
    {
        StoreScroll();
        State.Visit();
    }
    internal bool Travel(bool forward)
    {
        if(_popup!=null){Dismiss();return true;}
        StoreScroll();
        if(!State.Travel(forward))return false;
        _table=null;_lastTable=State.Group+State.Page;
        _offset=new Vector2(0,State.Scroll);
        Refresh();
        return true;
    }
    private void Navigate(string view)
    {
        State.View=view;
        Refresh();
    }
    private void Open(string id,string group)
    {
        Visit();
        State.Image=id;
        if(_data.Num("sequence") is float order)Opt["sequence"]=(int)order;
        State.Position=group;
        Navigate("Report");
    }
    private void Group(string group)
    {
        State.Finish(false);
        Visit();
        State.ResetChart();
        if(State.Group!=group)RestoreColumns(group);
        if(group=="Shortlist"||State.Group=="Shortlist")
        {
            Opt.Remove("sort");Opt.Remove("ascending");Opt.Remove("then");Opt.Remove("shortPosition");
            if(group=="Shortlist")
            {
                var gender=State.Get("gender");
                State.ClearFilters(Facets);
                if(gender!="")Opt["gender"]=gender;
                Opt.Remove("competition");
            }
        }
        Opt.Remove("profileLeague");Opt.Remove("sequence");Opt.Remove("roster");Opt.Remove("rosterPosition");
        State.Group=group;
        State.Page=0;
        State.Image=State.Position="";
        Opt.Remove("search");
        Opt.Remove("role"); Opt.Remove("weights");
        Navigate(State.View=="Scatter"?"Scatter":"Rankings");
    }
    private void Dismiss()
    {
        _picker=null;_pickerRender=null;_searchPending=false;
        HideSuggestions();_popup?.RemoveFromHierarchy();_popup=null;_page.Focus();
    }
    internal void Show(JsonElement data)
    {
        _data=data;
        _page.style.backgroundColor=new StyleColor(Light||_embedded?Base:new Color(.035f,.038f,.052f,.39f));
        Opt.Remove("exportColumns");
        if(data.Str("error")!=""){ReportKeys(false);Message(data.Str("error"));return;}
        Reset();
        if(State.Image=="" && (State.View=="Rankings"||State.View=="Scatter"&&State.On("split"))) State.Page=(int)(data.Num("page")??0);
        ReportKeys(!_embedded&&State.Image!=""&&data.Num("rowNumber")!=null);
        RememberView();
        var player=data.Field("player");
        if(_navigation!=null)
        {
            var name=Text(_navigation,"Moneyball",15,Color.white,112);
            name.style.unityTextAlign=TextAnchor.MiddleRight;
            Rule(_navigation);
            if(_navSample!=null) name.style.unityFontDefinition=new StyleFontDefinition(_navSample.resolvedStyle.unityFontDefinition);
            foreach(var key in new[]{"Squad","Search"}.Concat(data.Items("groups").Select(v=>v.ToString())).Append("Shortlist"))
            {
                var b=Nav(key=="Search"?"Player Search":key.Replace('_','/'),()=>Group(key),false);
                SecondaryStyle(b,State.Group==key);
                _navigation.Add(b);
            }
        }
        if(data.Str("leaguePending")!="True" && Opt.Remove("reconcileClubs"))
            State.RestrictClubs(data.Items("selectedClubs").Select(x=>x.ToString()));
        if(State.View=="Filters")
        {
            Filters(_page);
            if(Opt.Remove("countFacet",out var field))ChooseFacet(field.ToString());
            return;
        }
        var head=Row(_page,50);
        if(State.Image!=""&&!_embedded)
        {
            Portrait(head,player,44);
        }
        else if(!_embedded&&State.Group=="Squad")Picture(head,"club_"+data.Str("clubImage"),34);

        var title=_embedded?"Moneyball":State.Image!=""?player.Str("name","Player")+"   ·   "+player.Str("club"):
            State.Group switch {"Squad"=>data.Str("club","First Team")+"   ·   First Team","Search"=>"Player Search","Shortlist"=>"Shortlist",
                _=>"Player Rankings   ·   "+State.Group.Replace('_','/')};

        bool editor=State.View is "Filters" or "Views" or "Scoring";
        if(editor)title=State.View switch{"Filters"=>"Edit Search","Views"=>"Table Views",_=>"Role Scoring"}+"   ·   "+title;
        var identity=new VisualElement();Grow(identity);head.Add(identity);
        var heading=Text(Row(identity,State.Image!=""&&!_embedded?24:35),title,19,White);
        if(State.Image!=""&&!_embedded)
        {
            var details=new[]{player.Display("positions"),player.Display("nation"),player.Display("age")=="—"?"":player.Display("age")+" years old",player.Display("league")};
            Text(Row(identity,22),string.Join("   ·   ",details.Where(t=>t!=""&&t!="—")),14,Muted);
        }
        if(State.Image!=""&&!_embedded)
        {
            identity.tooltip="View FM27 profile";
            Clickable(identity);
            identity.RegisterCallback((EventCallback<ClickEvent>)(e=>{if(e.button==0)_profile(State.Image);}));
            identity.RegisterCallback((EventCallback<MouseEnterEvent>)(_=>heading.style.color=new StyleColor(Accent)));
            identity.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>heading.style.color=new StyleColor(White)));
        }
        if(_navSample!=null) heading.style.unityFontDefinition=new StyleFontDefinition(_navSample.resolvedStyle.unityFontDefinition);
        bool live=data.Str("active")=="True";
        if(live && data.Str("provisional")=="True")
        {
            bool cached=data.Num("pending")>0;
            var status=Text(head,cached?"Cached":"Provisional",14,Series[2],110);
            status.style.unityTextAlign=TextAnchor.MiddleRight;
            status.pickingMode=PickingMode.Position;
            status.tooltip=cached
                ? $"Showing saved rankings while FM27 checks {data.Num("pending"):N0} players. Open a report to check that player first."
                : "Rankings update as FM27 supplies the remaining players.";
        }
        if(State.Image!="")
        {
            if(!_embedded)Add(head,"View Profile",()=>_profile(State.Image),true);
        }
        var date=DateTime.TryParse(data.Str("date"),out var when)?when.ToString("ddd d MMM yyyy",CultureInfo.InvariantCulture):data.Str("date");
        var competition=State.Get("competition","All competitions");
        var mark=live&&competition!="All competitions"?"Archive · "+data.Str("archiveDate"):date;
        if(data.Str("chartSource").StartsWith("League archive"))mark=data.Str("chartSource");
        if(!Compact||State.Image==""||competition!="All competitions")Text(head,mark,14,Muted,mark.Length>18?172:128);
        if(!editor)
        {
        if(live)Add(head,competition+"  ▾",()=>Pick("Competition",new[]{"All competitions","League","Cup","Continental","International","Non-competitive"},s=>{
            if(s==competition)return;
            if(s=="All competitions")Opt.Remove("competition");else Opt["competition"]=s;
            State.Page=0;ClearZoom();Refresh();
        },selected:s=>s==competition));
        else Text(head,"League",14,Muted,68);
        Add(head,(live?"Current season":data.Str("season"))+"  ▾",()=>Pick("Season",new[]{"Current season"}.Concat(data.Items("seasons").Select(s=>s.ToString())),s=>{
            Opt.Remove("competition");Opt["season"]=s=="Current season"?"":s; State.Page=0;Refresh();
        }));
        if(State.Image=="")
        {
            if(data.Str("newerSave")=="True"&&data.Str("building")!="True")
                Add(head,data.Str("archiveDate")=="unavailable"?"Build archive":"Newer save",()=>{State.Export="list";Refresh();});
            Add(head,"Match Preparation",()=>OpenPreparation());
            Add(head,"Actions  ▾",Actions);
        }
        }

        if(State.Image==""&&State.Group=="Shortlist"&&!editor&&State.List("shortlist").Count>0)
            Add(head,"Clear shortlist",()=>Pick("Clear shortlist?",new[]{"Remove all shortlisted players"},_=>{
                State.ChangeShortlist(null);ResultsChanged();
            }));
        var tabs=Row(_page,0,true);
        if(State.Image=="")
        {
            if(_navigation==null) foreach(var key in new[]{"Squad","Search"}.Concat(data.Items("groups").Select(v=>v.ToString())).Append("Shortlist"))
                Add(tabs,key=="Search"?"Player Search":key.Replace('_','/'),()=>Group(key),State.Group==key);
        }
        else
        {
            foreach(var key in new[]{"Report","Statistics","Compare","Progression","Player info"})
                Tab(tabs,key,()=>{if(State.View!=key){Visit();Navigate(key);}},State.View==key);
            Rule(tabs);
            foreach(var pos in player.Items("position_groups").Select(s=>s.ToString()))
                Add(tabs,pos.Replace('_','/'),()=>{
                    if(pos!=player.Str("group")){Opt.Remove("role");Opt.Remove("weights");State.Position=pos;Refresh();}
                },pos==player.Str("group"));
            Space(tabs);
            PlayerActions(tabs,player);
            Star(tabs,State.Image);
            if(player.Str("source")!="Shortlist snapshot")Compare(tabs,State.Image);
        }
        var body=new VisualElement();
        body.style.flexGrow=1;
        body.style.minHeight=0;
        body.style.marginTop=6;
        _page.Add(body);
        string screen=State.Group+"|"+State.View+"|"+State.Image;
        if(screen!=_lastScreen)FadeIn(body);
        _lastScreen=screen;
        if(State.View=="Scoring") Scoring(body);
        else if(State.View=="Views") Views(body);
        else if(State.Image!="") Profile(body,player);
        else Rankings(body);
        var foot=Row(_page,39);
        _status=live?Text(foot,"",14,Bright,385):null;
        var note=live?"Club competitions   ·   Contract details from "+data.Str("archiveDate")+"   ·   — unavailable":"League archive   ·   — = unavailable";
        if(live && data.Str("archiveDate")=="unavailable")note="All club competitions   ·   — unavailable";
        _info=Text(foot,data.Str("file",_notice??note),13,Muted);
        _notice=null;
        Add(foot,"?",Help).tooltip="Keyboard shortcuts";
        if(data.Str("leaguePending")!="True" && State.Image=="" && (State.View=="Rankings"||State.View=="Scatter"&&State.On("split")))
        {
            int count=(int)(data.Num("count")??0);
            Text(foot,$"{(count==0?0:State.Page*30+1)}–{Math.Min(count,(State.Page+1)*30)} of {count:N0}",14,Muted,162);
            if(count>30)
            {
                int end=(count+29)/30;
                Add(foot,$"Page {State.Page+1:N0} of {end:N0}  ⌄",()=>Pick("Go to page",
                    Enumerable.Range(1,end).Select(n=>n.ToString()),n=>{State.Page=int.Parse(n)-1;Refresh();}));
            }
            if(count>30)
            {
                int end=(count+29)/30;
                int start=Math.Clamp(State.Page-2,0,Math.Max(0,end-5));
                for(int i=start;i<Math.Min(start+5,end);i++)
                {
                    int page=i;
                    Add(foot,$"{page+1:N0}",()=>{State.Page=page;Refresh();},page==State.Page);
                }
            }
        }
        if(data.Str("chooseSave")=="True"&&data.Str("building")=="True")Notify("An archive update is already running.");
        else if(data.Str("chooseSave")=="True")
            Pick("Update league archive from a save",data.Items("saves").Select(v=>v.ToString()),
                file=>Pick("Replace the archive for this season?",new[]{file},s=>{
                    State.Export="archive:"+s;Opt.Remove("season");Navigate("Rankings");
                    _info.text="Updating league archive from "+s+"…";
                }),file=>data.Field("saveInfo").Str(file)+"   "+file);
    }
    private void Star(VisualElement row,string id)
    {
        bool on=State.List("shortlist").Contains(id);
        Add(row,on?"★ Shortlisted":"☆ Shortlist",()=>{State.ChangeShortlist(id,_data.Field("player"));Refresh();},on);
    }
    private void Compare(VisualElement row,string id)
    {
        bool on=State.List("compare").Contains(id);
        Add(row,on?"✓ Selected":"+ Add to comparison",()=>ToggleComparison(id),on);
    }

    private void ToggleComparison(string id)
    {
        var selected=State.List("compare");
        if(selected.Count>=4&&!selected.Contains(id))
        {
            Pick("Select a player to replace",selected,old=>{
                State.Toggle("compare",old);State.Toggle("compare",id);Refresh();
            },key=>_data.Field("selection").Str(key,"Unavailable player"));
            return;
        }
        State.Toggle("compare",id);Refresh();
    }

    private static Color Grade(float? n)=>n>=75?Bright:n<40?new Color(1,.63f,.39f):White;
    private static readonly string[] Basic={"name","club","group","age","nation","minutes","goals","assists","avg_rating","value","wage","score"};
    private static readonly string[] Headings={"Player","Club","Position","Age","Nation","Mins","Gls","Asts","Avg Rat","Transfer Value","Wage","Moneyball"};
    private void Rankings(VisualElement host)
    {
        Toolbar(host);
        if(_data.Str("leaguePending")=="True")
        {
            Text(Row(host,68),"Loading league filters from FM27…",16,Muted);
            return;
        }
        if(State.View=="Scatter")
        {
            if(!State.On("split")){Scatter(host);return;}
            var chart=new VisualElement();Grow(chart,1.8f);chart.style.minHeight=0;host.Add(chart);
            Scatter(chart);
        }
        var box=Box(host);

        var columns=State.List("columns");
        if(columns.Count==0)columns=Basic.ToList();
        string sort=State.Get("sort",State.Group=="Search"?"":State.Group=="Shortlist"?"added":"score");
        if(sort=="proj_league_score")
        {
            columns.Remove(sort);
            columns.Insert(Math.Min(2,columns.Count),sort);
        }
        columns=VisibleColumns(box,columns);
        var col=Row(box,27);
        col.style.borderBottomWidth=1;
        col.style.borderBottomColor=new StyleColor(new Color(1,1,1,.14f));
        float Weight(string k)=>k switch{
            "name"=>2.55f,"club"=>2.1f,"nation"=>1.32f,"value" or "wage"=>1.24f,
            "score" or "proj_league_score"=>1.03f,"group"=>.96f,
            "avg_rating"=>State.On("percentiles")?1.1f:.84f,
            "age"=>.5f,"goals" or "assists"=>State.On("percentiles")?.84f:.52f,
            "minutes"=>State.On("percentiles")?1f:.74f,_=>1.32f};
        VisualElement Cell(VisualElement line,string key)
        {
            var cell=Row(line,27);Grow(cell,Weight(key));cell.style.flexShrink=1;
            cell.style.marginLeft=cell.style.marginRight=3;
            cell.style.overflow=Overflow.Hidden;
            return cell;
        }
        void Fit(TextElement v,string k)
        {
            v.style.flexShrink=1;
            v.style.marginLeft=v.style.marginRight=3;
            v.style.paddingLeft=v.style.paddingRight=2;
            v.style.unityTextAlign=TextAnchor.MiddleLeft;
            Grow(v,Weight(k));
        }
        Text(col,"#",12,Muted,46);
        Text(col,"★",13,Muted,25);
        Text(col,"+",14,Muted,25);
        foreach(var key in columns)
        {
            int index=Array.IndexOf(Basic,key);
            string label=index>=0?Headings[index]:MetricName(key);
            var order=State.List("then");
            int secondary=order.FindIndex(s=>s[1..]==key);
            var indicator=key==sort?(State.On("ascending")?" ↑":" ↓")+(order.Count>0?"1":""):
                secondary<0?"":(order[secondary][0]=='+'?" ↑":" ↓")+(secondary+2);
            var btn=Button(label+indicator,()=>{
                State.SortBy(key,_shiftSort||_multiSort);ResultsChanged();
            },false,26,true);
            btn.style.color=new StyleColor(indicator!=""?Accent:Muted);
            btn.style.fontSize=12;
            if(index<0&&label.Length>12)Font(btn,_navSample);
            btn.tooltip=MetricName(key)+"   ·   Shift + click to add a sort column";
            MetricHint(btn,key,extra:"\nShift + click to add a sort column.");
            Fit(btn,key); col.Add(btn);
        }
        var list=Scroll(box);
        string pageKey=State.Group+State.Page;
        if(_lastTable==pageKey&&_offset.y>0)
        {
            var saved=_offset;
            list.contentContainer.RegisterCallback((EventCallback<GeometryChangedEvent>)(_=>{
                if(saved.y>0){list.scrollOffset=saved;saved=Vector2.zero;}
            }));
        }
        else _offset=Vector2.zero;
        _lastTable=pageKey;
        _table=list;
        list.contentViewport.RegisterCallback((EventCallback<GeometryChangedEvent>)(_=>{
            col.style.marginRight=Math.Max(0,list.contentRect.width-list.contentViewport.contentRect.width);
        }));
        int i=0;
        foreach(var p in _data.Items("rows"))
        {
            var r=Row(list,28);
            string id=p.Str("img_id");
            bool chosen=State.List("compare").Contains(id);
            var bg=new StyleColor(Light?(chosen?Active:i%2==1?Base:Clear):chosen?new Color(.28f,.15f,.42f,.68f):i%2==1?new Color(1,1,1,.065f):Clear);
            i++;
            r.style.backgroundColor=bg;
            r.RegisterCallback((EventCallback<MouseEnterEvent>)(_=>r.style.backgroundColor=new StyleColor(Light?Surface:new Color(.27f,.19f,.39f))));
            r.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>r.style.backgroundColor=bg));
            Text(r,(State.Page*30+i).ToString(),13,Muted,46);
            foreach(var type in new[]{"shortlist","compare"})
            {
                bool marked=State.List(type).Contains(id);
                var b=Button(type=="shortlist"?(marked?"★":"☆"):"",()=>{
                    if(type=="compare"){ToggleComparison(id);return;}
                    State.ChangeShortlist(id,p);Refresh();
                },false,26,true);
                if(type=="compare")CheckMark(b,marked);
                b.tooltip=(marked?"Remove from ":"Add to ")+(type=="shortlist"?"shortlist":"comparison");
                b.style.fontSize=15;
                b.style.paddingLeft=b.style.paddingRight=0;
                b.style.color=new StyleColor(marked?(type=="shortlist"?Series[2]:Accent):Muted);
                b.style.justifyContent=Justify.Center;b.style.alignItems=Align.Center;
                b.style.width=27;r.Add(b);
            }
            foreach(var k in columns)
            {
                string value=p.Display(k);
                if(k=="value"&&p.Str("value_state")=="not_for_sale")value="Not for sale";
                var pct=p.Field("percentiles").Num(k);

                var cell=Cell(r,k);
                cell.tooltip=MetricName(k)+"   ·   "+value+"   ·   "+p.Str("name");
                if(k=="proj_league_score")cell.tooltip+="   ·   "+_data.Str("targetLeague")+"   Δ "+p.Display("proj_league_delta");
                if(k=="score"&&p.Str("tracking_reliable")=="False")cell.tooltip+="   ·   Partial match tracking";
                Clickable(cell);
                cell.RegisterCallback((EventCallback<ClickEvent>)(e=>{if(e.button!=0)return; if(k=="name"&&p.Str("source")!="Shortlist snapshot")_profile(id);else Open(id,p.Str("group"));}));
                if(k=="name")
                {
                    Portrait(cell,p,24);
                    var link=Text(cell,value,15,White);
                    link.style.marginLeft=0;
                    cell.tooltip="View profile · "+value;
                    if(p.Str("source")=="Shortlist snapshot")Text(cell,"Saved",13,Muted,49);
                    else if(p.Str("managed")=="True")Text(cell,"◆",13,Accent,15);
                    cell.RegisterCallback((EventCallback<MouseEnterEvent>)(_=>link.style.color=new StyleColor(Accent)));
                    cell.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>link.style.color=new StyleColor(White)));
                }
                else if(k=="club")
                {
                    Picture(cell,Badge(p),18);
                    Text(cell,value,15,White);
                }
                else if(pct!=null)
                {
                    var v=Text(cell,value,14,White);
                    v.style.marginLeft=v.style.marginRight=0;
                    var chip=GradeBadge(cell,pct);
                    chip.text=$"{pct:0}";
                    chip.style.width=30;chip.style.fontSize=12;
                    chip.style.marginLeft=chip.style.marginRight=1;
                }
                else if(k is "score" or "proj_league_score" || (k is "avg_rating" or "proj_avg_rating"&&pct==null))
                {
                    GradeBadge(cell,p.Num(k),k is "avg_rating" or "proj_avg_rating");
                    if(k=="score")Text(cell,"›",18,Muted,15);
                }
                else if(k=="group")
                {
                    var pos=Text(cell,value,13,Color.white,53);
                    pos.style.unityTextAlign=TextAnchor.MiddleCenter;
                    pos.style.height=22;
                    var c=value switch{"GK"=>new Color(.37f,.43f,.09f),"CB" or "FB/WB"=>new Color(0,.41f,.39f),
                        "DM" or "CM"=>new Color(.06f,.4f,.21f),"AM" or "W"=>new Color(.05f,.29f,.58f),"ST"=>new Color(.58f,.17f,.27f),_=>Surface};
                    Border(pos,1,Line,3);pos.style.backgroundColor=new StyleColor(c);
                }
                else
                {
                    var v=Text(cell,k=="wage"&&p.Num(k)!=null?value+" p/w":value,15,pct!=null?Grade(pct):White);
                    if(k=="contract_end"&&p.Str("status").Contains("Expiring soon")||
                       k=="release_clause"&&p.Str("bargain_clause")=="True"||k=="injury_risk"&&value=="High")
                        v.style.color=new StyleColor(Series[2]);
                    if(k=="value"&&p.Num(k)!=null){v.style.backgroundColor=new StyleColor(Panel);
                        v.style.unityTextAlign=TextAnchor.MiddleCenter;v.style.height=20;Border(v,1,Line,3);}
                }
            }
            if(State.Group=="Shortlist")
            {
                var line=Row(list,39);
                line.style.backgroundColor=bg;
                Text(line,"Scout note",14,Muted,103);
                NoteEditor(line,id);
            }
        }
        if(i==0)EmptyResults(list);
    }
    private void NoteEditor(VisualElement line,string id)
    {
        string saved=State.Read("notes",new Dictionary<string,string>()).GetValueOrDefault(id,"");
        var note=Input(line,saved,Compact?338:550,"Add a scout note");
        Add(line,"Save note",()=>{State.Note(id,note.text.Trim());Notify("Scout note saved.");Refresh();});
    }
}
