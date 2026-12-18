using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage
{
    private bool _shiftSort,_multiSort;
    private readonly List<UnityEngine.InputSystem.InputAction> _historyKeys=new();
    // FM polls its action map independently of UI Toolkit propagation.
    // Pause only bindings for horizontal history navigation while stepping
    // through a result set. The on-screen Back and Forward buttons still work.
    private void ReportKeys(bool enabled)
    {
        if(enabled==(_historyKeys.Count!=0))return;
        var input=SI.Input.InputManager.Instance;
        if(input==null)return;
        var owner=new SI.Input.InputRequestKey(_page,"MoneyballReports");
        if(!enabled)
        {
            foreach(var action in _historyKeys)input.UnblockInputAction(owner,action);
            _historyKeys.Clear();
            return;
        }
        var maps=input.m_asset.actionMaps;
        for(int m=0;m<maps.Count;m++)
        {
            var actions=maps[m].actions;
            for(int i=0;i<actions.Count;i++)
            {
                var action=actions[i];
                if(!action.enabled)continue;
                var bindings=action.bindings;
                for(int b=0;b<bindings.Count;b++)
                {
                    var binding=bindings[b];
                    if(binding.isPartOfComposite||binding.effectivePath?.ToLowerInvariant() is not
                        ("<keyboard>/leftarrow" or "<keyboard>/rightarrow"))continue;
                    input.BlockInputAction(owner,action);
                    _historyKeys.Add(action);
                    Plugin.Logger.LogInfo("Report navigation   ·   "+maps[m].name+" / "+action.name);
                    break;
                }
            }
        }
    }
    private string _lastSaved;
    private void StepPlayer(bool next)
    {
        if(_embedded||State.Image=="")return;
        string id=_data.Str(next?"following":"previous");
        if(id=="")return;
        Visit();
        State.Image=id;
        State.Position=_data.Items("groups").Any(g=>g.ToString()==State.Group)?State.Group:"";
        Refresh();
    }
    private void PlayerActions(VisualElement row,JsonElement player)
    {
        if(!_embedded&&_data.Num("rowNumber") is float n)
        {
            Add(row,"‹ Prev",()=>StepPlayer(false)).SetEnabled(_data.Str("previous")!="");
            Text(row,$"{n:N0} / {_data.Num("totalRows"):N0}",14,Muted,120);
            Add(row,"Next ›",()=>StepPlayer(true)).SetEnabled(_data.Str("following")!="");
            Rule(row);
        }
        Add(row,"Copy name",()=>{
            GUIUtility.systemCopyBuffer=player.Str("name");
            Notify("Copied "+player.Str("name"));
        });
        if(player.Str("source")=="Shortlist snapshot")
        {
            Text(row,"Saved snapshot   ·   Saved score "+player.Display("saved_score"),14,Muted,275);
            return;
        }
        if(player.Str("group")=="")return;
        bool pinned=State.Get("pin")==State.Image;
        Add(row,pinned?"Unpin":"Pin compare",()=>{
            State.Pin(pinned?null:State.Image,pinned?null:player.Str("group"));Refresh();
        },pinned).tooltip="Keep this player first in comparisons for "+player.Str("group");
        if(_data.Str("crossPin")=="True")
            Add(row,"Pinned   "+_data.Str("pinnedName")+"   ·   "+State.Get("pinGroup")+"   ×",()=>{
                State.Pin(null,null);Refresh();
            }).style.maxWidth=243;
    }
    private void Help()
    {
        Dismiss();
        _popup=new VisualElement();
        Cover(_popup);
        _popup.style.backgroundColor=new StyleColor(new Color(0,0,0,.62f));
        _popup.style.alignItems=Align.Center;
        _popup.style.justifyContent=Justify.Center;
        _page.Add(_popup);
        var panel=new VisualElement();
        panel.style.width=565;
        panel.style.backgroundColor=new StyleColor(Surface);
        panel.style.paddingLeft=panel.style.paddingRight=18;
        panel.style.paddingTop=panel.style.paddingBottom=12;
        Border(panel,1,Line,6);_popup.Add(panel);
        var head=Row(panel,44);
        Text(head,"Moneyball shortcuts",18,White);
        Add(head,"Close",Dismiss);
        foreach(var (key,action) in new[]{
            ("/  or  ⌘F","Focus player search"),("↑   ↓   Return","Choose a search suggestion"),
            ("←   →","Previous or next report in table order"),("Shift + click","Add a sort column or reverse its order"),
            ("Page Up / Down","Change result page"),("Esc","Dismiss a menu or go back"),("?","Show shortcuts")})
        {
            var line=Row(panel,37);
            Text(line,key,15,Accent,175);
            Text(line,action,15,White);
        }
        _page.Focus();
    }
    private string MetricTip(string key,bool inverted=false)
    {
        bool lower=_data.Items("lower").Any(k=>k.ToString()==key)^inverted;
        var tip=_data.Field("tips").Str(key,MetricName(key));
        return tip+(_data.Field("labels").Str(key)==""?"":lower?"   ·   Lower is better":"   ·   Higher is better");
    }
    private void Actions()
    {
        string theme=Light?"Use dark theme":"Use light theme";
        var commands=new List<string>{"Export CSV","Export table columns","Update Archive","Restore last view",
            State.On("compact")?"Show filters":"Expand table",theme,"Keyboard shortcuts","Reset table and filters"};
        if(ScoutState.Saved.ContainsKey("undoList"))commands.Insert(0,"Undo shortlist change");
        if(ScoutState.Saved.ContainsKey("undoView"))commands.Insert(0,"Restore deleted view");
        Pick("Actions",commands,s=>{
            switch(s)
            {
                case "Export CSV":State.Export="csv";break;
                case "Export table columns":
                    var cols=State.List("columns");
                    if(cols.Count==0)cols=Basic.ToList();
                    if(State.Get("sort")=="proj_league_score"){
                        cols.Remove("proj_league_score");cols.Insert(Math.Min(2,cols.Count),"proj_league_score");
                    }
                    Opt["exportColumns"]=cols;State.Export="columns";break;
                case "Update Archive":State.Export="list";break;
                case "Restore last view":
                    if(!ScoutState.Saved.TryGetValue("lastView",out var previous)){Notify("No previous view saved.");return;}
                    Visit();State.RestoreView(previous);_lastTable=null;break;
                case "Undo shortlist change":State.UndoShortlist();break;
                case "Restore deleted view":
                    var key=ScoutState.Saved["undoView"];
                    while(ScoutState.Saved.ContainsKey(key))key+=" (restored)";
                    State.Save(key,ScoutState.Saved["undoData"]);State.Save("undoView",null);State.Save("undoData",null);
                    Notify("Restored "+key);break;
                case "Keyboard shortcuts":Help();return;
                case "Expand table":case "Show filters":Opt["compact"]=!State.On("compact");break;
                case "Reset table and filters":
                    Visit();State.Options=new ScoutState().Options;State.Sync();State.Page=0;_lastTable=null;break;
                default:
                    Light=!Light;State.Save("light",Light?"1":"0");break;
            }
            Refresh();
        });
    }

    private void RememberView()
    {
        if(_embedded||State.Image!=""||State.View is not ("Scatter" or "Rankings"))return;
        var snapshot=State.Snapshot();
        if(_lastSaved==snapshot)return;
        if(_lastSaved!=null||State.Group!="Squad"||!ScoutState.Saved.ContainsKey("lastView"))
            State.Save("lastView",snapshot);
        _lastSaved=snapshot;
    }
}
