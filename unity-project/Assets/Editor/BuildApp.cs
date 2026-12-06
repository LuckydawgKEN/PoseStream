using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Builds the PoseStream Windows app headless:
///   Unity.exe -batchmode -quit -projectPath unity-project -executeMethod BuildApp.Build -out C:\path\PoseStream_v0.21.0
/// Copy python/dist/posestream-vision into &lt;out&gt;\vision afterwards.
/// </summary>
public static class BuildApp
{
    public static void Build()
    {
        string outDir = null;
        var a = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < a.Length - 1; i++) if (a[i] == "-out") outDir = a[i + 1];
        if (string.IsNullOrEmpty(outDir)) { Debug.LogError("###BUILD### pass -out <folder>"); EditorApplication.Exit(1); return; }

        string[] scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
        var opts = new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = Path.Combine(outDir, PlayerSettings.productName + ".exe"),
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None,
        };
        BuildReport r = BuildPipeline.BuildPlayer(opts);
        Debug.Log($"###BUILD### {r.summary.result} size={r.summary.totalSize / (1024 * 1024)}MB time={r.summary.totalTime.TotalSeconds:F0}s errors={r.summary.totalErrors} -> {opts.locationPathName}");
        if (r.summary.result != BuildResult.Succeeded) EditorApplication.Exit(1);
    }
}
