# Offline proof for the Flying Mage census

The fixture uses Unity doubles, not the licensed pack or native Unity. The real assets remain unknown until the pinned census runs. Put the census bytes in `FlyingMageIdentity.cs` and the four blocks below in their named files. Set `DOTNET_ROOT` to SDK 10.0.404 and run `bash replay.sh`.

## Stub.cs

```text
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
namespace UnityEngine
{
    public class Object { public string name, Guid; public long Id; }
    public class AnimationClip : Object { }
    public class GameObject : Object { }
    public static class Application { public static string unityVersion = "test-stub"; }
    public static class Debug { public static string Last; public static void Log(string s) => Last = s; }
    public static class JsonUtility
    {
        public static string ToJson(object o) => System.Text.Json.JsonSerializer.Serialize(o,
            new System.Text.Json.JsonSerializerOptions { IncludeFields = true });
    }
}
namespace UnityEditor
{
    public static class EditorUtility { public static void UnloadUnusedAssetsImmediate(bool b) { } }
    public static class AssetDatabase
    {
        public static bool Present;
        public static Dictionary<string, UnityEngine.Object[]> Paths = new();
        public static Dictionary<string, string[]> Hits = new();
        public static Dictionary<string, int> Loads = new();
        public static bool IsValidFolder(string p) => Present;
        public static string[] FindAssets(string filter, string[] roots) => Hits[filter];
        public static string GUIDToAssetPath(string guid) => guid;
        public static UnityEngine.Object[] LoadAllAssetsAtPath(string path)
        {
            Loads[path] = Loads.GetValueOrDefault(path) + 1;
            return Paths[path];
        }
        public static T LoadAssetAtPath<T>(string path) where T:UnityEngine.Object => Paths[path].OfType<T>().FirstOrDefault();
        public static bool TryGetGUIDAndLocalFileIdentifier(UnityEngine.Object x, out string guid, out long id)
        { guid = x.Guid; id = x.Id; return guid != null; }
    }
}
```

## Probe.cs

```text
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using ShowcaseHarness.Editor;
using UnityEditor;
using UnityEngine;

const string root="Assets/ActivePack/", a=root+"a.fbx", b=root+"b.fbx", c=root+"rig.prefab";
const string n="idle_Flying_to_Ground(Dynamic)", g="aabbccddeeff00112233445566778899", h="00112233445566778899aabbccddeeff";
int pass=0, fail=0;
void Seed()
{
    Debug.Last=null;
    AssetDatabase.Present=true;
    AssetDatabase.Paths=new()
    {
        [a]=new UnityEngine.Object[]{new AnimationClip {name=n,Guid=g,Id=4294967297},new AnimationClip {name=n,Guid=g,Id=-8589934591}},
        [b]=new UnityEngine.Object[]{new AnimationClip {name=n+" extra",Guid=h,Id=3}},
        [c]=new UnityEngine.Object[]{new GameObject {name="00_T-Pose",Guid=h,Id=1}}
    };
    AssetDatabase.Hits=new(){["t:AnimationClip"]=new[]{b,a,a},["t:Prefab"]=new[]{c},["t:Model"]=new[]{c}};
    AssetDatabase.Loads=new();
}
bool Verify()
{
    var j=JsonDocument.Parse(Debug.Last.Split(' ',2)[1]).RootElement;
    return j.GetProperty("exactCount").GetBoolean() && j.GetProperty("clips").EnumerateArray().Select(x=>x.GetProperty("localId").GetString()).SequenceEqual(new[]{"-8589934591","4294967297"}) &&
        j.GetProperty("characters").GetArrayLength()==1 && AssetDatabase.Loads[a]==1;
}
void Run(string label, Action plant, bool allowed)
{
    Seed();plant();
    try { FlyingMageIdentity.Run(); if (!allowed || !Verify()) throw new Exception("wrong acceptance"); }
    catch (InvalidDataException) { if (!allowed) { pass++;Console.WriteLine("ok "+label);return; } fail++;Console.WriteLine("FAIL "+label);return; }
    catch (Exception e) { fail++;Console.WriteLine("FAIL "+label+" "+e.Message);return; }
    pass++;Console.WriteLine("ok "+label);
}
Run("same GUID with distinct signed IDs beyond Int32",()=>{},true);
Run("reverse traversal order",()=>Array.Reverse(AssetDatabase.Hits["t:AnimationClip"]),true);
Run("clips exposed through model index only",()=>{AssetDatabase.Hits["t:AnimationClip"]=new[]{b};AssetDatabase.Hits["t:Model"]=new[]{a,c};},true);
Run("third exact clip exposed through model index only",()=>{AssetDatabase.Hits["t:AnimationClip"]=new[]{a};AssetDatabase.Hits["t:Model"]=new[]{b,c};AssetDatabase.Paths[b][0].name=n;},false);
Run("missing clip",()=>AssetDatabase.Paths[a]=AssetDatabase.Paths[a].Take(1).ToArray(),false);
Run("one near-name clip is not a match",()=>AssetDatabase.Paths[a][1].name=n.ToLowerInvariant(),false);
Run("extra exact clip",()=>AssetDatabase.Paths[b][0].name=n,false);
Run("duplicate persistent identity",()=>AssetDatabase.Paths[a][1].Id=AssetDatabase.Paths[a][0].Id,false);
Run("zero local ID",()=>AssetDatabase.Paths[a][1].Id=0,false);
Run("invalid GUID",()=>AssetDatabase.Paths[a][1].Guid="invalid",false);
Run("missing character",()=>AssetDatabase.Paths[c][0].name="Not the rig",false);
Run("ambiguous character",()=>{AssetDatabase.Paths[b]=new[]{new GameObject{name="00_T-Pose",Guid=g,Id=6}};AssetDatabase.Hits["t:Model"]=new[]{b,c};},false);
Run("wrong root",()=>AssetDatabase.Hits["t:AnimationClip"]=new[]{"Assets/ActivePackCopy/f.fbx"},false);
Run("no ActivePack",()=>AssetDatabase.Present=false,false);
Console.WriteLine($"{pass}/{pass+fail} passed");
return fail==0?0:1;
```

