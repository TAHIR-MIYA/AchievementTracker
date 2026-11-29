using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AchievementTracker
{
    /// <summary>
    /// Tiny localhost web server. OBS (or any recorder with a browser source) loads
    /// http://localhost:PORT/ and every unlock is pushed to it via Server-Sent Events.
    /// Because OBS renders the page itself, the popup always ends up in the recording,
    /// whatever capture mode the game uses.
    /// </summary>
    public static class OverlayServer
    {
        private static HttpListener? listener;
        private static CancellationTokenSource? cts;
        private static readonly List<HttpListenerResponse> clients = new List<HttpListenerResponse>();
        private static readonly object gate = new object();

        public static string? LastError { get; private set; }

        public static bool IsRunning
        {
            get { var l = listener; return l != null && l.IsListening; }
        }

        public static string Url(int port) => $"http://localhost:{port}/";

        public static void Start(int port)
        {
            Stop();
            LastError = null;
            try
            {
                var l = new HttpListener();
                l.Prefixes.Add(Url(port));   // localhost only: nothing outside this PC can connect
                l.Start();
                listener = l;
                cts = new CancellationTokenSource();
                CancellationToken token = cts.Token;
                AppLog.WriteInfo("obs-overlay-started");
                Task.Run(() => AcceptLoop(l, token));
                Task.Run(() => KeepAliveLoop(token));
            }
            catch (Exception ex)
            {
                listener = null;
                LastError = ex.Message;
                AppLog.WriteError("obs-overlay-start-failed", ex);
            }
        }

        public static void Stop()
        {
            try { cts?.Cancel(); } catch { }
            lock (gate)
            {
                foreach (var c in clients) { try { c.Abort(); } catch { } }
                clients.Clear();
            }
            try { listener?.Close(); } catch { }
            listener = null;
            cts = null;
        }

        public static void Broadcast(PopupData data)
        {
            if (!IsRunning) return;
            AppSettings settings = AppSettings.Current;

            // A milestone shows the game's cover, which the page loads from /cover/<App ID>
            string icon = !string.IsNullOrEmpty(data.CoverAppId) && data.CoverAppId.All(char.IsDigit) ? "/cover/" + data.CoverAppId : data.Icon;
            string json = JsonSerializer.Serialize(new
            {
                name = data.Name,
                icon,
                percent = data.Percent,
                pos = data.Position ?? settings.PopupPosition,
                seconds = data.DurationSeconds ?? settings.PopupSeconds,
                volume = data.SoundVolume,
                style = data.Style ?? settings.PopupStyle,
                header = data.Header,
                right = data.RightText,
                hi = data.Highlight
            });
            Send("data: " + json + "\n\n");
        }

        private static void Send(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            lock (gate)
            {
                for (int i = clients.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        clients[i].OutputStream.Write(bytes, 0, bytes.Length);
                        clients[i].OutputStream.Flush();
                    }
                    catch
                    {
                        try { clients[i].Abort(); } catch { }
                        clients.RemoveAt(i);
                    }
                }
            }
        }

        private static async Task KeepAliveLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(15000, token); } catch { break; }
                Send(": ping\n\n");
            }
        }

        private static async Task AcceptLoop(HttpListener l, CancellationToken token)
        {
            while (!token.IsCancellationRequested && l.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await l.GetContextAsync(); }
                catch { break; }
                _ = Task.Run(() => Handle(ctx));
            }
        }

        private static void Handle(HttpListenerContext ctx)
        {
            try
            {
                string path = ctx.Request.Url?.AbsolutePath ?? "/";
                HttpListenerResponse res = ctx.Response;

                if (path == "/events")
                {
                    res.ContentType = "text/event-stream";
                    res.AddHeader("Cache-Control", "no-cache");
                    res.SendChunked = true;
                    byte[] hello = Encoding.UTF8.GetBytes(": connected\n\n");
                    res.OutputStream.Write(hello, 0, hello.Length);
                    res.OutputStream.Flush();
                    lock (gate) { clients.Add(res); }
                    return;   // stay open; Broadcast() writes to it
                }

                if (path == "/unlock.mp3")
                {
                    string? file = FindAsset("unlock.mp3");
                    if (file == null) { res.StatusCode = 404; res.Close(); return; }
                    byte[] audio = File.ReadAllBytes(file);
                    res.ContentType = "audio/mpeg";
                    res.ContentLength64 = audio.Length;
                    res.OutputStream.Write(audio, 0, audio.Length);
                    res.Close();
                    return;
                }

                if (path.StartsWith("/cover/", StringComparison.Ordinal))
                {
                    string id = path.Substring("/cover/".Length);
                    string? coverFile = id.Length > 0 && id.All(char.IsDigit) ? SteamStore.CachedCoverPath(id) : null;
                    if (coverFile == null) { res.StatusCode = 404; res.Close(); return; }
                    byte[] coverBytes = File.ReadAllBytes(coverFile);
                    res.ContentType = "image/jpeg";
                    res.ContentLength64 = coverBytes.Length;
                    res.OutputStream.Write(coverBytes, 0, coverBytes.Length);
                    res.Close();
                    return;
                }

                if (path == "/icon.ico")
                {
                    byte[] iconBytes;
                    using (System.Drawing.Icon? appIcon = AppPaths.LoadIcon())
                    using (MemoryStream iconStream = new MemoryStream())
                    {
                        if (appIcon == null) { res.StatusCode = 404; res.Close(); return; }
                        appIcon.Save(iconStream);
                        iconBytes = iconStream.ToArray();
                    }
                    res.ContentType = "image/x-icon";
                    res.ContentLength64 = iconBytes.Length;
                    res.OutputStream.Write(iconBytes, 0, iconBytes.Length);
                    res.Close();
                    return;
                }

                if (path == "/")
                {
                    byte[] page = Encoding.UTF8.GetBytes(OverlayHtml);
                    res.ContentType = "text/html; charset=utf-8";
                    res.AddHeader("Cache-Control", "no-cache");
                    res.ContentLength64 = page.Length;
                    res.OutputStream.Write(page, 0, page.Length);
                    res.Close();
                    return;
                }

                res.StatusCode = 404;
                res.Close();
            }
            catch
            {
                try { ctx.Response.Abort(); } catch { }
            }
        }

        private static string? FindAsset(string fileName) => AppPaths.FindAsset(fileName);

        // URL options (all optional, the app's settings are used otherwise):
        //   ?pos=top-right | top-left | bottom-right | bottom-left    &seconds=5    &sound=1    &volume=0.0-1.0
        private const string OverlayHtml = """
<!doctype html>
<html>
<head>
<meta charset="utf-8">
<title>Achievement Overlay</title>
<style>
  html, body { margin: 0; background: transparent; overflow: hidden;
               font-family: 'Segoe UI Variable Text', 'Segoe UI', sans-serif; }
  #stage { position: fixed; }
  .card {
    position: relative; overflow: hidden;
    display: flex; align-items: center; gap: 16px;
    box-sizing: border-box; width: 420px; height: 84px; padding: 16px;
    background: var(--card-background, linear-gradient(180deg, #232A37, #1A1F29)); color: var(--card-text, #E8EBF1);
    border: 2px solid var(--card-border, #2F3849); border-radius: 14px;
    box-shadow: 0 8px 28px rgba(0,0,0,.5);
    transition: transform .45s cubic-bezier(.2,.9,.3,1);
  }
  .card.ultra { border-color: #F2B544; box-shadow: 0 8px 28px rgba(0,0,0,.5), 0 0 22px rgba(242,181,68,.35); }
  .card img { width: 52px; height: 52px; border-radius: 10px; object-fit: cover; background: #2A3242; flex: none; }
  .text { flex: 1; min-width: 0; }
  .top { display: flex; justify-content: space-between; align-items: baseline; gap: 12px; }
  .small { font-size: 12px; font-weight: 600; color: var(--card-accent, #F2B544); white-space: nowrap; }
  .rare { font-size: 12px; font-weight: 600; color: #8E97AB; white-space: nowrap; }
  .rare.hi { color: #F2B544; }
  .name { font-size: 17px; font-weight: 600; margin-top: 2px;
          white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .bar { position: absolute; left: 18px; right: 18px; bottom: 7px; height: 3px; border-radius: 2px;
         background: var(--card-accent, #F2B544); transform-origin: left center;
         animation: drain 5s linear .45s forwards; }
  @keyframes drain { from { transform: scaleX(1); } to { transform: scaleX(0); } }
</style>
</head>
<body>
<div id="stage"></div>
<script>
  const q = new URLSearchParams(location.search);
  const urlPos = q.get('pos');
  const urlSeconds = parseFloat(q.get('seconds'));
  const withSound = q.get('sound') === '1';
  const volume = Math.min(1, Math.max(0, parseFloat(q.get('volume') || '0.5')));
  const stage = document.getElementById('stage');
  const palettes = {
    classic: { background: 'linear-gradient(180deg, #232A37, #1A1F29)', border: '#2F3849', accent: '#F2B544', text: '#E8EBF1' },
    steam: { background: 'linear-gradient(180deg, #1B2838, #171D26)', border: '#31506B', accent: '#66C0F4', text: '#F3F4F7' },
    playstation: { background: 'linear-gradient(180deg, #1D2634, #151A23)', border: '#3D6288', accent: '#55A8FF', text: '#F3F6FB' },
    xbox: { background: 'linear-gradient(180deg, #1A2B1D, #101A12)', border: '#3D6845', accent: '#80C342', text: '#F2F7F1' },
    minimal: { background: 'linear-gradient(180deg, #111318, #111318)', border: '#40434A', accent: '#E8EBF1', text: '#E8EBF1' }
  };

  function place(pos) {
    stage.style.left = stage.style.right = stage.style.top = stage.style.bottom = '';
    stage.style[pos.indexOf('left') >= 0 ? 'left' : 'right'] = '40px';
    stage.style[pos.indexOf('bottom') >= 0 ? 'bottom' : 'top'] = '40px';
  }

  function tier(p) { return p < 5 ? 'Ultra rare' : p < 20 ? 'Rare' : p < 50 ? 'Uncommon' : 'Common'; }
  function fmt(p) { return (p < 10 ? p.toFixed(1) : String(Math.round(p))) + '%'; }

  const queue = [];
  let busy = false;

  function enqueue(a) { queue.push(a); if (!busy) next(); }

  function next() {
    const a = queue.shift();
    if (!a) { busy = false; return; }
    busy = true;

    const pos = urlPos || a.pos || 'top-right';
    const seconds = urlSeconds > 0 ? urlSeconds : (a.seconds > 0 ? a.seconds : 5);
    const hidden = pos.indexOf('bottom') >= 0 ? 'translateY(160%)' : 'translateY(-160%)';
    place(pos);

    const card = document.createElement('div');
    const palette = palettes[a.style] || palettes.classic;
    const ultraRare = typeof a.percent === 'number' && a.percent < 5 && !a.right;
    card.className = 'card' + (ultraRare ? ' ultra' : '');
    card.style.setProperty('--card-background', palette.background);
    card.style.setProperty('--card-border', ultraRare ? '#F2B544' : palette.border);
    card.style.setProperty('--card-accent', palette.accent);
    card.style.setProperty('--card-text', palette.text);
    card.style.transform = hidden;

    const img = document.createElement('img');
    const okIcon = typeof a.icon === 'string' && (/^https?:\/\//i.test(a.icon) || a.icon.indexOf('/cover/') === 0);
    img.src = okIcon ? a.icon : '/icon.ico';
    img.onerror = function () { img.style.visibility = 'hidden'; };

    const text = document.createElement('div');
    text.className = 'text';

    const top = document.createElement('div');
    top.className = 'top';
    const small = document.createElement('span');
    small.className = 'small';
    small.textContent = a.header || 'Achievement unlocked';
    top.appendChild(small);
    if (typeof a.right === 'string' && a.right) {
      const extra = document.createElement('span');
      extra.className = 'rare' + (a.hi ? ' hi' : '');
      extra.textContent = a.right;
      top.appendChild(extra);
    } else if (typeof a.percent === 'number') {
      const rare = document.createElement('span');
      rare.className = 'rare' + (a.percent < 20 ? ' hi' : '');
      rare.textContent = tier(a.percent) + ' ' + fmt(a.percent);
      top.appendChild(rare);
    }

    const name = document.createElement('div');
    name.className = 'name';
    name.textContent = String(a.name || '');
    text.appendChild(top);
    text.appendChild(name);

    const bar = document.createElement('div');
    bar.className = 'bar';
    bar.style.animationDuration = seconds + 's';

    card.appendChild(img);
    card.appendChild(text);
    card.appendChild(bar);
    stage.appendChild(card);

    card.getBoundingClientRect();           // force layout so the transition runs
    card.style.transform = 'translateY(0)';
    if (withSound) {
      try {
        const eventVolume = typeof a.volume === 'number' ? Math.min(1, Math.max(0, a.volume / 100)) : volume;
        const au = new Audio('/unlock.mp3');
        au.volume = eventVolume;
        au.play().catch(function () {});
      } catch (e) {}
    }

    setTimeout(function () { card.style.transform = hidden; }, seconds * 1000 + 450);
    setTimeout(function () { card.remove(); next(); }, seconds * 1000 + 1000);
  }

  const es = new EventSource('/events');      // reconnects automatically
  es.onmessage = function (ev) { try { enqueue(JSON.parse(ev.data)); } catch (e) {} };
</script>
</body>
</html>
""";
    }
}
