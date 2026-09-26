using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;

/// <summary>
/// PoseStream - Unity side ("the puppet").
/// Listens for UDP pose packets from pose_sender.py and moves a target
/// Transform (a sphere, for our first test) to one landmark.
///
/// SETUP:
///   1. Put this file in Assets/ (e.g. Assets/Scripts/).
///   2. Create an empty GameObject, add this component.
///   3. Create a small Sphere, drag it into the "Target" field.
///   4. Press Play, then run pose_sender.py. Move your wrist -> sphere moves.
///
/// IMPORTANT: only ONE program can bind port 5005 at a time. Stop
/// udp_echo_test.py (Ctrl+C) before pressing Play, or Unity can't bind.
/// </summary>
public class PoseReceiver : MonoBehaviour
{
    [Header("Network")]
    public int port = 5005;

    [Header("Mapping")]
    public Transform target;          // the sphere to drive
    public int landmarkIndex = 16;    // 16 = right wrist (MediaPipe topology)
    public float scale = 3f;          // meters -> scene units; tune in Inspector
    public Vector3 offset = Vector3.zero;
    public float smoothing = 15f;     // higher = snappier, lower = smoother/laggier

    // JSON shapes -- MUST match the Python payload: {"t":..,"lm":[{x,y,z,v},..]}
    [Serializable] class Lm { public float x, y, z, v; }
    [Serializable] class Packet { public long t; public Lm[] lm; }

    // networking runs on its own thread so a blocking Receive() never freezes Unity
    UdpClient client;
    Thread thread;
    volatile bool running;
    readonly object gate = new object();
    Vector3[] latest;                 // newest landmarks, already in scene space
    bool hasData;

    void Start()
    {
        running = true;
        thread = new Thread(ReceiveLoop) { IsBackground = true };
        thread.Start();
        Debug.Log($"PoseReceiver listening on UDP {port}");
    }

    void ReceiveLoop()
    {
        try
        {
            client = new UdpClient(port);                 // bind & listen
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (running)
            {
                byte[] data = client.Receive(ref any);     // blocks for a packet
                string json = System.Text.Encoding.UTF8.GetString(data);

                Packet p = JsonUtility.FromJson<Packet>(json);
                if (p == null || p.lm == null) continue;

                var pts = new Vector3[p.lm.Length];
                for (int i = 0; i < p.lm.Length; i++)
                {
                    Lm l = p.lm[i];
                    // MediaPipe world coords: X right, Y DOWN, Z toward camera,
                    // in meters. Unity is Y-UP, so flip Y. Then scale to taste.
                    pts[i] = new Vector3(l.x, -l.y, l.z) * scale + offset;
                }
                // hand the newest frame to the main thread; overwrite = drop stale
                lock (gate) { latest = pts; hasData = true; }
            }
        }
        catch (Exception e)
        {
            if (running) Debug.LogWarning("PoseReceiver stopped: " + e.Message);
        }
    }

    void Update()
    {
        Vector3[] pts = null;
        lock (gate) { if (hasData) pts = latest; }
        if (pts == null || target == null) return;
        if (landmarkIndex < 0 || landmarkIndex >= pts.Length) return;

        // smooth toward the newest position so it doesn't look jumpy
        target.localPosition = Vector3.Lerp(
            target.localPosition, pts[landmarkIndex], Time.deltaTime * smoothing);
    }

    void OnDisable()        { Stop(); }
    void OnApplicationQuit() { Stop(); }

    void Stop()
    {
        running = false;
        try { client?.Close(); } catch { }   // unblocks Receive()
        try { thread?.Join(200); } catch { }
    }
}
