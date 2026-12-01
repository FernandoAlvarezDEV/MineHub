// Panels.cs - Rendimiento (arriba a la izquierda) y Notas (abajo a la izquierda)
// Los dos solo existen con el menu abierto, igual que Spotify y Bluetooth.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace KnobMixer
{
    // ================= Lectura de rendimiento (PDH + DXGI + NVML) =================
    class TopApp { public string Name; public double Value; }
    class GpuInfo { public string Name, Luid; public bool Nvidia; public ulong Vram; public double Load; public int Temp = -1; public List<TopApp> Top; }
    class PerfSnapshot
    {
        public double Cpu, CpuGhz, MemUsed, MemTotal; public int CpuTemp = -1;
        public List<GpuInfo> Gpus = new List<GpuInfo>();
        public List<TopApp> TopCpu, TopRam;   // solo se llenan si WantTop (mouse encima de un anillo)
    }

    static class Perf
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string src, IntPtr user, out IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr c);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr q);
        [StructLayout(LayoutKind.Explicit)] struct FmtValue { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double D; }
        [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr c, uint fmt, IntPtr type, out FmtValue v);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArray(IntPtr c, uint fmt, ref uint size, out uint count, IntPtr buf);
        const uint FMT = 0x200 | 0x8000; // double, sin tope de 100

        [StructLayout(LayoutKind.Sequential)]
        class MemStat { public uint Length = 64, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MemStat m);

        // NVML viene con el driver de NVIDIA (System32\nvml.dll): da la temperatura sin abrir procesos
        [DllImport("nvml.dll")] static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr dev);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint t);

        static IntPtr q, cCpu, cPerf, cFreq, cGpu, cTherm, qProc, cProcCpu, cProcRam;
        static DateTime procAt;
        public static bool WantTop;   // leer por proceso cuesta algo mas: solo mientras el mouse esta encima de un anillo
        static readonly Dictionary<int, string> pidNames = new Dictionary<int, string>();
        static List<GpuInfo> gpus = new List<GpuInfo>();
        static bool ready, nvmlOk;
        static IntPtr nvDev;
        static readonly object gate = new object();

        static IntPtr Add(string path) { return Add(q, path); }
        static IntPtr Add(IntPtr query, string path)
        {
            IntPtr c;
            return PdhAddEnglishCounter(query, path, IntPtr.Zero, out c) == 0 ? c : IntPtr.Zero;
        }

        static void Init()
        {
            if (ready) return;
            ready = true;
            if (PdhOpenQuery(null, IntPtr.Zero, out q) == 0)
            {
                cCpu = Add(@"\Processor Information(_Total)\% Processor Utility");   // el mismo % que el Administrador de tareas
                if (cCpu == IntPtr.Zero) cCpu = Add(@"\Processor(_Total)\% Processor Time");
                cPerf = Add(@"\Processor Information(_Total)\% Processor Performance");
                cFreq = Add(@"\Processor Information(_Total)\Processor Frequency");
                cGpu = Add(@"\GPU Engine(*)\Utilization Percentage");
                cTherm = Add(@"\Thermal Zone Information(*)\Temperature");
                PdhCollectQueryData(q);
            }
            else q = IntPtr.Zero;
            // consulta aparte para los procesos: solo se lee con el mouse encima de un anillo
            if (PdhOpenQuery(null, IntPtr.Zero, out qProc) == 0)
            {
                cProcCpu = Add(qProc, @"\Process(*)\% Processor Time");
                cProcRam = Add(qProc, @"\Process(*)\Working Set - Private");
            }
            else qProc = IntPtr.Zero;
            gpus = Gpu.Adapters();
            try { nvmlOk = nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out nvDev) == 0; } catch { nvmlOk = false; }
        }

        static double Val(IntPtr c)
        {
            if (c == IntPtr.Zero) return 0;
            FmtValue v;
            return PdhGetFormattedCounterValue(c, FMT, IntPtr.Zero, out v) == 0 && v.Status <= 1 ? v.D : 0;
        }

        static List<KeyValuePair<string, double>> Many(IntPtr c)
        {
            var res = new List<KeyValuePair<string, double>>();
            if (c == IntPtr.Zero) return res;
            uint size = 0, count;
            PdhGetFormattedCounterArray(c, FMT, ref size, out count, IntPtr.Zero);
            if (size == 0) return res;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(c, FMT, ref size, out count, buf) != 0) return res;
                int stride = IntPtr.Size + 16; // nombre + PDH_FMT_COUNTERVALUE
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = new IntPtr(buf.ToInt64() + i * stride);
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                    uint status = (uint)Marshal.ReadInt32(item, IntPtr.Size);
                    double d = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, IntPtr.Size + 8));
                    if (status <= 1 && name != null) res.Add(new KeyValuePair<string, double>(name, d));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return res;
        }

        // "chrome#3" -> "chrome"; se suman todas las instancias de la misma app
        static Dictionary<string, double> GroupByName(List<KeyValuePair<string, double>> items)
        {
            var d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in items)
            {
                string n = kv.Key; int h = n.IndexOf('#'); if (h > 0) n = n.Substring(0, h);
                if (n == "_Total" || n == "Idle" || n == "System" || n == "Memory Compression") continue;
                double cur; d.TryGetValue(n, out cur); d[n] = cur + kv.Value;
            }
            return d;
        }

        static List<TopApp> Top(Dictionary<string, double> d, double div)
        {
            return d.Where(kv => kv.Value / div > 0.05).OrderByDescending(kv => kv.Value).Take(3)
                    .Select(kv => new TopApp { Name = kv.Key, Value = kv.Value / div }).ToList();
        }

        static int PidOf(string inst)   // "pid_1234_luid_..."
        {
            int i = inst.IndexOf("pid_", StringComparison.OrdinalIgnoreCase); if (i < 0) return 0;
            int j = inst.IndexOf('_', i + 4); int pid;
            return int.TryParse(inst.Substring(i + 4, (j > 0 ? j : inst.Length) - i - 4), out pid) ? pid : 0;
        }

        static string NameOfPid(int pid)
        {
            string n;
            if (pidNames.TryGetValue(pid, out n)) return n;
            try { using (var p = System.Diagnostics.Process.GetProcessById(pid)) n = p.ProcessName; } catch { n = "pid " + pid; }
            if (pidNames.Count > 500) pidNames.Clear();
            pidNames[pid] = n;
            return n;
        }

        public static PerfSnapshot Sample()
        {
            lock (gate)
            {
                Init();
                var s = new PerfSnapshot();
                if (q != IntPtr.Zero) PdhCollectQueryData(q);
                s.Cpu = Math.Max(0, Math.Min(100, Val(cCpu)));
                double perf = Val(cPerf), freq = Val(cFreq);
                s.CpuGhz = freq * (perf > 0 ? perf : 100) / 100.0 / 1000.0;

                var m = new MemStat();
                if (GlobalMemoryStatusEx(m))
                {
                    s.MemTotal = m.TotalPhys / 1073741824.0;
                    s.MemUsed = (m.TotalPhys - m.AvailPhys) / 1073741824.0;
                }

                if (WantTop && qProc != IntPtr.Zero)
                {
                    // el % de CPU sale de comparar dos lecturas: si la anterior es vieja, se toma otra antes
                    if ((DateTime.Now - procAt).TotalSeconds > 3) { PdhCollectQueryData(qProc); System.Threading.Thread.Sleep(300); }
                    PdhCollectQueryData(qProc); procAt = DateTime.Now;
                    s.TopCpu = Top(GroupByName(Many(cProcCpu)), Environment.ProcessorCount);
                    s.TopRam = Top(GroupByName(Many(cProcRam)), 1);
                }

                // GPU: como el Administrador de tareas -> por motor se suman los procesos; la GPU marca el motor mas ocupado
                var engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                var perPid = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);   // "luid..motor|pid" -> %
                foreach (var kv in Many(cGpu))
                {
                    string n = kv.Key;
                    int iL = n.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                    int iT = n.IndexOf("_engtype", StringComparison.OrdinalIgnoreCase);
                    if (iL < 0) continue;
                    string key = n.Substring(iL, (iT > iL ? iT : n.Length) - iL);
                    double cur; engines.TryGetValue(key, out cur);
                    engines[key] = cur + kv.Value;
                    if (WantTop && kv.Value > 0.05)
                    {
                        int pid = PidOf(n);
                        string pk = n.Substring(iL) + "|" + pid;   // un motor concreto de una GPU, de un proceso
                        perPid.TryGetValue(pk, out cur); perPid[pk] = cur + kv.Value;
                    }
                }
                foreach (var g in gpus)
                {
                    double best = 0;
                    foreach (var e in engines) if (e.Key.StartsWith(g.Luid, StringComparison.OrdinalIgnoreCase) && e.Value > best) best = e.Value;
                    var copy = new GpuInfo { Name = g.Name, Luid = g.Luid, Nvidia = g.Nvidia, Vram = g.Vram, Load = Math.Min(100, best) };
                    if (WantTop)
                    {
                        // por proceso: el motor que mas usa (igual que la columna GPU del Administrador de tareas)
                        var byApp = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                        foreach (var e in perPid)
                        {
                            if (!e.Key.StartsWith(g.Luid, StringComparison.OrdinalIgnoreCase)) continue;
                            string app = NameOfPid(int.Parse(e.Key.Split('|')[1]));
                            double cur; byApp.TryGetValue(app, out cur);
                            byApp[app] = Math.Max(cur, Math.Min(100, e.Value));
                        }
                        copy.Top = Top(byApp, 1);
                    }
                    if (g.Nvidia && nvmlOk)
                    {
                        uint t;
                        try { if (nvmlDeviceGetTemperature(nvDev, 0, out t) == 0 && t > 0 && t < 130) copy.Temp = (int)t; } catch { }
                    }
                    s.Gpus.Add(copy);
                }

                // Temperatura ACPI (sin permisos de admin). Solo se muestra si da un valor creible.
                double kmax = 0;
                foreach (var kv in Many(cTherm)) if (kv.Value > kmax) kmax = kv.Value;
                double c = kmax - 273.15;
                if (kmax > 0 && c > 20 && c < 110) s.CpuTemp = (int)Math.Round(c);
                return s;
            }
        }
    }

    // Nombres y LUID de las tarjetas graficas (DXGI)
    static class Gpu
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct AdapterDesc1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow; public int LuidHigh;
            public uint Flags;
        }

        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIFactory1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint i, out IDXGIAdapter1 a);
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIAdapter1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out AdapterDesc1 d);
        }

        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object f);

        public static string Short(string s)
        {
            if (s == null) return "GPU";
            foreach (var junk in new[] { "(R)", "(TM)", "(tm)", "NVIDIA ", "GeForce ", "AMD ", "Laptop GPU", " Graphics", " GPU" })
                s = s.Replace(junk, " ");
            s = string.Join(" ", s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            return s.Length == 0 ? "GPU" : s;
        }

        public static List<GpuInfo> Adapters()
        {
            var list = new List<GpuInfo>();
            try
            {
                Guid g = typeof(IDXGIFactory1).GUID; object o;
                if (CreateDXGIFactory1(ref g, out o) != 0) return list;
                var f = (IDXGIFactory1)o;
                for (uint i = 0; i < 16; i++)
                {
                    IDXGIAdapter1 a;
                    if (f.EnumAdapters1(i, out a) != 0) break;
                    AdapterDesc1 d;
                    if (a.GetDesc1(out d) == 0 && (d.Flags & 2) == 0 && d.VendorId != 0x1414)   // sin adaptadores por software
                    {
                        string luid = string.Format("luid_0x{0:X8}_0x{1:X8}", d.LuidHigh, d.LuidLow);
                        if (!list.Any(x => x.Luid == luid))
                            list.Add(new GpuInfo { Name = Short(d.Description), Luid = luid, Nvidia = d.VendorId == 0x10DE, Vram = d.DedicatedVideoMemory.ToUInt64() });
                    }
                    Marshal.ReleaseComObject(a);
                }
                Marshal.ReleaseComObject(f);
            }
            catch { }
            // Integrada primero (GPU 0), dedicada despues (GPU 1), como en el Administrador de tareas
            return list.OrderBy(x => x.Vram).ToList();
        }
    }

    // ================= Movimiento estilo macOS =================
    // Resorte criticamente amortiguado: arranca rapido y se asienta suave, sin rebotes ni tambaleos.
    static class Motion
    {
        class SpringEase : EasingFunctionBase
        {
            public SpringEase() { EasingMode = EasingMode.EaseIn; }   // EaseIn = usar la curva tal cual
            protected override double EaseInCore(double t)
            {
                const double w = 9;
                return 1 - (1 + w * t) * Math.Exp(-w * t) + t * (1 + w) * Math.Exp(-w);   // 0 -> 1 exacto
            }
            protected override Freezable CreateInstanceCore() { return new SpringEase(); }
        }
        static T F<T>(T f) where T : Freezable { f.Freeze(); return f; }
        public static readonly IEasingFunction Spring = F(new SpringEase());
        public static readonly IEasingFunction Out = F(new CubicEase { EasingMode = EasingMode.EaseOut });
        public static readonly IEasingFunction In = F(new CubicEase { EasingMode = EasingMode.EaseIn });

        // Aparecer: fundido + 96 % -> 100 % + unos pocos px. ~0,35 s
        public static void Show(UIElement root, ScaleTransform scale, TranslateTransform slide, double dx, double dy, int delayMs)
        {
            var begin = TimeSpan.FromMilliseconds(delayMs);
            var dur = TimeSpan.FromMilliseconds(360);
            root.Opacity = 0;
            root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { BeginTime = begin, EasingFunction = Out });
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, dur) { BeginTime = begin, EasingFunction = Spring });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, dur) { BeginTime = begin, EasingFunction = Spring });
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, dur) { BeginTime = begin, EasingFunction = Spring });
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, dur) { BeginTime = begin, EasingFunction = Spring });
        }

        // Desaparecer: rapido (0,15 s), apenas se encoge
        public static void Hide(UIElement root, ScaleTransform scale, TranslateTransform slide, double dx, double dy, Action done)
        {
            var dur = TimeSpan.FromMilliseconds(150);
            var fade = new DoubleAnimation(0, dur) { EasingFunction = In };
            fade.Completed += (s, e) => done();
            root.BeginAnimation(UIElement.OpacityProperty, fade);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.98, dur) { EasingFunction = In });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.98, dur) { EasingFunction = In });
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, dur) { EasingFunction = In });
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, dur) { EasingFunction = In });
        }
    }

    // ================= Panel de rendimiento (arriba a la izquierda) =================
    class PerfWindow : Window
    {
        public const double PW = 360, PH = 128;
        const double Ring = 58, Thick = 5;
        Border root;
        UniformGrid grid;
        TranslateTransform slide = new TranslateTransform();
        ScaleTransform scale = new ScaleTransform(1, 1);
        DispatcherTimer poll, anim;
        bool open, busy;
        List<Tile> tiles = new List<Tile>();
        static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        class Tile
        {
            public System.Windows.Shapes.Path Arc; public SolidColorBrush ArcBrush; public System.Windows.Media.Effects.DropShadowEffect Glow;
            public TextBlock Value, Label, Sub; public Border Badge; public TextBlock BadgeText;
            public double Cur, Target; public string Suffix = "%";
            public FrameworkElement Host;
        }

        // Globo "lo que mas usa" al pasar el mouse por un anillo
        Popup tip;
        StackPanel tipRows;
        TextBlock tipTitle;
        int hover = -1;
        PerfSnapshot last;
        public Action TaskManagerOpened = () => { };

        public PerfWindow()
        {
            Title = "MineHub Rendimiento";
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
            ShowInTaskbar = false; ShowActivated = false; Topmost = true;
            Width = PW; Height = PH;
            Background = Brushes.Transparent;

            grid = new UniformGrid { Rows = 1, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };

            var gloss = new Border
            {
                CornerRadius = new CornerRadius(30), IsHitTestVisible = false,
                Background = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(70, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(12, 255, 255, 255), 0.35),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.65),
                    new GradientStop(Color.FromArgb(20, 255, 255, 255), 1) }, new Point(0, 0), new Point(0.3, 1))
            };
            var g = new Grid();
            g.Children.Add(gloss); g.Children.Add(grid);
            root = new Border
            {
                CornerRadius = new CornerRadius(30),
                Background = new LinearGradientBrush(Color.FromArgb(205, 28, 28, 34), Color.FromArgb(215, 14, 14, 18), 90),
                BorderThickness = new Thickness(2.5),
                BorderBrush = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(120, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(55, 255, 255, 255), 0.5),
                    new GradientStop(Color.FromArgb(95, 255, 255, 255), 1) }, new Point(0, 0), new Point(1, 1)),
                Child = g, RenderTransformOrigin = new Point(0, 0)
            };
            root.SizeChanged += (s, e) => g.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width - 5, e.NewSize.Height - 5), 27, 27);
            var tg = new TransformGroup(); tg.Children.Add(scale); tg.Children.Add(slide);
            root.RenderTransform = tg;
            Content = root;

            poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            poll.Tick += (s, e) => Refresh();
            anim = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            anim.Tick += (s, e) => Animate();
            SourceInitialized += (s, e) => Glass.Apply(this);
        }

        Tile MakeTile(string label)
        {
            var t = new Tile();
            var track = new Ellipse { Width = Ring, Height = Ring, StrokeThickness = Thick, Stroke = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)) };
            t.ArcBrush = new SolidColorBrush(Color.FromArgb(240, 255, 255, 255));
            t.Glow = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 0, Opacity = 0.55, Color = Colors.White };
            t.Arc = new System.Windows.Shapes.Path { Width = Ring, Height = Ring, Stroke = t.ArcBrush, StrokeThickness = Thick, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            t.Value = new TextBlock
            {
                Foreground = Brushes.White, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Text = "–",
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            t.BadgeText = new TextBlock { FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
            t.Badge = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(5, 1, 5, 1), Child = t.BadgeText,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -6, -14, 0), Visibility = Visibility.Collapsed,
                BorderThickness = new Thickness(1), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1)
            };
            var ring = new Grid { Width = Ring, Height = Ring, HorizontalAlignment = HorizontalAlignment.Center };
            ring.Children.Add(track); ring.Children.Add(t.Arc); ring.Children.Add(t.Value); ring.Children.Add(t.Badge);

            t.Label = new TextBlock
            {
                Text = label, FontSize = 10, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), Margin = new Thickness(0, 7, 0, 0)
            };
            t.Sub = new TextBlock
            {
                FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)), Margin = new Thickness(2, 1, 2, 0), Text = " "
            };
            var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            col.Children.Add(ring); col.Children.Add(t.Label); col.Children.Add(t.Sub);
            int idx = tiles.Count;
            col.MouseEnter += (s, e) => { hover = idx; Perf.WantTop = true; ShowTip(); Refresh(); };
            col.MouseLeave += (s, e) => { if (hover == idx) { hover = -1; Perf.WantTop = false; tip.IsOpen = false; } };
            col.MouseLeftButtonUp += (s, e) => OpenTaskManager();
            t.Host = col;
            grid.Children.Add(col);
            tiles.Add(t);
            return t;
        }

        void BuildTip()
        {
            tipTitle = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), Margin = new Thickness(0, 0, 0, 5) };
            tipRows = new StackPanel();
            var body = new StackPanel(); body.Children.Add(tipTitle); body.Children.Add(tipRows);
            tip = new Popup
            {
                AllowsTransparency = true, Placement = PlacementMode.Bottom, StaysOpen = true, PopupAnimation = PopupAnimation.Fade,
                Child = new Border
                {
                    Width = 200, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 9, 12, 10), Margin = new Thickness(0, 6, 0, 0),
                    Background = new SolidColorBrush(Color.FromArgb(235, 22, 22, 28)), BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), Child = body
                }
            };
        }

        void ShowTip()
        {
            if (hover < 0 || hover >= tiles.Count) return;
            if (tip == null) BuildTip();
            var host = tiles[hover].Host;
            tip.PlacementTarget = host;
            // centrado bajo el anillo, sin salirse de los bordes del panel
            double x = host.TranslatePoint(new Point(0, 0), root).X, off = (host.ActualWidth - 200) / 2;
            tip.HorizontalOffset = Math.Max(-x + 6, Math.Min(off, root.ActualWidth - 6 - 200 - x));
            List<TopApp> top = null; string what = "CPU";
            if (last != null)
            {
                if (hover == 0) top = last.TopCpu;
                else if (hover == 1) { top = last.TopRam; what = "RAM"; }
                else if (hover - 2 < last.Gpus.Count) { top = last.Gpus[hover - 2].Top; what = "GPU " + (hover - 2); }
            }
            else if (hover == 1) what = "RAM";
            else if (hover > 1) what = "GPU " + (hover - 2);
            tipTitle.Text = "MÁS " + what + "  ·  clic: Administrador de tareas";
            tipRows.Children.Clear();
            if (top == null) tipRows.Children.Add(TipRow("Midiendo…", ""));
            else if (top.Count == 0) tipRows.Children.Add(TipRow("Nada en uso", ""));
            else foreach (var a in top) tipRows.Children.Add(TipRow(a.Name, hover == 1 ? Size(a.Value) : Math.Round(a.Value) + "%"));
            tip.IsOpen = true;
        }

        static string Size(double bytes)
        {
            double mb = bytes / 1048576.0;
            return mb >= 1024 ? (mb / 1024).ToString("0.0") + " GB" : Math.Round(mb) + " MB";
        }

        static FrameworkElement TipRow(string name, string value)
        {
            var g = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var v = new TextBlock { Text = value, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(10, 0, 0, 0) };
            DockPanel.SetDock(v, Dock.Right);
            g.Children.Add(v);
            g.Children.Add(new TextBlock { Text = name, FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), TextTrimming = TextTrimming.CharacterEllipsis });
            return g;
        }

        void OpenTaskManager()
        {
            try { System.Diagnostics.Process.Start("taskmgr.exe"); } catch { }
            TaskManagerOpened();
        }

        static Geometry ArcGeo(double frac)
        {
            frac = Math.Max(0, Math.Min(0.9999, frac));
            if (frac < 0.004) return Geometry.Empty;
            double r = (Ring - Thick) / 2, c = Ring / 2;
            double a = frac * 2 * Math.PI - Math.PI / 2;
            var fig = new PathFigure { StartPoint = new Point(c, c - r), IsClosed = false };
            fig.Segments.Add(new ArcSegment(new Point(c + r * Math.Cos(a), c + r * Math.Sin(a)), new Size(r, r), 0, frac > 0.5, SweepDirection.Clockwise, true));
            var g = new PathGeometry(); g.Figures.Add(fig); g.Freeze();
            return g;
        }

        // Blanco normal, ambar si va cargado, rojo si esta al limite
        static Color Level(double p, double warn, double crit)
        {
            if (p >= crit) return Color.FromRgb(255, 95, 95);
            if (p >= warn) return Color.FromRgb(255, 190, 80);
            return Color.FromArgb(240, 255, 255, 255);
        }

        static Color TempColor(int t)
        {
            if (t >= 80) return Color.FromRgb(255, 95, 95);
            if (t >= 65) return Color.FromRgb(255, 190, 80);
            return Color.FromRgb(110, 225, 150);
        }

        void SetLevel(Tile t, Color c)
        {
            if (t.ArcBrush.Color == c) return;
            t.ArcBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, TimeSpan.FromMilliseconds(400)));
            t.Glow.Color = c;
        }

        void SetBadge(Tile t, int temp)
        {
            if (temp < 0) { t.Badge.Visibility = Visibility.Collapsed; return; }
            var c = TempColor(temp);
            bool fresh = t.Badge.Visibility != Visibility.Visible;
            t.BadgeText.Text = temp + "°";
            t.BadgeText.Foreground = new SolidColorBrush(c);
            t.Badge.Background = new SolidColorBrush(Color.FromArgb(225, 22, 22, 28));
            t.Badge.BorderBrush = new SolidColorBrush(Color.FromArgb(150, c.R, c.G, c.B));
            t.Badge.ToolTip = "Temperatura: " + temp + " °C";
            t.Badge.Visibility = Visibility.Visible;
            if (fresh)
            {
                var st = (ScaleTransform)t.Badge.RenderTransform;
                var pop = new DoubleAnimation(0.7, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = Motion.Spring };
                st.BeginAnimation(ScaleTransform.ScaleXProperty, pop); st.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
        }

        void Refresh()
        {
            if (busy) return;
            busy = true;
            Task.Run(() =>
            {
                PerfSnapshot s = null;
                try { s = Perf.Sample(); } catch { }
                Dispatcher.BeginInvoke(new Action(() => { busy = false; if (s != null && open) Apply(s); }));
            });
        }

        void Apply(PerfSnapshot s)
        {
            last = s;
            if (hover >= 0) ShowTip();
            int want = 2 + s.Gpus.Count;
            if (tiles.Count != want)
            {
                grid.Children.Clear(); tiles.Clear();
                MakeTile("CPU");
                MakeTile("RAM");
                for (int i = 0; i < s.Gpus.Count; i++) MakeTile("GPU " + i);
                grid.Columns = want;
            }
            // CPU
            tiles[0].Target = s.Cpu;
            tiles[0].Sub.Text = s.CpuGhz > 0.1 ? s.CpuGhz.ToString("0.00") + " GHz" : " ";
            SetLevel(tiles[0], Level(s.Cpu, 70, 90));
            SetBadge(tiles[0], s.CpuTemp);
            // RAM
            double mp = s.MemTotal > 0 ? s.MemUsed / s.MemTotal * 100 : 0;
            tiles[1].Target = mp;
            tiles[1].Sub.Text = s.MemUsed.ToString("0.0") + " / " + s.MemTotal.ToString("0.0") + " GB";
            SetLevel(tiles[1], Level(mp, 85, 95));
            // GPUs
            for (int i = 0; i < s.Gpus.Count; i++)
            {
                var t = tiles[2 + i]; var gp = s.Gpus[i];
                t.Target = gp.Load;
                t.Sub.Text = gp.Name;
                t.Sub.ToolTip = gp.Name;
                SetLevel(t, Level(gp.Load, 70, 90));
                SetBadge(t, gp.Temp);
            }
            if (!anim.IsEnabled) anim.Start();
        }

        void Animate()
        {
            bool moving = false;
            foreach (var t in tiles)
            {
                double d = t.Target - t.Cur;
                if (Math.Abs(d) < 0.15) t.Cur = t.Target; else { t.Cur += d * 0.16; moving = true; }
                t.Arc.Data = ArcGeo(t.Cur / 100.0);
                string txt = Math.Round(t.Cur) + t.Suffix;
                if (t.Value.Text != txt) t.Value.Text = txt;
            }
            if (!moving) anim.Stop();
        }

        public void Open2(double left, double top)
        {
            open = true;
            Show(); UpdateLayout();
            Left = left; Top = top;
            Refresh();
            poll.Start();
            Motion.Show(root, scale, slide, -8, -6, 25);
            // los anillos se llenan desde cero cada vez que abres
            foreach (var t in tiles) { t.Cur = 0; t.Arc.Data = Geometry.Empty; t.Value.Text = "0" + t.Suffix; }   // sin mostrar el valor viejo
            if (tiles.Count > 0) anim.Start();
        }

        public void Close2()
        {
            if (!open) return;
            open = false; poll.Stop();
            hover = -1; Perf.WantTop = false; last = null;
            if (tip != null) tip.IsOpen = false;
            Motion.Hide(root, scale, slide, -6, 0, () => { if (!open) { anim.Stop(); Hide(); } });
        }
    }

    // ================= Bloc de notas (a la izquierda, abajo) =================
    class NotesWindow : Window
    {
        public const double NW = 240, BoxH = 190, BigW = 520, BigH = 470;   // tamano normal y expandido
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

        static readonly string Dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KnobMixer");
        static string FilePath { get { return System.IO.Path.Combine(Dir, "notas.txt"); } }
        static readonly Color Amber = Color.FromRgb(255, 200, 80);

        Border root, focusRing;
        TextBox box;
        TextBlock placeholder, status, count;
        TranslateTransform slide = new TranslateTransform();
        ScaleTransform scale = new ScaleTransform(1, 1);
        DispatcherTimer saveTimer, keepAlive;
        bool open, editing, dirty;
        double baseLeft, anchorBottom;
        bool big;                       // expandida o no (se guarda en ajustes.txt)
        Border expandBtn; TextBlock expandIcon;
        public Action Poke = () => { };
        public bool Editing { get { return editing && open; } }

        public NotesWindow()
        {
            Title = "MineHub Notas";
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
            ShowInTaskbar = false; ShowActivated = false; Topmost = true;
            Width = NW; SizeToContent = SizeToContent.Height;
            Background = Brushes.Transparent;

            // --- cabecera ---
            var icon = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Margin = new Thickness(0, 0, 10, 0),
                Background = new SolidColorBrush(Color.FromArgb(40, 255, 200, 80)),
                Child = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13, Foreground = new SolidColorBrush(Amber), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(new TextBlock { Text = "Notas", Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold });
            status = new TextBlock { Text = "clic para escribir", Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), FontSize = 11 };
            label.Children.Add(status);
            // boton expandir / reducir
            var restBg = Color.FromArgb(34, 255, 255, 255);
            expandIcon = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            expandBtn = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Cursor = Cursors.Hand, ToolTip = "Expandir",
                Background = new SolidColorBrush(restBg), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center, Child = expandIcon,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1)
            };
            expandBtn.MouseEnter += (s, e) => expandBtn.Background = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255));
            expandBtn.MouseLeave += (s, e) => expandBtn.Background = new SolidColorBrush(restBg);
            expandBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; ToggleSize(); };
            var head = new DockPanel { Margin = new Thickness(18, 16, 16, 6) };
            DockPanel.SetDock(icon, Dock.Left); DockPanel.SetDock(expandBtn, Dock.Right);
            head.Children.Add(icon); head.Children.Add(expandBtn); head.Children.Add(label);
            head.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2) { e.Handled = true; ToggleSize(); } };   // doble clic en la cabecera tambien

            // --- hoja ---
            box = new TextBox
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White,
                CaretBrush = new SolidColorBrush(Amber), SelectionBrush = new SolidColorBrush(Amber), SelectionOpacity = 0.35,
                FontSize = 13, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Height = BoxH, Padding = new Thickness(0),
                FocusVisualStyle = null, Cursor = Cursors.IBeam
            };
            placeholder = new TextBlock
            {
                Text = "Escribe aquí lo que no quieras olvidar…", FontSize = 13, IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), Margin = new Thickness(2, 0, 0, 0)
            };
            var sheetGrid = new Grid();
            sheetGrid.Children.Add(box); sheetGrid.Children.Add(placeholder);
            var sheet = new Border
            {
                CornerRadius = new CornerRadius(18), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(10, 4, 10, 0),
                Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)), Child = sheetGrid
            };

            count = new TextBlock
            {
                FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 22, 14), Text = " "
            };

            var stack = new StackPanel();
            stack.Children.Add(head); stack.Children.Add(sheet); stack.Children.Add(count);

            var gloss = new Border
            {
                CornerRadius = new CornerRadius(32), IsHitTestVisible = false,
                Background = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(70, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(10, 255, 255, 255), 0.3),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.65),
                    new GradientStop(Color.FromArgb(20, 255, 255, 255), 1) }, new Point(0, 0), new Point(0.3, 1))
            };
            focusRing = new Border { CornerRadius = new CornerRadius(30), IsHitTestVisible = false, BorderThickness = new Thickness(2), Margin = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(0, Amber.R, Amber.G, Amber.B)) };
            var grid = new Grid();
            grid.Children.Add(gloss); grid.Children.Add(stack); grid.Children.Add(focusRing);
            root = new Border
            {
                CornerRadius = new CornerRadius(32),
                Background = new LinearGradientBrush(Color.FromArgb(205, 28, 28, 34), Color.FromArgb(215, 14, 14, 18), 90),
                BorderThickness = new Thickness(2.5),
                BorderBrush = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(120, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(55, 255, 255, 255), 0.5),
                    new GradientStop(Color.FromArgb(95, 255, 255, 255), 1) }, new Point(0, 0), new Point(1, 1)),
                Child = grid, RenderTransformOrigin = new Point(0, 1)
            };
            root.SizeChanged += (s, e) => grid.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width - 5, e.NewSize.Height - 5), 29, 29);
            var tg = new TransformGroup(); tg.Children.Add(scale); tg.Children.Add(slide);
            root.RenderTransform = tg;
            Content = root;

            // Clic en cualquier parte del panel = empezar a escribir
            root.PreviewMouseLeftButtonDown += (s, e) => { if (expandBtn.IsMouseOver) return; if (!box.IsKeyboardFocusWithin) { CanActivate(true); Activate(); box.Focus(); if (!box.IsMouseOver) box.CaretIndex = box.Text.Length; } };
            box.GotKeyboardFocus += (s, e) => SetEditing(true);
            box.LostKeyboardFocus += (s, e) => SetEditing(false);
            Deactivated += (s, e) => { if (editing) Keyboard.ClearFocus(); };
            box.TextChanged += (s, e) =>
            {
                placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateCount();
                if (!loading) { dirty = true; status.Text = "Escribiendo…"; saveTimer.Stop(); saveTimer.Start(); Poke(); }
            };

            saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); Save(); };
            // mientras escribes el menu no se cierra solo
            keepAlive = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            keepAlive.Tick += (s, e) => { if (Editing) Poke(); else keepAlive.Stop(); };

            SourceInitialized += (s, e) =>
            {
                // A diferencia de los otros paneles, este SI puede recibir el teclado (si no, no se podria escribir)
                var h = new WindowInteropHelper(this).Handle;
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x80 | 0x08000000);   // fuera de Alt+Tab y sin robar el teclado hasta que hagas clic en el texto
            };
            // crece hacia arriba y a la derecha: la esquina de abajo a la izquierda queda fija
            SizeChanged += (s, e) => { if (open) Top = anchorBottom - ActualHeight; };
            Load();
            if (Settings.NotesBig) { big = true; Width = BigW; box.Height = BigH; SizeIcon(); }
        }

        void SizeIcon()
        {
            expandIcon.Text = big ? "" : "";
            expandBtn.ToolTip = big ? "Reducir" : "Expandir";
        }

        public void ToggleSize()
        {
            big = !big;
            Settings.NotesBig = big; Settings.Save();
            Poke();
            var dur = TimeSpan.FromMilliseconds(380);
            var ease = Motion.Spring;
            BeginAnimation(WidthProperty, new DoubleAnimation(big ? BigW : NW, dur) { EasingFunction = ease });
            box.BeginAnimation(HeightProperty, new DoubleAnimation(big ? BigH : BoxH, dur) { EasingFunction = ease });
            SizeIcon();
            var st = (ScaleTransform)expandBtn.RenderTransform;
            var pop = new DoubleAnimation(0.88, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = Motion.Spring };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, pop); st.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            if (editing) box.Focus();
        }

        bool loading;
        void Load()
        {
            loading = true;
            try { box.Text = File.Exists(FilePath) ? File.ReadAllText(FilePath, Encoding.UTF8) : ""; } catch { box.Text = ""; }
            loading = false;
            placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateCount();
        }

        void Save()
        {
            if (!dirty) return;
            dirty = false;
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, box.Text, Encoding.UTF8);
                status.Text = "Guardado ✓";
            }
            catch { status.Text = "No se pudo guardar"; dirty = true; }
            status.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(250)));
        }

        void UpdateCount()
        {
            int words = box.Text.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
            count.Text = words == 0 ? " " : words + (words == 1 ? " palabra" : " palabras");
        }

        // Solo mientras escribes la ventana puede tener el teclado; el resto del tiempo es como los otros paneles
        void CanActivate(bool yes)
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            int ex = GetWindowLong(h, -20);
            SetWindowLong(h, -20, yes ? ex & ~0x08000000 : ex | 0x08000000);
        }

        void SetEditing(bool on)
        {
            editing = on;
            var b = (SolidColorBrush)focusRing.BorderBrush;
            if (b.IsFrozen) { b = b.Clone(); focusRing.BorderBrush = b; }
            b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(on ? (byte)210 : (byte)0, Amber.R, Amber.G, Amber.B), TimeSpan.FromMilliseconds(220)));
            if (on) { status.Text = "Esc: terminar"; Poke(); keepAlive.Start(); }
            else { CanActivate(false); Save(); if (!dirty && status.Text == "Esc: terminar") status.Text = "clic para escribir"; }
        }

        public void StopEditing() { Keyboard.ClearFocus(); SetEditing(false); }

        public bool Contains(int x, int y)
        {
            if (!open || !IsVisible) return false;
            var h = new WindowInteropHelper(this).Handle;
            RECT r;
            return h != IntPtr.Zero && GetWindowRect(h, out r) && x >= r.L && x < r.R && y >= r.T && y < r.B;
        }

        // El panel de "Agregar dispositivo" de Bluetooth sale en este mismo sitio: las notas se corren a la izquierda
        public void Shift(double dx)
        {
            if (!open) return;
            double to = baseLeft + dx;
            if (Math.Abs(Left - to) < 1) return;
            var dur = TimeSpan.FromMilliseconds(140);
            var fade = new DoubleAnimation(1, 0, dur);
            fade.Completed += (s, e) =>
            {
                if (!open) return;
                Left = to;
                root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
                slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx < 0 ? 60 : -60, 0, TimeSpan.FromMilliseconds(500)) { EasingFunction = Motion.Spring });
            };
            root.BeginAnimation(OpacityProperty, fade);
        }

        public void Open2(double left, double bottom)
        {
            open = true;
            Show(); UpdateLayout();
            baseLeft = left; anchorBottom = bottom;
            Left = baseLeft; Top = bottom - ActualHeight;
            status.Text = "clic para escribir";
            Motion.Show(root, scale, slide, -8, 6, 50);
        }

        public void Close2()
        {
            if (!open) return;
            if (editing) StopEditing();
            saveTimer.Stop(); Save(); keepAlive.Stop();
            open = false;
            Motion.Hide(root, scale, slide, -6, 0, () => { if (!open) Hide(); });
        }
    }
}
