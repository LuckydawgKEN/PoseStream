using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Owns the packaged vision process (posestream-vision.exe): starts it when the
/// app asks, stops it on exit, and can ask it which cameras exist.
///
/// IT NO LONGER STARTS ITSELF. Launching from Start() meant the webcam light
/// came on the instant the app opened, before the user had chosen anything.
/// AppShell calls StartVision() when Start is pressed, so the camera is only
/// ever opened deliberately.
///
/// LAYOUT the build expects:
///     PoseStream/
///       pose stream.exe            - this Unity app
///       vision/
///         posestream-vision.exe    - the PyInstaller bundle
///         _internal/ ...
///
/// In the EDITOR there is usually no packaged exe, so this falls back to the
/// project's venv python running src/pose_sender.py -- which means the menu,
/// the camera picker and the error screens can all be tested without building.
/// </summary>
public class VisionLauncher : MonoBehaviour
{
    [Header("Packaged build")]
    [Tooltip("Path to the vision exe, relative to the folder containing the app.")]
    public string visionExe = "vision/posestream-vision.exe";

    [Header("Arguments")]
    [Tooltip("Extra args, e.g. a resolution like 960x540 or the backend name. 'nowindow' hides the OpenCV window so the app owns the view.")]
    public string extraArgs = "nowindow";

    [Tooltip("v0.24 GPU mode: InstantHMR on the GPU replaces MediaPipe's 3D body and hands. The vision process falls back to MediaPipe by itself if no GPU backend is available.")]
    public bool gpuMode = false;

    /// <summary>The vision process's own report of the tracking engine ("GPU mode: InstantHMR on dml ..."
    /// or "GPU mode unavailable (...)"), or null before it has said.</summary>
    public string EngineLine { get { lock (logGate) return engineLine; } }
    string engineLine;
    [Tooltip("Hide the vision process's console window. On for a product; turn off to watch its log live.")]
    public bool hideConsole = true;

    [Header("Editor fallback (no packaged exe)")]
    [Tooltip("Python that can run pose_sender.py, relative to the project folder.")]
    public string editorPython = "../python/.venv/Scripts/python.exe";
    [Tooltip("The sender script, relative to the project folder.")]
    public string editorScript = "../python/src/pose_sender.py";
    [Tooltip("Let the app launch the sender in the Editor too. Off = you run pose_sender.py yourself.")]
    public bool launchInEditor = true;

    // ---- state the UI reads ----
    public bool IsRunning
    {
        get { try { return proc != null && !proc.HasExited; } catch { return false; } }
    }

    /// <summary>Exit code if the process died on its own, otherwise null.</summary>
    public int? ExitCode
    {
        get { try { return (proc != null && proc.HasExited) ? proc.ExitCode : (int?)null; } catch { return null; } }
    }

    /// <summary>Tail of what the vision process printed - the real failure reason.</summary>
    public string LastOutput { get { lock (logGate) return log.ToString(); } }

    /// <summary>Set when we could not even start it (missing exe, and so on).</summary>
    public string LaunchError { get; private set; }

    /// <summary>True when nothing was launched because you are driving it manually in the Editor.</summary>
    public bool ManualInEditor { get; private set; }

    Process proc;
    readonly object logGate = new object();
    readonly StringBuilder log = new StringBuilder();

    // ------------------------------------------------------------------ paths
    // In a build dataPath is <app>_Data, so the app folder is its parent.
    // In the Editor it is <project>/Assets.
    string AppDir
    {
        get
        {
            return Application.isEditor
                ? Application.dataPath
                : Directory.GetParent(Application.dataPath).FullName;
        }
    }

    string PackagedExe { get { return Path.GetFullPath(Path.Combine(AppDir, visionExe)); } }

    /// <summary>Packaged exe if present, else the Editor's python + script.</summary>
    bool TryResolve(out string file, out string argPrefix)
    {
        string exe = PackagedExe;
        if (File.Exists(exe)) { file = exe; argPrefix = ""; return true; }

        string py = Path.GetFullPath(Path.Combine(AppDir, editorPython));
        string sc = Path.GetFullPath(Path.Combine(AppDir, editorScript));
        if (File.Exists(py) && File.Exists(sc))
        {
            file = py;
            argPrefix = "\"" + sc + "\" ";
            return true;
        }

        file = null; argPrefix = null;
        return false;
    }

    // ------------------------------------------------------------- camera list
    /// <summary>Has the camera query finished? Poll this from Update.</summary>
    public bool CameraListReady { get { return cameraListReady; } }
    /// <summary>Device names, in menu order. Valid once CameraListReady is true.</summary>
    public List<string> CameraList { get { return cameraList; } }
    /// <summary>Why the query found nothing, or null.</summary>
    public string CameraListError { get; private set; }

    volatile bool cameraListReady;
    List<string> cameraList = new List<string>();