## Probe.runtimeconfig.json

```text
{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}
```

## replay.sh

```text
#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"
sdk=${DOTNET_ROOT:?set DOTNET_ROOT to .NET SDK 10.0.404}
tmp=$(mktemp -d)
trap 'rm -rf -- "$tmp"' EXIT
cp Probe.runtimeconfig.json "$tmp/Run.runtimeconfig.json"
refs=()
for ref in "$sdk"/packs/Microsoft.NETCore.App.Ref/10.0.15/ref/net10.0/*.dll; do refs+=("-r:$ref"); done
compile() {
  "$sdk/dotnet" "$sdk/sdk/10.0.404/Roslyn/bincore/csc.dll" -nologo -warnaserror -langversion:12 -out:"$tmp/Run.dll" "${refs[@]}" Stub.cs Probe.cs "$1"
}
compile FlyingMageIdentity.cs
"$sdk/dotnet" "$tmp/Run.dll"
sed 's/if (path.Value != 0)/if ((path.Value \& 1) != 0)/' FlyingMageIdentity.cs > "$tmp/Index.cs"
compile "$tmp/Index.cs"
if "$sdk/dotnet" "$tmp/Run.dll" > "$tmp/index.log"; then exit 1; fi
cat "$tmp/index.log"
grep -Fx '12/14 passed' "$tmp/index.log"
sed 's/id.ToString(/unchecked((int)id).ToString(/' FlyingMageIdentity.cs > "$tmp/Wide.cs"
compile "$tmp/Wide.cs"
if "$sdk/dotnet" "$tmp/Run.dll" > "$tmp/wide.log"; then exit 1; fi
cat "$tmp/wide.log"
grep -Fx '11/14 passed' "$tmp/wide.log"
```

## replay.log

```text
ok same GUID with distinct signed IDs beyond Int32
ok reverse traversal order
ok clips exposed through model index only
ok third exact clip exposed through model index only
ok missing clip
ok one near-name clip is not a match
ok extra exact clip
ok duplicate persistent identity
ok zero local ID
ok invalid GUID
ok missing character
ok ambiguous character
ok wrong root
ok no ActivePack
14/14 passed
ok same GUID with distinct signed IDs beyond Int32
ok reverse traversal order
FAIL clips exposed through model index only
FAIL third exact clip exposed through model index only wrong acceptance
ok missing clip
ok one near-name clip is not a match
ok extra exact clip
ok duplicate persistent identity
ok zero local ID
ok invalid GUID
ok missing character
ok ambiguous character
ok wrong root
ok no ActivePack
12/14 passed
12/14 passed
FAIL same GUID with distinct signed IDs beyond Int32
FAIL reverse traversal order
FAIL clips exposed through model index only
ok third exact clip exposed through model index only
ok missing clip
ok one near-name clip is not a match
ok extra exact clip
ok duplicate persistent identity
ok zero local ID
ok invalid GUID
ok missing character
ok ambiguous character
ok wrong root
ok no ActivePack
11/14 passed
11/14 passed
```
