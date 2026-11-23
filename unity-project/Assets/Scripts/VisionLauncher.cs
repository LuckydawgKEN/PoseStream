using System.Diagnostics;
using System.IO;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Starts the packaged vision process (posestream-vision.exe) alongside the
/// app and shuts it down on exit, so the user only ever double-clicks one
/// executable.
///
/// LAYOUT the build expects:
///     PoseStream/
///       pose stream.exe            <- this Unity app
///       vision/
///         posestream-vision.exe    <- the PyInstaller bundle
///         _internal/ ...
///
/// In the EDITOR this does nothing by default, because you normally run
/// pose_sender.py yourself from a terminal. Tick launchInEditor to test the
/// packaged path without making a build.
/// </summary>
public class VisionLauncher : MonoBehaviour
{
    [Tooltip("Path to the vision exe, relative to the folder containing the app.")]
    public string visionExe = "vision/posestream-vision.exe";

    [Tooltip("Camera number passed to the vision process (1 = first camera).")]
    public int cameraNumber = 1;

    [Tooltip("Extra args, e.g. a resolution like 960x540 or the backend name.")]
    public string extraArgs = "";

    [Tooltip("Hide the vision process's console window (tidier, but you lose its log).")]
    public bool hideConsole = false;

    [Tooltip("Also launch while playing in the Editor. Off by default - in the Editor you usually run pose_sender.py yourself.")]
    public bool launchInEditor = false;

    Process proc;

    void Start()
    {
        if (Application.isEditor && !launchInEditor)
        {
            Debug.Log("VisionLauncher: skipped in Editor (run pose_sender.py yourself, or tick launchInEditor).");
            return;
        }

        // In a build, Application.dataPath is <app>_Data, so the app folder is its parent.
        string appDir = Application.isEditor
            ? Application.dataPath                       // Assets/ when testing in-Editor
            : Directory.GetParent(Application.dataPath).FullName;

        string exe = Path.GetFullPath(Path.Combine(appDir, visionExe));
        if (!File.Exists(exe))
        {
            Debug.LogError($"VisionLauncher: vision exe not found at\n{exe}\n" +
                           "Put the PyInstaller output in a 'vision' folder next to the app.");
            return;
        }

        string args = cameraNumber.ToString();
        if (!string.IsNullOrWhiteSpace(extraArgs)) args += " " + extraArgs.Trim();
        // Hand the child our PID so it can exit if we are force-killed or crash.
        // Without this an orphaned vision process keeps holding the webcam and
        // the next launch fails with "camera busy".
        args += " --parent " + System.Diagnostics.Process.GetCurrentProcess().Id;

        try
        {
            proc = new Process();
            proc.StartInfo.FileName = exe;
            proc.StartInfo.Arguments = args;
            proc.StartInfo.WorkingDirectory = Path.GetDirectoryName(exe);
            proc.StartInfo.UseShellExecute = !hideConsole;
            proc.StartInfo.CreateNoWindow = hideConsole;
            proc.Start();
            Debug.Log($"VisionLauncher: started {Path.GetFileName(exe)} (camera {cameraNumber}).");
        }
        catch (System.Exception e)
        {
            Debug.LogError("VisionLauncher: failed to start vision process -> " + e.Message);
            proc = null;
        }
    }

    // Shut the child down on every exit path, so closing the app never leaves
    // an orphaned process holding the webcam.
    void OnApplicationQuit() { StopVision(); }
    void OnDestroy() { StopVision(); }

    void StopVision()
    {
        if (proc == null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill();
                proc.WaitForExit(2000);
                Debug.Log("VisionLauncher: vision process stopped.");
            }
        }
        catch { /* already gone */ }
        finally
        {
            try { proc.Dispose(); } catch { }
            proc = null;
        }
    }
}