    /// <summary>
    /// Ask the vision side which cameras exist, by real device name, using the
    /// --list-cameras fast path (it answers before MediaPipe is even loaded).
    ///
    /// Split in two on purpose: the paths come from Application.dataPath, which
    /// is main-thread-only, but starting the process and waiting for it takes
    /// around two seconds -- long enough to freeze the menu if done inline. So
    /// we resolve here and query on a pool thread, then the UI polls
    /// CameraListReady. Nothing in the worker touches the Unity API.
    /// </summary>
    public void BeginListCameras()
    {
        cameraListReady = false;
        CameraListError = null;
        cameraList = new List<string>();

        string file, prefix;
        if (!TryResolve(out file, out prefix))
        {
            CameraListError = "Vision program not found.\nExpected: " + PackagedExe;
            cameraListReady = true;
            return;
        }
        string dir = Path.GetDirectoryName(file);

        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            var names = new List<string>();
            string err = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = file,
                    Arguments = prefix + "--list-cameras",
                    WorkingDirectory = dir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (var p = Process.Start(psi))
                {
                    // Drain stderr ASYNCHRONOUSLY before blocking on stdout.
                    // Both pipes are redirected, and a redirected pipe nobody
                    // reads fills its buffer and blocks the child's write. The
                    // child would then never exit, never close stdout, and
                    // ReadToEnd below would block forever -- leaving the menu
                    // stuck on "looking for cameras" with the WaitForExit
                    // timeout never reached, because it sits after the read.
                    p.ErrorDataReceived += delegate { };
                    p.BeginErrorReadLine();

                    string stdout = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(15000);
                    names = ParseCameraNames(stdout);
                    if (names.Count == 0)
                        err = "No cameras reported.\nIs the webcam plugged in, or Iriun running?";
                }
            }
            catch (Exception e)
            {
                err = "Could not list cameras: " + e.Message;
            }
            cameraList = names;
            CameraListError = err;
            cameraListReady = true;     // written LAST: the UI reads it as the gate
        });
    }

    // Hand-parsed on purpose: the shape is fixed and tiny
    // ({"cameras":[{"n":1,"name":"Integrated Webcam"},...]}), and JsonUtility
    // would need extra [Serializable] types to read it.
    static List<string> ParseCameraNames(string json)
    {
        var found = new List<string>();
        if (string.IsNullOrEmpty(json)) return found;
        const string key = "\"name\"";
        int i = 0;
        while ((i = json.IndexOf(key, i, StringComparison.Ordinal)) >= 0)
        {
            i = json.IndexOf(':', i + key.Length);
            if (i < 0) break;
            int a = json.IndexOf('"', i + 1);
            if (a < 0) break;
            int b = json.IndexOf('"', a + 1);
            if (b < 0) break;
            found.Add(json.Substring(a + 1, b - a - 1));
            i = b + 1;
        }
        return found;
    }

    // ----------------------------------------------------------------- start
    /// <summary>
    /// Start the vision process on the given 1-based camera number. Returns
    /// false only if we could not launch at all. A camera that refuses to open
    /// shows up afterwards as the process exiting, which AppShell reports.
    /// </summary>
    public bool StartVision(int cameraNumber)
    {
        StopVision();
        LaunchError = null;
        ManualInEditor = false;
        lock (logGate) log.Length = 0;

        if (Application.isEditor && !launchInEditor)
        {
            ManualInEditor = true;
            Debug.Log("VisionLauncher: launchInEditor is off - run pose_sender.py yourself.");
            return true;            // the UI then simply waits for frames
        }

        string file, prefix;
        if (!TryResolve(out file, out prefix))
        {
            LaunchError = "Vision program not found. Expected:\n" + PackagedExe;
            Debug.LogError("VisionLauncher: " + LaunchError);
            return false;
        }

        var args = new StringBuilder();
        args.Append(prefix).Append(cameraNumber.ToString());
        if (!string.IsNullOrWhiteSpace(extraArgs)) args.Append(' ').Append(extraArgs.Trim());
        if (gpuMode) args.Append(" hmr");
        lock (logGate) engineLine = null;
        // Hand the child our PID so it exits with us even if we are force-killed
        // or crash. Without it an orphan keeps the webcam and the next launch
        // fails with "camera busy".
        args.Append(" --parent ").Append(Process.GetCurrentProcess().Id);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = args.ToString(),
                WorkingDirectory = Path.GetDirectoryName(file),
            };
            if (hideConsole)
            {
                // Redirecting lets the error screen show what actually went
                // wrong, and implies no console window.
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
            }
            else
            {
                psi.UseShellExecute = true;     // visible console, no capture
            }

            proc = new Process { StartInfo = psi };
            if (hideConsole)
            {
                proc.OutputDataReceived += OnChildLine;
                proc.ErrorDataReceived += OnChildLine;
            }
            proc.Start();
            if (hideConsole)
            {
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
            }
            Debug.Log("VisionLauncher: started " + Path.GetFileName(file) + " on camera " + cameraNumber);
            return true;
        }
        catch (Exception e)
        {
            LaunchError = e.Message;
            Debug.LogError("VisionLauncher: failed to start -> " + e.Message);
            proc = null;
            return false;
        }
    }

    void OnChildLine(object sender, DataReceivedEventArgs e)
    {
        if (e.Data == null) return;
        lock (logGate)
        {
            if (e.Data.StartsWith("GPU mode")) engineLine = e.Data;
            log.AppendLine(e.Data);
            // Keep only the tail: this feeds an error message, not a log file.
            if (log.Length > 4000) log.Remove(0, log.Length - 4000);
        }
    }

    // ------------------------------------------------------------------ stop
    public void StopVision()
    {
        if (proc == null) { ManualInEditor = false; return; }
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
            ManualInEditor = false;
        }
    }

    // Shut the child down on every exit path, so closing the app never leaves
    // an orphaned process holding the webcam.
    void OnApplicationQuit() { StopVision(); }
    void OnDestroy() { StopVision(); }
}
