// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenKSP
{
    public static class Lifecycle
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Begin()
        {
            ScreenModes.Begin();
            string root = Path.Combine(Application.persistentDataPath, "KSP");
            Debug.Log("OpenKSP.Native unity=" + Application.unityVersion + " arch=" +
                SystemInfo.processorType + " files=" + root + " scenes=" + SceneManager.sceneCountInBuildSettings);
            if (Directory.Exists(root)) Directory.SetCurrentDirectory(root);
            ScreenModes.Prime(root);
            BundleRoutes.Begin(root);
            var keyboard = new GameObject("OpenKSP.Keyboard", typeof(KeyboardFrames));
            UnityEngine.Object.DontDestroyOnLoad(keyboard);
            SceneManager.sceneLoaded += (s, m) => Debug.Log("OpenKSP.Native loaded " + s.buildIndex +
                " " + s.path + " roots=" + s.rootCount);
            foreach (string name in new[] { "ConfigNode", "HighLogic", "GameDatabase", "PartLoader" })
            {
                var type = Type.GetType(name + ", Assembly-CSharp");
                if (type == null) Debug.LogError("OpenKSP.Native missing " + name);
                else Debug.Log("OpenKSP.Native registered " + type.FullName);
            }
        }
    }
}
