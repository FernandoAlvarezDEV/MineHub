// Mini Spotify estilo reloj para KnobMixer
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace KnobMixer
{
    // ---------------- API de Spotify (OAuth PKCE, sin secreto) ----------------
    static class SpotifyApi
    {
        public const string Redirect = "http://127.0.0.1:8888/callback";
        const string Scopes = "playlist-read-private playlist-read-collaborative user-read-playback-state user-modify-playback-state user-read-currently-playing user-library-read user-library-modify";
        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KnobMixer");
        static string ClientFile { get { return Path.Combine(Dir, "spotify_client.txt"); } }
        static string RefreshFile { get { return Path.Combine(Dir, "spotify_refresh.txt"); } }

        static string clientId, refresh, access;
        static DateTime expires = DateTime.MinValue;
        static readonly object gate = new object();
        public static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        static SpotifyApi()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            try { Directory.CreateDirectory(Dir); } catch { }
            try { clientId = File.ReadAllText(ClientFile).Trim(); } catch { }
            try { refresh = File.ReadAllText(RefreshFile).Trim(); } catch { }
            if (clientId == "") clientId = null;
            if (refresh == "") refresh = null;
        }

        public static bool Connected { get { return clientId != null && refresh != null; } }
        public static string SavedClientId { get { return clientId; } }

        static string B64Url(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

        // Abre el navegador, espera el callback y guarda el refresh token
        public static string Login(string cid)
        {
            var rnd = new byte[48]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(rnd);
            string verifier = B64Url(rnd);
            string challenge; using (var sha = SHA256.Create()) challenge = B64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            string state = Guid.NewGuid().ToString("N");

            var listener = new TcpListener(IPAddress.Loopback, 8888);
            try { listener.Start(); } catch { return "El puerto 8888 está ocupado"; }
            string url = "https://accounts.spotify.com/authorize?response_type=code&client_id=" + Uri.EscapeDataString(cid) +
                         "&scope=" + Uri.EscapeDataString(Scopes) + "&redirect_uri=" + Uri.EscapeDataString(Redirect) +
                         "&code_challenge_method=S256&code_challenge=" + challenge + "&state=" + state;
            Process.Start(url);

            string code = null, error = null;
            var deadline = DateTime.Now.AddMinutes(4);
            try
            {
                while (code == null && error == null && DateTime.Now < deadline)
                {
                    if (!listener.Pending()) { System.Threading.Thread.Sleep(100); continue; }
                    using (var client = listener.AcceptTcpClient())
                    using (var ns = client.GetStream())
                    {
                        var reader = new StreamReader(ns);
                        string line = reader.ReadLine() ?? "";
                        var parts = line.Split(' ');
                        if (parts.Length < 2 || !parts[1].StartsWith("/callback")) { Respond(ns, "404"); continue; }
                        var q = ParseQuery(parts[1]);
                        string st; q.TryGetValue("state", out st);
                        if (st != state) { Respond(ns, "Estado inválido"); continue; }
                        q.TryGetValue("code", out code);
                        if (code == null) { q.TryGetValue("error", out error); if (error == null) error = "cancelado"; }
                        Respond(ns, code != null ? "✅ Spotify conectado. Ya puedes cerrar esta pestaña." : "❌ No se conectó: " + error);
                    }
                }
            }
            finally { listener.Stop(); }
            if (code == null) return error ?? "Tiempo agotado";

            try
            {
                var tok = TokenRequest(new Dictionary<string, string> {
                    {"grant_type","authorization_code"}, {"code",code}, {"redirect_uri",Redirect},
                    {"client_id",cid}, {"code_verifier",verifier} });
                clientId = cid;
                File.WriteAllText(ClientFile, cid);
                Apply(tok);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        static void Respond(Stream ns, string msg)
        {
            var body = Encoding.UTF8.GetBytes("<html><meta charset=utf-8><body style='font-family:Segoe UI;background:#111;color:#fff;display:grid;place-items:center;height:100vh;font-size:22px'>" + WebUtilityEncode(msg) + "</body></html>");
            var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
            ns.Write(head, 0, head.Length); ns.Write(body, 0, body.Length); ns.Flush();
        }
        static string WebUtilityEncode(string s) { return WebUtility.HtmlEncode(s); }

        static Dictionary<string, string> ParseQuery(string path)
        {
            var d = new Dictionary<string, string>();
            int i = path.IndexOf('?'); if (i < 0) return d;
            foreach (var kv in path.Substring(i + 1).Split('&'))
            {
                var p = kv.Split(new[] { '=' }, 2);
                d[Uri.UnescapeDataString(p[0])] = p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "";
            }
            return d;
        }

        static Dictionary<string, object> TokenRequest(Dictionary<string, string> form)
        {
            using (var wc = new WebClient())
            {
                var nv = new System.Collections.Specialized.NameValueCollection();
                foreach (var kv in form) nv[kv.Key] = kv.Value;
                var bytes = wc.UploadValues("https://accounts.spotify.com/api/token", nv);
                return (Dictionary<string, object>)Json.DeserializeObject(Encoding.UTF8.GetString(bytes));
            }
        }

        static void Apply(Dictionary<string, object> tok)
        {
            access = (string)tok["access_token"];
            expires = DateTime.Now.AddSeconds(Convert.ToInt32(tok["expires_in"]) - 60);
            object rt;
            if (tok.TryGetValue("refresh_token", out rt) && rt != null)
            {
                refresh = (string)rt;
                try { File.WriteAllText(RefreshFile, refresh); } catch { }
            }
        }

        static bool EnsureToken()
        {
            lock (gate)
            {
                if (!Connected) return false;
                if (access != null && DateTime.Now < expires) return true;
                try
                {
                    Apply(TokenRequest(new Dictionary<string, string> {
                        {"grant_type","refresh_token"}, {"refresh_token",refresh}, {"client_id",clientId} }));
                    return true;
                }
                catch (WebException ex)
                {
                    var r = ex.Response as HttpWebResponse;
                    if (r != null && r.StatusCode == HttpStatusCode.BadRequest) // token revocado
                    {
                        // token rechazado: se conserva y se reintenta luego
                    }
                    return false;
                }
                catch { return false; }
            }
        }

        // Devuelve (codigo HTTP, cuerpo)
        public static int Call(string method, string path, string body, out string response)
        {
            response = null;
            if (!EnsureToken()) return 401;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("https://api.spotify.com/v1" + path);
                req.Method = method;
                req.Headers["Authorization"] = "Bearer " + access;
                req.Timeout = 8000;
                if (body != null || method == "PUT" || method == "POST")
                {
                    var b = Encoding.UTF8.GetBytes(body ?? "");
                    req.ContentType = "application/json";
                    req.ContentLength = b.Length;
                    using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
                }
                using (var res = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(res.GetResponseStream()))
                {
                    response = sr.ReadToEnd();
                    return (int)res.StatusCode;
                }
            }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                if (r == null) return 0;
                try { using (var sr = new StreamReader(r.GetResponseStream())) response = sr.ReadToEnd(); } catch { }
                return (int)r.StatusCode;
            }
            catch { return 0; }
        }

        public static Dictionary<string, object> GetJson(string path)
        {
            string body;
            int code = Call("GET", path, null, out body);
            if (code != 200 || string.IsNullOrEmpty(body)) return null;
            try { return Json.DeserializeObject(body) as Dictionary<string, object>; } catch { return null; }
        }
    }

    static class J
    {
        public static object Get(object o, params object[] path)
        {
            foreach (var p in path)
            {
                if (o == null) return null;
                if (p is string) { var d = o as Dictionary<string, object>; object v; if (d == null || !d.TryGetValue((string)p, out v)) return null; o = v; }
                else { var a = o as object[]; int i = (int)p; if (a == null || i >= a.Length) return null; o = a[i]; }
            }
            return o;
        }
        public static string Str(object o, params object[] path) { return Get(o, path) as string; }
    }

    class Playlist { public string Name, Uri, Image, Owner; public int Tracks; }
    class NowPlaying { public string Title, Artist, Image; public bool Playing; public double Progress; }

    // Controles de reproduccion via Windows (funcionan sin Premium)
    static class SpotMedia
    {
        static void Wait(Windows.Foundation.IAsyncInfo op)
        {
            for (int i = 0; i < 200 && op.Status == Windows.Foundation.AsyncStatus.Started; i++)
                System.Threading.Thread.Sleep(10);
        }
        // 0 = play/pause, 1 = siguiente, 2 = anterior
        public static NowPlaying Info()
        {
            try
            {
                var op = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                Wait(op);
                foreach (var s in op.GetResults().GetSessions())
                {
                    if (!(s.SourceAppUserModelId ?? "").ToLowerInvariant().Contains("spotify")) continue;
                    var p = s.TryGetMediaPropertiesAsync(); Wait(p);
                    var props = p.GetResults();
                    var pb = s.GetPlaybackInfo();
                    var tl = s.GetTimelineProperties();
                    double dur = tl.EndTime.TotalMilliseconds;
                    string key = "local:" + props.Title + "|" + props.Artist;
                    if (!LocalCovers.ContainsKey(key)) LocalCovers[key] = ReadThumb(props.Thumbnail);
                    return new NowPlaying
                    {
                        Title = props.Title, Artist = props.Artist, Image = LocalCovers[key] != null ? key : null,
                        Playing = pb.PlaybackStatus == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                        Progress = dur > 0 ? tl.Position.TotalMilliseconds / dur : 0
                    };
                }
            }
            catch { }
            return null;
        }

        // Portada que Spotify le pasa a Windows (no depende de la Web API)
        public static readonly Dictionary<string, System.Windows.Media.ImageSource> LocalCovers = new Dictionary<string, System.Windows.Media.ImageSource>();
        static System.Windows.Media.ImageSource ReadThumb(Windows.Storage.Streams.IRandomAccessStreamReference r)
        {
            if (r == null) return null;
            try
            {
                var op = r.OpenReadAsync(); Wait(op);
                using (var st = op.GetResults())
                {
                    uint size = (uint)st.Size;
                    if (size == 0) return null;
                    var reader = new Windows.Storage.Streams.DataReader(st.GetInputStreamAt(0));
                    var load = reader.LoadAsync(size); Wait(load);
                    var bytes = new byte[load.GetResults()];
                    reader.ReadBytes(bytes);
                    var bi = new System.Windows.Media.Imaging.BitmapImage();
                    bi.BeginInit(); bi.StreamSource = new MemoryStream(bytes); bi.DecodePixelWidth = 128;
                    bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bi.EndInit(); bi.Freeze();
                    return bi;
                }
            }
            catch { return null; }
        }

        public static bool Do(int action)
        {
            try
            {
                var op = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                Wait(op);
                foreach (var s in op.GetResults().GetSessions())
                {
                    if ((s.SourceAppUserModelId ?? "").ToLowerInvariant().Contains("spotify"))
                    {
                        Windows.Foundation.IAsyncInfo t = action == 0 ? (Windows.Foundation.IAsyncInfo)s.TryTogglePlayPauseAsync()
                            : action == 1 ? (Windows.Foundation.IAsyncInfo)s.TrySkipNextAsync() : s.TrySkipPreviousAsync();
                        Wait(t);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }
    }

    // ---------------- Ventanita estilo reloj ----------------
    class SpotifyWindow : Window
    {
        public const double SW = 240;
        Border root, coverBox, focusRing, progressFill;
        ImageBrush coverBrush = new ImageBrush { Stretch = Stretch.UniformToFill };
        TextBlock title, artist, status;
        List<Border> buttons = new List<Border>();
        List<TextBlock> icons = new List<TextBlock>();
        List<Action> actions = new List<Action>();
        int sel = 1;
        bool open, focused;
        NowPlaying np;
        string trackId, coverUrl;
        bool shuffle, liked;
        string repeat = "off";
        DispatcherTimer poll;
        TranslateTransform slide = new TranslateTransform();
        ScaleTransform scale = new ScaleTransform(1, 1);
        public Action Poke = () => { };
        public Action ConnectRequested = () => { };
        const int B_PREV = 0, B_PLAY = 1, B_NEXT = 2, B_SHUF = 3, B_LIKE = 4, B_REP = 5;

        public SpotifyWindow()
        {
            Title = "KnobMixer Spotify";
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
            ShowInTaskbar = false; ShowActivated = false; Topmost = true;
            Width = SW; SizeToContent = SizeToContent.Height;
            Background = Brushes.Transparent;

            // --- portada + titulo ---
            coverBox = new Border
            {
                Width = 56, Height = 56, CornerRadius = new CornerRadius(14), Background = coverBrush, Margin = new Thickness(0, 0, 12, 0),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.45 }
            };
            var coverGrid = new Grid();
            coverGrid.Children.Add(new Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)), Margin = new Thickness(0, 0, 12, 0) });
            coverGrid.Children.Add(coverBox);
            title = new TextBlock { Text = "Spotify", Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            artist = new TextBlock { Foreground = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            var tStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            tStack.Children.Add(title); tStack.Children.Add(artist);
            var head = new DockPanel { Margin = new Thickness(16, 20, 16, 0) };
            DockPanel.SetDock(coverGrid, Dock.Left);
            head.Children.Add(coverGrid); head.Children.Add(tStack);

            // --- progreso ---
            progressFill = new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            var progress = new Grid { Height = 4, Margin = new Thickness(18, 14, 18, 0) };
            progress.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)) });
            progress.Children.Add(progressFill);

            // --- controles: fila principal y fila secundaria ---
            var row1 = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
            var row2 = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
            row1.Children.Add(MakeButton("", 38, false, () => Prev()));
            row1.Children.Add(MakeButton("", 50, true, () => PlayPause()));
            row1.Children.Add(MakeButton("", 38, false, () => Next()));
            row2.Children.Add(MakeButton("", 34, false, () => ToggleShuffle()));
            row2.Children.Add(MakeButton("", 34, false, () => ToggleLike()));
            row2.Children.Add(MakeButton("", 34, false, () => CycleRepeat()));

            status = new TextBlock { Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(12, 10, 12, 16), Text = " " };

            var stack = new StackPanel();
            stack.Children.Add(head); stack.Children.Add(progress); stack.Children.Add(row1); stack.Children.Add(row2); stack.Children.Add(status);

            var gloss = new Border
            {
                CornerRadius = new CornerRadius(40), IsHitTestVisible = false,
                Background = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(75, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(10, 255, 255, 255), 0.3),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.65),
                    new GradientStop(Color.FromArgb(20, 255, 255, 255), 1) }, new Point(0, 0), new Point(0.3, 1))
            };
            focusRing = new Border { CornerRadius = new CornerRadius(38), IsHitTestVisible = false, BorderThickness = new Thickness(2), Margin = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(0, 30, 215, 96)) };
            var grid = new Grid();
            grid.Children.Add(gloss); grid.Children.Add(stack); grid.Children.Add(focusRing);

            root = new Border
            {
                CornerRadius = new CornerRadius(40),
                Background = new LinearGradientBrush(Color.FromArgb(205, 28, 28, 34), Color.FromArgb(215, 14, 14, 18), 90),
                BorderThickness = new Thickness(2.5),
                BorderBrush = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(120, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(55, 255, 255, 255), 0.5),
                    new GradientStop(Color.FromArgb(95, 255, 255, 255), 1) }, new Point(0, 0), new Point(1, 1)),
                Child = grid, RenderTransformOrigin = new Point(1, 0)
            };
            root.SizeChanged += (s, e) => grid.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width - 5, e.NewSize.Height - 5), 37, 37);
            var tg = new TransformGroup(); tg.Children.Add(scale); tg.Children.Add(slide);
            root.RenderTransform = tg;
            Content = root;

            poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            poll.Tick += (s, e) => RefreshNow();
            SourceInitialized += (s, e) => Glass.Apply(this);
            UpdateIcons();
        }

        Border MakeButton(string glyph, double size, bool primary, Action click)
        {
            var icon = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = primary ? 19 : 14,
                Foreground = primary ? Brushes.Black : Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            var b = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Margin = new Thickness(7, 0, 7, 0),
                Background = primary ? (Brush)new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)) : new SolidColorBrush(Color.FromArgb(32, 255, 255, 255)),
                BorderThickness = new Thickness(1.5), BorderBrush = new SolidColorBrush(Colors.Transparent),
                Child = icon, Cursor = Cursors.Hand, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1)
            };
            int idx = buttons.Count;
            b.MouseLeftButtonUp += (s, e) => { sel = idx; Highlight(); Activate(idx); };
            buttons.Add(b); icons.Add(icon); actions.Add(click);
            return b;
        }

        static void Bounce(FrameworkElement el)
        {
            var st = el.RenderTransform as ScaleTransform;
            if (st == null || st.IsFrozen) { st = new ScaleTransform(1, 1); el.RenderTransformOrigin = new Point(0.5, 0.5); el.RenderTransform = st; }
            var a = new DoubleAnimation(0.9, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = Motion.Spring };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a); st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        void Activate(int i) { Poke(); Bounce(buttons[i]); actions[i](); }

        void Highlight()
        {
            for (int i = 0; i < buttons.Count; i++)
            {
                var bd = (SolidColorBrush)buttons[i].BorderBrush;
                if (bd.IsFrozen) { bd = bd.Clone(); buttons[i].BorderBrush = bd; }
                bool on = focused && i == sel;
                bd.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? Color.FromArgb(230, 30, 215, 96) : Colors.Transparent, TimeSpan.FromMilliseconds(180)));
            }
        }

        void UpdateIcons()
        {
            icons[B_PLAY].Text = np != null && np.Playing ? "" : "";
            SetToggle(B_SHUF, shuffle, "");
            SetToggle(B_LIKE, liked, liked ? "" : "");
            SetToggle(B_REP, repeat != "off", repeat == "track" ? "" : "");
        }

        void SetToggle(int i, bool on, string glyph)
        {
            icons[i].Text = glyph;
            icons[i].Foreground = on ? (Brush)new SolidColorBrush(Color.FromRgb(30, 215, 96)) : new SolidColorBrush(Color.FromArgb(200, 255, 255, 255));
            buttons[i].Background = new SolidColorBrush(Color.FromArgb(on ? (byte)55 : (byte)32, 255, 255, 255));
        }

        // ---------- datos ----------
        static Dictionary<string, ImageSource> imgCache = new Dictionary<string, ImageSource>();
        static ImageSource Img(string url)
        {
            if (url == null) return null;
            if (url.StartsWith("local:")) { ImageSource li; SpotMedia.LocalCovers.TryGetValue(url, out li); return li; }
            ImageSource s;
            if (imgCache.TryGetValue(url, out s)) return s;
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit(); bi.UriSource = new Uri(url); bi.DecodePixelWidth = 128; bi.CacheOption = BitmapCacheOption.OnLoad; bi.EndInit();
                s = bi;
            }
            catch { s = null; }
            imgCache[url] = s;
            return s;
        }

        static bool? LikedState(string id)
        {
            string body;
            int code = SpotifyApi.Call("GET", "/me/library/contains?uris=" + Uri.EscapeDataString("spotify:track:" + id), null, out body);
            if (code != 200) code = SpotifyApi.Call("GET", "/me/tracks/contains?ids=" + id, null, out body);
            if (code != 200 || body == null) return null;
            return body.Contains("true");
        }

        void RefreshNow()
        {
            Task.Run(() =>
            {
                if (np == null)
                {
                    var quick = SpotMedia.Info(); // instantaneo, desde Windows
                    if (quick != null) Dispatcher.BeginInvoke(new Action(() => { if (np == null) ShowNow(quick); }));
                }
                var d = SpotifyApi.Connected ? SpotifyApi.GetJson("/me/player") : null;
                if (d == null && SpotifyApi.Connected) d = SpotifyApi.GetJson("/me/player/currently-playing");
                NowPlaying n = null; string id = null; bool? sh = null; string rep = null; bool? lk = null;
                if (d != null && J.Get(d, "item") != null)
                {
                    var artists = J.Get(d, "item", "artists") as object[];
                    double dur = Convert.ToDouble(J.Get(d, "item", "duration_ms") ?? 1);
                    n = new NowPlaying
                    {
                        Title = J.Str(d, "item", "name"),
                        Artist = artists == null ? (J.Str(d, "item", "show", "name") ?? "") : string.Join(", ", artists.Select(a => J.Str(a, "name"))),
                        Image = J.Str(d, "item", "album", "images", 0, "url") ?? J.Str(d, "item", "images", 0, "url"),
                        Playing = J.Get(d, "is_playing") is bool && (bool)J.Get(d, "is_playing"),
                        Progress = Convert.ToDouble(J.Get(d, "progress_ms") ?? 0) / Math.Max(1, dur)
                    };
                    id = J.Str(d, "item", "id");
                    if (J.Get(d, "shuffle_state") is bool) sh = (bool)J.Get(d, "shuffle_state");
                    rep = J.Str(d, "repeat_state");
                    if (id != null && id != trackId) lk = LikedState(id);
                }
                if (n == null)
                {
                    n = SpotMedia.Info();
                    if (n != null) { id = trackId; if (n.Image == null && np != null && np.Title == n.Title) n.Image = np.Image; }
                }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (sh.HasValue) shuffle = sh.Value;
                    if (rep != null) repeat = rep;
                    if (id != trackId) { trackId = id; if (lk.HasValue) liked = lk.Value; else liked = false; }
                    ShowNow(n);
                }));
            });
        }

        void ShowNow(NowPlaying n)
        {
            bool changed = np == null || n == null || np.Title != n.Title;
            np = n;
            if (n == null)
            {
                title.Text = "Nada sonando"; artist.Text = "Abre Spotify";
                coverBrush.ImageSource = null; progressFill.Width = 0;
                UpdateIcons();
                return;
            }
            if (changed) { title.Text = n.Title; artist.Text = n.Artist; }
            if (n.Image != null && n.Image != coverUrl)
            {
                coverUrl = n.Image;
                coverBrush.ImageSource = Img(n.Image);
                // fundido solo si cambia la cancion: al abrir llega primero la portada de Windows y luego la de Spotify
                if (changed) coverBox.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350)));
            }
            else if (changed && n.Image == null) { coverUrl = null; coverBrush.ImageSource = null; }
            UpdateIcons();
            double w = (SW - 36) * Math.Max(0, Math.Min(1, n.Progress));
            progressFill.BeginAnimation(WidthProperty, new DoubleAnimation(w, TimeSpan.FromMilliseconds(400)));
        }

        // ---------- acciones ----------
        public void Flash(string text)
        {
            status.Text = text;
            status.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(250)));
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
            t.Tick += (s, e) => { t.Stop(); if (status.Text == text) status.Text = " "; };
            t.Start();
        }

        void After(int code, string ok)
        {
            string msg = code >= 200 && code < 300 ? ok
                : code == 403 ? "Necesitas Premium para esto"
                : code == 401 ? "Reconecta Spotify (bandeja)"
                : code == 404 ? "Abre Spotify primero" : "No se pudo";
            Dispatcher.BeginInvoke(new Action(() => { if (msg != null) Flash(msg); }));
            System.Threading.Thread.Sleep(400);
            Dispatcher.BeginInvoke(new Action(RefreshNow));
        }

        void Media(int action)
        {
            Poke();
            Task.Run(() =>
            {
                bool ok = SpotMedia.Do(action);
                if (!ok && SpotifyApi.Connected)
                {
                    string r;
                    if (action == 1) SpotifyApi.Call("POST", "/me/player/next", null, out r);
                    else if (action == 2) SpotifyApi.Call("POST", "/me/player/previous", null, out r);
                    else SpotifyApi.Call("PUT", np != null && np.Playing ? "/me/player/pause" : "/me/player/play", null, out r);
                }
                System.Threading.Thread.Sleep(350);
                Dispatcher.BeginInvoke(new Action(RefreshNow));
            });
            if (action == 0 && np != null) { np.Playing = !np.Playing; UpdateIcons(); }
        }
        public void PlayPause() { Bounce(buttons[B_PLAY]); Media(0); }
        public void Next() { Bounce(buttons[B_NEXT]); Media(1); }
        public void Prev() { Bounce(buttons[B_PREV]); Media(2); }

        void ToggleShuffle()
        {
            if (!SpotifyApi.Connected) { ConnectRequested(); return; }
            shuffle = !shuffle; UpdateIcons();
            bool s = shuffle;
            Task.Run(() => { string r; After(SpotifyApi.Call("PUT", "/me/player/shuffle?state=" + (s ? "true" : "false"), null, out r), s ? "Aleatorio activado" : "Aleatorio desactivado"); });
        }

        void CycleRepeat()
        {
            if (!SpotifyApi.Connected) { ConnectRequested(); return; }
            repeat = repeat == "off" ? "context" : repeat == "context" ? "track" : "off";
            UpdateIcons();
            string rp = repeat;
            string label = rp == "off" ? "Repetir: no" : rp == "context" ? "Repetir: todo" : "Repetir: esta canción";
            Task.Run(() => { string r; After(SpotifyApi.Call("PUT", "/me/player/repeat?state=" + rp, null, out r), label); });
        }

        void ToggleLike()
        {
            if (!SpotifyApi.Connected) { ConnectRequested(); return; }
            if (trackId == null) { Flash("Nada sonando"); return; }
            liked = !liked; UpdateIcons();
            bool lk = liked; string id = trackId;
            Task.Run(() =>
            {
                string r;
                string uri = Uri.EscapeDataString("spotify:track:" + id);
                int code = SpotifyApi.Call(lk ? "PUT" : "DELETE", "/me/library?uris=" + uri, null, out r);
                if (code >= 400 || code == 0) code = SpotifyApi.Call(lk ? "PUT" : "DELETE", "/me/tracks?ids=" + id, null, out r);
                if (code == 403 || code == 401)
                {
                    Dispatcher.BeginInvoke(new Action(() => { liked = !lk; UpdateIcons(); Flash("Falta permiso: reconectando…"); ConnectRequested(); }));
                    return;
                }
                After(code, lk ? "♥ Agregada a Me gusta" : "Quitada de Me gusta");
            });
        }

        // Navegacion con rueda / flechas entre botones
        public void Move(int dir)
        {
            Poke();
            sel = (sel + dir + buttons.Count) % buttons.Count;
            Highlight();
        }

        public void PlaySelected()
        {
            if (!SpotifyApi.Connected) { ConnectRequested(); return; }
            Activate(sel);
        }

        public void SetFocused(bool f)
        {
            focused = f;
            var b = (SolidColorBrush)focusRing.BorderBrush;
            if (b.IsFrozen) { b = b.Clone(); focusRing.BorderBrush = b; }
            b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(f ? (byte)200 : (byte)0, 30, 215, 96), TimeSpan.FromMilliseconds(220)));
            Highlight();
        }

        public void Reconnected() { trackId = null; if (open) RefreshNow(); }

        public void Open2(double right, double top)
        {
            open = true;
            Show(); UpdateLayout();
            Left = right - SW; Top = top;
            RefreshNow();
            poll.Start();
            Motion.Show(root, scale, slide, 10, -6, 25);
            coverBox.RenderTransformOrigin = new Point(0.5, 0.5);
            var cs = new ScaleTransform(); coverBox.RenderTransform = cs;
            var pop = new DoubleAnimation(0.9, 1, TimeSpan.FromMilliseconds(360)) { BeginTime = TimeSpan.FromMilliseconds(60), EasingFunction = Motion.Spring };
            cs.BeginAnimation(ScaleTransform.ScaleXProperty, pop); cs.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }

        public void Close2()
        {
            if (!open) return;
            open = false; poll.Stop();
            Motion.Hide(root, scale, slide, 6, 0, () => { if (!open) Hide(); });
        }
    }

    // ---------------- Efecto vidrio compartido ----------------
    static class Glass
    {
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

        public static void Apply(Window w)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            int ex = GetWindowLong(hwnd, -20);
            SetWindowLong(hwnd, -20, ex | 0x08000000 | 0x80); // sin foco, fuera de Alt+Tab
        }
    }
}
