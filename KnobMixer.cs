// KnobMixer - controla el volumen por aplicacion con la ruedita del teclado (Ajazz AK820)
// Ctrl+Shift+CapsLock abre/cierra el menu. Con el menu abierto:
//   Rueda arriba/abajo  -> sube/baja la app seleccionada
//   Pulsar la rueda     -> pasa a la siguiente app
//   Flechas arriba/abajo-> cambiar app   |  Esc -> cerrar
//   Rueda del raton     -> moverse entre apps  |  Ctrl + rueda raton -> volumen
//   Espacio / Enter     -> pausar / reanudar la cancion
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace KnobMixer
{
    // ---------------- Core Audio COM interop ----------------
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int mask, out IMMDeviceCollection devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        int OpenPropertyStore(int access, out IPropertyStore store);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        int GetCount(out int count);
        int Item(int i, out IMMDevice dev);
    }

    [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid fmtid; public int pid; }
    [StructLayout(LayoutKind.Sequential)] struct PropVariant { public short vt, r1, r2, r3; public IntPtr p, p2; }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        int GetCount(out int c);
        int GetAt(int i, out PropKey k);
        int GetValue(ref PropKey k, out PropVariant v);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr a);
        int UnregisterControlChangeNotify(IntPtr a);
        int GetChannelCount(out int c);
        int SetMasterVolumeLevel(float db, ref Guid ctx);
        int SetMasterVolumeLevelScalar(float v, ref Guid ctx);
        int GetMasterVolumeLevel(out float db);
        int GetMasterVolumeLevelScalar(out float v);
        int SetChannelVolumeLevel(int c, float v, ref Guid g);
        int SetChannelVolumeLevelScalar(int c, float v, ref Guid g);
        int GetChannelVolumeLevel(int c, out float v);
        int GetChannelVolumeLevelScalar(int c, out float v);
        int SetMute(int mute, ref Guid g);
        int GetMute(out int mute);
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigCo { }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        int GetMixFormat(IntPtr a, IntPtr b);
        int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        int ResetDeviceFormat(IntPtr a);
        int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        int SetProcessingPeriod(IntPtr a, IntPtr b);
        int GetShareMode(IntPtr a, IntPtr b);
        int SetShareMode(IntPtr a, IntPtr b);
        int GetPropertyValue(IntPtr a, int b, IntPtr c, IntPtr d);
        int SetPropertyValue(IntPtr a, int b, IntPtr c, IntPtr d);
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        int GetAudioSessionControl(IntPtr a, int b, out IntPtr c);
        int GetSimpleAudioVolume(IntPtr a, int b, out IntPtr c);
        int GetSessionEnumerator(out IAudioSessionEnumerator e);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        int GetCount(out int count);
        int GetSession(int i, out IAudioSessionControl2 s);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        int GetState(out int state);
        int GetDisplayName(out IntPtr name);
        int SetDisplayName(IntPtr a, IntPtr b);
        int GetIconPath(out IntPtr p);
        int SetIconPath(IntPtr a, IntPtr b);
        int GetGroupingParam(out Guid g);
        int SetGroupingParam(IntPtr a, IntPtr b);
        int RegisterAudioSessionNotification(IntPtr a);
        int UnregisterAudioSessionNotification(IntPtr a);
        int GetSessionIdentifier(out IntPtr s);
        int GetSessionInstanceIdentifier(out IntPtr s);
        int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        int SetMasterVolume(float level, ref Guid ctx);
        int GetMasterVolume(out float level);
        int SetMute(int mute, ref Guid ctx);
        int GetMute(out int mute);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        int GetPeakValue(out float peak);
    }

    class AppAudio
    {
        public uint Pid;
        public string Name;
        public List<string> ProcNames = new List<string>();
        public ImageSource Icon;
        public bool Active;
        public bool IsDevice, IsDefault, IsOutput;
        public string DeviceId;
        public IAudioEndpointVolume Endpoint;
        public string Key { get { return Name + (IsDefault ? "*" : ""); } }
        public List<ISimpleAudioVolume> Volumes = new List<ISimpleAudioVolume>();
        public List<IAudioMeterInformation> Meters = new List<IAudioMeterInformation>();

        public float Volume
        {
            get
            {
                float v = 0;
                try { if (Endpoint != null) Endpoint.GetMasterVolumeLevelScalar(out v); else Volumes[0].GetMasterVolume(out v); } catch { }
                return v;
            }
            set
            {
                Guid g = Guid.Empty;
                float c = Math.Max(0f, Math.Min(1f, value));
                if (Endpoint != null) { try { Endpoint.SetMasterVolumeLevelScalar(c, ref g); } catch { } return; }
                foreach (var sv in Volumes) { try { sv.SetMasterVolume(c, ref g); } catch { } }
            }
        }
        public bool Muted
        {
            get
            {
                int m = 0;
                try { if (Endpoint != null) Endpoint.GetMute(out m); else Volumes[0].GetMute(out m); } catch { }
                return m != 0;
            }
            set
            {
                Guid g = Guid.Empty;
                if (Endpoint != null) { try { Endpoint.SetMute(value ? 1 : 0, ref g); } catch { } return; }
                foreach (var sv in Volumes) { try { sv.SetMute(value ? 1 : 0, ref g); } catch { } }
            }
        }
        public float Peak
        {
            get
            {
                float max = 0;
                foreach (var m in Meters) { try { float p; m.GetPeakValue(out p); if (p > max) max = p; } catch { } }
                return max;
            }
        }
    }

    static class Audio
    {
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);

        static string ExePath(uint pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024); int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        static Dictionary<string, ImageSource> iconCache = new Dictionary<string, ImageSource>();
        static ImageSource IconFor(string path)
        {
            if (path == null) return null;
            ImageSource img;
            if (iconCache.TryGetValue(path, out img)) return img;
            try
            {
                using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(path))
                {
                    img = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    img.Freeze();
                }
            }
            catch { img = null; }
            iconCache[path] = img;
            return img;
        }

        public static List<AppAudio> GetDevices(int flow)
        {
            var list = new List<AppAudio>();
            try
            {
                var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
                string defId = null;
                try { IMMDevice d; en.GetDefaultAudioEndpoint(flow, 0, out d); d.GetId(out defId); } catch { }
                IMMDeviceCollection col;
                en.EnumAudioEndpoints(flow, 1, out col);
                int n; col.GetCount(out n);
                for (int i = 0; i < n; i++)
                {
                    IMMDevice dev; col.Item(i, out dev);
                    var a = new AppAudio { IsDevice = true, IsOutput = flow == 0 };
                    dev.GetId(out a.DeviceId);
                    a.IsDefault = a.DeviceId == defId;
                    a.Active = true;
                    a.Name = flow == 0 ? "Altavoces" : "Micrófono";
                    try
                    {
                        IPropertyStore ps; dev.OpenPropertyStore(0, out ps);
                        var key = new PropKey { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
                        PropVariant v; ps.GetValue(ref key, out v);
                        if (v.vt == 31) a.Name = Marshal.PtrToStringUni(v.p);
                    }
                    catch { }
                    object o;
                    Guid iid = typeof(IAudioEndpointVolume).GUID;
                    if (dev.Activate(ref iid, 23, IntPtr.Zero, out o) == 0) a.Endpoint = (IAudioEndpointVolume)o;
                    iid = typeof(IAudioMeterInformation).GUID;
                    if (dev.Activate(ref iid, 23, IntPtr.Zero, out o) == 0) a.Meters.Add((IAudioMeterInformation)o);
                    list.Add(a);
                }
            }
            catch { }
            return list.OrderByDescending(m => m.IsDefault).ThenBy(m => m.Name).ToList();
        }

        public static bool SetDefault(string id)
        {
            try
            {
                var pc = (IPolicyConfig)new PolicyConfigCo();
                for (int role = 0; role < 3; role++) pc.SetDefaultEndpoint(id, role);
                return true;
            }
            catch { return false; }
        }

        class PidInfo { public string Name, Proc; public ImageSource Icon; }
        static readonly Dictionary<uint, PidInfo> pidCache = new Dictionary<uint, PidInfo>();
        public static List<AppAudio> GetApps()
        {
            var result = new Dictionary<uint, AppAudio>();
            try
            {
                var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
                IMMDevice dev;
                en.GetDefaultAudioEndpoint(0, 1, out dev);
                Guid iid = typeof(IAudioSessionManager2).GUID;
                object o;
                dev.Activate(ref iid, 23, IntPtr.Zero, out o);
                var mgr = (IAudioSessionManager2)o;
                IAudioSessionEnumerator se;
                mgr.GetSessionEnumerator(out se);
                int count; se.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl2 s;
                    se.GetSession(i, out s);
                    int state; s.GetState(out state);
                    if (state == 2) continue;                    // expirada
                    if (s.IsSystemSoundsSession() == 0) continue; // S_OK = sonidos del sistema
                    uint pid; s.GetProcessId(out pid);
                    if (pid == 0) continue;

                    AppAudio app;
                    if (!result.TryGetValue(pid, out app))
                    {
                        app = new AppAudio { Pid = pid };
                        // Nombre, icono y proceso se cachean por PID: el refresco cada 2 s ya no crea objetos Process ni lee versiones de exe
                        PidInfo info;
                        if (!pidCache.TryGetValue(pid, out info))
                        {
                            info = new PidInfo();
                            string path = ExePath(pid);
                            string name = null;
                            try { if (path != null) name = FileVersionInfo.GetVersionInfo(path).FileDescription; } catch { }
                            try { using (var pr = Process.GetProcessById((int)pid)) { info.Proc = pr.ProcessName.ToLowerInvariant(); if (string.IsNullOrWhiteSpace(name)) name = pr.ProcessName; } } catch { if (string.IsNullOrWhiteSpace(name)) name = "PID " + pid; }
                            info.Name = name.Trim();
                            info.Icon = IconFor(path);
                            if (pidCache.Count > 200) pidCache.Clear();
                            pidCache[pid] = info;
                        }
                        app.Name = info.Name;
                        app.Icon = info.Icon;
                        if (info.Proc != null) app.ProcNames.Add(info.Proc);
                        result[pid] = app;
                    }
                    app.Active |= state == 1;
                    app.Volumes.Add((ISimpleAudioVolume)s);
                    app.Meters.Add((IAudioMeterInformation)s);
                }
            }
            catch { }

            // Agrupar procesos con el mismo nombre (Chrome, Discord... tienen varios)
            var merged = new List<AppAudio>();
            foreach (var g in result.Values.GroupBy(a => a.Name.ToLowerInvariant()))
            {
                var first = g.First();
                foreach (var other in g.Skip(1))
                {
                    first.Volumes.AddRange(other.Volumes);
                    first.Meters.AddRange(other.Meters);
                    first.Active |= other.Active;
                    foreach (var pn in other.ProcNames) if (!first.ProcNames.Contains(pn)) first.ProcNames.Add(pn);
                    if (first.Icon == null) first.Icon = other.Icon;
                }
                merged.Add(first);
            }
            return merged.OrderByDescending(a => a.Active).ThenBy(a => a.Name).ToList();
        }
    }

    // ---------------- Control de reproduccion por app (Windows Media Controls) ----------------
    static class Media
    {
        static void Wait(Windows.Foundation.IAsyncInfo op)
        {
            for (int i = 0; i < 200 && op.Status == Windows.Foundation.AsyncStatus.Started; i++)
                System.Threading.Thread.Sleep(10);
        }
        public static bool TogglePause(List<string> procNames)
        {
            try
            {
                var op = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                Wait(op);
                var mgr = op.GetResults();
                foreach (var s in mgr.GetSessions())
                {
                    string id = (s.SourceAppUserModelId ?? "").ToLowerInvariant();
                    foreach (var pn in procNames)
                    {
                        if (id.Contains(pn))
                        {
                            var t = s.TryTogglePlayPauseAsync();
                            Wait(t);
                            return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }
    }

    // ---------------- Hook de teclado global ----------------
    static class KeyHook
    {
        delegate IntPtr Proc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, Proc fn, IntPtr mod, uint tid);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

        static Proc proc = Callback;
        static IntPtr hook;
        public static Func<int, bool> OnKeyDown; // devuelve true para "tragarse" la tecla

        public static void Reinstall()
        {
            var old = hook;
            hook = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);
            if (old != IntPtr.Zero && hook != IntPtr.Zero) UnhookWindowsHookEx(old);
        }

        public static void Install()
        {
            hook = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);
        }
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        // El hook del raton solo existe con el menu abierto: con el menu cerrado
        // cada movimiento del raton del sistema no despierta a MineHub.
        public static void MouseOn() { if (mhook == IntPtr.Zero) mhook = SetWindowsHookEx(14, mproc, GetModuleHandle(null), 0); }
        public static void MouseOff() { if (mhook != IntPtr.Zero) { UnhookWindowsHookEx(mhook); mhook = IntPtr.Zero; } }

        // Rueda del raton (WH_MOUSE_LL)
        static Proc mproc = MouseCallback;
        static IntPtr mhook;
        public static Func<int, int, int, bool> OnWheel; // delta (+ arriba / - abajo), x, y de pantalla; true = tragarse
        static IntPtr MouseCallback(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0 && w.ToInt32() == 0x020A && OnWheel != null)
            {
                int delta = (short)((Marshal.ReadInt32(l, 8) >> 16) & 0xFFFF);
                if (OnWheel(delta, Marshal.ReadInt32(l, 0), Marshal.ReadInt32(l, 4))) return (IntPtr)1;
            }
            return CallNextHookEx(mhook, code, w, l);
        }
        public static bool Down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        static IntPtr Callback(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0)
            {
                int vk = Marshal.ReadInt32(l);
                int msg = w.ToInt32();
                bool down = msg == 0x100 || msg == 0x104;
                bool up = msg == 0x101 || msg == 0x105;
                if (down && OnKeyDown != null && OnKeyDown(vk)) return (IntPtr)1;
                if (up && Swallowing(vk)) return (IntPtr)1;
            }
            return CallNextHookEx(hook, code, w, l);
        }
        public static HashSet<int> Swallowed = new HashSet<int>();
        static bool Swallowing(int vk) { return Swallowed.Remove(vk); }
    }

    // ---------------- Ventana Liquid Glass ----------------
    class MixerWindow : Window
    {
        const double W = 360;
        StackPanel list;
        Border root;
        TranslateTransform slide = new TranslateTransform();
        ScaleTransform scale = new ScaleTransform(1, 1);
        List<AppAudio> apps = new List<AppAudio>();
        List<Row> rows = new List<Row>();
        int selected, appCount, outCount;
        bool open;
        TextBlock sub;
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, int flags, IntPtr extra);

        public void PlayPause()
        {
            Poke();
            if (selected < apps.Count && apps[selected].IsDevice)
            {
                var dev = apps[selected];
                bool ok = Audio.SetDefault(dev.DeviceId);
                Flash(ok ? (dev.IsOutput ? "🔊  " : "🎙  ") + dev.Name : "No pude cambiar el dispositivo");
                Reload(true);
                return;
            }
            if (selected < apps.Count)
            {
                var names = apps[selected].ProcNames.ToList();
                string label = apps[selected].Name;
                System.Threading.Tasks.Task.Run(() =>
                {
                    bool ok = Media.TogglePause(names);
                    Dispatcher.BeginInvoke(new Action(() => Flash(ok ? "⏯  " + label : "No encontré controles de " + label)));
                });
            }
        }

        void Flash(string text)
        {
            var old = "clic: elegir · arrastra la barra · clic der.: silenciar";
            sub.Text = text;
            sub.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(250)));
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            t.Tick += (s, e) => { t.Stop(); sub.Text = old; };
            t.Start();
        }
        DispatcherTimer meterTimer, idleTimer, refreshTimer;

        class Row
        {
            public Border Container, Fill, PeakFill;
            public TextBlock Percent;
            public AppAudio App;
            // Las barras se recortan con un Clip (solo repinta) en vez de cambiar Width,
            // que recalculaba el layout de toda la ventana 25 veces por segundo
            public RectangleGeometry FillClip = new RectangleGeometry(new Rect(0, 0, 0, 6), 3, 3), PeakClip = new RectangleGeometry(new Rect(0, 0, 0, 6), 3, 3);
            public double FillW, PeakW; public string LastText; public bool Dragging, Hover;
            public void SetFill(double w) { FillW = w; FillClip.Rect = new Rect(0, 0, Math.Max(0, w), 6); }
            public void SetPeak(double w) { PeakW = w; PeakClip.Rect = new Rect(0, 0, Math.Max(0, w), 6); }
        }

        public MixerWindow()
        {
            Title = "KnobMixer";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Width = W;
            SizeToContent = SizeToContent.Height;
            Background = Brushes.Transparent;

            list = new StackPanel { Margin = new Thickness(10, 4, 10, 6) };

            var header = new DockPanel { Margin = new Thickness(18, 16, 18, 8) };
            var title = new TextBlock
            {
                Text = "Mezclador", FontSize = 17, FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI")
            };
            sub = new TextBlock
            {
                Text = "clic: elegir · arrastra la barra · clic der.: silenciar", FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 0, 2)
            };
            DockPanel.SetDock(title, Dock.Left);
            header.Children.Add(title);
            header.Children.Add(sub);

            var stack = new StackPanel();
            stack.Children.Add(header);
            stack.Children.Add(list);

            // Capa "liquid glass": tinte + brillo especular arriba + borde luminoso
            var gloss = new Border
            {
                CornerRadius = new CornerRadius(22),
                IsHitTestVisible = false,
                Background = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(70, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(14, 255, 255, 255), 0.35),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.6),
                    new GradientStop(Color.FromArgb(22, 255, 255, 255), 1) }, new Point(0, 0), new Point(0.4, 1))
            };
            var grid = new Grid();
            grid.Children.Add(gloss);
            grid.Children.Add(stack);

            root = new Border
            {
                CornerRadius = new CornerRadius(22),
                Background = new LinearGradientBrush(Color.FromArgb(205, 30, 30, 38), Color.FromArgb(215, 14, 14, 18), 90),
                BorderThickness = new Thickness(1),
                BorderBrush = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(160, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(30, 255, 255, 255), 0.5),
                    new GradientStop(Color.FromArgb(90, 255, 255, 255), 1) }, new Point(0, 0), new Point(1, 1)),
                Child = grid,
                RenderTransformOrigin = new Point(1, 0),
            };
            root.SizeChanged += (s2, e2) => grid.Clip = new RectangleGeometry(new Rect(0, 0, e2.NewSize.Width - 2, e2.NewSize.Height - 2), 21, 21);
            var tg = new TransformGroup();
            tg.Children.Add(scale);
            tg.Children.Add(slide);
            root.RenderTransform = tg;
            Content = root;

            meterTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) }; // ~60 fps, solo con el menu abierto
            meterTimer.Tick += (s, e) => UpdateMeters();
            idleTimer = new DispatcherTimer();   // se cierra solo tras unos segundos sin tocar nada (3 s por defecto, ver Ajustes)
            idleTimer.Tick += (s, e) => Close2();
            refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            refreshTimer.Tick += (s, e) => Reload(true);

            SourceInitialized += (s, e) => Glass.Apply(this);
        }

        // ---------- filas ----------
        Row BuildRow(AppAudio app)
        {
            var r = new Row { App = app };
            var icon = new Image { Width = 30, Height = 30, Source = app.Icon, Margin = new Thickness(0, 0, 12, 0) };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            var iconHost = new Border { Child = icon, VerticalAlignment = VerticalAlignment.Center };
            if (app.IsDevice)
                iconHost.Child = new Border
                {
                    Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Margin = new Thickness(0, 0, 12, 0),
                    Background = new SolidColorBrush(Color.FromArgb(app.IsDefault ? (byte)70 : (byte)28, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(app.IsDefault ? (byte)120 : (byte)40, 255, 255, 255)),
                    Child = new TextBlock { Text = app.IsOutput ? "\uE767" : "\uE720", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                };
            else if (app.Icon == null)
                iconHost.Child = new Border
                {
                    Width = 30, Height = 30, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 12, 0),
                    Background = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
                    Child = new TextBlock { Text = app.Name.Substring(0, 1).ToUpper(), Foreground = Brushes.White, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                };

            var name = new TextBlock
            {
                Text = app.IsDevice && app.IsDefault ? app.Name + "  ✓" : app.Name, Foreground = Brushes.White, FontSize = 13.5, FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            r.Percent = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), FontSize = 12.5,
                HorizontalAlignment = HorizontalAlignment.Right, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
            };
            var top = new DockPanel();
            DockPanel.SetDock(r.Percent, Dock.Right);
            top.Children.Add(r.Percent);
            top.Children.Add(name);

            r.Fill = new Border
            {
                CornerRadius = new CornerRadius(3), Clip = r.FillClip,
                Background = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255))
            };
            r.PeakFill = new Border
            {
                CornerRadius = new CornerRadius(3), Clip = r.PeakClip,
                Background = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255))
            };
            var track = new Grid { Height = 6 };
            track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)) });
            track.Children.Add(r.Fill);
            track.Children.Add(r.PeakFill);
            // zona de agarre mas alta que la barra: clic o arrastrar = fijar volumen
            var trackHit = new Grid { Height = 16, Margin = new Thickness(0, 2, 0, -5), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand };
            trackHit.Children.Add(track);
            Action<System.Windows.Input.MouseEventArgs> setFromMouse = e =>
            {
                double f = Math.Max(0, Math.Min(1, e.GetPosition(track).X / Math.Max(1, track.ActualWidth)));
                int i = rows.IndexOf(r); if (i < 0) return;
                if (selected != i) { selected = i; Highlight(); }
                if (r.App.Muted) r.App.Muted = false;
                r.App.Volume = (float)f;
                r.SetFill(TrackW * f);                                   // la barra sigue al cursor sin retraso
                string t = Math.Round(f * 100) + "%"; if (t != r.LastText) { r.LastText = t; r.Percent.Text = t; }
                Poke();
            };
            var grow = new ScaleTransform(1, 1); track.RenderTransformOrigin = new Point(0.5, 0.5); track.RenderTransform = grow;
            Action<double> growTo = v =>
            {
                var a = new DoubleAnimation(v, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                grow.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            };
            trackHit.MouseEnter += (s, e) => growTo(1.5);
            trackHit.MouseLeave += (s, e) => { if (!r.Dragging) growTo(1); };
            trackHit.MouseLeftButtonDown += (s, e) => { e.Handled = true; r.Dragging = true; trackHit.CaptureMouse(); growTo(2); setFromMouse(e); };
            trackHit.MouseMove += (s, e) => { if (r.Dragging) setFromMouse(e); };
            System.Windows.Input.MouseButtonEventHandler endDrag = (s, e) => { e.Handled = true; trackHit.ReleaseMouseCapture(); };
            trackHit.MouseLeftButtonUp += endDrag;
            trackHit.LostMouseCapture += (s, e) => { r.Dragging = false; growTo(trackHit.IsMouseOver ? 1.5 : 1); };


            var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            body.Children.Add(top);
            body.Children.Add(trackHit);

            var dp = new DockPanel();
            DockPanel.SetDock(iconHost, Dock.Left);
            dp.Children.Add(iconHost);
            dp.Children.Add(body);

            r.Container = new Border
            {
                CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 10, 14, 10), Margin = new Thickness(0, 2, 0, 2),
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Colors.Transparent), Child = dp, Opacity = app.Active ? 1 : 0.55, Cursor = System.Windows.Input.Cursors.Hand
            };
            // clic: seleccionar · doble clic / clic en el icono: pausar app o usar este dispositivo · clic derecho: silenciar
            Func<bool> pick = () => { int i = rows.IndexOf(r); if (i < 0) return false; if (selected != i) { selected = i; Highlight(); } Poke(); return true; };
            r.Container.MouseLeftButtonUp += (s, e) => { pick(); };
            r.Container.MouseEnter += (s, e) => { r.Hover = true; Highlight(); };
            r.Container.MouseLeave += (s, e) => { r.Hover = false; Highlight(); };
            r.Container.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2 && pick()) PlayPause(); };
            r.Container.MouseRightButtonUp += (s, e) => { e.Handled = true; if (pick()) ToggleMute(); };
            iconHost.Background = Brushes.Transparent;
            iconHost.ToolTip = app.IsDevice ? "Usar este dispositivo" : "Pausar / reanudar";
            iconHost.MouseLeftButtonDown += (s, e) => { e.Handled = true; if (pick()) PlayPause(); };
            return r;
        }

        const double TrackW = W - 20 - 26 - 42; // ancho util de la barra

        void Reload(bool keepSelection)
        {
            uint selPid = (keepSelection && selected < apps.Count) ? apps[selected].Pid : 0;
            string selName = (selected < apps.Count) ? apps[selected].Name : null;
            if (!keepSelection && selected < apps.Count && !apps[selected].IsDevice) selName = null;
            var freshApps = Audio.GetApps();
            appCount = freshApps.Count;
            var outs = Audio.GetDevices(0);
            outCount = outs.Count;
            var fresh = freshApps.Concat(outs).Concat(Audio.GetDevices(1)).ToList();
            if (keepSelection && fresh.Select(a => a.Key).SequenceEqual(apps.Select(a => a.Key)))
            {
                // misma lista: solo actualizar estado activo
                for (int i = 0; i < fresh.Count; i++) { rows[i].App = fresh[i]; rows[i].Container.Opacity = fresh[i].Active ? 1 : 0.55; }
                apps = fresh;
                return;
            }
            apps = fresh;
            list.Children.Clear(); rows.Clear();
            if (appCount == 0)
                list.Children.Add(new TextBlock { Text = "Ninguna app esta reproduciendo audio", Foreground = Brushes.White, Opacity = 0.7, Margin = new Thickness(10, 6, 10, 12) });
            for (int i = 0; i < apps.Count; i++)
            {
                if (i == appCount) AddSection("SALIDA");
                if (i == appCount + outCount) AddSection("ENTRADA");
                var r = BuildRow(apps[i]);
                rows.Add(r);
                list.Children.Add(r.Container);
                r.SetFill(TrackW * apps[i].Volume);
                r.Percent.Text = Math.Round(apps[i].Volume * 100) + "%";
            }
            selected = 0;
            if (selName != null) { int idx = apps.FindIndex(a => a.Name == selName); if (idx >= 0) selected = idx; }
            Highlight();
        }

        void AddSection(string label)
        {
            list.Children.Add(new Border { Height = 1, Margin = new Thickness(8, 10, 8, 6), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) });
            list.Children.Add(new TextBlock
            {
                Text = label + "  ·  espacio: usar este", FontSize = 10.5, FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), Margin = new Thickness(10, 2, 10, 4)
            });
        }

        void Highlight()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                bool on = i == selected;
                var bg = (SolidColorBrush)rows[i].Container.Background;
                var bd = (SolidColorBrush)rows[i].Container.BorderBrush;
                if (bg.IsFrozen) { bg = bg.Clone(); rows[i].Container.Background = bg; }
                if (bd.IsFrozen) { bd = bd.Clone(); rows[i].Container.BorderBrush = bd; }
                var dur = TimeSpan.FromMilliseconds(220);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? Color.FromArgb(55, 255, 255, 255) : rows[i].Hover ? Color.FromArgb(26, 255, 255, 255) : Colors.Transparent, dur) { EasingFunction = ease });
                bd.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? Color.FromArgb(90, 255, 255, 255) : Colors.Transparent, dur) { EasingFunction = ease });
            }
        }

        void UpdateMeters()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                float vol = r.App.Volume;
                bool muted = r.App.Muted;
                double target = muted ? 0 : TrackW * vol;
                double fw = r.Dragging ? target : r.FillW + (target - r.FillW) * 0.22;              // animacion suave
                if (Math.Abs(target - fw) < 0.25) fw = target;
                if (fw != r.FillW) r.SetFill(fw);
                double peak = muted ? 0 : Math.Max(TrackW * vol * Math.Min(1, r.App.Peak * 1.4), r.PeakW * 0.92); // caida suave del medidor
                if (peak < 0.3) peak = 0;
                if (Math.Abs(peak - r.PeakW) > 0.2 || (peak == 0 && r.PeakW != 0)) r.SetPeak(peak);
                string txt = muted ? "Silencio" : Math.Round(vol * 100) + "%";
                if (txt != r.LastText) { r.LastText = txt; r.Percent.Text = txt; }
            }
        }

        // ---------- abrir / cerrar ----------
        public bool IsOpen { get { return open; } }
        public static double TopOffset = 0;
        public Rect Area { get; private set; }   // zona de trabajo del monitor donde se abrio el menu

        public void Open2()
        {
            open = true;
            idleTimer.Interval = TimeSpan.FromSeconds(Settings.AutoCloseSec);
            // Abre al instante con la lista que ya tenia; la lista real se lee justo despues de dibujar
            if (rows.Count == 0) Reload(false);
            else
            {
                selected = 0;
                for (int i = 0; i < apps.Count; i++) if (apps[i].IsDevice && apps[i].Name == lastDevice) { selected = i; break; }
                Highlight();
                Dispatcher.BeginInvoke(new Action(() => { if (open) Reload(true); }), DispatcherPriority.Background);
            }
            Show();
            UpdateLayout();
            Area = Screens.WorkAreaAtMouse(this);
            Left = Area.Right - W - 18;
            Top = Area.Top + 18 + TopOffset;

            Motion.Show(root, scale, slide, 0, -10, 0);
            // sin cascada de filas: entran todas junto con el panel (la cascada de arriba a abajo parecia un parpadeo)
            meterTimer.Start(); refreshTimer.Start(); Poke();
            KeyHook.MouseOn();
            if (Opened != null) Opened();
        }

        public void Close2()
        {
            if (!open) return;
            open = false;
            idleTimer.Stop(); refreshTimer.Stop();
            lastDevice = selected < apps.Count && apps[selected].IsDevice ? apps[selected].Name : null;
            KeyHook.MouseOff();
            if (Closed != null) Closed();
            Motion.Hide(root, scale, slide, 0, -6, () => { if (!open) { meterTimer.Stop(); Hide(); Mem.TrimSoon(); } });
        }

        string lastDevice;   // si cerraste con un dispositivo elegido, se vuelve a elegir al abrir

        public void Poke() { idleTimer.Stop(); idleTimer.Start(); }
        public event Action Opened, Closed;

        public void Step(float delta)
        {
            Poke();
            if (selected >= apps.Count) return;
            apps[selected].Volume = apps[selected].Volume + delta;
            // pequeño "pulso" en la fila
            var c = rows[selected].Container;
            var st = new ScaleTransform(1, 1); c.RenderTransformOrigin = new Point(0.5, 0.5); c.RenderTransform = st;
            var a = new DoubleAnimation(1.025, 1, TimeSpan.FromMilliseconds(180));
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a); st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        public void ToggleMute()
        {
            Poke();
            if (selected >= apps.Count) return;
            var a = apps[selected];
            a.Muted = !a.Muted;
            if (a.Muted && a.Volume > 0) { } // el volumen se conserva al desmutear
            var c = rows[selected].Container;
            var st = new ScaleTransform(1, 1); c.RenderTransformOrigin = new Point(0.5, 0.5); c.RenderTransform = st;
            var an = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(280)) { EasingFunction = Motion.Spring };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, an); st.BeginAnimation(ScaleTransform.ScaleYProperty, an);
        }

        public void Move(int dir)
        {
            Poke();
            if (rows.Count == 0) return;
            selected = (selected + dir + rows.Count) % rows.Count;
            Highlight();
        }
    }

    // Devuelve al sistema la memoria que WPF usa solo mientras el menu esta visible
    static class Mem
    {
        [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr h);
        static System.Windows.Threading.DispatcherTimer t;
        public static void TrimSoon()
        {
            if (t == null)
            {
                t = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(1.5) };
                t.Tick += (s, e) => { t.Stop(); Trim(); };
            }
            t.Stop(); t.Start();
        }
        // Ya no se vacia la memoria: eso obligaba a Windows a recargarla del disco al abrir (apertura lenta).
        public static void Trim() { }

        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSizeEx(IntPtr h, UIntPtr min, UIntPtr max, int flags);
        // Pide a Windows que mantenga la app siempre cargada en RAM (minimo garantizado)
        public static void KeepResident()
        {
            try
            {
                var p = System.Diagnostics.Process.GetCurrentProcess();
                p.PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal;
                SetProcessWorkingSetSizeEx(p.Handle, new UIntPtr(120UL << 20), new UIntPtr(1024UL << 20), 1 /* HARDWS_MIN_ENABLE */);
            }
            catch { }
        }
    }

    // ---------------- Ajustes (ajustes.txt en la carpeta de datos) ----------------
    static class Settings
    {
        public static bool ShowSpotify = true, ShowBluetooth = true, ShowPerf = true, ShowNotes = true;
        public static bool BatteryAlerts = true, NotesBig;
        public static int AutoCloseSec = 3;

        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KnobMixer");
        static string FilePath { get { return Path.Combine(Dir, "ajustes.txt"); } }

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('='); if (eq < 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    bool b = v == "1"; int n;
                    switch (k)
                    {
                        case "spotify": ShowSpotify = b; break;
                        case "bluetooth": ShowBluetooth = b; break;
                        case "rendimiento": ShowPerf = b; break;
                        case "notas": ShowNotes = b; break;
                        case "avisos_bateria": BatteryAlerts = b; break;
                        case "notas_grandes": NotesBig = b; break;
                        case "cierre_segundos": if (int.TryParse(v, out n) && n >= 1 && n <= 60) AutoCloseSec = n; break;
                    }
                }
            }
            catch { }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(FilePath, new[] {
                    "spotify=" + B(ShowSpotify), "bluetooth=" + B(ShowBluetooth), "rendimiento=" + B(ShowPerf), "notas=" + B(ShowNotes),
                    "avisos_bateria=" + B(BatteryAlerts), "notas_grandes=" + B(NotesBig), "cierre_segundos=" + AutoCloseSec });
            }
            catch { }
        }
        static string B(bool b) { return b ? "1" : "0"; }

        // "Iniciar con Windows" = acceso directo en la carpeta Inicio del usuario
        static string StartupLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "MineHub.lnk"); } }
        public static bool StartWithWindows
        {
            get { return File.Exists(StartupLink); }
            set
            {
                try
                {
                    if (!value) { File.Delete(StartupLink); return; }
                    string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
                    var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                    var lnk = shell.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { StartupLink });
                    var t = lnk.GetType();
                    t.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, lnk, new object[] { exe });
                    t.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, lnk, new object[] { Path.GetDirectoryName(exe) });
                    t.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, lnk, null);
                }
                catch { }
            }
        }
    }

    // Zona de trabajo (sin barra de tareas) del monitor donde esta el mouse, en unidades WPF.
    // Windows ya ajusta estas medidas a la escala de cada monitor (100 %, 125 %...).
    static class Screens
    {
        public static Rect WorkAreaAtMouse(Visual v)
        {
            var wa = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Control.MousePosition).WorkingArea;
            var src = PresentationSource.FromVisual(v);
            if (src == null) return SystemParameters.WorkArea;
            var m = src.CompositionTarget.TransformFromDevice;
            return new Rect(m.Transform(new Point(wa.Left, wa.Top)), m.Transform(new Point(wa.Right, wa.Bottom)));
        }
    }

    // ---------------- Arranque ----------------
    static class Program
    {
        const int VK_CAPITAL = 0x14, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_ESCAPE = 0x1B,
                  VK_UP = 0x26, VK_DOWN = 0x28, VK_VOL_MUTE = 0xAD, VK_VOL_DOWN = 0xAE, VK_VOL_UP = 0xAF;
        const float STEP = 0.02f; // 2% por "clic" de la rueda
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);

        static bool IsModifier(int vk) { return (vk >= 0x10 && vk <= 0x12) || (vk >= 0xA0 && vk <= 0xA5) || vk == 0x5B || vk == 0x5C || vk == VK_CAPITAL; }
        static bool IsKnobKey(int vk) { return vk == VK_VOL_UP || vk == VK_VOL_DOWN || vk == VK_VOL_MUTE; }

        // Menu del icono de la bandeja: abrir, ajustes rapidos, Spotify, salir
        static System.Windows.Forms.ContextMenu TrayMenu(Action open, Action connect, Action quit)
        {
            Func<string, bool, Action<System.Windows.Forms.MenuItem>, System.Windows.Forms.MenuItem> check = (text, on, toggle) =>
            {
                var mi = new System.Windows.Forms.MenuItem(text) { Checked = on };
                mi.Click += (s, e) => { toggle(mi); Settings.Save(); };
                return mi;
            };
            var panels = new System.Windows.Forms.MenuItem("Paneles", new[] {
                check("Spotify", Settings.ShowSpotify, mi => mi.Checked = Settings.ShowSpotify = !mi.Checked),
                check("Bluetooth", Settings.ShowBluetooth, mi => mi.Checked = Settings.ShowBluetooth = !mi.Checked),
                check("Rendimiento", Settings.ShowPerf, mi => mi.Checked = Settings.ShowPerf = !mi.Checked),
                check("Notas", Settings.ShowNotes, mi => mi.Checked = Settings.ShowNotes = !mi.Checked) });
            var close = new System.Windows.Forms.MenuItem("Cerrar solo tras");
            foreach (int sec in new[] { 3, 5, 10 })
            {
                int n = sec;
                close.MenuItems.Add(check(n + " segundos", Settings.AutoCloseSec == n, mi =>
                {
                    Settings.AutoCloseSec = n;
                    foreach (System.Windows.Forms.MenuItem o in close.MenuItems) o.Checked = o == mi;
                }));
            }
            foreach (System.Windows.Forms.MenuItem o in close.MenuItems) o.RadioCheck = true;
            var alerts = check("Avisar batería baja", Settings.BatteryAlerts, mi => mi.Checked = BatteryAlerts.Enabled = Settings.BatteryAlerts = !mi.Checked);
            var startup = new System.Windows.Forms.MenuItem("Iniciar con Windows");
            startup.Click += (s, e) => { Settings.StartWithWindows = !startup.Checked; startup.Checked = Settings.StartWithWindows; };
            var menu = new System.Windows.Forms.ContextMenu(new[] {
                new System.Windows.Forms.MenuItem("Abrir mezclador", (s, e) => open()) { DefaultItem = true },
                new System.Windows.Forms.MenuItem("-"),
                panels, close, alerts, startup,
                new System.Windows.Forms.MenuItem("-"),
                new System.Windows.Forms.MenuItem("Conectar Spotify…", (s, e) => connect()),
                new System.Windows.Forms.MenuItem("Salir", (s, e) => quit()) });
            menu.Popup += (s, e) => startup.Checked = Settings.StartWithWindows;   // por si lo cambiaste desde Windows
            return menu;
        }

        [STAThread]
        static void Main()
        {
            bool created;
            var mutex = new System.Threading.Mutex(true, "KnobMixer_SingleInstance", out created);
            if (!created) return;

            Settings.Load();
            BatteryAlerts.Enabled = Settings.BatteryAlerts;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var win = new MixerWindow();
            var spot = new SpotifyWindow();
            var bt = new BtWindow();
            var perf = new PerfWindow();
            var notes = new NotesWindow();
            notes.Poke = () => win.Poke();
            perf.TaskManagerOpened = () => win.Close2();
            foreach (var extra in new Window[] { perf, notes })
                extra.MouseMove += (s, e) => { if (win.IsOpen) win.Poke(); };
            int panel = 0; // 0 mezclador, 1 Spotify, 2 Bluetooth
            bool spotFocus = false, btFocus = false;
            spot.Poke = () => win.Poke();
            bt.Poke = () => win.Poke();
            Func<int, bool> shown = p => p == 0 || (p == 1 && Settings.ShowSpotify) || (p == 2 && Settings.ShowBluetooth);
            Func<int, int, int> nextPanel = (p, dir) => { for (int q = p + dir; q >= 0 && q <= 2; q += dir) if (shown(q)) return q; return p; };
            Action<int> setPanel = p => { panel = shown(p) ? Math.Max(0, Math.Min(2, p)) : 0; spotFocus = panel == 1; btFocus = panel == 2; spot.SetFocused(spotFocus); bt.SetFocused(btFocus); };
            Action<bool> focus = f => setPanel(f ? 1 : 0);
            // Mouse: al pasar por encima de un panel, ese panel toma el foco y se reinicia el cierre automatico
            var panels = new Window[] { win, spot, bt };
            for (int pi = 0; pi < 3; pi++)
            {
                int pidx = pi;
                panels[pi].MouseEnter += (s, e) => { if (win.IsOpen) { setPanel(pidx); win.Poke(); } };
                panels[pi].MouseMove += (s, e) => { if (win.IsOpen) win.Poke(); };
            }
            Func<int, int, int> panelAt = (x, y) =>
            {
                for (int pi = 2; pi >= 0; pi--)
                {
                    if (!panels[pi].IsVisible) continue;
                    var h = new System.Windows.Interop.WindowInteropHelper(panels[pi]).Handle;
                    RECT rc; if (h != IntPtr.Zero && GetWindowRect(h, out rc) && x >= rc.L && x < rc.R && y >= rc.T && y < rc.B) return pi;
                }
                return -1;
            };
            // ¿el mouse esta encima de alguna ventana de MineHub?
            var everyWin = new Window[] { win, spot, bt, perf, notes };
            Func<bool> mouseOverHub = () =>
            {
                POINT p; if (!GetCursorPos(out p)) return false;
                foreach (var w in everyWin)
                {
                    if (!w.IsVisible) continue;
                    var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                    RECT rc; if (h != IntPtr.Zero && GetWindowRect(h, out rc) && p.X >= rc.L && p.X < rc.R && p.Y >= rc.T && p.Y < rc.B) return true;
                }
                return false;
            };
            bool typingElsewhere = false;   // escribiste algo en otra app con el menu abierto: tus teclas ya no se tocan
            Battery.Start();
            win.Opened += () =>
            {
                var wa = win.Area;
                double col = wa.Right - 360 - 18 - 12;          // borde derecho de la columna Spotify / Bluetooth
                double y = wa.Top + 18;
                if (Settings.ShowPerf) perf.Open2(wa.Left + 18, wa.Top + 18);           // arriba a la izquierda de la pantalla
                if (Settings.ShowSpotify) { spot.Open2(col, y); y += spot.ActualHeight + 12; }
                if (Settings.ShowBluetooth) bt.Open2(col, y);
                if (Settings.ShowNotes) notes.Open2(wa.Left + 18, wa.Bottom - 18);       // abajo a la izquierda de la pantalla
                setPanel(0);
                typingElsewhere = false;
                Battery.Wake();
            };
            win.Closed += () => { spot.Close2(); bt.Close2(); perf.Close2(); notes.Close2(); Battery.MenuOpen = false; };
            Action connect = () =>
            {
                string cid = SpotifyApi.SavedClientId;
                if (cid == null)
                {
                    cid = Microsoft.VisualBasic.Interaction.InputBox(
                        "1. Entra a developer.spotify.com/dashboard y crea una app\n" +
                        "2. Redirect URI:  " + SpotifyApi.Redirect + "\n" +
                        "3. Marca 'Web API' y guarda\n4. Copia el Client ID y pégalo aquí:",
                        "Conectar Spotify", "").Trim();
                    if (cid == "") return;
                }
                spot.Flash("Abriendo el navegador…");
                System.Threading.Tasks.Task.Run(() =>
                {
                    string err = SpotifyApi.Login(cid);
                    app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (err == null) { spot.Flash("✅ Spotify conectado"); spot.Reconnected(); }
                        else System.Windows.MessageBox.Show("No se pudo conectar Spotify:\n" + err, "KnobMixer");
                    }));
                });
            };
            spot.ConnectRequested = () => app.Dispatcher.BeginInvoke(connect);

            var tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location),
                Text = "MineHub (Ctrl+Shift+BloqMayus)",
                Visible = true,
                ContextMenu = TrayMenu(() => win.Open2(), connect, () => app.Shutdown())
            };
            BatteryAlerts.Notify = (title, text) => app.Dispatcher.BeginInvoke(new Action(() =>
                tray.ShowBalloonTip(8000, title, text, System.Windows.Forms.ToolTipIcon.Warning)));
            Battery.Updated += BatteryAlerts.Check;   // llega desde el hilo de la bateria, no bloquea la interfaz
            tray.MouseClick += (s, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) win.Open2(); };
            app.Exit += (s, e) => { tray.Visible = false; tray.Dispose(); };

            KeyHook.OnKeyDown = vk =>
            {
                if (vk == VK_CAPITAL && KeyHook.Down(VK_CONTROL) && KeyHook.Down(VK_SHIFT))
                {
                    KeyHook.Swallowed.Add(vk);
                    app.Dispatcher.BeginInvoke(new Action(() => { if (win.IsOpen) win.Close2(); else win.Open2(); }));
                    return true;
                }
                if (!win.IsOpen) return false; // menu cerrado: la rueda controla el volumen general como siempre
                if (notes.Editing)
                {
                    // escribiendo en las notas: todas las teclas van al texto; Esc solo termina de escribir
                    if (vk != VK_ESCAPE) return false;
                    KeyHook.Swallowed.Add(vk);
                    app.Dispatcher.BeginInvoke(new Action(() => notes.StopEditing()));
                    return true;
                }
                // Espacio, Enter, flechas, Esc, N, B, + son teclas de escribir: si estas escribiendo en otra app,
                // solo se usan con el mouse encima de un panel. La perilla (teclas de volumen) siempre funciona.
                if (!IsKnobKey(vk) && !IsModifier(vk))
                {
                    if (mouseOverHub()) typingElsewhere = false;
                    else if (typingElsewhere) return false;
                }
                Action act = null;
                bool ctrl = KeyHook.Down(VK_CONTROL);
                if (vk == 0x25) act = () => setPanel(nextPanel(panel, 1));   // flecha izquierda: mezclador -> Spotify -> Bluetooth
                else if (vk == 0x27) act = () => setPanel(nextPanel(panel, -1)); // flecha derecha: de vuelta
                else if (btFocus)
                {
                    if (bt.PairOpen) switch (vk)   // panelito "Agregar dispositivo" abierto
                    {
                        case VK_VOL_UP: case VK_UP: act = () => bt.Pair.Move(-1); break;
                        case VK_VOL_DOWN: case VK_DOWN: act = () => bt.Pair.Move(1); break;
                        case VK_VOL_MUTE: case 0x20: case 0x0D: act = () => bt.Pair.Activate(); break;
                        case VK_ESCAPE: act = () => bt.Pair.Escape(); break;   // Esc cierra solo el panelito
                        case 0xBB: case 0x6B: act = () => bt.OpenPair(); break; // + otra vez: cerrar
                    }
                    else switch (vk)
                    {
                        case VK_VOL_UP: case VK_UP: act = () => bt.Move(-1); break;
                        case VK_VOL_DOWN: case VK_DOWN: act = () => bt.Move(1); break;
                        case VK_VOL_MUTE: case 0x20: case 0x0D: act = () => bt.Activate(); break;
                        case 0xBB: case 0x6B: act = () => bt.OpenPair(); break; // tecla + : agregar dispositivo
                        case VK_ESCAPE: act = () => win.Close2(); break;
                    }
                    if (act != null) { var a1 = act; act = () => { win.Poke(); a1(); }; }
                }
                else if (spotFocus)
                {
                    switch (vk)
                    {
                        case VK_VOL_UP: act = ctrl ? (Action)(() => spot.Next()) : () => spot.Move(-1); break;
                        case VK_VOL_DOWN: act = ctrl ? (Action)(() => spot.Prev()) : () => spot.Move(1); break;
                        case VK_UP: act = () => spot.Move(-1); break;
                        case VK_DOWN: act = () => spot.Move(1); break;
                        case VK_VOL_MUTE: act = () => spot.PlayPause(); break;
                        case 0x20: case 0x0D: act = () => spot.PlaySelected(); break;
                        case 0x4E: act = () => spot.Next(); break;  // N
                        case 0x42: act = () => spot.Prev(); break;  // B
                        case VK_ESCAPE: act = () => win.Close2(); break;
                    }
                    if (act != null) { var a0 = act; act = () => { win.Poke(); a0(); }; }
                }
                else switch (vk)
                {
                    case VK_VOL_UP: act = () => win.Step(STEP); break;
                    case VK_VOL_DOWN: act = () => win.Step(-STEP); break;
                    case VK_VOL_MUTE: act = () => win.ToggleMute(); break;
                    case VK_DOWN: act = () => win.Move(1); break;
                    case VK_UP: act = () => win.Move(-1); break;
                    case 0x20: case 0x0D: act = () => win.PlayPause(); break; // Espacio / Enter
                    case VK_ESCAPE: act = () => win.Close2(); break;
                }
                if (act == null) { if (!IsKnobKey(vk) && !IsModifier(vk)) typingElsewhere = true; return false; }
                KeyHook.Swallowed.Add(vk);
                app.Dispatcher.BeginInvoke(act);
                return true;
            };
            KeyHook.OnWheel = (delta, mx, my) =>
            {
                if (!win.IsOpen || delta == 0) return false;
                if (notes.Contains(mx, my)) { win.Poke(); return false; } // sobre las notas la rueda desplaza el texto
                bool ctrl = KeyHook.Down(VK_CONTROL);
                int dir = delta > 0 ? 1 : -1;
                app.Dispatcher.BeginInvoke(new Action(() =>
                {
                    int under = panelAt(mx, my);
                    if (under >= 0 && under != panel) setPanel(under); // la rueda actua sobre el panel bajo el cursor
                    if (btFocus) { win.Poke(); if (bt.PairOpen) bt.Pair.Move(-dir); else bt.Move(-dir); }
                    else if (spotFocus) { win.Poke(); if (ctrl) { if (dir > 0) spot.Next(); else spot.Prev(); } else spot.Move(-dir); }
                    else if (ctrl) win.Step(STEP * dir);   // Ctrl + rueda: volumen de la app seleccionada
                    else win.Move(-dir);              // rueda: moverse entre apps
                }));
                return true;
            };
            KeyHook.Install();
            var hookWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            hookWatch.Tick += (s, e) => { if (!win.IsOpen) KeyHook.Reinstall(); };
            hookWatch.Start();
            // Calentamiento: abre y cierra todo una vez, invisible, para que la primera apertura real sea instantanea
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                var all = new Window[] { win, spot, bt, perf, notes };
                foreach (var w in all) w.Opacity = 0;
                win.Open2();
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                t.Tick += (s, e) =>
                {
                    t.Stop();
                    win.Close2();
                    var t2 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                    t2.Tick += (s2, e2) => { t2.Stop(); foreach (var w in all) w.Opacity = 1; Mem.KeepResident(); };
                    t2.Start();
                };
                t.Start();
            }), DispatcherPriority.ApplicationIdle);
            app.Run();
            GC.KeepAlive(mutex);
        }
    }
}
