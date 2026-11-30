using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;

/// <summary>
/// Receives the annotated camera frames from the vision process and exposes
/// them as a Texture, so the app can show the camera view and the avatar side
/// by side in one window.
///
/// WHY THE FRAMES COME OVER A SOCKET
///   A webcam can only be opened by one process, so Unity cannot take its own
///   WebCamTexture while the vision process holds the camera. The frames are
///   handed over instead -- and because the vision process has already drawn
///   the skeleton, the subject-lock state and the hand overlays onto them, we
///   get the whole tracking visualisation for free.
///
/// WE CONNECT OUT, WE NEVER LISTEN
///   A leaked Unity socket on :5005 has already cost this project a long
///   debugging session, so nothing here binds a port. The reader thread simply
///   retries the outbound connect until the vision process is up, which also
///   makes start-up order irrelevant.
///
/// Wire format, repeated:  [4-byte big-endian length][JPEG bytes]
/// </summary>
public class CameraFeed : MonoBehaviour
{
    [Header("Source")]
    public string host = "127.0.0.1";
    public int port = 5007;
    [Tooltip("Seconds between reconnect attempts while the vision process is not up yet.")]
    [Range(0.1f, 5f)] public float retrySeconds = 1f;

    /// <summary>Newest frame, or null until the first one arrives.</summary>
    public Texture2D Texture { get; private set; }
    /// <summary>Is the vision process currently streaming to us?</summary>
    public bool Connected => connected;
    /// <summary>Frames actually arriving per second (the real end-to-end rate).</summary>
    public float Fps { get; private set; }
    public int FramesReceived { get; private set; }

    // ---- reader thread ----
    volatile bool running, connected;
    Thread thread;
    volatile TcpClient client;
    readonly object sendGate = new object();

    /// <summary>
    /// Send a one-line command to the vision process (for example "relock").
    /// It travels on the same connection the frames arrive on -- TCP is full
    /// duplex -- so no extra port is opened. Returns false when not connected.
    /// </summary>
    public bool SendCommand(string command)
    {
        var c = client;
        if (!connected || c == null)
        {
            Debug.LogWarning("CameraFeed.SendCommand: not connected (connected=" + connected + ", client=" + (c != null) + ")");
            return false;
        }
        try
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(command.Trim() + "\n");
            lock (sendGate) c.GetStream().Write(bytes, 0, bytes.Length);
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning("CameraFeed.SendCommand failed: " + e.GetType().Name + ": " + e.Message);
            return false;
        }
    }
    readonly object gate = new object();
    byte[] pending;                 // newest JPEG, waiting for the main thread

    int fpsFrames; float fpsClock;

    // Receiver lives on OnEnable, NOT Start: Unity does not re-run Start when a
    // component is re-enabled, so a Start-based thread would die on the first
    // disable and never come back.
    void OnEnable()
    {
        if (running) return;
        running = true;
        thread = new Thread(Loop) { IsBackground = true };
        thread.Start();
    }

    void OnDisable()        { Stop(); }
    void OnApplicationQuit() { Stop(); }

    void Stop()
    {
        running = false;
        try { client?.Close(); } catch { }      // unblocks a parked Read
        try { thread?.Join(250); } catch { }
        connected = false;
    }

    // -------------------------------------------------------------- reader
    void Loop()
    {
        var header = new byte[4];
        while (running)
        {
            try
            {
                client = new TcpClient { NoDelay = true };
                client.Connect(host, port);
                connected = true;
                var stream = client.GetStream();

                while (running)
                {
                    ReadExactly(stream, header, 4);
                    int len = (header[0] << 24) | (header[1] << 16)
                            | (header[2] << 8)  |  header[3];
                    // A silly length means we have lost framing; drop the
                    // connection rather than trying to allocate gigabytes.
                    if (len <= 0 || len > 8 * 1024 * 1024)
                        throw new IOException("bad frame length " + len);

                    var data = new byte[len];
                    ReadExactly(stream, data, len);
                    // Overwrite rather than queue: a late frame is worthless,
                    // and the preview must never add latency to the avatar.
                    lock (gate) pending = data;
                }
            }
            catch (Exception)
            {
                // Vision process not up yet, or it went away. Not worth logging
                // every second -- Connected already tells the UI what to show.
            }
            finally
            {
                connected = false;
                try { client?.Close(); } catch { }
                client = null;
            }

            if (running) Thread.Sleep(Mathf.Max(50, (int)(retrySeconds * 1000f)));
        }
    }

    static void ReadExactly(NetworkStream s, byte[] buf, int count)
    {
        int off = 0;
        while (off < count)
        {
            int n = s.Read(buf, off, count - off);
            if (n <= 0) throw new IOException("stream closed");
            off += n;
        }
    }

    // --------------------------------------------------------- main thread
    void Update()
    {
        byte[] data;
        lock (gate) { data = pending; pending = null; }

        if (data != null)
        {
            if (Texture == null)
            {
                Texture = new Texture2D(2, 2, TextureFormat.RGB24, false);
                Texture.wrapMode = TextureWrapMode.Clamp;
            }
            Texture.LoadImage(data);        // also resizes to the frame's size
            FramesReceived++;
            fpsFrames++;
        }

        fpsClock += Time.deltaTime;
        if (fpsClock >= 0.5f)
        {
            Fps = fpsFrames / fpsClock;
            fpsFrames = 0;
            fpsClock = 0f;
        }
    }

    void OnDestroy()
    {
        if (Texture != null) Destroy(Texture);
    }
}
