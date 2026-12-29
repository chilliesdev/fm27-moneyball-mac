using System.Collections.Generic;
using System.Linq;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

// FM owns the panel stack and its selection. Temporarily replace just the
// active style on the native caption or indicator while a mod tab covers it.
internal sealed class TabHighlight
{
    private readonly string _on,_off;
    private VisualElement _row;
    private readonly List<(VisualElement item,bool hadOff)> _hidden=new();

    internal TabHighlight(string prefix){_on=prefix+"true";_off=prefix+"false";}

    internal void Show(VisualElement row,VisualElement selected)
    {
        if(row==null||selected==null||!row.Contains(selected))
        {
            Restore();
            return;
        }
        if(row.Pointer!=_row?.Pointer)Restore();
        _row=row;
        // Take a snapshot before changing any selectors. FM can build several
        // indicators for a single dropdown, including a hidden phone layout.
        var active=row.Query<VisualElement>(null,_on).ToList();
        // FM may select a different native tab before closing our page.
        // Keep only the newest group of native selection marks in that case.
        bool newSelection=false;
        for(int i=0;i<active.Count;i++)
        {
            var item=active[i];
            if(item.Pointer==selected.Pointer||selected.Contains(item))continue;
            if(!_hidden.Exists(entry=>entry.item.Pointer==item.Pointer))
            {
                if(!newSelection)_hidden.Clear();
                newSelection=true;
                _hidden.Add((item,item.ClassListContains(_off)));
            }
            item.RemoveFromClassList(_on);
            item.AddToClassList(_off);
        }
    }

    private void Restore()
    {
        if(_row==null)return;
        // A new native selection takes precedence over the original. Never
        // restore an indicator that left this row.
        if(_row.Q<VisualElement>(null,_on)==null)
        {
            foreach(var (item,hadOff) in _hidden)
            {
                if(!_row.Contains(item)||!item.ClassListContains(_off))continue;
                if(!hadOff)item.RemoveFromClassList(_off);
                item.AddToClassList(_on);
            }
        }
        _hidden.Clear();
        _row=null;
    }
}
