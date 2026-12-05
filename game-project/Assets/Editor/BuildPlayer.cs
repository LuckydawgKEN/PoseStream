using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>Builds the standalone game. Run from the menu or in batchmode.</summary>
public static class BuildPlayer
{
    [MenuItem("PoseStream/Build standalone game")]
    public static void Build()
    {
        PlayerSettings.productName = "PoseStream Emotes";
        PlayerSettings.companyName = "UPES Minor Project";
        PlayerSettings.bundleVersion = "1.0.0";
        PlayerSettings.defaultScreenWidth = 1600;
        PlayerSettings.defaultScreenHeight = 900;
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.resizableWindow = true;
        PlayerSettings.runInBackground = true;

        var opts = new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/Game.unity" },
            locationPathName = "Builds/PoseStreamEmotes/PoseStreamEmotes.exe",
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None,
        };
        var report = BuildPipeline.BuildPlayer(opts);
        var s = report.summary;
        string msg = "###PLAYER###\nresult=" + s.result
                     + "\nsize_mb=" + (s.totalSize / 1048576)
                     + "\nerrors=" + s.totalErrors
                     + "\noutput=" + s.outputPath;
        Debug.Log(msg);
        Console.WriteLine(msg);
    }
}
