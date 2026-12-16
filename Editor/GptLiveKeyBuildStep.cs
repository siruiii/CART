using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace cart_sw2449.Editor
{
    /// <summary>
    /// Bundles the OpenAI key (OPENAI_API_KEY or UserSettings/openai_api_key.txt) into player builds so
    /// <see cref="GptLiveSession"/> can connect on the headset. The key is written to Assets/Resources just before
    /// the build and deleted right after it, or on the next script reload if the build failed.
    /// Local development only: anyone with the APK can read the key.
    /// </summary>
    public class GptLiveKeyBuildStep : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        private const string k_AssetPath = "Assets/Resources/" + GptLiveSession.BundledKeyResource + ".txt";

        /// <summary>Order among build callbacks.</summary>
        public int callbackOrder => 0;

        /// <summary>Writes the key into Resources for the build.</summary>
        /// <param name="report">The build's report.</param>
        public void OnPreprocessBuild(BuildReport report)
        {
            string key = GptLiveSession.LoadApiKey();
            if (string.IsNullOrEmpty(key))
            {
                Debug.LogWarning("[GptLive] No OpenAI API key to bundle; the session will not start in this build.");
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(k_AssetPath));
            File.WriteAllText(k_AssetPath, key);
            AssetDatabase.ImportAsset(k_AssetPath, ImportAssetOptions.ForceSynchronousImport);
        }

        /// <summary>Removes the key from Assets after the build.</summary>
        /// <param name="report">The build's report.</param>
        public void OnPostprocessBuild(BuildReport report)
        {
            RemoveKeyAsset();
        }

        [InitializeOnLoadMethod]
        private static void CleanUpAfterFailedBuild()
        {
            // A failed build skips OnPostprocessBuild; the next reload removes the leftover key.
            if (!BuildPipeline.isBuildingPlayer)
                EditorApplication.delayCall += RemoveKeyAsset;
        }

        private static void RemoveKeyAsset()
        {
            if (File.Exists(k_AssetPath))
                AssetDatabase.DeleteAsset(k_AssetPath);
        }
    }
}
