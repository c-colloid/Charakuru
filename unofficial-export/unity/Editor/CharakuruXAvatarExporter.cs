// Charakuru (unofficial) — VRChat avatar prefab -> .xavatar (pixiv XWear Packager)
//
// Independent editor script for this fork (not part of the upstream kit, and it
// contains no XWear Packager code). Put it in an Editor folder of the project made
// by the VRChat stage (CharakuruVRChatExporter.cs) and install XWear Packager
// (VPM package com.pixiv.vroid.xwear, Unity 2022.3) yourself from
// https://download.vroid.com/dist/VRoidVpm/vpm.json. Its terms
// (https://vroid.notion.site/XWear-Packager-1228d0cd82ea80669a8ad2e6f56d18ca)
// allow use by yourself only and forbid redistributing the software, so never
// bundle it into anything you publish.
//
// Menu:  Tools > Charakuru (unofficial) > Export XAvatar...
// Batch: Unity.exe -batchmode -projectPath <project> -executeMethod CharakuruUnofficial.XAvatarExporter.RunFromCommandLine
//          (-charakuruPrefab <Assets/.../avatar_VRChat.prefab> | -charakuruVrm <avatar.vrm>)
//          -charakuruOut <path/to/avatar.xavatar> [-charakuruName <name>]
//          [-charakuruAuthor <name>] [-charakuruLicenseUrl <url>] -quit
//
// With -charakuruVrm the VRChat stage runs first and its prefab is used.
// XWear Packager types are reached by reflection, so this file compiles without it;
// the same validation the XWear Packager window does runs before writing the file.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace CharakuruUnofficial
{
    public static class XAvatarExporter
    {
        static readonly string[] ForbiddenNames = { "elyth_base_walk", "donor", "charakuru-1.", "AGENTS.md", "server.mjs" };

        [Serializable]
        public class Report
        {
            public bool ok;
            public string prefab, xavatar, itemName, author;
            public List<string> licenseUrls = new List<string>();
            public List<string> warnings = new List<string>();
            public string Summary() => ok ? $"Exported {xavatar}\nwarnings: {warnings.Count}" : "Failed: " + string.Join("\n", warnings);
        }

        [MenuItem("Tools/Charakuru (unofficial)/Export XAvatar...")]
        static void Menu()
        {
            var vrm = EditorUtility.OpenFilePanel("Charakuru avatar.vrm", "", "vrm");
            if (string.IsNullOrEmpty(vrm)) return;
            var outPath = EditorUtility.SaveFilePanel("XAvatar", Path.GetDirectoryName(vrm), Path.GetFileNameWithoutExtension(vrm), "xavatar");
            if (string.IsNullOrEmpty(outPath)) return;
            try
            {
                var report = Export(null, vrm, outPath, null, null, null);
                EditorUtility.DisplayDialog("Charakuru", report.Summary(), "OK");
            }
            catch (Exception e) { EditorUtility.DisplayDialog("Charakuru", e.Message, "OK"); }
        }

        public static void RunFromCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string key) { var i = Array.IndexOf(args, key); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            try
            {
                var report = Export(Arg("-charakuruPrefab"), Arg("-charakuruVrm"), Arg("-charakuruOut"), Arg("-charakuruName"),
                    Arg("-charakuruAuthor"), Arg("-charakuruLicenseUrl"));
                EditorApplication.Exit(report.ok ? 0 : 1);
            }
            catch (Exception e)
            {
                Debug.LogError("CHARAKURU_XAVATAR_FAILED " + e);
                EditorApplication.Exit(1);
            }
        }

        public static Report Export(string prefabPath, string vrmPath, string outPath, string name, string author, string licenseUrl)
        {
            if (string.IsNullOrEmpty(outPath)) throw new ArgumentException("output .xavatar path is required");
            var utilType = Find("XWear.XWearPackage.Editor.Exporter.EditorExporterUtilV2");
            var itemType = Find("XWear.XWearPackage.Editor.Window.PackageWindowContent+ExportItem");
            var providerType = Find("XWear.IO.Editor.EditorAssetProvider");
            var optionsType = Find("XWear.IO.Runtime.Exporter.ExportContextV2+ExportOptions");
            var fileType = Find("XWear.IO.Runtime.Exporter.XFileType");
            if (utilType == null || itemType == null || providerType == null || optionsType == null || fileType == null)
                throw new InvalidOperationException("XWear Packager (com.pixiv.vroid.xwear 0.3.x) is not installed in this project");

            var report = new Report();
            if (string.IsNullOrEmpty(prefabPath))
            {
                if (string.IsNullOrEmpty(vrmPath)) throw new ArgumentException("-charakuruPrefab or -charakuruVrm is required");
                // VRChat stage first; its prefab is the XAvatar source
                var tmp = Path.Combine(Path.GetTempPath(), "charakuru_xavatar_" + Guid.NewGuid().ToString("N") + ".unitypackage");
                var vrc = VRChatExporter.Export(vrmPath, tmp, name);
                prefabPath = vrc.prefab;
                report.warnings.AddRange(vrc.warnings.Select(w => "VRChat stage: " + w));
                try { File.Delete(tmp); File.Delete(tmp + ".report.json"); } catch (IOException) { }
            }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null) throw new FileNotFoundException("Prefab not found in the project", prefabPath);
            report.prefab = prefabPath;

            var bad = AssetDatabase.GetDependencies(prefabPath, true)
                .Where(p => ForbiddenNames.Any(f => p.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
            if (bad.Length > 0) throw new InvalidOperationException("Refusing to export kit assets: " + string.Join(", ", bad));

            name = string.IsNullOrEmpty(name) ? prefab.name.Replace("_VRChat", "") : name;
            if (string.IsNullOrEmpty(author)) report.warnings.Add("No -charakuruAuthor: the author field of the XAvatar license is empty.");
            if (string.IsNullOrEmpty(licenseUrl)) report.warnings.Add("No -charakuruLicenseUrl: the XAvatar has no license URL. Put your own terms URL there before sharing.");

            var item = Activator.CreateInstance(itemType);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                ExtractEmbeddedMaterials(instance, $"Assets/CharakuruExport/{Sanitize(name)}_xavatar", report);
                Set(itemType, item, "targetGameObject", instance);
                var lc = Get(itemType, item, "licenseContent");
                Set(lc.GetType(), lc, "itemName", name);
                Set(lc.GetType(), lc, "author", author ?? "");
                Set(lc.GetType(), lc, "licenseUrls", new List<string> { licenseUrl ?? "" });

                // Same as the window's "fix" button for AvatarHasNotHumanoidMapComponentInRoot
                var mapUtil = Find("XWear.IO.Runtime.Humanoid.HumanoidMapGenerateUtil");
                var addMap = mapUtil?.GetMethod("AddAndAssignHumanoidMapComponent", BindingFlags.Public | BindingFlags.Static);
                if (addMap == null) throw new MissingMethodException("HumanoidMapGenerateUtil.AddAndAssignHumanoidMapComponent not found; this XWear Packager version is not supported");
                addMap.Invoke(null, new object[] { instance, Enum.Parse(fileType, "Avatar") });

                var options = Activator.CreateInstance(optionsType);
                // let XWear Packager merge duplicated skeletons the way its window's fix buttons do
                optionsType.GetField("forceRunModelModifiersIfRequired")?.SetValue(options, true);
                var avatar = Enum.Parse(fileType, "Avatar");
                var execute = utilType.GetMethod("ExecuteExport", BindingFlags.Public | BindingFlags.Static);
                if (execute == null) throw new MissingMethodException("EditorExporterUtilV2.ExecuteExport not found; this XWear Packager version is not supported");
                var children = Activator.CreateInstance(typeof(List<>).MakeGenericType(itemType));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
                if (File.Exists(outPath)) File.Delete(outPath);
                try
                {
                    execute.Invoke(null, new object[] { outPath, item, children, avatar, Activator.CreateInstance(providerType), options });
                }
                catch (TargetInvocationException e) { throw new InvalidOperationException("XWear Packager failed: " + (e.InnerException ?? e).Message, e.InnerException ?? e); }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(instance);
            }
            if (!File.Exists(outPath)) throw new IOException(".xavatar was not written: " + outPath);

            report.ok = true;
            report.xavatar = outPath;
            report.itemName = name;
            report.author = author;
            if (!string.IsNullOrEmpty(licenseUrl)) report.licenseUrls.Add(licenseUrl);
            File.WriteAllText(outPath + ".report.json", JsonUtility.ToJson(report, true));
            Debug.Log("CHARAKURU_XAVATAR_OK " + JsonUtility.ToJson(report));
            return report;
        }

        static string Sanitize(string s) => new string(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c).ToArray());

        // XWear Packager copies each texture file into its package, so textures must be
        // real image assets. The VRM importer keeps them (and the materials) inside
        // the .vrm, so write PNG and .mat assets next to it and point the instance at those.
        static void ExtractEmbeddedMaterials(GameObject root, string folder, Report report)
        {
            AssetDatabase.DeleteAsset(folder);
            Directory.CreateDirectory(folder + "/textures");
            Directory.CreateDirectory(folder + "/materials");
            AssetDatabase.Refresh();
            var textures = new Dictionary<Texture, Texture>();
            var materials = new Dictionary<Material, Material>();
            var used = new HashSet<string>();
            string Unique(string dir, string baseName, string ext)
            {
                var n = Sanitize(baseName); var p = $"{dir}/{n}{ext}"; var i = 1;
                while (!used.Add(p) || File.Exists(p)) p = $"{dir}/{n}_{i++}{ext}";
                return p;
            }
            Texture Extract(Texture tex, string prop)
            {
                if (tex == null) return null;
                var path = AssetDatabase.GetAssetPath(tex);
                if (!string.IsNullOrEmpty(path) && AssetImporter.GetAtPath(path) is TextureImporter) return tex;
                if (textures.TryGetValue(tex, out var done)) return done;
                var srgb = UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsSRGBFormat(tex.graphicsFormat);
                var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32,
                    srgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
                var prev = RenderTexture.active;
                try
                {
                    Graphics.Blit(tex, rt);
                    RenderTexture.active = rt;
                    var copy = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false, !srgb);
                    copy.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
                    copy.Apply();
                    var file = Unique(folder + "/textures", string.IsNullOrEmpty(tex.name) ? "texture" : tex.name, ".png");
                    File.WriteAllBytes(file, copy.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(copy);
                    AssetDatabase.ImportAsset(file, ImportAssetOptions.ForceSynchronousImport);
                    var imp = (TextureImporter)AssetImporter.GetAtPath(file);
                    imp.sRGBTexture = srgb;
                    if (prop == "_BumpMap") imp.textureType = TextureImporterType.NormalMap;
                    imp.SaveAndReimport();
                    return textures[tex] = AssetDatabase.LoadAssetAtPath<Texture>(file);
                }
                finally { RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt); }
            }
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials; var changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i]; if (m == null) continue;
                    var mp = AssetDatabase.GetAssetPath(m);
                    if (mp.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!materials.TryGetValue(m, out var copy))
                    {
                        copy = new Material(m) { name = m.name };
                        foreach (var prop in m.GetTexturePropertyNames())
                            if (m.GetTexture(prop) != null) copy.SetTexture(prop, Extract(m.GetTexture(prop), prop));
                        AssetDatabase.CreateAsset(copy, Unique(folder + "/materials", m.name, ".mat"));
                        materials[m] = copy;
                    }
                    mats[i] = copy; changed = true;
                }
                if (changed) r.sharedMaterials = mats;
            }
            AssetDatabase.SaveAssets();
            report.warnings.Add($"Extracted {textures.Count} embedded textures and {materials.Count} materials to {folder} for XWear Packager.");
        }

        static Type Find(string fullName) =>
            AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName, false)).FirstOrDefault(t => t != null);

        static object Get(Type t, object o, string field) => t.GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(o)
            ?? throw new MissingFieldException(t.Name, field);

        static void Set(Type t, object o, string field, object value)
        {
            var f = t.GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null) { f.SetValue(o, value); return; }
            // ExportItem.ItemName is a write-only property that forwards to licenseContent.itemName
            var p = t.GetProperty(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p == null || !p.CanWrite) throw new MissingFieldException(t.Name, field);
            p.SetValue(o, value);
        }
    }
}
