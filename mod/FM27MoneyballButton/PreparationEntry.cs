using System;
using UnityEngine.UIElements;
using Panel=SI.Bindable.Panel;

namespace FM27MoneyballButton;

internal sealed partial class GameTabs
{
    private Button _boardButton;
    private Panel _prepHost,_prepTitle;
    private ScoutPage.PreparationBoard _board;
    private string _boardClock;
    private float _nextBoardCheck;
    private string _displayedContext;

    private void PreparationEntry(Panel panel,Panel selectionTitle)
    {
        if(selectionTitle?.Pointer==_prepTitle?.Pointer&&panel?.Pointer==_prepHost?.Pointer&&(_boardButton?.panel!=null||panel==null))return;
        _boardButton?.RemoveFromHierarchy();
        _boardButton=null;
        if(_prepHost!=null)CloseBoard();
        _prepHost=panel;_prepTitle=selectionTitle;
        if(panel==null)return;
        if(selectionTitle!=null)
        {
            var text=selectionTitle.Q<VisualElement>("SecondaryTabsList")?.Q<TextElement>()??selectionTitle.Q<TextElement>("MainTabText");
            ScoutPage.BodyFont=text??ScoutPage.BodyFont;
            ScoutPage.SubtitleFont=text??ScoutPage.SubtitleFont;
        }
        if(panel.name is "MatchTactics" or "TeamNewsPanel")
        {
            var sample=panel.Q<TextElement>("active-tweaks-label")??panel.Q<VisualElement>("team-shape")?.Q<TextElement>();
            if(sample!=null)ScoutPage.BodyFont=ScoutPage.SubtitleFont=sample;
        }
        _boardButton=ScoutPage.Nav("Match Preparation",OpenBoard,false);
        _boardButton.name="moneyball-preparation-button";
        var tabs=panel.name is "TacticalPlannerTool" or "FullScreenTeamSelection"?(_prepTitle??_title)?.Q<VisualElement>("SecondaryNavigationTabs"):null;
        if(panel.name=="MatchTactics")
        {
            var row=panel.Q<VisualElement>("active-tweaks-visible")?.parent;
            if(row!=null){_boardButton.style.marginLeft=10;row.Add(_boardButton);return;}
        }
        if(tabs!=null)
        {
            tabs.Add(_boardButton);
        }
        else
        {
            _boardButton.style.position=Position.Absolute;
            _boardButton.style.right=panel.name=="TeamNewsPanel"?246:64;
            _boardButton.style.top=8;
            _boardButton.style.backgroundColor=new StyleColor(new UnityEngine.Color(.28f,.07f,.49f));
            panel.Add(_boardButton);
        }
    }
    private sealed record ReturnBoard(int Index,string Body,string Report,string Host,string Clock,ScoutPage.PreparationBoard Board);
    private ReturnBoard _returnBoard;
    private ScoutPage.PreparationBoard _profileBoard;
    private bool _leftBoard;
    private void BoardProfile(BoardPlayer p)
    {
        var version=++_lookup;
        _source=null;_profileBoard=_board;_profileIndex=-1;
        _lookupDeadline=UnityEngine.Time.unscaledTime+5;
        if(!_feed.Locate(p.Id,i=>{if(version==_lookup)_profileIndex=i;},p.Index))_profileIndex=0;
    }
    private void RestoreBoard(int index)
    {
        var place=_returnBoard;
        if(place==null)return;
        if(place.Clock!=_feed.Clock||index<place.Index){_returnBoard=null;return;}
        if(index>place.Index){_leftBoard=true;return;}
        if(!_leftBoard||_arriving!=null||place.Body!=_body?.name||place.Report!=_report?.name||
            place.Host!=_prepHost?.name||_title?.panel==null)return;
        _returnBoard=null;
        _board=place.Board;_boardClock=place.Clock;
        _board.Attach(_title.panel.visualTree,BoardInset());
        SyncTabs();
        ReadBoard();
    }
    private float BoardInset()
    {
        if(_prepHost?.name=="TeamNewsPanel")return 62;
        if(_prepHost?.name=="MatchTactics")return _prepHost.worldBound.yMin;
        var tabs=(_prepTitle??_title)?.Q<VisualElement>("SecondaryNavigationTabs");
        return tabs!=null&&tabs.worldBound.height>0?tabs.worldBound.yMax+2:(_title?.Q<VisualElement>("MainNavigationBar")?.worldBound.yMax??0);
    }
    private void OpenBoard()
    {
        CloseBoard();
        var root=(_prepHost??_title)?.panel?.visualTree;
        if(root==null)return;
        _returnBoard=null;
        _board=new ScoutPage.PreparationBoard(root,CloseBoard,ReadBoard,_prepHost?.name is "MatchTactics" or "TeamNewsPanel"?null:BoardProfile,BoardInset(),
            _prepHost?.name=="MatchTactics"?new LiveFeed.LivePitchReader(_prepHost):null,
            ()=>{if(!float.IsPositiveInfinity(_nextBoardCheck))ReadBoard(true);});
        SyncTabs();
        ReadBoard();
    }
    private void ReadBoard()=>ReadBoard(false);
    private void ReadBoard(bool background)
    {
        _boardClock=_feed.Clock;
        var board=_board;
        if(!background)board.Loading();
        else board.Updating(true,background:true);
        _nextBoardCheck=float.PositiveInfinity;
        try
        {
            _feed.Prepare(_prepHost??_title,fixture=>{
                if(_board!=board||!board.Attached)return;
                _nextBoardCheck=UnityEngine.Time.unscaledTime+(!fixture.Valid?2:fixture.Live?5:12);
                // Unchanged checks must not interrupt pointer capture, an
                // open menu or a drawing in progress.
                if(background&&fixture.Revision!=null&&_displayedContext==fixture.Revision&&!board.WaitingForFixture)
                {
                    board.UpdateMinute(fixture.Minute);
                    return;
                }
                if(board.Show(fixture,background))_displayedContext=fixture.Revision;
                else
                {
                    _displayedContext=null;
                    _nextBoardCheck=UnityEngine.Time.unscaledTime+(board.WaitingForFixture?.5f:2f);
                }
            });
        }
        catch(Exception e)
        {
            Plugin.Logger.LogWarning("Match Preparation · "+e);
            _displayedContext=null;
            _nextBoardCheck=UnityEngine.Time.unscaledTime+3;
            board.Show(new(),background);
        }
    }
    private void CloseBoard()
    {
        _feed.CancelPreparation();
        _board?.Close();_board=null;
        SyncTabs();
        _displayedContext=null;
    }
}
