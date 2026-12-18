using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

namespace AIGuide.Sbox;

/// <summary>Optional API adapters: missing Hammer or convenience members must not prevent the plugin from compiling.</summary>
internal static class GuideCompatibility
{
    private const BindingFlags Members=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    private static readonly Dictionary<string,Type> typeCache=new(StringComparer.Ordinal);
    private static Type ResolveType(string fullName)
    {
        if(typeCache.TryGetValue(fullName,out var cached))return cached;
        var found=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType(fullName,false)).FirstOrDefault(t=>t!=null);
        typeCache[fullName]=found;
        return found;
    }
    private static Type HammerType=>ResolveType("Editor.MapEditor.Hammer");
    private static Type SelectionType=>ResolveType("Editor.MapEditor.Selection");
    private static Type MapDocumentType=>ResolveType("Editor.MapDoc.MapDocument");
    private static Type MapNodeType=>ResolveType("Editor.MapDoc.MapNode");
    internal static bool HammerAvailable=>HammerType!=null&&MapDocumentType!=null;
    private static object Field(object value,string name)
    {
        for(var type=value.GetType();type!=null;type=type.BaseType)
            if(type.GetField(name,Members|BindingFlags.DeclaredOnly) is {} field)return field.GetValue(value);
        return null;
    }
    private static object Prop(object value,string name)=>value?.GetType().GetProperty(name,Members)?.GetValue(value);
    internal static long? NodeId(object node)
    {
        if(node==null)return null;
        var property=node.GetType().GetProperty("NodeId",Members);
        if(property?.GetValue(node) is int id)return id;
        var native=Field(node,"native");
        var method=native?.GetType().GetMethod("GetNodeID",Members,Type.EmptyTypes);
        if(method?.Invoke(native,null) is int legacyId)return legacyId;
        // Older wrappers may not bind GetNodeID either. Native handles identify
        // surviving objects for this open document; never persist these IDs.
        return native!=null&&Field(native,"self") is IntPtr pointer&&pointer!=IntPtr.Zero?-pointer.ToInt64():null;
    }
    internal static bool? HammerModified(Type hammer)
    {
        if(hammer==null)return null;
        if(hammer.GetProperty("HasUnsavedChanges",Members)?.GetValue(null) is bool value)return value;
        var app=hammer.GetField("App",Members)?.GetValue(null);
        return app?.GetType().GetMethod("IsActiveMapModified",Members,Type.EmptyTypes)?.Invoke(app,null) is bool modified?modified:null;
    }
    internal static bool IsMapNode(object value,out string name,out long? nodeId)
    {
        name=null;nodeId=null;
        if(value==null||MapNodeType is not {} nodeType||!nodeType.IsInstanceOfType(value))return false;
        name=Prop(value,"Name") as string;
        nodeId=NodeId(value);
        return true;
    }
    internal static bool IsHammerWindowActive()
    {
        var window=HammerType?.GetProperty("Window",Members)?.GetValue(null);
        return Prop(window,"IsActiveWindow") is true;
    }
    internal static bool TryGetActiveHammerMap(out object map,out string pathName)
    {
        map=null;pathName=null;
        if(HammerType is not {} hammerType)return false;
        if(hammerType.GetProperty("Open",Members)?.GetValue(null) is not true)return false;
        map=hammerType.GetProperty("ActiveMap",Members)?.GetValue(null);
        if(map==null)return false;
        pathName=Prop(map,"PathName") as string??"";
        return true;
    }
    internal static JsonObject ReadHammerContext(JsonArray selected)
    {
        if(!TryGetActiveHammerMap(out _,out var pathName))return null;
        var hammerType=HammerType;
        var selectionType=SelectionType;
        var selectedItems=new JsonArray();
        if(selectionType?.GetProperty("All",Members)?.GetValue(null) is IEnumerable nodes)
        {
            foreach(var node in nodes)
            {
                if(node==null)continue;
                var id=NodeId(node);
                var name=Prop(node,"Name") as string;
                if(id is not null)selected?.Add(id.Value.ToString());
                if(name!=null)selected?.Add(name);
                selectedItems.Add(new JsonObject{["NodeId"]=id,["Name"]=name});
            }
        }
        var selectMode=selectionType?.GetProperty("SelectMode",Members)?.GetValue(null)?.ToString();
        var currentMaterial=Prop(hammerType.GetProperty("CurrentMaterial",Members)?.GetValue(null),"ResourcePath") as string;
        return new JsonObject
        {
            ["file"]=pathName,
            ["modified"]=HammerModified(hammerType),
            ["selection_mode"]=selectMode,
            ["current_material"]=currentMaterial,
            ["selected"]=selectedItems
        };
    }
    internal static object MapWorld(object map)=>Prop(map,"World");
    internal static IEnumerable<object> MapChildren(object world)
    {
        if(Prop(world,"Children") is not IEnumerable children)yield break;
        foreach(var node in children)if(node!=null&&Equals(Prop(node,"World"),world))yield return node;
    }
    internal static IEnumerable<object> WalkMapWorld(object world)
    {
        if(world==null)yield break;
        yield return world;
        foreach(var node in MapChildren(world))yield return node;
    }
    internal static object[] SelectedMapNodes(object world)
    {
        if(world==null||SelectionType?.GetProperty("All",Members)?.GetValue(null) is not IEnumerable nodes)return Array.Empty<object>();
        var list=new List<object>();
        foreach(var node in nodes)if(node!=null&&Equals(Prop(node,"World"),world))list.Add(node);
        return list.ToArray();
    }
    internal static object GetHammerSelectMode()=>SelectionType?.GetProperty("SelectMode",Members)?.GetValue(null);
    internal static void RestoreHammerSelection(object world,object mode,long[] selectedIds)
    {
        if(world==null||SelectionType is not {} selectionType)return;
        selectionType.GetMethod("Clear",Members,Type.EmptyTypes)?.Invoke(null,null);
        if(mode!=null)selectionType.GetProperty("SelectMode",Members)?.SetValue(null,mode);
        var add=MapNodeType!=null?selectionType.GetMethod("Add",Members,new[]{MapNodeType}):selectionType.GetMethod("Add",Members);
        if(add==null||selectedIds==null)return;
        var all=WalkMapWorld(world).ToArray();
        foreach(var id in selectedIds)
            if(all.FirstOrDefault(n=>NodeId(n)==id) is {} node)add.Invoke(null,new[]{node});
    }
    internal static void DeleteMapNode(object map,object node)
    {
        if(map==null||node==null)return;
        var method=MapNodeType!=null?map.GetType().GetMethod("DeleteNode",Members,new[]{MapNodeType}):map.GetType().GetMethod("DeleteNode",Members);
        method?.Invoke(map,new[]{node});
    }
    internal static Type SavedObjectsType()=>MapDocumentType?.Assembly.GetType("NativeHammer.CSavedObjects");
    internal static string QtProfile(JsonObject build,IReadOnlyDictionary<string,string> loaded)
    {
        bool Matches(JsonObject modules)=>modules is {Count:>0}&&modules.All(p=>loaded.TryGetValue(p.Key,out var hash)&&hash.Equals(p.Value?.GetValue<string>(),StringComparison.OrdinalIgnoreCase));
        if(Matches(build["modules"] as JsonObject))return "build";
        if(build["compatible_module_sets"] is JsonArray profiles)foreach(var profile in profiles.OfType<JsonObject>())
            if(Matches(profile["modules"] as JsonObject))return profile["engine"]?.GetValue<string>()??"compatible";
        throw new NotSupportedException("AI Guide has no verified Qt ABI profile for this engine. Update the plugin's adapter profile; do not replace engine DLLs.");
    }
}
