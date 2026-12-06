// Charakuru (unofficial) — VRM 1.0 -> Warudo character mod (.warudo)
//
// Independent editor script for this fork (not part of the upstream kit).
// Use it in a Warudo modding project: Unity 2021.3.45f2 + Warudo Mod Tool
// (https://github.com/HakuyaLabs/Warudo-Mod-Tool, it already contains UniVRM).
// Put this file in an Editor folder OUTSIDE the mod's assets folder, and create
// the mod once with Warudo > New Mod before running it.
//
// Menu:  Tools > Charakuru (unofficial) > Build Warudo character mod...
// Batch: Unity.exe -batchmode -projectPath <project> -executeMethod CharakuruUnofficial.WarudoExporter.RunFromCommandLine
//          -charakuruVrm <path/to/avatar.vrm> [-charakuruName <name>] [-charakuruForce]
//        (no -quit: the editor exits by itself when the .warudo file is written)
//
// Warudo reads VRM 1.0 natively (spring bones, expressions, MToon), so this only
// wraps the checked VRM as Warudo's "Character" prefab and builds the mod.
// Warudo and UMod types are reached by reflection so the file also compiles
// in projects without the Warudo Mod Tool.

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UniVRM10;
using UnityEditor;
using UnityEngine;

namespace CharakuruUnofficial
{
    public static class WarudoExporter
    {
        const string Root = "Assets/CharakuruExport";
        static readonly string[] ForbiddenNames = { "elyth_base_walk", "donor", "charakuru-1.", "AGENTS.md", "server.mjs" };

        [Serializable]
        public class Report
        {
            public bool ok;
            public string modName, prefab, exportDirectory, warudoFile, vrm;
            public bool springBones, expressions;
            public System.Collections.Generic.List<string> warnings = new System.Collections.Generic.List<string>();
        }

        [MenuItem("Tools/Charakuru (unofficial)/Build Warudo character mod...")]
        static void Menu()
        {
            var vrm = EditorUtility.OpenFilePanel("Charakuru avatar.vrm", "", "vrm");
            if (string.IsNullOrEmpty(vrm)) return;
            try
            {
                var name = Path.GetFileNameWithoutExtension(vrm);
                var force = EditorUtility.DisplayDialog("Charakuru", "Replace the active mod's Character prefab with " + name + "?", "Replace", "Cancel");
                if (!force) return;
                var report = Prepare(vrm, null, true);
                StartBuild(report, false);
            }
            catch (Exception e)
            {
                EditorUtility.DisplayDialog("Charakuru", e.Message, "OK");
            }
        }

        public static void RunFromCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string key) { var i = Array.IndexOf(args, key); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            try
            {
                var report = Prepare(Arg("-charakuruVrm"), Arg("-charakuruName"), args.Contains("-charakuruForce"));
                StartBuild(report, true);
            }
            catch (Exception e)
            {
                Debug.LogError("CHARAKURU_WARUDO_FAILED " + e);
                EditorApplication.Exit(1);
            }
        }

        // ------------------------------------------------------------------ prepare

