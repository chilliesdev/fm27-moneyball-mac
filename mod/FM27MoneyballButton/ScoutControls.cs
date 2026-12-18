using System;
using SI.Input;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage
{
    private static VirtualMouseSubsystem _mouse;
    private static IntPtr _cursorOwner;
    // FM uses a separate virtual pointer for controllers. A desktop mouse
    // reads the UI Toolkit cursor style on the element under the pointer.
    private static Texture2D _hand;
    private static StyleCursor _linkStyle;
    private static ICursorManager _cursorManager;
    private static bool _loggedCursor;
    private static StyleCursor LinkCursor()
    {
        if(_hand==null)
        {
            const int size=32;
            var pixels=new Color[size*size];
            // Round strokes for the index finger, three bent fingers and thumb.
            var strokes=new (float x,float y,float dx,float dy,float r)[]{
                (10,4,0,15,3),(15,11,0,9,3),(20,12,0,8,3),(25,14,-1,7,3),
                (5,16,7,8,3),(13,21,9,0,5),(14,26,7,0,4)};
            for(int y=0;y<size;y++)
            for(int x=0;x<size;x++)
            {
                float d=size;
                foreach(var s in strokes)
                {
                    float a=x-s.x,b=y-s.y;
                    float t=Math.Clamp((a*s.dx+b*s.dy)/(s.dx*s.dx+s.dy*s.dy),0,1);
                    a-=t*s.dx;b-=t*s.dy;
                    d=Math.Min(d,MathF.Sqrt(a*a+b*b)-s.r);
                }
                float tone=.12f+.88f*Math.Clamp(-d-.65f,0,1);
                pixels[(size-1-y)*size+x]=new Color(tone,tone,tone,Math.Clamp(.75f-d,0,1));
            }
            _hand=new Texture2D(size,size,TextureFormat.RGBA32,false){hideFlags=HideFlags.HideAndDontSave};
            _hand.SetPixels(pixels);
            _hand.Apply(false,false);
            _linkStyle=new StyleCursor(new UnityEngine.UIElements.Cursor{texture=_hand,hotspot=new Vector2(10,2)});
        }
        return _linkStyle;
    }
    private static void CursorOver(VisualElement target,bool active)
    {
        if(!active&&_cursorOwner!=target.Pointer)return;
        if(active&&_cursorOwner==target.Pointer)return;
        _cursorOwner=active?target.Pointer:IntPtr.Zero;
        // A chart point changes under the mouse without a panel enter event.
        // Update the panel immediately. Release it even on a tab change.
        if(active)
        {
            _cursorManager=target.elementPanel?.cursorManager;
            _cursorManager?.SetCursor(LinkCursor().value);
            if(!_loggedCursor&&_cursorManager?.TryCast<CursorManager>() is CursorManager manager)
            {
                Plugin.Logger.LogInfo($"Link cursor · hand applied {manager.isCursorOverriden}");
                _loggedCursor=manager.isCursorOverriden;
            }
        }
        else
        {
            _cursorManager?.ResetCursor();
            _cursorManager=null;
        }
        if(_mouse==null)_mouse=UnityEngine.Object.FindFirstObjectByType<VirtualMouseSubsystem>(FindObjectsInactive.Include);
        if(_mouse==null||!_mouse.IsActive)return;
        if(active)_mouse.AddCursorState(VirtualMouseSubsystem.CursorIconStates.Interactable);
        else _mouse.RemoveCursorState(VirtualMouseSubsystem.CursorIconStates.Interactable);
    }
    private static void Clickable(VisualElement target)
    {
        target.style.cursor=LinkCursor();
        target.RegisterCallback((EventCallback<MouseEnterEvent>)(_=>CursorOver(target,target.enabledInHierarchy)));
        target.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>CursorOver(target,false)));
        target.RegisterCallback((EventCallback<DetachFromPanelEvent>)(_=>CursorOver(target,false)));
    }

    private static void CheckMark(VisualElement host,bool marked)
    {
        var icon=new VisualElement{pickingMode=PickingMode.Ignore};
        icon.style.width=icon.style.height=15;
        icon.style.flexShrink=0;
        Border(icon,1.25f,White,2);
        icon.style.backgroundColor=new StyleColor(marked?White:Clear);
        if(marked)icon.generateVisualContent=(Action<MeshGenerationContext>)(ctx=>{
            var pen=ctx.painter2D;
            pen.strokeColor=Base;pen.lineWidth=1.6f;
            pen.BeginPath();pen.MoveTo(new(2,7));pen.LineTo(new(5,10));pen.LineTo(new(11,3));pen.Stroke();
        });
        host.Add(icon);
    }

    private static Button Switch(VisualElement host,string label,bool on,Action action)
    {
        var b=Button("",action,false,31,true);
        b.tooltip=label;
        b.style.flexDirection=FlexDirection.Row;b.style.alignItems=Align.Center;
        var text=Text(b,label,15,White);
        text.style.flexGrow=0;text.style.flexBasis=StyleKeyword.Auto;
        var track=new VisualElement{pickingMode=PickingMode.Ignore};
        track.style.width=44;track.style.height=24;
        track.style.marginLeft=6;
        track.style.justifyContent=Justify.Center;
        track.style.alignItems=on?Align.FlexEnd:Align.FlexStart;
        track.style.backgroundColor=new StyleColor(Surface);
        track.style.paddingLeft=track.style.paddingRight=4;
        Border(track,1,on?Accent:Muted,12);
        var handle=new VisualElement{pickingMode=PickingMode.Ignore};
        handle.style.width=handle.style.height=16;
        handle.style.backgroundColor=new StyleColor(on?Accent:Muted);
        Border(handle,0,Clear,8);
        track.Add(handle);b.Add(track);host.Add(b);
        return b;
    }
}
