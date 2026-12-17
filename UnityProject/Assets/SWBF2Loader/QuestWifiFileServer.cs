using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace SWBF2VR.Loader
{
    /// <summary>
    /// Lightweight LAN-only HTTP upload server (pure TcpListener, zero external dependencies)
    /// that lets Meta Quest testers copy their legal SWBF2 (2005) _lvl_pc files wirelessly
    /// from any PC browser — no USB cable, SideQuest, or ADB required.
    /// </summary>
    public sealed class QuestWifiFileServer : MonoBehaviour
    {
        public bool IsRunning { get; private set; }
        public string ServerUrl { get; private set; } = string.Empty;
        public string StatusSummary { get; private set; } = "Idle";
        public int FilesUploaded { get; private set; }
        public long TotalBytesUploaded { get; private set; }
        public event Action OnLaunchRequested;

        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _stopRequested;
        private volatile bool _launchPending;
        private string _targetLvlRoot;
        private string _persistentRoot;

        private readonly object _statusLock = new object();
        private string _liveStatus = "Waiting for browser connection...";

        public bool StartServer(int preferredPort = 8080)
        {
            if (IsRunning) return true;

            _persistentRoot = Application.persistentDataPath;
            _targetLvlRoot = Path.Combine(_persistentRoot, "GameData", "data", "_lvl_pc");
            Directory.CreateDirectory(_targetLvlRoot);

            _stopRequested = false;
            _launchPending = false;
            FilesUploaded = 0;
            TotalBytesUploaded = 0;

            int boundPort = -1;
            for (int port = preferredPort; port <= preferredPort + 5; port++)
            {
                try
                {
                    _listener = new TcpListener(IPAddress.Any, port);
                    _listener.Start();
                    boundPort = port;
                    break;
                }
                catch
                {
                    _listener = null;
                }
            }

            if (_listener == null || boundPort < 0)
            {
                StatusSummary = "Could not open LAN port 8080 (check Wi-Fi).";
                Debug.LogError("[SWBF2VR] QuestWifiFileServer failed to bind TCP port.");
                return false;
            }

            string ip = GetLocalIpv4Address();
            ServerUrl = $"http://{ip}:{boundPort}";
            IsRunning = true;
            SetLiveStatus($"Open {ServerUrl} on your PC");

            _acceptThread = new Thread(AcceptLoop)
            {
                IsBackground = true,
                Name = "BF2XR_WifiServer"
            };
            _acceptThread.Start();

            Debug.Log($"[SWBF2VR] Wi-Fi File Transfer Server started at {ServerUrl} -> {_targetLvlRoot}");
            return true;
        }

        public void StopServer()
        {
            _stopRequested = true;
            IsRunning = false;
            try { _listener?.Stop(); } catch { }
            _listener = null;
        }

        private void Update()
        {
            lock (_statusLock)
            {
                StatusSummary = _liveStatus;
            }

            if (_launchPending)
            {
                _launchPending = false;
                StopServer();
                OnLaunchRequested?.Invoke();
            }
        }

        private void OnDestroy()
        {
            StopServer();
        }

        private void SetLiveStatus(string msg)
        {
            lock (_statusLock)
            {
                _liveStatus = msg;
            }
        }

        private void AcceptLoop()
        {
            while (!_stopRequested && _listener != null)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
                }
                catch (SocketException)
                {
                    if (_stopRequested) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!_stopRequested) Debug.LogWarning($"[SWBF2VR] Wi-Fi accept error: {ex.Message}");
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                client.ReceiveTimeout = 60000;
                client.SendTimeout = 30000;
                try
                {
                    NetworkStream stream = client.GetStream();
                    if (!ReadHttpHeaders(stream, out string method, out string rawTarget, out Dictionary<string, string> headers, out byte[] leftoverBody))
                    {
                        return;
                    }

                    string path = rawTarget;
                    string query = string.Empty;
                    int qIdx = rawTarget.IndexOf('?');
                    if (qIdx >= 0)
                    {
                        path = rawTarget.Substring(0, qIdx);
                        query = rawTarget.Substring(qIdx + 1);
                    }

                    if (method == "OPTIONS")
                    {
                        SendResponse(stream, "204 No Content", "text/plain", Array.Empty<byte>());
                        return;
                    }

                    if (method == "GET" && (path == "/" || path == "/index.html"))
                    {
                        byte[] html = Encoding.UTF8.GetBytes(BuildWebUploaderHtml());
                        SendResponse(stream, "200 OK", "text/html; charset=utf-8", html);
                        return;
                    }

                    if (method == "GET" && path == "/api/status")
                    {
                        string json = BuildStatusJson();
                        SendResponse(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                        return;
                    }

                    if (method == "PUT" && path == "/api/upload")
                    {
                        HandleFileUpload(stream, query, headers, leftoverBody);
                        return;
                    }

                    if (method == "POST" && path == "/api/launch")
                    {
                        WriteQuestLocalConfig();
                        SendResponse(stream, "200 OK", "application/json", Encoding.UTF8.GetBytes("{\"ok\":true}"));
                        _launchPending = true;
                        return;
                    }

                    SendResponse(stream, "404 Not Found", "text/plain", Encoding.UTF8.GetBytes("Not Found"));
                }
                catch (Exception ex)
                {
                    if (!_stopRequested)
                    {
                        Debug.LogWarning($"[SWBF2VR] Wi-Fi client error: {ex.Message}");
                    }
                }
            }
        }

        private void HandleFileUpload(NetworkStream stream, string query, Dictionary<string, string> headers, byte[] leftoverBody)
        {
            string relPath = GetQueryParam(query, "path");
            string safeRel = SanitizeRelativePath(relPath);
            if (string.IsNullOrEmpty(safeRel))
            {
                SendResponse(stream, "400 Bad Request", "application/json", Encoding.UTF8.GetBytes("{\"error\":\"Invalid file path or extension (only .lvl and .bnk allowed).\"}"));
                return;
            }

            if (!headers.TryGetValue("content-length", out string clStr) || !long.TryParse(clStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long contentLength) || contentLength < 0 || contentLength > 512L * 1024 * 1024)
            {
                SendResponse(stream, "411 Length Required", "application/json", Encoding.UTF8.GetBytes("{\"error\":\"Missing or invalid Content-Length.\"}"));
                return;
            }

            string finalPath = Path.GetFullPath(Path.Combine(_targetLvlRoot, safeRel.Replace('/', Path.DirectorySeparatorChar)));
            string rootFull = Path.GetFullPath(_targetLvlRoot);
            if (!finalPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            {
                SendResponse(stream, "403 Forbidden", "application/json", Encoding.UTF8.GetBytes("{\"error\":\"Path outside target directory.\"}"));
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(finalPath));
            string tempPath = finalPath + ".part";
            long written = 0;

            try
            {
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                {
                    if (leftoverBody != null && leftoverBody.Length > 0)
                    {
                        int take = (int)Math.Min(leftoverBody.Length, contentLength);
                        fs.Write(leftoverBody, 0, take);
                        written += take;
                    }

                    byte[] buf = new byte[65536];
                    int lastPct = -1;
                    while (written < contentLength && !_stopRequested)
                    {
                        int toRead = (int)Math.Min(buf.Length, contentLength - written);
                        int got = stream.Read(buf, 0, toRead);
                        if (got <= 0) break;
                        fs.Write(buf, 0, got);
                        written += got;

                        int pct = contentLength > 0 ? (int)((written * 100L) / contentLength) : 100;
                        if (pct != lastPct && (pct % 5 == 0 || pct == 100))
                        {
                            lastPct = pct;
                            SetLiveStatus($"Uploading: {safeRel} ({pct}%)\nTotal uploaded: {FilesUploaded} files ({TotalBytesUploaded / (1024f * 1024f):F0} MB)");
                        }
                    }
                }

                if (written != contentLength)
                {
                    TryDeleteFile(tempPath);
                    SendResponse(stream, "400 Bad Request", "application/json", Encoding.UTF8.GetBytes("{\"error\":\"Incomplete upload.\"}"));
                    return;
                }

                if (File.Exists(finalPath)) File.Delete(finalPath);
                File.Move(tempPath, finalPath);

                FilesUploaded++;
                TotalBytesUploaded += written;
                SetLiveStatus($"Uploaded {FilesUploaded} files ({TotalBytesUploaded / (1024f * 1024f):F0} MB)\nLast: {safeRel}");

                SendResponse(stream, "200 OK", "application/json", Encoding.UTF8.GetBytes($"{{\"ok\":true,\"bytes\":{written}}}"));
            }
            catch (Exception ex)
            {
                TryDeleteFile(tempPath);
                SendResponse(stream, "500 Internal Server Error", "application/json", Encoding.UTF8.GetBytes($"{{\"error\":\"{EscapeJson(ex.Message)}\"}}"));
            }
        }

        private void WriteQuestLocalConfig()
        {
            try
            {
                var cfg = new LocalConfig
                {
                    gameInstallPath = _persistentRoot,
                    defaultMapLvl = "tat/tat2.lvl",
                    loadCollisionMeshes = true,
                    enableVrRig = true
                };
                File.WriteAllText(Path.Combine(_persistentRoot, "local_config.json"), JsonUtility.ToJson(cfg, prettyPrint: true));
            }
            catch { }
        }

        private string BuildStatusJson()
        {
            var sb = new StringBuilder(2048);
            sb.Append("{\"files\":{");
            bool first = true;
            int mapCount = 0;

            if (Directory.Exists(_targetLvlRoot))
            {
                string[] ignored = { "COMMON", "Shell", "fpm", "load", "movies", "side", "sound", "Test" };
                var ignoredSet = new HashSet<string>(ignored, StringComparer.OrdinalIgnoreCase);

                foreach (string file in Directory.GetFiles(_targetLvlRoot, "*", SearchOption.AllDirectories))
                {
                    if (file.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
                    string rel = file.Substring(_targetLvlRoot.Length).TrimStart(Path.DirectorySeparatorChar, '/').Replace('\\', '/');
                    long len = new FileInfo(file).Length;
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append('"').Append(EscapeJson(rel.ToLowerInvariant())).Append("\":").Append(len);

                    int slash = rel.IndexOf('/');
                    if (slash > 0 && rel.EndsWith(".lvl", StringComparison.OrdinalIgnoreCase) && !rel.Contains("sky"))
                    {
                        string folder = rel.Substring(0, slash);
                        if (!ignoredSet.Contains(folder)) mapCount++;
                    }
                }
            }

            bool hasCore = File.Exists(Path.Combine(_targetLvlRoot, "common.lvl")) && File.Exists(Path.Combine(_targetLvlRoot, "core.lvl"));
            sb.Append("},\"ready\":").Append(hasCore && mapCount > 0 ? "true" : "false");
            sb.Append(",\"mapCount\":").Append(mapCount);
            sb.Append(",\"target\":\"").Append(EscapeJson(_targetLvlRoot)).Append("\"}");
            return sb.ToString();
        }

        private static bool ReadHttpHeaders(
            NetworkStream stream,
            out string method,
            out string target,
            out Dictionary<string, string> headers,
            out byte[] leftoverBody)
        {
            method = string.Empty;
            target = string.Empty;
            headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            leftoverBody = Array.Empty<byte>();

            using (var ms = new MemoryStream())
            {
                byte[] buf = new byte[4096];
                int headerEnd = -1;
                while (ms.Length < 32768)
                {
                    int r = stream.Read(buf, 0, buf.Length);
                    if (r <= 0) return false;
                    ms.Write(buf, 0, r);
                    headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
                    if (headerEnd >= 0) break;
                }
                if (headerEnd < 0) return false;

                byte[] raw = ms.GetBuffer();
                int totalLen = (int)ms.Length;
                string headerText = Encoding.ASCII.GetString(raw, 0, headerEnd);
                int bodyStart = headerEnd + 4;
                if (bodyStart < totalLen)
                {
                    leftoverBody = new byte[totalLen - bodyStart];
                    Buffer.BlockCopy(raw, bodyStart, leftoverBody, 0, leftoverBody.Length);
                }

                string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0) return false;

                string[] reqParts = lines[0].Split(' ');
                if (reqParts.Length < 2) return false;
                method = reqParts[0].ToUpperInvariant();
                target = reqParts[1];

                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    string k = lines[i].Substring(0, colon).Trim();
                    string v = lines[i].Substring(colon + 1).Trim();
                    headers[k] = v;
                }
                return true;
            }
        }

        private static int FindHeaderEnd(byte[] data, int len)
        {
            for (int i = 0; i <= len - 4; i++)
            {
                if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                    return i;
            }
            return -1;
        }

        private static void SendResponse(NetworkStream stream, string status, string contentType, byte[] body)
        {
            string head =
                $"HTTP/1.1 {status}\r\n" +
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Access-Control-Allow-Origin: *\r\n" +
                "Access-Control-Allow-Methods: GET, PUT, POST, OPTIONS\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            stream.Write(headBytes, 0, headBytes.Length);
            if (body.Length > 0) stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static string GetQueryParam(string query, string key)
        {
            if (string.IsNullOrEmpty(query)) return string.Empty;
            string[] parts = query.Split('&');
            foreach (string part in parts)
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (string.Equals(part.Substring(0, eq), key, StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
                }
            }
            return string.Empty;
        }

        private static string SanitizeRelativePath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return null;
            string p = rawPath.Replace('\\', '/').TrimStart('/');
            if (p.Contains("..") || p.Contains(":")) return null;
            if (!p.EndsWith(".lvl", StringComparison.OrdinalIgnoreCase) && !p.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase))
                return null;

            string[] segs = p.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length == 0 || segs.Length > 3) return null;
            foreach (string seg in segs)
            {
                if (seg == "." || seg == "..") return null;
            }
            return string.Join("/", segs);
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static string EscapeJson(string s)
        {
            return (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string GetLocalIpv4Address()
        {
            try
            {
                using (var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0))
                {
                    sock.Connect("8.8.8.8", 65530);
                    if (sock.LocalEndPoint is IPEndPoint ep && !IPAddress.IsLoopback(ep.Address))
                    {
                        return ep.Address.ToString();
                    }
                }
            }
            catch { }

            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                            return ua.Address.ToString();
                    }
                }
            }
            catch { }

            return "127.0.0.1";
        }

        private static string BuildWebUploaderHtml()
        {
            return @"<!DOCTYPE html>
<html lang='en'>
<head>
<meta charset='utf-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'>
<title>BF2XR - Wi-Fi Game File Setup</title>
<style>
  body { font-family: system-ui, -apple-system, Segoe UI, sans-serif; background: #0a101c; color: #e8f1ff; margin: 0; padding: 24px; }
  .card { max-width: 720px; margin: 0 auto; background: #121c30; border: 1px solid #263b5e; border-radius: 14px; padding: 24px; box-shadow: 0 12px 32px rgba(0,0,0,.45); }
  h1 { margin: 0 0 8px; color: #55d6ff; font-size: 24px; }
  p { color: #b7c9e6; line-height: 1.5; }
  .step { background: #0e1626; border: 1px solid #203454; border-radius: 10px; padding: 16px; margin: 16px 0; }
  .row { display: flex; gap: 10px; flex-wrap: wrap; align-items: center; margin-top: 10px; }
  button, .file-btn { background: #1c6ea4; color: #fff; border: 0; border-radius: 8px; padding: 11px 18px; font-size: 15px; font-weight: 600; cursor: pointer; display: inline-block; }
  button:hover, .file-btn:hover { background: #2686c5; }
  button:disabled { opacity: .45; cursor: not-allowed; }
  button.green { background: #1e8e52; }
  button.green:hover { background: #27ab64; }
  button.alt { background: #273752; }
  input[type=file] { display: none; }
  label.chk { display: inline-flex; align-items: center; gap: 6px; color: #cfe0ff; font-size: 14px; cursor: pointer; }
  .bar-bg { width: 100%; height: 18px; background: #09101d; border-radius: 9px; overflow: hidden; margin: 12px 0; border: 1px solid #24385a; }
  .bar-fill { height: 100%; width: 0%; background: linear-gradient(90deg, #27a8ff, #55f0ff); transition: width .12s; }
  .log { font-family: ui-monospace, Consolas, monospace; font-size: 12px; background: #080d17; border: 1px solid #1d2f4d; border-radius: 8px; padding: 10px; max-height: 180px; overflow-y: auto; white-space: pre-wrap; color: #9ec0e8; }
  .badge { display: inline-block; padding: 3px 9px; border-radius: 999px; font-size: 12px; font-weight: 600; background: #1b314f; color: #7cdfff; }
</style>
</head>
<body>
<div class='card'>
  <h1>BF2XR &mdash; Quest Wi-Fi Setup</h1>
  <p>Copy your legally owned <b>Star Wars: Battlefront II (Classic, 2005)</b> files wirelessly from your PC to your Meta Quest. No USB cable or SideQuest needed.</p>

  <div class='step'>
    <b>1. Select your PC's <code>_lvl_pc</code> (or <code>GameData</code>) folder</b>
    <p style='margin:6px 0;font-size:13px;'>Usually: <code>...\Star Wars Battlefront II Classic\GameData\data\_lvl_pc</code></p>
    <div class='row'>
      <label class='file-btn'>Choose Folder... <input id='folderInput' type='file' webkitdirectory directory multiple></label>
      <span id='questBadge' class='badge'>Checking Quest...</span>
    </div>
    <div class='row'>
      <label class='chk'><input type='radio' name='pack' value='starter' checked> Starter Pack (8 iconic maps + all 4 factions)</label>
      <label class='chk'><input type='radio' name='pack' value='all'> Full Pack (all 29 maps)</label>
      <label class='chk'><input id='incAudio' type='checkbox' checked> Include Authentic SFX &amp; Music</label>
    </div>
    <p id='selectionSummary' style='margin:10px 0 0;font-size:13px;color:#84d9ff;'></p>
  </div>

  <div class='step'>
    <b>2. Upload &amp; Launch</b>
    <div class='row'>
      <button id='uploadBtn' disabled>Upload Selected Files to Quest</button>
      <button id='launchBtn' class='green' disabled>Launch Game on Quest</button>
    </div>
    <div class='bar-bg'><div id='barFill' class='bar-fill'></div></div>
    <div id='progressText' style='font-size:13px;color:#cfe2ff;margin-bottom:8px;'>Waiting for folder selection...</div>
    <div id='logBox' class='log'>Ready.</div>
  </div>
</div>

<script>
const BASE_FILES = ['core.lvl','common.lvl','ingame.lvl','side/imp.lvl','side/rep.lvl','side/all.lvl','side/cis.lvl'];
const AUDIO_BASE = ['sound/common.bnk','sound/shell.lvl'];
const STARTER_MAPS = ['tat/tat2.lvl','kam/kam1.lvl','kas/kas2.lvl','cor/cor1.lvl','end/end1.lvl','hot/hot1.lvl','nab/nab2.lvl','dea/dea1.lvl'];
const IGNORED_DIRS = new Set(['common','shell','fpm','load','movies','side','sound','test']);

let questStatus = { files: {}, ready: false, mapCount: 0 };
let pickedMap = new Map(); // normalized rel path -> File
let queue = [];

const folderInput = document.getElementById('folderInput');
const uploadBtn = document.getElementById('uploadBtn');
const launchBtn = document.getElementById('launchBtn');
const barFill = document.getElementById('barFill');
const progressText = document.getElementById('progressText');
const selectionSummary = document.getElementById('selectionSummary');
const questBadge = document.getElementById('questBadge');
const logBox = document.getElementById('logBox');
const incAudio = document.getElementById('incAudio');

function log(msg) { logBox.textContent = msg + '\n' + logBox.textContent.slice(0, 4000); }

async function refreshStatus() {
  try {
    const r = await fetch('/api/status');
    questStatus = await r.json();
    const n = Object.keys(questStatus.files || {}).length;
    questBadge.textContent = questStatus.ready ? `Quest Ready (${questStatus.mapCount} maps, ${n} files)` : `Quest has ${n} files`;
    launchBtn.disabled = !questStatus.ready;
    rebuildQueue();
  } catch (e) { questBadge.textContent = 'Connection error'; }
}

function normalizeRelPath(webkitRel) {
  const norm = webkitRel.replace(/\\/g, '/');
  const lower = norm.toLowerCase();
  const idx = lower.indexOf('_lvl_pc/');
  if (idx >= 0) return norm.slice(idx + 8);
  // If user selected _lvl_pc directly, first segment is the folder name itself
  const firstSlash = norm.indexOf('/');
  return firstSlash >= 0 ? norm.slice(firstSlash + 1) : norm;
}

folderInput.addEventListener('change', () => {
  pickedMap.clear();
  for (const f of folderInput.files) {
    const rel = normalizeRelPath(f.webkitRelativePath || f.name);
    const low = rel.toLowerCase();
    if (!low.endsWith('.lvl') && !low.endsWith('.bnk')) continue;
    pickedMap.set(low, { rel, file: f });
  }
  log(`Scanned ${pickedMap.size} SWBF2 .lvl/.bnk files in chosen folder.`);
  rebuildQueue();
});

document.querySelectorAll('input[name=pack], #incAudio').forEach(el => el.addEventListener('change', rebuildQueue));

function rebuildQueue() {
  queue = [];
  if (pickedMap.size === 0) { uploadBtn.disabled = true; return; }
  const mode = document.querySelector('input[name=pack]:checked').value;
  const wantAudio = incAudio.checked;
  const wanted = new Set(BASE_FILES);
  if (wantAudio) AUDIO_BASE.forEach(x => wanted.add(x));

  const maps = [];
  if (mode === 'starter') {
    STARTER_MAPS.forEach(m => { if (pickedMap.has(m)) maps.push(m); });
  } else {
    for (const [low] of pickedMap) {
      const s = low.indexOf('/');
      if (s > 0 && low.endsWith('.lvl') && !low.includes('sky')) {
        const dir = low.slice(0, s);
        if (!IGNORED_DIRS.has(dir)) maps.push(low);
      }
    }
  }
  maps.forEach(m => {
    wanted.add(m);
    if (wantAudio) {
      const planet = m.slice(0, m.indexOf('/'));
      const ps = `sound/${planet}.lvl`;
      if (pickedMap.has(ps)) wanted.add(ps);
    }
  });

  let totalBytes = 0, skipped = 0;
  for (const low of wanted) {
    const item = pickedMap.get(low);
    if (!item) continue;
    if (questStatus.files && questStatus.files[low] === item.file.size) { skipped++; continue; }
    queue.push(item);
    totalBytes += item.file.size;
  }

  const mb = (totalBytes / 1048576).toFixed(1);
  selectionSummary.textContent = queue.length > 0
    ? `Ready to upload ${queue.length} files (${mb} MB) — ${skipped} already on Quest.`
    : `All ${skipped} selected files are already up-to-date on your Quest!`;
  uploadBtn.disabled = queue.length === 0;
}

uploadBtn.addEventListener('click', async () => {
  uploadBtn.disabled = true;
  folderInput.disabled = true;
  let totalBytes = queue.reduce((a, b) => a + b.file.size, 0);
  let sentBytes = 0;

  for (let i = 0; i < queue.length; i++) {
    const item = queue[i];
    progressText.textContent = `[${i + 1}/${queue.length}] Uploading ${item.rel} (${(item.file.size / 1048576).toFixed(1)} MB)...`;
    try {
      const res = await fetch('/api/upload?path=' + encodeURIComponent(item.rel), {
        method: 'PUT',
        body: item.file
      });
      if (!res.ok) throw new Error('HTTP ' + res.status);
      sentBytes += item.file.size;
      const pct = Math.min(100, Math.round((sentBytes / Math.max(1, totalBytes)) * 100));
      barFill.style.width = pct + '%';
      log(`OK: ${item.rel}`);
    } catch (err) {
      log(`ERROR ${item.rel}: ${err.message}`);
      progressText.textContent = `Upload failed on ${item.rel}. Keep Quest awake and try again.`;
      uploadBtn.disabled = false;
      folderInput.disabled = false;
      return;
    }
  }

  progressText.textContent = 'Upload complete! Click Launch Game on Quest.';
  folderInput.disabled = false;
  await refreshStatus();
});

launchBtn.addEventListener('click', async () => {
  launchBtn.disabled = true;
  try {
    await fetch('/api/launch', { method: 'POST' });
    progressText.textContent = 'Launching BF2XR on your Meta Quest! Put on your headset.';
    log('Launch signal sent to Quest.');
  } catch (e) {
    progressText.textContent = 'Sent launch signal (server stopped). Put on your Quest!';
  }
});

refreshStatus();
</script>
</body>
</html>";
        }
    }
}
