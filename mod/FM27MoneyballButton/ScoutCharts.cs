using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UIElements;

namespace FM27MoneyballButton;

internal sealed partial class ScoutPage
{
    private static readonly Color[] DaySeries={new(.01f,.38f,.28f),new(.44f,.1f,.69f),new(.62f,.28f,.01f),new(.04f,.29f,.65f),new(.68f,.12f,.19f)};
    private static Color[] Series=>Light?DaySeries:NightSeries;
    private static readonly Color[] NightSeries={new(.29f,.9f,.67f),new(.92f,.54f,1f),new(1,.74f,.38f),new(.48f,.76f,1),new(1,.57f,.55f)};
    private static void PathLine(Painter2D pen,Color color,float width,Vector2 a,Vector2 b)
    {
        pen.strokeColor=color;
        pen.lineWidth=width;
        pen.BeginPath();
        pen.MoveTo(a);
        pen.LineTo(b);
        pen.Stroke();
    }
    private static void Dot(Painter2D pen,Vector2 p,float radius,Color color)
    {
        pen.fillColor=color;
        pen.BeginPath();
        pen.Arc(p,radius,Angle.Degrees(0),Angle.Degrees(360),ArcDirection.Clockwise);
        pen.Fill(FillRule.NonZero);
    }

    private static Label PlotLabel(VisualElement host,string text,Color color,float size=14)
    {
        var label=Text(host,text,size,color);
        label.style.position=Position.Absolute;
        label.style.unityTextAlign=TextAnchor.MiddleCenter;
        label.style.height=24;
        label.style.marginLeft=label.style.marginRight=0;
        return label;
    }
    private static void Place(Label label,Vector2 centre,float width)
    {
        label.style.left=centre.x-width/2;
        label.style.top=centre.y-12;
        label.style.width=width;
    }
    private static void Arc(Painter2D pen,Vector2 c,float radius,float start,float end,float width,Color color)
    {
        if(radius<=0||width<=0||end<=start)return;
        pen.BeginPath();pen.strokeColor=color;pen.lineWidth=width;
        pen.Arc(c,radius,Angle.Degrees(start),Angle.Degrees(end),ArcDirection.Clockwise);
        pen.Stroke();
    }

    private void ScoreRings(VisualElement host,JsonElement[] axes,int[] selected,float[][] series)
    {
        var grid=Row(host,0);Grow(grid);grid.style.minHeight=0;
        foreach(int index in selected)
        {
            var panel=new VisualElement();Grow(panel);panel.style.alignSelf=Align.Stretch;grid.Add(panel);
            var label=Text(Row(panel,28),axes[index].Str("label"),16,White);
            MetricHint(label,axes[index].Str("key"));
            label.style.unityTextAlign=TextAnchor.MiddleCenter;
            var circle=new VisualElement();Grow(circle);panel.Add(circle);
            var primary=series[0][index];
            var value=PlotLabel(circle,float.IsFinite(primary)?(primary*100).ToString("0.#"):"—",White,34);
            Font(value,_navSample);value.style.height=43;
            var suffix=PlotLabel(circle,"out of 100",Muted,13);
            var actual=PlotLabel(circle,_data.Field("player").Display(axes[index].Str("key"),false)
                +"   "+axes[index].Str("label"),Bright,15);
            float Radius()=>Math.Min(164,Math.Min(circle.contentRect.width,circle.contentRect.height)/2-8);
            circle.RegisterCallback((EventCallback<GeometryChangedEvent>)(_=>{
                var c=circle.contentRect.center;
                bool room=Radius()>=116;
                Place(value,c+new Vector2(0,room?-38:-21),92);
                Place(suffix,c+new Vector2(0,room?0:17),84);
                actual.style.display=room?DisplayStyle.Flex:DisplayStyle.None;
                Place(actual,c+new Vector2(0,33),Math.Max(1,(Radius()-36)*1.7f));
            }));
            circle.generateVisualContent=(Action<MeshGenerationContext>)(ctx=>{
                var c=circle.contentRect.center;
                float radius=Radius();
                float width=Math.Min(27,(radius-42)/series.Length);
                for(int i=0;i<series.Length;i++)
                {
                    float r=radius-(i+.5f)*width;
                    Arc(ctx.painter2D,c,r,-90,270,width*.76f,Surface);
                    if(float.IsFinite(series[i][index]))
                        Arc(ctx.painter2D,c,r,-90,-90+360*series[i][index],width*.76f,series.Length==1?Rating(primary*100):Series[i]);
                }
            });
        }
    }

