using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class GameTabs
{
    private readonly TabHighlight _primary=new(ScoutPage.PrimaryTab);
    private readonly TabHighlight _secondary=new("navigation-secondary-tab-portal-default-active-");
    private readonly TabHighlight _secondaryText=new(ScoutPage.SecondaryTab);

    private void SyncTabs()
    {
        bool career=_page!=null&&!_playerPage;
        bool player=_page!=null&&_playerPage&&_board==null;
        bool preparation=_board?.Attached==true&&_boardButton?.panel!=null&&
            (_prepHost?.name is "TacticalPlannerTool" or "FullScreenTeamSelection")&&!career;
        if(_mainTab!=null)ScoutPage.TabStyle(_mainTab,true,career);
        if(_playerTab!=null)ScoutPage.TabStyle(_playerTab,false,player);
        if(_boardButton!=null)ScoutPage.TabStyle(_boardButton,false,preparation);

        var main=career?_mainTab:null;
        _primary.Show(main==null?null:_title?.Q<VisualElement>("MainNavigationBar"),main);
        var child=preparation?_boardButton:player?_playerTab:null;
        var tabs=child==null?null:(_prepTitle??_title)?.Q<VisualElement>("SecondaryNavigationTabs");
        _secondary.Show(tabs,child);
        _secondaryText.Show(tabs,child);
    }
}

internal sealed partial class ScoutPage
{
    internal const string PrimaryTab="navigation-tab-portal-default-active-";
    internal const string SecondaryTab="navigation-secondary-text-portal-default-active-";

    internal static Button Nav(string label,Action click,bool main)
    {
        var b=Button("",click,false,main?31:24,true);
        b.tooltip=label;
        var s=b.style;
        s.alignSelf=Align.Center;
        s.flexDirection=FlexDirection.Row;
        s.alignItems=Align.Center;
        s.justifyContent=Justify.Center;
        Border(b,0,Clear,0);
        s.marginTop=s.marginBottom=0;
        // Keep the secondary underline under the caption, outside the gap.
        s.marginLeft=s.marginRight=6;
        s.paddingLeft=s.paddingRight=0;
        var text=new Label(label){name="moneyball-tab-label",pickingMode=PickingMode.Ignore};
        text.AddToClassList(main?"thematic-md":"body-md");
        text.AddToClassList(main?"portal-text":"secondary-navigation-tab-text");
        text.style.marginLeft=text.style.marginRight=text.style.marginTop=text.style.marginBottom=0;
        text.style.paddingLeft=text.style.paddingRight=text.style.paddingTop=text.style.paddingBottom=0;
        text.style.unityTextAlign=TextAnchor.MiddleCenter;
        b.Add(text);
        if(main)
        {
            var chip=new VisualElement{pickingMode=PickingMode.Ignore};
            chip.AddToClassList("navigation-chip");
            chip.style.position=Position.Absolute;
            chip.style.left=new StyleLength(Length.Percent(50));chip.style.marginLeft=-6;
            chip.style.width=12;chip.style.height=3;chip.style.bottom=0;
            b.Add(chip);
        }
        else s.borderTopWidth=s.borderBottomWidth=2;
        TabStyle(b,main,false);
        return b;
    }

    internal static void TabStyle(Button tab,bool main,bool selected)
    {
        string prefix=main?PrimaryTab:SecondaryTab;
        tab.EnableInClassList(prefix+"true",selected);
        tab.EnableInClassList(prefix+"false",!selected);
        if(!main)tab.style.borderBottomColor=new StyleColor(selected?Color.white:Clear);
    }
    internal static void MatchNav(Button tab,TextElement sample)
    {
        _navSample=sample;
        var label=tab?.Q<Label>("moneyball-tab-label");
        if(label==null)return;
        Font(label,sample);
        label.style.fontSize=sample.resolvedStyle.fontSize;
    }
}
