using System;
using System.Collections.Generic;
using System.Linq;
using FM27MoneyballButton;
using UnityEngine.UIElements;

// Minimal class-selector tree for the native presentation tests. No FM client.
namespace UnityEngine.UIElements
{
    internal class VisualElement
    {
        private readonly HashSet<string> _classes=new();
        internal readonly List<VisualElement> Children=new();
        internal readonly object Pointer=new();
        internal bool Contains(VisualElement item)=>Children.Any(c=>c==item||c.Contains(item));
        internal bool ClassListContains(string key)=>_classes.Contains(key);
        internal void AddToClassList(string key)=>_classes.Add(key);
        internal void RemoveFromClassList(string key)=>_classes.Remove(key);
        internal List<T> Query<T>(string name,string key) where T:VisualElement =>
            Children.SelectMany(child=>child.Query<T>(name,key)).Prepend(this).OfType<T>()
                .Where(c=>c.ClassListContains(key)).ToList();
        internal T Q<T>(string name,string key) where T:VisualElement=>Query<T>(name,key).FirstOrDefault();
    }
}

internal static class TabHighlightTests
{
    internal static void Run()
    {
        const string on="active-true",off="active-false";
        var highlight=new TabHighlight("active-");
        var row=new VisualElement();
        var mod=new VisualElement();
        var overview=new VisualElement();
        var next=new VisualElement();
        var native=new VisualElement();
        native.Children.AddRange(new[]{overview,next});
        row.Children.AddRange(new[]{mod,native});
        void Check(VisualElement expected)
        {
            if(row.Query<VisualElement>(null,on).Single()!=expected)
                throw new Exception("Incorrect navigation highlight");
        }
        void Open()
        {
            mod.AddToClassList(on);
            highlight.Show(row,mod);
            Check(mod);
        }
        void Close(VisualElement expected)
        {
            mod.RemoveFromClassList(on);
            highlight.Show(null,null);
            Check(expected);
        }
        overview.AddToClassList(on);
        Open();Open();
        if(!overview.ClassListContains(off))throw new Exception("Host still selected");
        Close(overview);
        if(overview.ClassListContains(off))throw new Exception("Host has both states");
        Open();
        overview.AddToClassList(on);
        Open();
        Close(overview);
        Open();
        next.AddToClassList(on);
        Open();
        Close(next);
        Open();
        native.Children.Remove(next);
        overview.AddToClassList(on);
        Close(overview);
        if(next.ClassListContains(on))throw new Exception("Restored a detached tab");
        Console.WriteLine("PASS single tab highlight, native refresh, selection change and restoration");
    }
}
