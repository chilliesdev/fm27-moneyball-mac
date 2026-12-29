using System;
using System.Linq;
using FM.UI;
using SI.Bindable;
using SI.Core;
using UnityEngine;
using UnityEngine.UIElements;
using System.Collections.Generic;
using PanelManager=SI.Bindable.PanelManager;

namespace FM27MoneyballButton;

internal sealed partial class LiveFeed
{
    // Resolve against this career, including when the source was an old archive.
    // Verify the current occupant of the record before dispatching a panel request.
    internal bool Locate(string id,Action<int> found,int currentIndex=0)
    {
        if(_tree==null||string.IsNullOrEmpty(id))return false;
        var index=currentIndex>0?currentIndex:_squad.FirstOrDefault(pair=>pair.Value==id).Key;
        if(index<=0)index=_records.Values.FirstOrDefault(r=>r.Id==id)?.Index??0;
        if(index<=0)return false;
        int epoch=_epoch;
        Action<Bindings.Key,TypedValue> verify=(_,value)=>{
            if(epoch==_epoch)found(value?.AsString()==id?index:0);
        };
        BindingUtils.Request(_tree,TypedValue.CreateFromBoxed(new PersonReference(index)),
            "UniqueId",PanelManager.Instance,verify);
        return true;
    }
}

internal sealed partial class GameTabs
{
    // FM owns the panel stack. A Moneyball page lives inside one panel.
    // Restore that page when FM returns to its host, including nested reports.
    private sealed record Bookmark(int Index,string Body,string Report,string Portrait,bool Embedded,ScoutState State);
    private readonly Dictionary<int,Bookmark> _returns=new();
    private Bookmark _departing,_forward,_arriving;
    private int _seenHistory=-1;
    private float _settleUntil;
    private int _profileIndex;
    private int _lookup;
    private float _lookupDeadline;
    private ScoutPage _source;
    private int NativeIndex()=>PanelHistoryManagerModule.Instance?.PanelHistoryManager?.m_current.Value??-1;

    private void Profile(string id)
    {
        if(id==_portrait&&_report?.name=="PlayerReport")
        {
            _forward=CurrentPage();Close();Arrows();return;
        }
        var version=++_lookup;
        _source=_page;
        _profileIndex=-1;
        _lookupDeadline=Time.unscaledTime+5;
        _page.Notify("Opening player profile…");
        if(!_feed.Locate(id,index=>{if(version==_lookup)_profileIndex=index;}))_profileIndex=0;
    }

    // Use FM's configured player panel and argument, on the next Unity frame.
    // A binding reply is not a UI event and must not open panels itself.
    private void DispatchProfile()
    {
        if(_profileBoard!=null)
        {
            var board=_profileBoard;
            if(_board!=board||_boardClock!=_feed.Clock){_profileBoard=null;return;}
            if(_profileIndex<0&&Time.unscaledTime<_lookupDeadline)return;
            _profileBoard=null;
            if(_profileIndex>0)
            {
                var place=new ReturnBoard(NativeIndex(),_body?.name,_report?.name,_prepHost?.name,_boardClock,board);
                if(OpenProfile(_profileIndex))
                {
                    _returnBoard=place;_leftBoard=false;CloseBoard();return;
                }
            }
            board.Notice("FM27 profile unavailable. Refresh the lineup.");
            return;
        }
        if(_source==null)return;
        if(_source!=_page){_source=null;return;}
        if(_profileIndex<0&&Time.unscaledTime<_lookupDeadline)return;
        _source=null;
        if(_profileIndex<=0){_page.Notify("Player not yet available in the current FM27 career.");return;}
        if(!OpenProfile(_profileIndex))_page?.Notify("FM27 player profile unavailable.");
    }

    private bool OpenProfile(int index)
    {
        try
        {
            // Resolve the configured career panel from the active UI theme.
            // Use the case-sensitive Player argument from the panel binding root.
            var route=SI.UI.EmbeddedDataStylingManager.Instance?.TryCast<FMEmbeddedDataStylingManager>()
                ?.m_embeddedDataHandler?.m_personReferenceClickedHandler;
            var panel=route?.m_playerPanelRef;
            if(panel==null||!panel.RuntimeKeyIsValid()||!string.Equals(route.m_playerParamName,"Player",StringComparison.OrdinalIgnoreCase))
                return false;
            var value=TypedValue.CreateFromBoxed(new PersonReference(index));
            _departing=_page==null?null:CurrentPage();
            PanelManager.Instance.Open(panel,"Player",value,null,null,RebindMethod.RebindIfOpen);
            return true;
        }
        catch(Exception ex){_departing=null;Plugin.Logger.LogWarning(ex);return false;}
    }

