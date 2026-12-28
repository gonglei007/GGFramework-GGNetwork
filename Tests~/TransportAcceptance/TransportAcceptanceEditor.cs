using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using GGFramework.GGNetwork.Transport;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

public static class TransportAcceptanceEditor
{
    const string Scene = "Assets/Catalog.unity";
    const string Prefab = "Assets/CatalogProfile.prefab";
    const string Data = "prior-catalog.txt";
    static string Arg(string key) => TransportAcceptance.Arg(key);
    static void Require(bool value,string name) { if(!value) throw new InvalidOperationException(name); }
    static string Digest(string file) { using var hash = SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(file))).Replace("-", "").ToLowerInvariant(); }
    static string Fingerprint() => string.Join("|",AssetDatabase.AssetPathToGUID(Scene),AssetDatabase.AssetPathToGUID(Prefab),
        Digest(Scene),Digest(Prefab),Digest(Data));
    static void CreateFixture()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var profile = new GameObject("Transport catalog profile");
        var p = profile.AddComponent<TransportAcceptance>();
        p.endpointSetting = "legacy-profile-catalog";
        p.requestTimeout = 8;
        var asset = PrefabUtility.SaveAsPrefabAsset(profile, Prefab);
        UnityEngine.Object.DestroyImmediate(profile);
        var host = new GameObject("Independent catalog consumer").AddComponent<TransportAcceptance>();
        host.endpointSetting = "legacy-profile-catalog";
        host.requestTimeout = 8;
        host.legacyPrefab = asset;
        Require(EditorSceneManager.SaveScene(scene, Scene),"save scene");
        AssetDatabase.SaveAssets();
        File.WriteAllText(Data,"catalog-cache-v1");
        File.WriteAllText("baseline.txt",Fingerprint());
    }
    static void VerifyFixture()
    {
        var open = EditorSceneManager.OpenScene(Scene, OpenSceneMode.Single);
        var host = open.GetRootGameObjects().Single().GetComponent<TransportAcceptance>();
        Require(host && host.endpointSetting=="legacy-profile-catalog" && host.requestTimeout==8 &&
            host.legacyPrefab && host.legacyPrefab.GetComponent<TransportAcceptance>().requestTimeout==8 &&
            GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(host.legacyPrefab)==0,"loaded existing consumer and prefab");
        Require(Fingerprint()==File.ReadAllText("baseline.txt") && File.ReadAllText(Data)=="catalog-cache-v1",
            "scene / prefab GUID and exact bytes, and existing catalog data");
    }
    static string VisibleApi(Assembly assembly) => string.Join("\n",assembly.GetExportedTypes().OrderBy(t=>t.FullName)
        .Select(t=>t.FullName+"\n"+string.Join("\n",t.GetMembers(BindingFlags.Public|BindingFlags.DeclaredOnly|
            BindingFlags.Static|BindingFlags.Instance)
        .Where(m=>m is not MethodBase b || !b.IsSpecialName || b.IsConstructor)
        .Where(m=>m is not Type)
        .Select(m=>"  "+m).OrderBy(m=>m,StringComparer.Ordinal))))+"\n";
    public static void Build()
    {
        var ass = typeof(RawHttpClient).Assembly;
        var info = PackageInfo.FindForAssembly(ass);
        Require(info!=null && info.name=="com.gonglei.ggframework.ggnetwork.transport" &&
            info.version==Arg("--transport-version") && ass.GetName().Name=="GGFramework.GGNetwork.Runtime","resolved package & assembly");
        Require(info.dependencies.Length==1 && info.dependencies[0].name=="com.unity.modules.unitywebrequest" &&
            info.dependencies[0].version=="1.0.0","standalone declared dependency");
        Require(!ass.GetReferencedAssemblies().Any(a=>a.Name.StartsWith("GGFramework.")),"standalone no framework assembly references");
        var stage = Arg("--transport-stage");
        if(stage=="clean" || stage=="baseline") CreateFixture();
        VerifyFixture();
        var dir=Arg("--transport-output");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir,"api.txt"),VisibleApi(ass));
        PlayerSettings.companyName="GGFramework Acceptance";
        PlayerSettings.productName="Transport catalog acceptance";
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone,ScriptingImplementation.Mono2x);
        var build=BuildPipeline.BuildPlayer(new BuildPlayerOptions {
            scenes=new[]{Scene},target=BuildTarget.StandaloneWindows64,targetGroup=BuildTargetGroup.Standalone,
            locationPathName=Path.Combine(dir,"TransportAcceptance.exe"),options=BuildOptions.Development
        }).summary;
        Require(build.result==BuildResult.Succeeded,"Windows x64 Mono build");
        File.WriteAllLines(Arg("--transport-report"),new[]{"result=PASS","stage="+stage,"package="+info.name+"@"+info.version,
            "source="+info.source,"assembly="+ass.GetName().Name,"dependency="+info.dependencies[0].name+"@"+info.dependencies[0].version,
            "platform="+build.platform,"backend=Mono","unity="+Application.unityVersion,"fingerprint="+Fingerprint()});
    }
}
