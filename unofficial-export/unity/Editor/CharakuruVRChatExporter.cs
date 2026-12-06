// Charakuru (unofficial) — VRM 1.0 -> VRChat avatar -> .unitypackage
//
// Independent editor script for this fork (not part of the upstream kit).
// Put this file in any Editor folder of a VRChat avatar project (VCC, Unity 2022.3)
// that has UniVRM (com.vrmc.vrm 0.131+) and the VRChat Avatars SDK installed.
//
// Menu:  Tools > Charakuru (unofficial) > Export VRChat package...
// Batch: Unity.exe -batchmode -projectPath <project> -executeMethod CharakuruUnofficial.VRChatExporter.RunFromCommandLine
//          -charakuruVrm <path/to/avatar.vrm> -charakuruOut <path/to/avatar_vrchat.unitypackage> [-charakuruName <name>] -quit
//
// VRChat SDK types are reached by reflection, so this file compiles even if the
// SDK is missing or renames something; anything it could not set is listed in
// the report (<package>.report.json) instead of failing silently.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UniVRM10;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace CharakuruUnofficial
{
    public static class VRChatExporter
    {
        const string Root = "Assets/CharakuruExport";
        static readonly string[] ForbiddenNames = { "elyth_base_walk", "donor", "charakuru-1.", "AGENTS.md", "server.mjs" };

        // VRChat viseme slot order: sil, PP, FF, TH, DD, kk, CH, SS, nn, RR, aa, E, ih, oh, ou
        static readonly string[] VisemeFromVrm = { null, "ou", "ih", "ee", "aa", "ih", "ih", "ih", "ou", "ou", "aa", "ee", "ih", "oh", "ou" };

        // Hand gesture (GestureRight) -> VRM preset expression
        static readonly (int gesture, string expr)[] GestureMap =
            { (1, "angry"), (2, "surprised"), (4, "happy"), (6, "sad"), (7, "relaxed") };

        [MenuItem("Tools/Charakuru (unofficial)/Export VRChat package...")]
        static void Menu()
        {
            var vrm = EditorUtility.OpenFilePanel("Charakuru avatar.vrm", "", "vrm");
            if (string.IsNullOrEmpty(vrm)) return;
            var outPath = EditorUtility.SaveFilePanel("VRChat unitypackage", Path.GetDirectoryName(vrm),
                Path.GetFileNameWithoutExtension(vrm) + "_vrchat", "unitypackage");
            if (string.IsNullOrEmpty(outPath)) return;
            var report = Export(vrm, outPath, null);
            EditorUtility.DisplayDialog("Charakuru", report.Summary(), "OK");
        }

        public static void RunFromCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string key) { var i = Array.IndexOf(args, key); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            try
            {
                var report = Export(Arg("-charakuruVrm"), Arg("-charakuruOut"), Arg("-charakuruName"));
                EditorApplication.Exit(report.ok ? 0 : 1);
            }
            catch (Exception e)
            {
                Debug.LogError("CHARAKURU_VRC_FAILED " + e);
                EditorApplication.Exit(1);
            }
        }

        // ------------------------------------------------------------------ export

        [Serializable]
        public class Report
        {
            public bool ok;
            public string package, prefab, vrm;
            public int physBones, physBoneColliders, constraints, contacts, gestures;
            public bool visemes, eyeLook, eyelidBlink, faceTrackingSection, faceTrackingBlink;
            public string visemeMesh;
            public List<string> warnings = new List<string>();
            public List<string> notSet = new List<string>();
            public string Summary() => ok
                ? $"Exported {package}\nPhysBones {physBones}, colliders {physBoneColliders}, constraints {constraints}, contacts {contacts}\nwarnings: {warnings.Count}, fields not set: {notSet.Count}"
                : "Failed: " + string.Join("\n", warnings);
        }

        public static Report Export(string vrmPath, string packagePath, string name)
        {
            if (string.IsNullOrEmpty(vrmPath) || !File.Exists(vrmPath)) throw new FileNotFoundException("VRM not found", vrmPath);
            if (string.IsNullOrEmpty(packagePath)) throw new ArgumentException("output .unitypackage path is required");
            if (Vrc.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor") == null)
                throw new InvalidOperationException("VRChat Avatars SDK is not installed in this project");

            name = Sanitize(string.IsNullOrEmpty(name) ? Path.GetFileNameWithoutExtension(vrmPath) : name);
            var report = new Report { package = packagePath };
            var folder = $"{Root}/{name}";
            AssetDatabase.DeleteAsset(folder); // our own output folder from an earlier run
            Directory.CreateDirectory(folder);
            AssetDatabase.Refresh();

            // 1. bring the VRM into the project (UniVRM's importer builds the prefab)
            var vrmAsset = $"{folder}/{name}.vrm";
            var fullAsset = Path.GetFullPath(vrmAsset);
            if (!string.Equals(Path.GetFullPath(vrmPath), fullAsset, StringComparison.OrdinalIgnoreCase))
                File.Copy(vrmPath, fullAsset, true);
            AssetDatabase.Refresh();
            AssetDatabase.ImportAsset(vrmAsset, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            report.vrm = vrmAsset;
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(vrmAsset);
            if (source == null) throw new InvalidOperationException("UniVRM did not import " + vrmAsset + " (is com.vrmc.vrm installed?)");

            var go = (GameObject)PrefabUtility.InstantiatePrefab(source);
            try
            {
                PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                go.name = name;
                var vrm = go.GetComponent<Vrm10Instance>();
                var animator = go.GetComponent<Animator>();
                if (vrm == null || vrm.Vrm == null) throw new InvalidOperationException("Not a VRM 1.0 model");
                if (animator == null || animator.avatar == null || !animator.avatar.isHuman) throw new InvalidOperationException("No humanoid Avatar on the imported model");

                var expressions = ReadExpressions(vrm.Vrm.Expression);
                var descriptor = Vrc.Add(go, "VRC.SDK3.Avatars.Components.VRCAvatarDescriptor", report);

                SetupView(go.transform, animator, descriptor, report);
                SetupVisemes(go.transform, expressions, descriptor, report);
                SetupEyes(go.transform, animator, expressions, descriptor, report);
                SetupFaceTracking(go.transform, expressions, descriptor, report);
                SetupPhysBones(go, vrm, report);
                SetupConstraints(go, report);
                var contactParams = SetupContacts(go.transform, animator, report);
                var fx = BuildFx(folder, go.transform, expressions, contactParams, report);
                SetupLayers(descriptor, fx, report);

                RemoveVrmComponents(go);

                var prefabPath = $"{folder}/{name}_VRChat.prefab";
                PrefabUtility.SaveAsPrefabAsset(go, prefabPath, out var saved);
                if (!saved) throw new InvalidOperationException("Could not save " + prefabPath);
                report.prefab = prefabPath;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
            AssetDatabase.SaveAssets();

            // 2. package: the prefab and everything it uses under Assets/
            var paths = AssetDatabase.GetDependencies(report.prefab, true)
                .Where(p => p.StartsWith("Assets/", StringComparison.Ordinal)).Distinct().ToArray();
            var bad = paths.Where(p => ForbiddenNames.Any(f => p.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
            if (bad.Length > 0) throw new InvalidOperationException("Refusing to package kit assets: " + string.Join(", ", bad));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(packagePath)));
            AssetDatabase.ExportPackage(paths, packagePath, ExportPackageOptions.Default);
            if (!File.Exists(packagePath)) throw new IOException("unitypackage was not written: " + packagePath);

            report.ok = true;
            File.WriteAllText(packagePath + ".report.json", JsonUtility.ToJson(report, true));
            Debug.Log("CHARAKURU_VRC_OK " + JsonUtility.ToJson(report));
            return report;
        }

        static string Sanitize(string s) => new string(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c).ToArray());

        // ------------------------------------------------------------------ expressions

        class Bind { public string path; public string shape; public float weight; }

        static Dictionary<string, List<Bind>> ReadExpressions(VRM10ObjectExpression e)
        {
            var map = new Dictionary<string, VRM10Expression>
            {
                ["happy"] = e.Happy, ["angry"] = e.Angry, ["sad"] = e.Sad, ["relaxed"] = e.Relaxed, ["surprised"] = e.Surprised,
                ["aa"] = e.Aa, ["ih"] = e.Ih, ["ou"] = e.Ou, ["ee"] = e.Ee, ["oh"] = e.Oh,
                ["blink"] = e.Blink, ["blink_left"] = e.BlinkLeft, ["blink_right"] = e.BlinkRight,
            };
            foreach (var c in e.CustomClips.Where(c => c != null)) map["custom:" + c.name] = c;
            var result = new Dictionary<string, List<Bind>>();
            foreach (var kv in map)
            {
                if (kv.Value == null || kv.Value.MorphTargetBindings == null || kv.Value.MorphTargetBindings.Length == 0) continue;
                result[kv.Key] = kv.Value.MorphTargetBindings
                    .Select(b => new Bind { path = b.RelativePath, shape = "#" + b.Index, weight = b.Weight }).ToList();
            }
            return result;
        }

        static SkinnedMeshRenderer Smr(Transform root, string path)
        {
            var t = string.IsNullOrEmpty(path) ? root : root.Find(path);
            return t ? t.GetComponent<SkinnedMeshRenderer>() : null;
        }

        static string ShapeName(Transform root, Bind b)
        {
            var smr = Smr(root, b.path);
            if (smr == null || smr.sharedMesh == null) return null;
            var i = int.Parse(b.shape.Substring(1));
            return i >= 0 && i < smr.sharedMesh.blendShapeCount ? smr.sharedMesh.GetBlendShapeName(i) : null;
        }

        // ------------------------------------------------------------------ descriptor

        static void SetupView(Transform root, Animator animator, object d, Report r)
        {
            var l = animator.GetBoneTransform(HumanBodyBones.LeftEye);
            var rr = animator.GetBoneTransform(HumanBodyBones.RightEye);
            var head = animator.GetBoneTransform(HumanBodyBones.Head);
            Vector3 world = l && rr ? (l.position + rr.position) * 0.5f + root.forward * 0.02f
                          : head.position + root.up * 0.07f + root.forward * 0.08f;
            if (!(l && rr)) r.warnings.Add("No eye bones: view position estimated from the head bone; check it in the descriptor.");
            Vrc.Set(d, "ViewPosition", root.InverseTransformPoint(world), r);
        }

        static void SetupVisemes(Transform root, Dictionary<string, List<Bind>> ex, object d, Report r)
        {
            var mouth = new[] { "aa", "ih", "ou", "ee", "oh" };
            var path = mouth.Where(ex.ContainsKey).SelectMany(k => ex[k]).GroupBy(b => b.path)
                .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            var smr = path == null ? null : Smr(root, path);
            if (smr == null) { r.warnings.Add("No aa/ih/ou/ee/oh expressions: lip sync left as default."); return; }
            var names = new string[15];
            for (int i = 0; i < 15; i++)
            {
                var key = VisemeFromVrm[i];
                var bind = key != null && ex.TryGetValue(key, out var list) ? list.FirstOrDefault(b => b.path == path) : null;
                names[i] = bind == null ? "-none-" : ShapeName(root, bind) ?? "-none-";
                if (bind != null && ex[key].Count > 1) r.warnings.Add($"Expression {key} uses several shape keys; viseme uses only {names[i]}.");
            }
            Vrc.SetEnum(d, "lipSync", "VisemeBlendShape", r);
            Vrc.Set(d, "VisemeSkinnedMesh", smr, r);
            Vrc.Set(d, "VisemeBlendShapes", names, r);
            r.visemes = true; r.visemeMesh = path;
        }

        // Steam Frame (and other eye trackers) drive VRChat's Eye Look over OSC:
        // gaze rotates the eye bones, eyelid openness drives the blink blendshape.
        static void SetupEyes(Transform root, Animator animator, Dictionary<string, List<Bind>> ex, object d, Report r)
        {
            var l = animator.GetBoneTransform(HumanBodyBones.LeftEye);
            var rr = animator.GetBoneTransform(HumanBodyBones.RightEye);
            if (!(l && rr))
            {
                r.warnings.Add("No LeftEye/RightEye humanoid bones: eye tracking (Steam Frame gaze) cannot move the eyes. Add eye bones in Blender before VRM export.");
            }
            Vrc.Set(d, "enableEyeLook", true, r);
            var settings = Vrc.Get(d, "customEyeLookSettings", r);
            if (settings == null) return;
            if (l && rr)
            {
                Vrc.Set(settings, "leftEye", l, r);
                Vrc.Set(settings, "rightEye", rr, r);
                // normalized VRM bones: X right, Y up, Z forward
                SetEyeRotations(settings, "eyesLookingStraight", Quaternion.identity, r);
                SetEyeRotations(settings, "eyesLookingUp", Quaternion.Euler(-12, 0, 0), r);
                SetEyeRotations(settings, "eyesLookingDown", Quaternion.Euler(12, 0, 0), r);
                SetEyeRotations(settings, "eyesLookingLeft", Quaternion.Euler(0, -16, 0), r);
                SetEyeRotations(settings, "eyesLookingRight", Quaternion.Euler(0, 16, 0), r);
                r.eyeLook = true;
            }
            if (ex.TryGetValue("blink", out var blink) && blink.Count > 0)
            {
                var smr = Smr(root, blink[0].path);
                var index = int.Parse(blink[0].shape.Substring(1));
                Vrc.SetEnum(settings, "eyelidType", "Blendshapes", r);
                Vrc.Set(settings, "eyelidsSkinnedMesh", smr, r);
                Vrc.Set(settings, "eyelidsBlendshapes", new[] { index, -1, -1 }, r);
                r.eyelidBlink = true;
                if (blink.Count > 1) r.warnings.Add("Blink uses several shape keys; eyelids use only the first.");
            }
            else r.warnings.Add("No blink expression: eyelid tracking will not close the eyes.");
            Vrc.Set(d, "customEyeLookSettings", settings, r);
        }

        static void SetEyeRotations(object settings, string field, Quaternion q, Report r)
        {
            var rot = Vrc.Get(settings, field, r);
            if (rot == null) return;
            Vrc.Set(rot, "linked", true, r);
            Vrc.Set(rot, "left", q, r);
            Vrc.Set(rot, "right", q, r);
            Vrc.Set(settings, field, rot, r);
        }

        // SDK 3.10.6+ adds a "Face Tracking" section to the descriptor (verified against SDK 3.10.6:
        // enableFaceTracking, faceTrackingMeshes, faceTrackingParameterBehaviors with ApplyToBlendshape).
        // Steam Frame has eye tracking only, so only EyeClosedLeft/Right are mapped to the blink shape keys.
        static void SetupFaceTracking(Transform root, Dictionary<string, List<Bind>> ex, object d, Report r)
        {
            var fields = d.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Where(f => f.Name.IndexOf("faceTracking", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
            r.faceTrackingSection = fields.Length > 0;
            if (fields.Length == 0) { r.warnings.Add("This SDK has no Face Tracking section (needs 3.10.6+); Eye Look still works with Steam Frame OSC."); return; }

            var behaviorType = Vrc.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor+FaceTrackingParameterBehavior");
            var keyType = Vrc.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor+FaceTrackingKey");
            if (behaviorType == null || keyType == null) { r.notSet.Add("faceTracking (behavior/key types not found in this SDK)"); return; }

            // (input key, shape key list) pairs: per-eye shapes when the VRM has them, else one shape driven by both eyes.
            var plan = new List<(string[] keys, Bind bind)>();
            if (ex.TryGetValue("blink_left", out var bl) && bl.Count > 0 && ex.TryGetValue("blink_right", out var br) && br.Count > 0)
            {
                plan.Add((new[] { "EyeClosedLeft" }, bl[0]));
                plan.Add((new[] { "EyeClosedRight" }, br[0]));
            }
            else if (ex.TryGetValue("blink", out var b) && b.Count > 0)
                plan.Add((new[] { "EyeClosedLeft", "EyeClosedRight" }, b[0]));
            else { r.warnings.Add("No blink expression: Face Tracking section left disabled."); return; }

            var meshes = new List<SkinnedMeshRenderer>();
            var behaviors = new List<object>();
            foreach (var (keys, bind) in plan)
            {
                var smr = Smr(root, bind.path);
                var shape = ShapeName(root, bind);
                if (smr == null || shape == null) { r.notSet.Add("faceTracking blink shape (mesh/shape key not found)"); continue; }
                if (!meshes.Contains(smr)) meshes.Add(smr);
                var beh = Activator.CreateInstance(behaviorType);
                Vrc.SetEnum(beh, "targetMode", "ApplyToBlendshape", r);
                Vrc.Set(beh, "targetBlendshapeName", shape, r);
                Vrc.Set(beh, "inputTrackingKeys", keys.Select(k => (int)Enum.Parse(keyType, k)).ToArray(), r);
                Vrc.Set(beh, "inputTrackingKeyNames", keys, r);
                Vrc.Set(beh, "inputInverted", keys.Select(_ => false).ToArray(), r);
                Vrc.SetEnum(beh, "combineMode", "Max", r);
                behaviors.Add(beh);
            }
            if (behaviors.Count == 0) return;
            Vrc.Set(d, "enableFaceTracking", true, r);
            // the descriptor's lists start out null, so assign whole lists
            Vrc.Set(d, "faceTrackingMeshes", meshes, r);
            var listType = typeof(List<>).MakeGenericType(behaviorType);
            var behaviorList = (IList)Activator.CreateInstance(listType);
            foreach (var x in behaviors) behaviorList.Add(x);
            Vrc.Set(d, "faceTrackingParameterBehaviors", behaviorList, r);
            r.faceTrackingBlink = true;
            r.warnings.Add("Face Tracking: only eye closing (EyeClosedLeft/Right) is mapped to the blink shape keys. Verify in the Avatar Descriptor.");
        }

        // ------------------------------------------------------------------ PhysBones

        static void SetupPhysBones(GameObject go, Vrm10Instance vrm, Report r)
        {
            var colliders = new Dictionary<VRM10SpringBoneCollider, Component>();
            Component ColliderFor(VRM10SpringBoneCollider c)
            {
                if (colliders.TryGetValue(c, out var made)) return made;
                var pc = Vrc.Add(c.gameObject, "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider", r);
                switch (c.ColliderType)
                {
                    case VRM10SpringBoneColliderTypes.Sphere:
                    case VRM10SpringBoneColliderTypes.SphereInside:
                        Vrc.SetEnum(pc, "shapeType", "Sphere", r);
                        Vrc.Set(pc, "position", c.Offset, r);
                        Vrc.Set(pc, "radius", c.Radius, r);
                        break;
                    case VRM10SpringBoneColliderTypes.Capsule:
                    case VRM10SpringBoneColliderTypes.CapsuleInside:
                        var axis = c.Tail - c.Offset;
                        Vrc.SetEnum(pc, "shapeType", "Capsule", r);
                        Vrc.Set(pc, "position", (c.Offset + c.Tail) * 0.5f, r);
                        Vrc.Set(pc, "radius", c.Radius, r);
                        Vrc.Set(pc, "height", axis.magnitude + c.Radius * 2, r);
                        Vrc.Set(pc, "rotation", axis.sqrMagnitude > 1e-8f ? Quaternion.FromToRotation(Vector3.up, axis.normalized) : Quaternion.identity, r);
                        break;
                    case VRM10SpringBoneColliderTypes.Plane:
                        Vrc.SetEnum(pc, "shapeType", "Plane", r);
                        Vrc.Set(pc, "position", c.Offset, r);
                        Vrc.Set(pc, "rotation", Quaternion.FromToRotation(Vector3.up, c.Normal.normalized), r);
                        break;
                }
                if (c.ColliderType == VRM10SpringBoneColliderTypes.SphereInside || c.ColliderType == VRM10SpringBoneColliderTypes.CapsuleInside)
                    Vrc.Set(pc, "insideBounds", true, r);
                colliders[c] = pc;
                return pc;
            }

            var holder = new GameObject("PhysBones").transform;
            holder.SetParent(go.transform, false);
            foreach (var spring in vrm.SpringBone.Springs)
            {
                var joints = spring.Joints.Where(j => j != null).ToList();
                if (joints.Count == 0) continue;
                var first = joints[0];
                var pb = Vrc.Add(new GameObject("PB_" + (spring.Name ?? first.name)).With(holder), "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone", r);
                Vrc.Set(pb, "rootTransform", first.transform, r);
                // Joints outside the VRM chain stay still: ignore sibling branches the spring does not list
                var listed = new HashSet<Transform>(joints.Select(j => j.transform));
                var ignore = new List<Transform>();
                foreach (var j in joints)
                    foreach (Transform child in j.transform)
                        if (!listed.Contains(child) && !child.GetComponentsInChildren<Transform>(true).Any(listed.Contains))
                            ignore.Add(child);
                Vrc.AddRange(pb, "ignoreTransforms", ignore, r);
                // Approximate VRM -> PhysBone (Simplified). Tune by eye in VRChat.
                var stiff = joints.Average(j => j.m_stiffnessForce);
                var drag = joints.Average(j => j.m_dragForce);
                var grav = joints.Average(j => j.m_gravityPower);
                Vrc.SetEnum(pb, "integrationType", "Simplified", r);
                Vrc.Set(pb, "pull", Mathf.Clamp01(0.1f + stiff * 0.1f), r);
                Vrc.Set(pb, "spring", Mathf.Clamp01((1f - drag) * 0.4f), r);
                Vrc.Set(pb, "stiffness", 0.2f, r);
                Vrc.Set(pb, "gravity", Mathf.Clamp01(grav), r);
                var scale = Mathf.Max(first.transform.lossyScale.x, 1e-6f);
                Vrc.Set(pb, "radius", first.m_jointRadius / scale, r);
                var pcs = spring.ColliderGroups.Where(g => g != null).SelectMany(g => g.Colliders).Where(c => c != null).Distinct().Select(ColliderFor).Where(x => x != null).ToList();
                Vrc.AddRange(pb, "colliders", pcs, r);
                r.physBones++;
            }
            r.physBoneColliders = colliders.Count;
            if (r.physBones == 0) UnityEngine.Object.DestroyImmediate(holder.gameObject);
        }

        static GameObject With(this GameObject g, Transform parent) { g.transform.SetParent(parent, false); return g; }

        // ------------------------------------------------------------------ Constraints

        // VRM 1.0 node constraints (roll / aim / rotation) -> VRC Constraints
        static void SetupConstraints(GameObject go, Report r)
        {
            foreach (var c in go.GetComponentsInChildren<Vrm10RotationConstraint>(true))
                MakeConstraint(c.gameObject, "VRCRotationConstraint", c.Source, c.Weight, null, r);
            foreach (var c in go.GetComponentsInChildren<Vrm10RollConstraint>(true))
                MakeConstraint(c.gameObject, "VRCRotationConstraint", c.Source, c.Weight, k =>
                {
                    var axis = c.RollAxis.ToString();
                    Vrc.Set(k, "AffectsRotationX", axis == "X", r);
                    Vrc.Set(k, "AffectsRotationY", axis == "Y", r);
                    Vrc.Set(k, "AffectsRotationZ", axis == "Z", r);
                }, r);
            foreach (var c in go.GetComponentsInChildren<Vrm10AimConstraint>(true))
                MakeConstraint(c.gameObject, "VRCAimConstraint", c.Source, c.Weight, k =>
                {
                    var a = c.AimAxis.ToString();
                    var v = a.EndsWith("X") ? Vector3.right : a.EndsWith("Y") ? Vector3.up : Vector3.forward;
                    Vrc.Set(k, "AimAxis", a.StartsWith("Negative") ? -v : v, r);
                    Vrc.SetEnum(k, "WorldUp", "None", r);
                }, r);
        }

        static void MakeConstraint(GameObject target, string type, Transform source, float weight, Action<Component> extra, Report r)
        {
            if (source == null) { r.warnings.Add($"{target.name}: constraint without source skipped"); return; }
            var k = Vrc.Add(target, "VRC.SDK3.Dynamics.Constraint.Components." + type, r);
            if (k == null) return;
            var srcType = Vrc.Find("VRC.Dynamics.VRCConstraintSource");
            var src = srcType == null ? null : Activator.CreateInstance(srcType);
            if (src != null)
            {
                Vrc.Set(src, "SourceTransform", source, r);
                Vrc.Set(src, "Weight", weight, r);
                Vrc.Invoke(k, "AddSource", r, src);
            }
            extra?.Invoke(k);
            Vrc.Invoke(k, "ActivateConstraint", r); // keeps the rest-pose offsets, sets IsActive and Locked
            Vrc.Invoke(k, "ApplyConfigurationChanges", r);
            r.constraints++;
        }

        // ------------------------------------------------------------------ Contacts

        // Head pat and nose boop receivers. They only set animator parameters; the FX
        // layer turns them into expressions. Other players' hands/fingers trigger them.
        static List<(string param, string type, string expr)> SetupContacts(Transform root, Animator animator, Report r)
        {
            var result = new List<(string, string, string)>();
            var head = animator.GetBoneTransform(HumanBodyBones.Head);
            if (head == null) return result;
            var holder = new GameObject("Contacts").With(head).transform;
            var top = holder.InverseTransformPoint(head.position + root.up * 0.14f);
            var nose = holder.InverseTransformPoint(head.position + root.up * 0.06f + root.forward * 0.09f);
            if (AddReceiver(holder, "HeadPat", top, 0.13f, "Proximity", "CK_HeadPat", new[] { "Hand", "Finger" }, r))
                result.Add(("CK_HeadPat", "Float", "relaxed"));
            if (AddReceiver(holder, "Boop", nose, 0.03f, "Constant", "CK_Boop", new[] { "Finger" }, r))
                result.Add(("CK_Boop", "Bool", "surprised"));
            r.warnings.Add("Contact positions are estimated from the head bone; check HeadPat/Boop spheres in the scene.");
            return result;
        }

        static bool AddReceiver(Transform parent, string name, Vector3 pos, float radius, string receiverType, string param, string[] tags, Report r)
        {
            var c = Vrc.Add(new GameObject(name).With(parent), "VRC.SDK3.Dynamics.Contact.Components.VRCContactReceiver", r);
            if (c == null) return false;
            Vrc.SetEnum(c, "shapeType", "Sphere", r);
            Vrc.Set(c, "position", pos, r);
            Vrc.Set(c, "radius", radius, r);
            Vrc.Set(c, "allowSelf", false, r);
            Vrc.Set(c, "allowOthers", true, r);
            Vrc.Set(c, "localOnly", false, r);
            Vrc.SetEnum(c, "receiverType", receiverType, r);
            Vrc.Set(c, "parameter", param, r);
            Vrc.AddRange(c, "collisionTags", tags, r);
            r.contacts++;
            return true;
        }

        // ------------------------------------------------------------------ FX layer

        static AnimatorController BuildFx(string folder, Transform root, Dictionary<string, List<Bind>> ex, List<(string param, string type, string expr)> contacts, Report r)
        {
            var path = $"{folder}/FX.controller";
            AssetDatabase.DeleteAsset(path);
            var fx = AnimatorController.CreateAnimatorControllerAtPath(path);
            fx.AddParameter("GestureRight", AnimatorControllerParameterType.Int);
            foreach (var c in contacts)
                fx.AddParameter(c.param, c.type == "Bool" ? AnimatorControllerParameterType.Bool : AnimatorControllerParameterType.Float);

            var shapes = new HashSet<(string path, string shape)>();
            var clips = new Dictionary<string, AnimationClip>();
            AnimationClip ClipFor(string expr)
            {
                if (clips.TryGetValue(expr, out var clip)) return clip;
                if (!ex.TryGetValue(expr, out var binds)) return null;
                clip = new AnimationClip { name = expr };
                foreach (var b in binds)
                {
                    var shape = ShapeName(root, b);
                    if (shape == null) continue;
                    shapes.Add((b.path, shape));
                    clip.SetCurve(b.path, typeof(SkinnedMeshRenderer), "blendShape." + shape, AnimationCurve.Constant(0, 0, b.weight * 100f));
                }
                AssetDatabase.CreateAsset(clip, $"{folder}/FX_{expr}.anim");
                return clips[expr] = clip;
            }

            // Layer 0 must stay empty in VRChat FX ("base" layer); add our own layers after it.
            var face = NewLayer(fx, "Face (GestureRight)");
            var neutralState = face.stateMachine.AddState("Neutral");
            neutralState.writeDefaultValues = false;
            face.stateMachine.defaultState = neutralState;
            var mapped = new HashSet<int>();
            foreach (var (gesture, expr) in GestureMap)
            {
                var clip = ClipFor(expr);
                if (clip == null) continue;
                var s = face.stateMachine.AddState(expr);
                s.motion = clip; s.writeDefaultValues = false;
                var t = face.stateMachine.AddAnyStateTransition(s);
                t.AddCondition(AnimatorConditionMode.Equals, gesture, "GestureRight");
                t.duration = 0.1f; t.canTransitionToSelf = false; t.hasExitTime = false;
                mapped.Add(gesture); r.gestures++;
            }
            for (int g = 0; g <= 7; g++)
            {
                if (mapped.Contains(g)) continue;
                var t = face.stateMachine.AddAnyStateTransition(neutralState);
                t.AddCondition(AnimatorConditionMode.Equals, g, "GestureRight");
                t.duration = 0.1f; t.canTransitionToSelf = false; t.hasExitTime = false;
            }

            if (contacts.Count > 0)
            {
                var layer = NewLayer(fx, "Contacts");
                var idle = layer.stateMachine.AddState("Idle");
                idle.writeDefaultValues = false;
                layer.stateMachine.defaultState = idle;
                foreach (var c in contacts)
                {
                    var clip = ClipFor(c.expr);
                    if (clip == null) { r.warnings.Add($"{c.param}: no {c.expr} expression, contact has no visible effect"); continue; }
                    var s = layer.stateMachine.AddState(c.param);
                    s.motion = clip; s.writeDefaultValues = false;
                    var on = idle.AddTransition(s); on.hasExitTime = false; on.duration = 0.15f;
                    var off = s.AddTransition(idle); off.hasExitTime = false; off.duration = 0.25f;
                    if (c.type == "Bool") { on.AddCondition(AnimatorConditionMode.If, 0, c.param); off.AddCondition(AnimatorConditionMode.IfNot, 0, c.param); }
                    else { on.AddCondition(AnimatorConditionMode.Greater, 0.3f, c.param); off.AddCondition(AnimatorConditionMode.Less, 0.2f, c.param); }
                }
            }

            // Neutral clip: every animated shape back to 0 (write defaults are off)
            var neutral = new AnimationClip { name = "neutral" };
            foreach (var (p, shape) in shapes)
                neutral.SetCurve(p, typeof(SkinnedMeshRenderer), "blendShape." + shape, AnimationCurve.Constant(0, 0, 0));
            AssetDatabase.CreateAsset(neutral, $"{folder}/FX_neutral.anim");
            neutralState.motion = neutral;
            AnimationClip empty = null;
            foreach (var l in fx.layers) foreach (var st in l.stateMachine.states)
                    if (st.state.motion == null)
                    {
                        if (empty == null) { empty = new AnimationClip { name = "empty" }; AssetDatabase.CreateAsset(empty, $"{folder}/FX_empty.anim"); }
                        st.state.motion = empty;
                    }
            EditorUtility.SetDirty(fx);
            return fx;
        }

        static AnimatorControllerLayer NewLayer(AnimatorController fx, string name)
        {
            fx.AddLayer(name);
            var layers = fx.layers;
            layers[layers.Length - 1].defaultWeight = 1f;
            fx.layers = layers;
            return fx.layers[fx.layers.Length - 1];
        }

        static void SetupLayers(object d, AnimatorController fx, Report r)
        {
            var layerType = Vrc.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor+CustomAnimLayer");
            var animType = Vrc.Find("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor+AnimLayerType");
            if (layerType == null || animType == null) { r.notSet.Add("baseAnimationLayers (assign FX.controller to the FX slot by hand)"); return; }
            object Layer(string type, RuntimeAnimatorController controller)
            {
                var l = Activator.CreateInstance(layerType);
                Vrc.Set(l, "type", Enum.Parse(animType, type), r);
                Vrc.Set(l, "isEnabled", true, r);
                Vrc.Set(l, "isDefault", controller == null, r);
                Vrc.Set(l, "animatorController", controller, r);
                return l;
            }
            var baseLayers = Array.CreateInstance(layerType, 5);
            var names = new[] { "Base", "Additive", "Gesture", "Action", "FX" };
            for (int i = 0; i < 5; i++) baseLayers.SetValue(Layer(names[i], names[i] == "FX" ? fx : null), i);
            var special = Array.CreateInstance(layerType, 3);
            var specialNames = new[] { "Sitting", "TPose", "IKPose" };
            for (int i = 0; i < 3; i++) special.SetValue(Layer(specialNames[i], null), i);
            Vrc.Set(d, "customizeAnimationLayers", true, r);
            Vrc.Set(d, "baseAnimationLayers", baseLayers, r);
            Vrc.Set(d, "specialAnimationLayers", special, r);
        }

        // ------------------------------------------------------------------ cleanup

        static void RemoveVrmComponents(GameObject go)
        {
            // VRChat rejects non-whitelisted scripts; everything VRM-specific has been converted above.
            var all = go.GetComponentsInChildren<MonoBehaviour>(true)
                .Where(m => m != null && (m.GetType().Namespace ?? "").StartsWith("UniVRM10", StringComparison.Ordinal)).ToList();
            // groups reference colliders: remove in dependency-free order
            foreach (var m in all.OrderBy(m => m is Vrm10Instance ? 2 : m is VRM10SpringBoneColliderGroup ? 0 : 1))
                UnityEngine.Object.DestroyImmediate(m);
        }

        // ------------------------------------------------------------------ reflection helpers

        static class Vrc
        {
            static readonly Dictionary<string, Type> cache = new Dictionary<string, Type>();

            public static Type Find(string fullName)
            {
                if (cache.TryGetValue(fullName, out var t)) return t;
                t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName, false)).FirstOrDefault(x => x != null);
                return cache[fullName] = t;
            }

            public static Component Add(GameObject go, string type, Report r)
            {
                var t = Find(type);
                if (t == null) { r.notSet.Add("component " + type + " (type not found in this SDK)"); return null; }
                var existing = go.GetComponent(t);
                return existing != null ? existing : go.AddComponent(t);
            }

            static MemberInfo Member(object o, string name) =>
                (MemberInfo)o.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                ?? o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

            public static object Get(object o, string name, Report r)
            {
                if (o == null) return null;
                switch (Member(o, name))
                {
                    case FieldInfo f: return f.GetValue(o);
                    case PropertyInfo p when p.CanRead: return p.GetValue(o);
                }
                r.notSet.Add($"{o.GetType().Name}.{name}");
                return null;
            }

            public static void Set(object o, string name, object value, Report r)
            {
                if (o == null) return;
                try
                {
                    switch (Member(o, name))
                    {
                        case FieldInfo f: f.SetValue(o, Convert(value, f.FieldType)); return;
                        case PropertyInfo p when p.CanWrite: p.SetValue(o, Convert(value, p.PropertyType)); return;
                    }
                }
                catch (Exception e) { r.notSet.Add($"{o.GetType().Name}.{name} ({e.GetType().Name})"); return; }
                r.notSet.Add($"{o.GetType().Name}.{name}");
            }

            public static void SetEnum(object o, string name, string value, Report r)
            {
                if (o == null) return;
                var m = Member(o, name);
                var t = (m as FieldInfo)?.FieldType ?? (m as PropertyInfo)?.PropertyType;
                if (t == null || !t.IsEnum || !Enum.GetNames(t).Contains(value)) { r.notSet.Add($"{o.GetType().Name}.{name}={value}"); return; }
                Set(o, name, Enum.Parse(t, value), r);
            }

            public static void AddRange(object o, string name, IEnumerable items, Report r)
            {
                var list = Get(o, name, r) as IList;
                if (list == null) { r.notSet.Add($"{o?.GetType().Name}.{name} (not a list)"); return; }
                foreach (var i in items) list.Add(i);
            }

            public static void Invoke(object o, string method, Report r, params object[] args)
            {
                if (o == null) return;
                var m = o.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(x => x.Name == method && x.GetParameters().Length == args.Length);
                if (m == null) { r.notSet.Add($"{o.GetType().Name}.{method}()"); return; }
                try { m.Invoke(o, args); } catch (Exception e) { r.notSet.Add($"{o.GetType().Name}.{method}() ({e.InnerException?.GetType().Name ?? e.GetType().Name})"); }
            }

            static object Convert(object value, Type target)
            {
                if (value == null || target.IsInstanceOfType(value)) return value;
                if (target.IsArray && value is Array a)
                {
                    var arr = Array.CreateInstance(target.GetElementType(), a.Length);
                    for (int i = 0; i < a.Length; i++) arr.SetValue(a.GetValue(i), i);
                    return arr;
                }
                if (typeof(IList).IsAssignableFrom(target) && value is IEnumerable e && target.IsGenericType)
                {
                    var list = (IList)Activator.CreateInstance(target);
                    foreach (var i in e) list.Add(i);
                    return list;
                }
                return System.Convert.ChangeType(value, target);
            }
        }
    }
}