    private void Radar(VisualElement host)
    {
        var axes=_data.Items("axes").ToArray();
        var series=_data.Items("series").Select(a=>a.EnumerateArray().Select(x=>
            x.ValueKind==JsonValueKind.Number?x.GetSingle()/100:float.NaN).ToArray()).ToArray();
        var available=Enumerable.Range(0,axes.Length).Where(i=>series.Any(row=>float.IsFinite(row[i]))).ToArray();
        if(available.Length==0){Text(Row(host,50),"No measured statistics for this role.",15,Muted);return;}
        if(available.Length<=2){ScoreRings(host,axes,available,series);return;}
        var plot=new VisualElement();
        Grow(plot);plot.style.minHeight=0;
        host.Add(plot);
        var labels=axes.Select(x=>PlotLabel(plot,x.Str("label"),Muted)).ToArray();
        for(int i=0;i<labels.Length;i++)MetricHint(labels[i],axes[i].Str("key"));
        var vectors=axes.Select((_,i)=>{
            float t=i*2*MathF.PI/axes.Length;
            return new Vector2(MathF.Sin(t),-MathF.Cos(t));
        }).ToArray();
        var valuesByPlayer=_data.Items("axisValues").Select(a=>a.EnumerateArray().Select(x=>
            x.ValueKind==JsonValueKind.Number?x.GetSingle().ToString("0.###"):"—").ToArray()).ToArray();
        var scores=axes.Select((_,i)=>PlotLabel(plot,float.IsFinite(series[0][i])?(series[0][i]*100).ToString("0.#"):"—",Bright,14)).ToArray();
        var overall=series.Length==1?PlotLabel(plot,_data.Field("player").Display("score"),White,20):null;
        if(overall!=null)Font(overall,_navSample);
        var focus=PlotLabel(plot,"",White,15);
        focus.style.backgroundColor=new StyleColor(Light?Panel:new Color(.06f,.065f,.09f,.96f));
        focus.style.display=DisplayStyle.None;
        Border(focus,1,Line,4);
        int hovered=-1;
        void Highlight(int i)
        {
            if(hovered==i)return;
            if(hovered>=0)labels[hovered].style.color=new StyleColor(Muted);
            hovered=i;
            if(i<0){focus.style.display=DisplayStyle.None;return;}
            labels[i].style.color=new StyleColor(White);
            focus.text=axes[i].Str("label")+"    "+string.Join("   /   ",valuesByPlayer.Select(p=>p[i]));
            Place(focus,plot.contentRect.center,Math.Min(395,plot.contentRect.width));
            focus.style.display=DisplayStyle.Flex;
        }
        plot.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>Highlight(-1)));
        plot.RegisterCallback((EventCallback<MouseMoveEvent>)(e=>{
            var delta=e.localMousePosition-plot.contentRect.center;
            float angle=MathF.Atan2(delta.x,-delta.y);
            int i=((int)MathF.Round(angle*vectors.Length/(2*MathF.PI))+vectors.Length)%vectors.Length;
            Highlight(delta.sqrMagnitude<900?-1:i);
        }));
        float Radius()=>Math.Max(1,Math.Min(plot.contentRect.width*.5f-Math.Min(151,plot.contentRect.width*.22f),plot.contentRect.height*.5f-57));
        plot.RegisterCallback((EventCallback<GeometryChangedEvent>)(_=>{
            var c=plot.contentRect.center;
            if(overall!=null)
            {
                Place(overall,c,66);
                overall.style.display=Radius()>=145?DisplayStyle.Flex:DisplayStyle.None;
            }
            for(int i=0;i<labels.Length;i++)
            {
                var v=vectors[i];
                var p=c+v*(Radius()+33);
                float width=Math.Min(158,c.x*.68f);
                p.x=Math.Clamp(p.x+v.x*width*.5f,width/2,Math.Max(width/2,c.x*2-width/2));
                bool fits=plot.contentRect.height>=340;
                Place(labels[i],p+new Vector2(0,fits?-9:0),width);
                Place(scores[i],p+new Vector2(0,10),56);
                scores[i].style.display=fits?DisplayStyle.Flex:DisplayStyle.None;
            }
        }));
        plot.generateVisualContent=(Action<MeshGenerationContext>)(ctx=>{
            var pen=ctx.painter2D;
            var c=plot.contentRect.center;
            var r=Radius();
            if(r<2)return;
            if(series.Length==1)
            {
                // Single-player percentile wheel. Each spoke is independent.
                float step=360f/axes.Length,inner=r*.18f;
                for(int i=0;i<axes.Length;i++)
                {
                    float a=i*step-90-step/2+1,b=a+step-2;
                    Arc(pen,c,(r+inner)/2,a,b,r-inner,new Color(.14f,.15f,.19f));
                    if(!float.IsFinite(series[0][i]))continue;
                    float span=series[0][i]*(r-inner);
                    var color=Rating(series[0][i]*100);
                    Arc(pen,c,inner+span/2,a,b,span,color);
                }
                for(int ring=1;ring<=5;ring++)
                    Arc(pen,c,inner+(r-inner)*ring/5,-90,270,1,new Color(1,1,1,.19f));
                return;
            }
            for(int ring=5;ring>0;ring--)
            {
                pen.BeginPath();
                pen.MoveTo(c+vectors[0]*(r*ring/5));
                foreach(var v in vectors.Skip(1))pen.LineTo(c+v*(r*ring/5));
                pen.ClosePath();
                pen.fillColor=ring%2==0?Surface:new Color(.145f,.154f,.19f);
                pen.Fill(FillRule.NonZero);
                pen.lineWidth=1;pen.strokeColor=Line;pen.Stroke();
            }
            foreach(var v in vectors)PathLine(pen,Line,1,c,c+v*r);
            for(int j=series.Length-1;j>=0;j--)
            {
                var values=series[j];
                var color=Series[j%Series.Length];
                Vector2 Point(int i)=>c+vectors[i]*(r*values[i]);
                if(values.All(float.IsFinite))
                {
                    pen.BeginPath();pen.MoveTo(Point(0));
                    for(int i=1;i<values.Length;i++)pen.LineTo(Point(i));
                    pen.ClosePath();
                    var tint=color;tint.a=.22f;pen.fillColor=tint;pen.Fill(FillRule.NonZero);
                }
                for(int i=0;i<values.Length;i++)
                {
                    int next=(i+1)%values.Length;
                    if(!float.IsFinite(values[i]))continue;
                    if(float.IsFinite(values[next]))PathLine(pen,color,2,Point(i),Point(next));
                    Dot(pen,Point(i),3.5f,color);
                }
            }
        });
    }
    private static void Trend(VisualElement box,JsonElement[] rows,JsonElement[] rivals,string key)
    {
        var values=rows.Select(r=>r.Num(key)).ToArray();
        var comparison=rivals.Select(r=>r.Num(key)).ToArray();
        var observed=values.Concat(comparison).Where(v=>v.HasValue).Select(v=>v.Value).ToArray();
        if(observed.Length<2)
        {
            Text(Row(box,36),"This statistic needs two seasons of data for a trend.",14,Muted);
            return;
        }
        float min=observed.Min(),max=observed.Max();
        float pad=Math.Max((max-min)*.2f,key=="avg_rating"?.1f:.01f);
        float low=min>=0?Math.Max(0,min-pad):min-pad;
        float high=max+pad;
        var plot=new VisualElement();
        Grow(plot);
        plot.style.marginLeft=94;plot.style.marginRight=52;
        plot.style.marginTop=20;plot.style.marginBottom=34;
        box.Add(plot);
        var ticks=Enumerable.Range(0,5).Select(i=>PlotLabel(plot,Tick(low+(high-low)*i/4,key),Muted,13)).ToArray();
        var seasons=rows.Select(r=>PlotLabel(plot,r.Str("season"),Muted,13)).ToArray();
        var figures=rows.Select(r=>PlotLabel(plot,r.Display(key),Bright,14)).ToArray();
        var alternate=rivals.Select(r=>PlotLabel(plot,r.Display(key),Series[1],13)).ToArray();
        float X(int i)=>12+Math.Max(1,plot.contentRect.width-24)*i/(rows.Length-1);
        float Y(float value)=>plot.contentRect.height*(high-value)/(high-low);
        plot.RegisterCallback((EventCallback<GeometryChangedEvent>)(_=>{
            float h=plot.contentRect.height;
            for(int i=0;i<ticks.Length;i++)
            {
                Place(ticks[i],new(-58,h*(1-i/4f)),58);
                ticks[i].style.unityTextAlign=TextAnchor.MiddleRight;
                ticks[i].style.display=h>=113||i%2==0?DisplayStyle.Flex:DisplayStyle.None;
            }
            int stride=Math.Max(1,(int)Math.Ceiling(88/Math.Max(1,X(1)-X(0))));
            for(int i=0;i<rows.Length;i++)
            {
                bool show=(rows.Length-1-i)%stride==0;
                seasons[i].style.display=figures[i].style.display=show?DisplayStyle.Flex:DisplayStyle.None;
                Place(seasons[i],new(X(i),h+16),86);
                bool above=comparison.Length==0||!(comparison[i]>values[i]);
                Place(figures[i],new(X(i),values[i] is float v?Y(v)+(above?-16:16):h/2),82);
                if(i<comparison.Length)
                {
                    alternate[i].style.display=show&&comparison[i].HasValue?DisplayStyle.Flex:DisplayStyle.None;
                    Place(alternate[i],new(X(i),comparison[i] is float a?Y(a)+(above?16:-16):h/2),82);
                }
            }
            plot.MarkDirtyRepaint();
        }));
        plot.generateVisualContent=(Action<MeshGenerationContext>)(ctx=>{
            var pen=ctx.painter2D;
            float w=plot.contentRect.width,h=plot.contentRect.height;
            for(int i=0;i<=4;i++)PathLine(pen,Line,1,new(0,h*i/4),new(w,h*i/4));
            void Draw(float?[] data,Color color)
            {
                for(int i=0;i<data.Length;i++)
                {
                    if(data[i] is not float current)continue;
                    var point=new Vector2(X(i),Y(current));
                    if(i>0 && data[i-1] is float last)
                        PathLine(pen,color,2,new(X(i-1),Y(last)),point);
                    Dot(pen,point,5,color);
                    Dot(pen,point,2,Base);
                }
            }
            Draw(values,Series[0]);
            Draw(comparison,Series[1]);
        });
    }
    private float _pointDue;
    private string _pointRequest;
    private Action<JsonElement> _pointReady;
    internal string TakePoint()
    {
        if(_pointRequest==null||Time.unscaledTime<_pointDue||_popup!=null)return null;
        var id=_pointRequest;_pointRequest=null;return id;
    }
    internal void PointResult(JsonElement data)=>_pointReady?.Invoke(data);
    private VisualElement Plot(VisualElement box,string xKey,string yKey)
    {
        var points=_data.Items("points").Select(p=>(x:p[0].GetSingle(),y:p[1].GetSingle(),id:p[2].ToString(),
            name:p[3].ToString(),a:p[4].GetSingle(),b:p[5].GetSingle(),kind:p[6].GetInt32())).ToArray();
        var axes=_data.Items("extent").Select(x=>x.GetSingle()).ToArray();
        if(axes.Length!=4)
        {
            string message=_data.Str("chartSource");
            Text(Row(box,56),message.StartsWith("Shots faced")?message:"No players have both statistics in this range.",16,Muted);
            return null;
        }
        var means=_data.Items("mean").Select(x=>x.GetSingle()).ToArray();
        var descriptions=_data.Items("quadrants").ToArray();
        float splitX=Math.Clamp((means[0]-axes[0])/axes[1],0,1);
        float splitY=Math.Clamp(1-(means[1]-axes[2])/axes[3],0,1);
        var head=Row(box,34);
        var normal=new Color(.73f,.735f,.78f,.88f);
        var squad=new Color(.72f,.26f,.91f);
        var selected=Series[2];
        string status=$"{points.Length:N0} plotted   ·   {_data.Num("elite"):N0} in best quadrant";
        if(_data.Num("omitted")>0)status+=$"   ·   {_data.Num("omitted"):N0} missing data";
        if(_data.Num("outside")>0)status+=$"   ·   {_data.Num("outside"):N0} outside view";
        if(_data.Num("hidden")>0)status+=$"   ·   {_data.Num("hidden"):N0} hidden";
        Text(head,status,15,White);
        bool boxMode=false;
        Vector2? origin=null;
        Button zoomButton=null;
        Text(head,$"Group averages    X  {Tick(means[0],xKey)}     Y  {Tick(means[1],yKey)}",14,Muted,310);
        Color Colour(int type)=>type switch{4=>Bright,3=>Series[3],2=>selected,1=>squad,_=>normal};
        var keys=new[]{"Other players","My squad","Comparison","Shortlist","Benchmark"};
        foreach(int marker in _data.Items("series").Select(v=>v.GetInt32()))
        {
            string name=keys[marker];var color=Colour(marker);
            string key=marker.ToString();
            bool hidden=State.List("hiddenSeries").Contains(key);
            var toggle=Button("",()=>{State.Toggle("hiddenSeries",key);Refresh();},false,28,true);
            toggle.tooltip=(hidden?"Show ":"Hide ")+name;
            toggle.style.flexDirection=FlexDirection.Row;toggle.style.alignItems=Align.Center;
            var swatch=new VisualElement();
            swatch.style.width=swatch.style.height=11;swatch.style.backgroundColor=new StyleColor(hidden?Clear:color);
            Border(swatch,1,hidden?Muted:White,6);toggle.Add(swatch);
            Text(toggle,name,14,hidden?Muted:White,name.Length*8+25);head.Add(toggle);
        }
        var plot=new VisualElement();
        Grow(plot);plot.style.minHeight=0;
        plot.style.marginLeft=108;plot.style.marginRight=45;plot.style.marginTop=48;plot.style.marginBottom=77;
        box.Add(plot);
        var xlabel=Text(Row(box,28),MetricName(xKey),18,White);
        xlabel.style.unityTextAlign=TextAnchor.MiddleCenter;
        var ylabel=PlotLabel(plot,MetricName(yKey),White,18);
        MetricHint(xlabel,xKey);MetricHint(ylabel,yKey);
        ylabel.style.rotate=new StyleRotate(new Rotate(Angle.Degrees(-90)));
        var tones=Light?new[]{DaySeries[4],DaySeries[2],DaySeries[0]}:new[]{new Color(1,.29f,.29f),new Color(1,.94f,.26f),new Color(.52f,.93f,.31f)};
        var corners=descriptions.Select((q,i)=>{
            var color=tones[(int)(q.Num("quality")??1)];
            var a=PlotLabel(plot,q.Str("vertical"),color,15);
            var b=PlotLabel(plot,q.Str("horizontal"),color,15);
            a.style.unityTextAlign=b.style.unityTextAlign=i%2==0?TextAnchor.MiddleLeft:TextAnchor.MiddleRight;
            a.pickingMode=b.pickingMode=PickingMode.Position;
            a.tooltip=b.tooltip=$"{q.Num("count"):N0} players   ·   "+q.Str("label");
            return (a,b);
        }).ToArray();
        var ticks=Enumerable.Range(0,6).Select(i=>(
            bottom:PlotLabel(plot,Tick(axes[0]+axes[1]*i/5,xKey),Muted),
            left:PlotLabel(plot,Tick(axes[2]+axes[3]*i/5,yKey),Muted))).ToArray();

        var tags=Enumerable.Range(0,points.Length).Where(i=>points[i].kind==4||State.On("names")&&(points[i].kind>0||i<30))
            .OrderByDescending(i=>points[i].kind).Take(50)
            .Select(i=>(i,label:PlotLabel(plot,points[i].name,Colour(points[i].kind),13))).ToArray();
        // As in Player Analytics, distinguish our players with their faces.
        var faces=Enumerable.Range(0,points.Length).Where(i=>points[i].kind is 1 or 2 or 4).OrderByDescending(i=>points[i].kind).Take(42).Select(i=>{
            var icon=new VisualElement{pickingMode=PickingMode.Ignore};
            icon.style.position=Position.Absolute;
            icon.style.width=icon.style.height=25;
            icon.style.overflow=Overflow.Hidden;
            Border(icon,1.5f,Colour(points[i].kind),13);
            icon.style.backgroundColor=new StyleColor(Base);
            var name=points[i].name.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            var label=Text(icon,name.Length>0?name[^1][..1]:"",13,White);
            label.style.unityTextAlign=TextAnchor.MiddleCenter;
            plot.Add(icon);
            Picture(icon,"person_"+points[i].id,22,label);
            return (i,icon);
        }).ToArray();
        float plotWidth=0,plotHeight=0;
        Vector2 Point(int i)
        {
            var pt=points[i];
            return new Vector2((pt.x*1500-105)/1335*plotWidth,(pt.y*800-70)/630*plotHeight);
        }
        var tip=PlotLabel(plot,"",White);
        tip.style.backgroundColor=new StyleColor(Surface);
        Border(tip,1,Line,5);
        tip.style.display=DisplayStyle.None;
        tip.style.height=62;
        var occupied=new System.Collections.Generic.List<Rect>();
        var visible=new System.Collections.Generic.List<int>();
        var cells=new Dictionary<(int,int),List<int>>();
        var portraits=new Dictionary<int,Vector2>();
        plot.RegisterCallback((EventCallback<GeometryChangedEvent>)(_=>{
            float w=plot.contentRect.width,h=plot.contentRect.height;
            if(w<10||h<10)return;
            plotWidth=w;plotHeight=h;
            Place(ylabel,new(-94,h/2),Math.Max(1,h));
            for(int i=0;i<corners.Length;i++)
            {
                var (a,b)=corners[i];
                bool left=i%2==0,top=i<2;
                bool shown=(left?splitX>0:splitX<1)&&(top?splitY>0:splitY<1);
                a.style.display=b.style.display=shown?DisplayStyle.Flex:DisplayStyle.None;
                float width=w*.49f,side=left?width/2:w-width/2;
                Place(a,new(side,top?-35:h+20),width);
                Place(b,new(side,top?-15:h+40),width);
            }
            portraits.Clear();
            foreach(var (idx,icon) in faces)
            {
                // When players have the same appearances, keep their exact
                // data points and put overlapping portraits beside them.
                var point=Point(idx);
                var pos=point;
                for(int step=0;step<=10;step++)
                {
                    float x=point.x+(step%2==0?-1:1)*((step+1)/2)*29;
                    if(x<0||x>w)continue;
                    var candidate=new Vector2(x,point.y);
                    if(portraits.Values.Any(p=>(p-candidate).sqrMagnitude<27*27))continue;
                    pos=candidate;break;
                }
                portraits[idx]=pos;
                icon.style.left=pos.x-12.5f;icon.style.top=pos.y-12.5f;
            }
            for(int i=0;i<ticks.Length;i++)
            {
                Place(ticks[i].bottom,new(w*i/5,h+65),82);
                Place(ticks[i].left,new(-48,h*(1-i/5f)),71);
                ticks[i].left.style.unityTextAlign=TextAnchor.MiddleRight;
            }
            visible.Clear();occupied.Clear();cells.Clear();
            var bins=new System.Collections.Generic.HashSet<(int,int)>();
            for(int i=0;i<points.Length;i++)
            {
                var pt=Point(i);
                var cell=((int)(pt.x/16),(int)(pt.y/16));
                if(!cells.TryGetValue(cell,out var nearby))cells[cell]=nearby=new();
                nearby.Add(i);
                if(points[i].kind!=0||bins.Add(((int)(pt.x/5),(int)(pt.y/5))))visible.Add(i);
                if(points[i].kind!=0)
                {
                    var face=portraits.GetValueOrDefault(i,pt);
                    occupied.Add(new Rect(face.x-13,face.y-13,26,26));
                }
            }
            foreach(var (i,label) in tags)
            {
                label.style.display=DisplayStyle.None;
                var pt=portraits.GetValueOrDefault(i,Point(i));
                float tw=Math.Min(210,Math.Max(76,points[i].name.Length*7+16));
                foreach(var delta in new[]{new Vector2(16,-26),new Vector2(-tw-16,-26),new Vector2(16,3),new Vector2(-tw-16,3)})
                {
                    var rect=new Rect(pt+delta,new Vector2(tw,24));
                    if(rect.xMin<0||rect.yMin<0||rect.xMax>w||rect.yMax>h||occupied.Any(r=>r.Overlaps(rect)))continue;
                    occupied.Add(rect);
                    Place(label,rect.center,tw);
                    label.style.display=DisplayStyle.Flex;
                    label.style.backgroundColor=new StyleColor(new Color(.06f,.06f,.09f,.88f));
                    break;
                }
            }
            plot.MarkDirtyRepaint();
        }));
        int hover=-1;
        plot.generateVisualContent=(Action<MeshGenerationContext>)(ctx=>{
            var pen=ctx.painter2D;
            float w=plot.contentRect.width,h=plot.contentRect.height;
            float sx=w*splitX,sy=h*splitY;
            if(sx>0&&sx<w)PathLine(pen,Muted,1,new(sx,0),new(sx,h));
            if(sy>0&&sy<h)PathLine(pen,Muted,1,new(0,sy),new(w,sy));
            float radius=visible.Count>1400?3.1f:visible.Count>250?4.3f:6.6f;
            foreach(int i in visible)
            {
                int kind=points[i].kind;
                var pt=Point(i);
                if(portraits.TryGetValue(i,out var face)&&face!=pt)
                {
                    PathLine(pen,Colour(kind),1.25f,pt,face);
                    Dot(pen,pt,3,Colour(kind));
                    continue;
                }
                if(kind>0||visible.Count<600)Dot(pen,pt,kind>0?8:radius+.75f,White);
                Dot(pen,pt,kind>0?7:radius,Colour(kind));
            }
            if(hover>=0)
            {
                var pt=Point(hover);
                PathLine(pen,Muted,1,new(0,pt.y),pt);
                PathLine(pen,Muted,1,new(pt.x,h),pt);
                Dot(pen,pt,7,White);Dot(pen,pt,5,Colour(points[hover].kind));
            }
        });
        int Near(Vector2 xy)
        {
            foreach(var (id,face) in portraits)
                if((face-xy).sqrMagnitude<=169)return id;
            int index=-1;float d=169;
            int x=(int)(xy.x/16),y=(int)(xy.y/16);
            for(int col=x-1;col<=x+1;col++)
            for(int row=y-1;row<=y+1;row++)
            {
                if(!cells.TryGetValue((col,row),out var neighbours))continue;
                foreach(int i in neighbours)
                {
                    var delta=Point(i)-xy;
                    if(delta.sqrMagnitude>d||points[i].kind==0&&delta.sqrMagnitude>64)continue;
                    d=delta.sqrMagnitude;index=i;
                }
            }
            return index;
        }
        void Highlight(int i)
        {
            if(i==hover)return;
            hover=i;CursorOver(plot,i>=0);plot.MarkDirtyRepaint();
            plot.style.cursor=i>=0?LinkCursor():new StyleCursor(StyleKeyword.Null);
            tip.style.display=i<0?DisplayStyle.None:DisplayStyle.Flex;
            _pointRequest=null;_pointReady=null;
            if(i<0)return;
            var pt=Point(i);var p=points[i];
            int quadrant=(p.a>=means[0]?1:0)+(p.b<means[1]?2:0);
            tip.text=$"{p.name}   ·   {descriptions[quadrant].Num("count"):N0} in quadrant\n{MetricName(xKey)}   {Tick(p.a,xKey)}    ·    {MetricName(yKey)}   {Tick(p.b,yKey)}";
            tip.style.height=62;
            _pointRequest=p.id;_pointDue=Time.unscaledTime+.18f;
            _pointReady=data=>{
                var player=data.Field("player");
                if(data.Str("point")!=p.id||player.Str("name")==""||tip.panel==null)return;
                var projection=player.Num("proj_league_score")==null?"":
                    "   →   "+player.Display("proj_league_score")+"   "+player.Str("projection_target")+
                    (player.Str("projection_proxy")=="True"?" (estimate)":"");
                tip.text+="\n"+player.Display("club")+"   ·   "+player.Display("league")+"   ·   "+player.Display("age")+" yrs"+
                    "\n"+player.Display("positions")+"   ·   "+player.Display("minutes")+" min   ·   "+player.Display("value")+
                    "   ·   MB "+player.Display("score")+projection+
                    (player.Str("tracking_reliable")=="False"?"   ·   Partial tracking":"");
                tip.style.height=104;
                _pointReady=null;
            };
            float width=Math.Min(plot.contentRect.width,545);
            var centre=new Vector2(Math.Clamp(pt.x,width/2,plot.contentRect.width-width/2),pt.y>121?pt.y-100:pt.y+34);
            Place(tip,centre-new Vector2(0,19),width);
        }
        var selection=new VisualElement{pickingMode=PickingMode.Ignore};
        selection.style.position=Position.Absolute;
        selection.style.backgroundColor=new StyleColor(new Color(.73f,.38f,.96f,.18f));
        selection.style.display=DisplayStyle.None;
        Border(selection,1,Accent,2);
        plot.Add(selection);
        void Cancel(){origin=null;selection.style.display=DisplayStyle.None;}
        zoomButton=Add(head,"Box zoom",()=>{
            Cancel();boxMode=!boxMode;
            zoomButton.text=boxMode?"Select first corner":"Box zoom";
        });
        zoomButton.tooltip="Drag on the chart or select two opposite corners. Click again to cancel.";
        plot.RegisterCallback((EventCallback<MouseLeaveEvent>)(_=>{if(!boxMode)Cancel();Highlight(-1);}));
        plot.RegisterCallback((EventCallback<DetachFromPanelEvent>)(_=>CursorOver(plot,false)));
        plot.RegisterCallback((EventCallback<MouseMoveEvent>)(e=>{
            var pt=e.localMousePosition;
            if(origin is not Vector2 start){Highlight(boxMode?-1:Near(pt));return;}
            Highlight(-1);
            selection.style.left=Math.Min(start.x,pt.x);selection.style.top=Math.Min(start.y,pt.y);
            selection.style.width=Math.Abs(start.x-pt.x);selection.style.height=Math.Abs(start.y-pt.y);
            selection.style.display=DisplayStyle.Flex;
        }));
        plot.RegisterCallback((EventCallback<MouseDownEvent>)(e=>{
            if(e.button==0&&!boxMode)origin=e.localMousePosition;
        }));
        plot.RegisterCallback((EventCallback<MouseUpEvent>)(e=>{
            if(e.button!=0)return;
            if(boxMode&&origin==null)
            {
                origin=e.localMousePosition;
                zoomButton.text="Select opposite corner";
                selection.style.left=origin.Value.x-3;selection.style.top=origin.Value.y-3;
                selection.style.width=selection.style.height=6;selection.style.display=DisplayStyle.Flex;
                return;
            }
            if(origin is not Vector2 start)return;
            Cancel();
            var end=e.localMousePosition;
            var delta=end-start;
            if(boxMode){boxMode=false;zoomButton.text="Box zoom";}
            else if(delta.sqrMagnitude<36)
            {
                int i=Near(start);
                if(i>=0)Open(points[i].id,State.Group);
                return;
            }
            if(Math.Abs(delta.x)<6||Math.Abs(delta.y)<6||plotWidth<=0||plotHeight<=0)return;
            float scale=Math.Min(plotWidth/Math.Abs(delta.x),plotHeight/Math.Abs(delta.y));
            var center=(start+end)*.5f;
            State.Zoom(scale,center.x/plotWidth,1-center.y/plotHeight,.5f,.5f);
            Refresh();
        }));
        plot.RegisterCallback((EventCallback<WheelEvent>)(e=>{
            var v=e.localMousePosition;
            float z=State.Read("zoom",1f),next=Math.Clamp(e.delta.y<0?z*1.3f:z/1.3f,1,30);
            if(next==z||v.x<0||v.y<0||v.x>plotWidth||v.y>plotHeight)return;
            float x=v.x/plotWidth,y=1-v.y/plotHeight;
            State.Zoom(next/z,x,y,x,y);e.StopPropagation();Refresh();
        }));
        return plot;
    }
    private static string Tick(float n,string key)=>key=="avg_rating"?n.ToString("0.00"):key is "wage" or "value"?
        n>=1e6f?$"£{n/1e6f:0.##}M":n>=1e3f?$"£{n/1e3f:0.#}K":$"£{n:0}":n.ToString("0.###");
}