        public static Report Prepare(string vrmPath, string name, bool force)
        {
            if (string.IsNullOrEmpty(vrmPath) || !File.Exists(vrmPath)) throw new FileNotFoundException("VRM not found", vrmPath);
            var descriptorType = Find("Warudo.Plugins.Core.Assets.Character.CharacterRigDescriptor");
            if (descriptorType == null) throw new InvalidOperationException("Warudo Mod Tool is not installed in this project");
            var profile = ActiveProfile(out var modName);
            var assetsPath = ToProjectPath((string)Prop(profile, "ModAssetsPath"));
            var exportPath = (string)Prop(profile, "ModExportPath");
            if (string.IsNullOrEmpty(assetsPath)) throw new InvalidOperationException("The active mod has no assets folder. Create one with Warudo > New Mod.");

            name = string.IsNullOrEmpty(name) ? Path.GetFileNameWithoutExtension(vrmPath) : name;
            name = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c).ToArray());
            var report = new Report { modName = modName, exportDirectory = exportPath };
            // the build fails with DirectoryNotFound when the export folder does not exist yet
            if (!string.IsNullOrEmpty(exportPath)) Directory.CreateDirectory(exportPath);

            var prefabPath = $"{assetsPath}/Character.prefab";
            if (File.Exists(prefabPath) && !force)
                throw new InvalidOperationException($"{prefabPath} already exists. Re-run with -charakuruForce (or confirm in the menu) to replace it.");

            // VRM lives outside the mod folder; the build collects it as a dependency of the prefab
            var folder = $"{Root}/{name}";
            Directory.CreateDirectory(folder);
            var vrmAsset = $"{folder}/{name}.vrm";
            if (!string.Equals(Path.GetFullPath(vrmPath), Path.GetFullPath(vrmAsset), StringComparison.OrdinalIgnoreCase))
                File.Copy(vrmPath, Path.GetFullPath(vrmAsset), true);
            AssetDatabase.Refresh();
            AssetDatabase.ImportAsset(vrmAsset, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            report.vrm = vrmAsset;
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(vrmAsset);
            if (source == null) throw new InvalidOperationException("UniVRM did not import " + vrmAsset);

            var go = (GameObject)PrefabUtility.InstantiatePrefab(source);
            try
            {
                PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                var vrm = go.GetComponentInChildren<Vrm10Instance>(true);
                var animator = go.GetComponent<Animator>();
                if (vrm == null) throw new InvalidOperationException("Not a VRM 1.0 model");
                if (animator == null || animator.avatar == null || !animator.avatar.isHuman) throw new InvalidOperationException("No humanoid Avatar on the imported model");

                report.springBones = vrm.SpringBone.Springs.Count > 0;
                report.expressions = vrm.Vrm != null && vrm.Vrm.Expression.Clips.Any(c => c.Clip != null && c.Clip.MorphTargetBindings.Length > 0);
                if (!report.springBones) report.warnings.Add("No VRM spring bones: hair and clothes will not sway in Warudo.");
                if (!report.expressions) report.warnings.Add("No VRM expressions: blink, lip sync and face tracking blendshapes will be missing.");
                if (animator.GetBoneTransform(HumanBodyBones.LeftEye) == null)
                    report.warnings.Add("No eye bones: Warudo eye tracking can only use blendshapes.");

                // Same steps as Warudo > Setup Character... for a VRM 1.x model
                go.transform.position = Vector3.zero;
                go.transform.rotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;
                var descriptor = go.GetComponent(descriptorType);
                if (descriptor == null) descriptor = go.AddComponent(descriptorType);
                var configure = descriptorType.GetMethod("ConfigureVrm10", BindingFlags.Public | BindingFlags.Instance);
                if (configure == null) throw new MissingMethodException("CharacterRigDescriptor.ConfigureVrm10 not found; this Warudo Mod Tool version is not supported");
                try { configure.Invoke(descriptor, new object[] { vrm }); }
                catch (TargetInvocationException e) when (e.InnerException is NotImplementedException)
                {
                    // The public Mod Tool (0.15.2) ships CharacterRigDescriptor as a stub: ConfigureVrm10 throws.
                    report.warnings.Add("CharacterRigDescriptor.ConfigureVrm10 is not implemented in this Warudo Mod Tool version; the character was not configured and may not load in Warudo.");
                }
                EditorUtility.SetDirty(descriptor);
                go.name = "Character";
                PrefabUtility.SaveAsPrefabAsset(go, prefabPath, out var saved);
                if (!saved) throw new InvalidOperationException("Could not save " + prefabPath);
                report.prefab = prefabPath;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
            AssetDatabase.SaveAssets();

            var bad = AssetDatabase.GetDependencies(report.prefab, true)
                .Where(p => ForbiddenNames.Any(f => p.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
            if (bad.Length > 0) throw new InvalidOperationException("Refusing to build with kit assets: " + string.Join(", ", bad));
            return report;
        }

        // ------------------------------------------------------------------ build

        static void StartBuild(Report report, bool exitWhenDone)
        {
            var dir = string.IsNullOrEmpty(report.exportDirectory) ? null : Path.GetFullPath(report.exportDirectory);
            var started = DateTime.UtcNow;
            if (!EditorApplication.ExecuteMenuItem("Warudo/Build Mod"))
                throw new InvalidOperationException("Menu Warudo/Build Mod not found");

            // UMod may build asynchronously: wait for a fresh .warudo in the export folder
            var deadline = started.AddMinutes(15);
            void Poll()
            {
                var file = dir != null && Directory.Exists(dir)
                    ? new DirectoryInfo(dir).GetFiles("*.warudo", SearchOption.AllDirectories)
                        .Where(f => f.LastWriteTimeUtc >= started).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
                    : null;
                if (file != null && !IsLocked(file))
                {
                    EditorApplication.update -= Poll;
                    report.ok = true;
                    report.warudoFile = file.FullName;
                    var json = JsonUtility.ToJson(report, true);
                    File.WriteAllText(file.FullName + ".report.json", json);
                    Debug.Log("CHARAKURU_WARUDO_OK " + JsonUtility.ToJson(report));
                    if (exitWhenDone) EditorApplication.Exit(0);
                    else EditorUtility.DisplayDialog("Charakuru", "Built " + file.FullName + "\nPut it in Warudo's Characters folder.", "OK");
                }
                else if (DateTime.UtcNow > deadline)
                {
                    EditorApplication.update -= Poll;
                    Debug.LogError("CHARAKURU_WARUDO_FAILED no .warudo file appeared in " + (dir ?? "(no export folder)"));
                    if (exitWhenDone) EditorApplication.Exit(1);
                }
            }
            EditorApplication.update += Poll;
            Poll();
        }

        static bool IsLocked(FileInfo f)
        {
            try { using (f.Open(FileMode.Open, FileAccess.Read, FileShare.None)) return false; }
            catch (IOException) { return true; }
        }

        // ------------------------------------------------------------------ reflection

        static object ActiveProfile(out string modName)
        {
            var settingsType = Find("UMod.ModTools.Export.ExportSettings");
            var assetType = Find("UMod.Shared.ModScriptableAsset`1");
            if (settingsType == null || assetType == null) throw new InvalidOperationException("UMod export settings not found (is the Warudo Mod Tool installed?)");
            var active = assetType.MakeGenericType(settingsType)
                .GetProperty("Active", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)?.GetValue(null);
            var settings = active?.GetType().GetMethod("Load", Type.EmptyTypes)?.Invoke(active, null);
            // Mod Tool 0.15.2: Active is the settings object itself (no Load()), and it can be an empty default
            // instance. The asset made by Warudo > New Mod is the one that holds the profiles.
            if (settings == null && Prop(active, "ActiveExportProfile") != null) settings = active;
            if (settings == null)
                settings = AssetDatabase.FindAssets("t:ExportSettings").Select(AssetDatabase.GUIDToAssetPath)
                    .Select(p => AssetDatabase.LoadAssetAtPath(p, settingsType)).FirstOrDefault(a => a != null && Prop(a, "ActiveExportProfile") != null);
            if (settings == null) throw new InvalidOperationException("Export settings are missing. Open Warudo > Mod Settings once.");
            var profile = Prop(settings, "ActiveExportProfile");
            if (profile == null) throw new InvalidOperationException("No active mod. Create one with Warudo > New Mod.");
            modName = (string)Prop(profile, "ModName");
            return profile;
        }

        static object Prop(object o, string name) =>
            o?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(o);

        static Type Find(string fullName) =>
            AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName, false)).FirstOrDefault(t => t != null);

        static string ToProjectPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            var full = Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');
            var project = Path.GetFullPath(".").Replace('\\', '/').TrimEnd('/') + "/";
            return full.StartsWith(project, StringComparison.OrdinalIgnoreCase) ? full.Substring(project.Length) : path.Replace('\\', '/').TrimEnd('/');
        }
    }
}
