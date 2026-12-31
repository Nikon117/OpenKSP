// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenKSP
{
    public static class NativeBuild
    {
        public static void Export()
        {
            var work = Directory.GetParent(Application.dataPath).Parent;
            if (work.Name != "out" || EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
                throw new InvalidOperationException("Use Export-Native.ps1");
            PlayerSettings.companyName = "OpenKSP";
            PlayerSettings.productName = "OpenKSP Native Test";
            PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "org.openksp.nativeplayer");
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetApiCompatibilityLevel(BuildTargetGroup.Android, ApiCompatibilityLevel.NET_4_6);
            PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Android, ManagedStrippingLevel.Low);
            PlayerSettings.stripEngineCode = false;
            // The converted scene programs sample screen-space cascaded shadows
            // and use probe volumes. Generate Android built-ins for the same path.
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
            foreach (var tier in new[] { GraphicsTier.Tier1, GraphicsTier.Tier2, GraphicsTier.Tier3 })
            {
                var settings = EditorGraphicsSettings.GetTierSettings(BuildTargetGroup.Standalone, tier);
                settings.cascadedShadowMaps = true;
                settings.enableLPPV = true;
                EditorGraphicsSettings.SetTierSettings(BuildTargetGroup.Android, tier, settings);
            }
            var architecture = AndroidArchitecture.ARM64;
            string output = "native-gradle";
            PlayerSettings.Android.targetArchitectures = architecture;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel24;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            EditorUserBuildSettings.exportAsGoogleAndroidProject = true;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            const string path = "Assets/NativeTest.unity";
            if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException(path);
            string folder = Path.Combine(work.FullName, output);
            Directory.CreateDirectory(folder);
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                scenes = new[] { path }, target = BuildTarget.Android, locationPathName = folder,
                options = BuildOptions.None
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new Exception("Android export failed: " + report.summary.result);
            Debug.Log("OpenKSP.Native.Export " + folder);
        }
    }
}