    private Bookmark CurrentPage()=>new(NativeIndex(),_body?.name,_report?.name,_portrait,_playerPage,_page.State);
    private void ResetNavigation()
    {
        _source=null;_lookup++;_profileBoard=null;_returnBoard=null;
        _returns.Clear();_arriving=_departing=_forward=null;
        _seenHistory=-1;
        _enabledBack=_enabledNext=null;
    }

    private VisualElement _back,_next;
    private VisualElement _enabledBack,_enabledNext;
    private void EnableArrow(VisualElement widget,bool required,ref VisualElement changed)
    {
        if(!required&&changed!=null)
        {
            if(changed.panel!=null)changed.SetEnabled(false);
            changed=null;
        }
        if(required&&widget!=null&&!widget.enabledSelf)
        {
            widget.SetEnabled(true);
            changed=widget;
        }
    }
    private void Arrows()
    {
        var history=PanelHistoryManagerModule.Instance?.PanelHistoryManager;
        if(history==null)return;
        if(history.CanPrevious)_enabledBack=null;
        if(history.CanNext)_enabledNext=null;
        EnableArrow(_back,!history.CanPrevious&&_page!=null,ref _enabledBack);
        EnableArrow(_next,!history.CanNext&&(_forward!=null||_page?.State.CanForward==true),ref _enabledNext);
    }

    private void TrackNavigation()
    {
        int index=NativeIndex();
        if(index!=_seenHistory)
        {
            if(_departing!=null && index>_departing.Index&&_departing.Index>=0)
                _returns[_departing.Index]=_departing;
            _departing=_forward=_arriving=null;
            if(_seenHistory>=0)Close();
            if(index<_seenHistory)
            {
                _returns.Remove(index,out _arriving);
                foreach(var key in _returns.Keys.Where(k=>k>index).ToList())_returns.Remove(key);
                _settleUntil=Time.unscaledTime+5;
            }
            _seenHistory=index;
        }
        // The history index can change before FM finishes restoring the panel.
        if(_arriving!=null)
        {
            var place=_arriving;
            if(_page!=null||Time.unscaledTime>_settleUntil)_arriving=null;
            else if(place.Body==_body?.name&&place.Report==_report?.name&&place.Portrait==_portrait)
            {
                _arriving=null;
                Mount(place.Embedded,place.State);
            }
        }
        RestoreBoard(index);
        Arrows();
    }

    private void TitleDown(PointerDownEvent e)
    {
        if(e.button!=0)return;
        var target=e.target.TryCast<VisualElement>();
        if(target==null)return;
        bool Hit(VisualElement v)=>v!=null&&(v.Pointer==target.Pointer||v.Contains(target));
        if(Hit(_boardButton)||Hit(_mainTab)||Hit(_playerTab)||_page?.OwnsNavigation(target)==true)return;
        // The title panel also receives clicks on the stretchable space
        // between the club menu and Search. Leave history intact there.
        if(!Hit(_back)&&!Hit(_next)&&!Hit(_continue)&&!IsTitleControl(target))return;
        if(_board!=null)CloseBoard();
        if(Hit(_continue))
        {
            _resumeAt=Time.realtimeSinceStartup+2;
            Plugin.Logger.LogInfo("Continue · pausing scouting");
        }
        bool back=Hit(_back),next=Hit(_next);
        if((back||next)&&_page!=null&&_page.Travel(next))
        {
            e.StopImmediatePropagation();Arrows();return;
        }
        if(back&&_page!=null)
        {
            e.StopImmediatePropagation();
            _forward=CurrentPage();
            _departing=null;
            Close();
            Arrows();
            return;
        }
        if(next&&_forward!=null&&_page==null&&_forward.Index==NativeIndex())
        {
            e.StopImmediatePropagation();
            var place=_forward;_forward=null;
            Mount(place.Embedded,place.State);
            Arrows();return;
        }
        _forward=null;
        _departing=_page!=null?CurrentPage():null;
        Close();
    }

    private bool IsTitleControl(VisualElement target)
    {
        for(var item=target;item!=null&&item.Pointer!=_title.Pointer;item=item.parent)
        {
            if(item.name is "MainNavigationBar" or "SecondaryNavigationBar" or
                "ManagingClubButtons" or "RightAlignedContainer")break;
            // Native subtab captions and dropdowns can be plain elements.
            if(item.ClassListContains(ScoutPage.SecondaryTab+"false")||
                item.ClassListContains(ScoutPage.PrimaryTab+"false"))return true;
            if(item.TryCast<Button>()!=null || item.name?.EndsWith("Button",StringComparison.Ordinal)==true ||
                item.name is "ClubImage" or "PlayerName" || item.focusable)return true;
        }
        return false;
    }
}
