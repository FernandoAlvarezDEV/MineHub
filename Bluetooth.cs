// Panel Bluetooth + baterias para MineHub
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace KnobMixer
{
    class BtDevice
    {
        public string Name, Via, Key;
        public int Kind;            // 0 otro, 1 raton, 2 audifonos, 3 teclado, 4 mando, 5 telefono
        public int Percent = -1;
        public bool Charging, Connected, IsBluetooth;
        public string Detail;
        public string Id;           // Id AEP de Windows (para consultar/conectar)
        public Guid Container;      // ContainerId: une el dispositivo con sus salidas de audio
    }

    static class Battery
    {
        static List<BtDevice> wb = new List<BtDevice>();
        static Dictionary<string, int> pnpBattery = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        static bool? radioOn;
        static Windows.Devices.Radios.Radio btRadio;
        public static event Action Updated;
        static readonly object gate = new object();

        internal static void Wait(Windows.Foundation.IAsyncInfo op, int ms = 5000)
        {
            for (int i = 0; i < ms / 10 && op.Status == Windows.Foundation.AsyncStatus.Started; i++) Thread.Sleep(10);
        }

        static readonly AutoResetEvent wake = new AutoResetEvent(false);
        public static volatile bool MenuOpen;
        static DateTime lastWb = DateTime.MinValue;
        public static void Wake() { MenuOpen = true; if ((DateTime.Now - lastWb).TotalSeconds > 20) wake.Set(); }
        public static void Start()
        {
            var t = new Thread(() =>
            {
                while (true)
                {
                    lastWb = DateTime.Now;
                    try { PollWirelessBattery(); } catch (Exception ex) { try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "minehub_bt.log"), ex.ToString()); } catch { } }
                    try { PollPnp(); } catch { }
                    try { PollRadio(); } catch { }
                    if (Updated != null) Updated();
                    // Con el menu abierto cada 45 s; cerrado, cada 5 min (abrirlo fuerza una lectura)
                    wake.WaitOne(MenuOpen ? 45000 : 300000);
                }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            t.Start();
        }

        public static void PollNow()
        {
            Task.Run(() => { try { PollPnp(); PollRadio(); } catch { } if (Updated != null) Updated(); });
        }

        // App "Wireless Battery" (drivers de ratones, teclados, audifonos 2.4 GHz y Bluetooth)
        static void PollWirelessBattery()
        {
            string dir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
            string exe = Path.Combine(dir, "WirelessBattery.exe");
            if (!File.Exists(exe)) return;
            var psi = new ProcessStartInfo(exe, "--tsv")
            {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            var list = new List<BtDevice>();
            using (var p = Process.Start(psi))
            {
                string all = p.StandardOutput.ReadToEnd();
                p.WaitForExit(20000);
                foreach (var line in all.Split('\n'))
                {
                    var f = line.TrimEnd('\r').Split('\t');
                    if (f.Length < 10) continue;
                    int kind, pct;
                    int.TryParse(f[3], out kind); int.TryParse(f[4], out pct);
                    list.Add(new BtDevice
                    {
                        Key = f[0], Name = f[1], Via = f[2], Kind = kind, Percent = pct,
                        Charging = f[5] == "1", Connected = f[6] == "1",
                        Detail = f[9], IsBluetooth = f[2].ToLowerInvariant().Contains("bluetooth")
                    });
                }
            }
            lock (gate) wb = list;
        }

        // Bateria que Windows conoce de los dispositivos Bluetooth (la de Configuracion)
        static void PollPnp()
        {
            const string key = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
            var op = Windows.Devices.Enumeration.Pnp.PnpObject.FindAllAsync(
                Windows.Devices.Enumeration.Pnp.PnpObjectType.Device,
                new List<string> { key, "System.ItemNameDisplay" }, "");
            Wait(op);
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in op.GetResults())
            {
                object v, n;
                if (!o.Properties.TryGetValue(key, out v) || v == null) continue;
                if (!o.Properties.TryGetValue("System.ItemNameDisplay", out n) || n == null) continue;
                try { d[n.ToString()] = Convert.ToInt32(v); } catch { }
            }
            lock (gate) pnpBattery = d;
        }

        static void PollRadio()
        {
            var acc = Windows.Devices.Radios.Radio.RequestAccessAsync(); Wait(acc);
            var op = Windows.Devices.Radios.Radio.GetRadiosAsync(); Wait(op);
            foreach (var r in op.GetResults())
                if (r.Kind == Windows.Devices.Radios.RadioKind.Bluetooth)
                {
                    btRadio = r;
                    radioOn = r.State == Windows.Devices.Radios.RadioState.On;
                    return;
                }
            radioOn = null;
        }

        public static bool? RadioOn { get { return radioOn; } }

        public static bool SetRadio(bool on)
        {
            try
            {
                if (btRadio == null) PollRadio();
                if (btRadio == null) return false;
                var op = btRadio.SetStateAsync(on ? Windows.Devices.Radios.RadioState.On : Windows.Devices.Radios.RadioState.Off);
                Wait(op);
                bool ok = op.GetResults() == Windows.Devices.Radios.RadioAccessStatus.Allowed;
                PollRadio();
                return ok;
            }
            catch { return false; }
        }

        static int KindFromName(string n)
        {
            n = n.ToLowerInvariant();
            if (n.Contains("bud") || n.Contains("head") || n.Contains("pods") || n.Contains("audif") || n.Contains("ear") || n.Contains("speaker") || n.Contains("jbl")) return 2;
            if (n.Contains("mouse") || n.Contains("raton") || n.Contains("mx ")) return 1;
            if (n.Contains("keyboard") || n.Contains("teclado") || n.Contains("keys")) return 3;
            if (n.Contains("controller") || n.Contains("gamepad") || n.Contains("xbox") || n.Contains("dualsense")) return 4;
            if (n.Contains("phone") || n.Contains("iphone") || n.Contains("galaxy s") || n.Contains("pixel")) return 5;
            return 0;
        }

        // Clase de dispositivo Bluetooth (2 telefono, 4 audio) cuando el nombre no dice nada
        internal static int KindFromCod(Windows.Devices.Enumeration.DeviceInformation di)
        {
            object v;
            if (!di.Properties.TryGetValue("System.Devices.Aep.Bluetooth.Cod.Major", out v) || v == null) return 0;
            int major; try { major = Convert.ToInt32(v); } catch { return 0; }
            return major == 4 ? 2 : major == 2 ? 5 : 0;
        }
        internal static int Guess(string name) { return KindFromName(name ?? ""); }

        // Dispositivos Bluetooth emparejados + todos los que reportan bateria
        public static List<BtDevice> GetAll()
        {
            var result = new List<BtDevice>();
            Dictionary<string, int> pnp; List<BtDevice> wbl;
            lock (gate) { pnp = pnpBattery; wbl = wb; }
            try
            {
                var props = new List<string> { "System.Devices.Aep.IsConnected", "System.Devices.Aep.ContainerId", "System.Devices.Aep.Bluetooth.Cod.Major" };
                foreach (var sel in new[] {
                    Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromPairingState(true),
                    Windows.Devices.Bluetooth.BluetoothLEDevice.GetDeviceSelectorFromPairingState(true) })
                {
                    var op = Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(sel, props);
                    Wait(op);
                    foreach (var di in op.GetResults())
                    {
                        string name = di.Name;
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        object c; bool con = di.Properties.TryGetValue("System.Devices.Aep.IsConnected", out c) && c is bool && (bool)c;
                        var ex = result.FirstOrDefault(x => x.Name == name);
                        if (ex != null) { ex.Connected |= con; continue; }
                        var dev = new BtDevice { Name = name, Via = "Bluetooth", Connected = con, IsBluetooth = true, Kind = KindFromName(name), Id = di.Id };
                        object cid; if (di.Properties.TryGetValue("System.Devices.Aep.ContainerId", out cid) && cid is Guid) dev.Container = (Guid)cid;
                        if (dev.Kind == 0) dev.Kind = KindFromCod(di);
                        int pct;
                        foreach (var kv in pnp)
                            if (kv.Key.StartsWith(name, StringComparison.OrdinalIgnoreCase) || name.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase))
                            { pct = kv.Value; dev.Percent = pct; break; }
                        result.Add(dev);
                    }
                }
            }
            catch { }

            foreach (var w in wbl)
            {
                if (!w.Connected) continue;
                var match = result.FirstOrDefault(r => r.Name.Equals(w.Name, StringComparison.OrdinalIgnoreCase)
                    || r.Name.StartsWith(w.Name, StringComparison.OrdinalIgnoreCase) || w.Name.StartsWith(r.Name, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    if (w.Percent >= 0) match.Percent = w.Percent;
                    match.Charging = w.Charging; match.Connected = true; match.Detail = w.Detail;
                    if (match.Kind == 0) match.Kind = w.Kind;
                }
                else result.Add(w);
            }
            return result.OrderByDescending(r => r.Connected).ThenByDescending(r => r.Percent >= 0).ThenBy(r => r.Name).ToList();
        }
    }

    // ---------------- Aviso de bateria baja (funciona con el menu cerrado) ----------------
    // Avisa una vez al 15 % y otra al 5 % por dispositivo; se rearma al cargarlo o al pasar del 25 %.
    static class BatteryAlerts
    {
        public static bool Enabled = true;
        public static Action<string, string> Notify;   // titulo, texto
        static readonly Dictionary<string, int> warned = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        static readonly object gate = new object();

        public static void Check()
        {
            if (!Enabled || Notify == null) return;
            List<BtDevice> all;
            try { all = Battery.GetAll(); } catch { return; }
            lock (gate)
                foreach (var d in all)
                {
                    if (d.Percent < 0) continue;
                    if (d.Charging || d.Percent > 25) { warned.Remove(d.Name); continue; }
                    if (!d.Connected) continue;
                    int level = d.Percent <= 5 ? 5 : d.Percent <= 15 ? 15 : 0, prev;
                    if (level == 0 || (warned.TryGetValue(d.Name, out prev) && prev <= level)) continue;
                    warned[d.Name] = level;
                    Notify("Batería baja", d.Name + " está al " + d.Percent + " %. Conéctalo a cargar pronto.");
                }
        }
    }

    // ---------------- Conectar / desconectar audio Bluetooth ----------------
    // Lo mismo que hace el boton "Conectar" de Configuracion: cada salida de audio Bluetooth
    // (A2DP "bthenum" y manos libres "bthhfenum") tiene un filtro KS que acepta las
    // propiedades KSPROPSETID_BtAudio ONESHOT_RECONNECT / ONESHOT_DISCONNECT. No pide permisos de administrador.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBtMMEnum
    {
        int EnumAudioEndpoints(int dataFlow, int mask, out IBtMMCollection devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IBtMMDevice device);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IBtMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBtMMDevice
    {
        int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        int OpenPropertyStore(int access, out IPropertyStore store);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        int GetState(out int state);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBtMMCollection { int GetCount(out int c); int Item(int i, out IBtMMDevice d); }
    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDeviceTopology
    {
        int GetConnectorCount(out int c);
        int GetConnector(int i, out IConnector c);
    }
    [ComImport, Guid("9c2c4058-23f5-41de-877a-df3af236a09e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IConnector
    {
        int GetType(out int t); int GetDataFlow(out int f); int ConnectTo(IntPtr c); int Disconnect(); int IsConnected(out bool b);
        int GetConnectedTo(out IntPtr c);
        int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string s);
        int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string s);
    }
    [StructLayout(LayoutKind.Sequential)] struct KsProp { public Guid Set; public int Id; public int Flags; }
    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IKsControl { [PreserveSig] int KsProperty(ref KsProp p, int len, IntPtr data, int dataLen, out int returned); }

    static class BtAudio
    {
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);
        static readonly Guid BtAudioSet = new Guid("7fa06c40-b8f6-4c7e-8556-e8c33a12e54d");
        static readonly PropKey ContainerKey = new PropKey { fmtid = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), pid = 2 };

        // Filtros KS de audio Bluetooth del dispositivo (uno por perfil)
        static List<IKsControl> Filters(Guid container)
        {
            var found = new List<IKsControl>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var en = (IBtMMEnum)new MMDeviceEnumeratorCo();
            IBtMMCollection col;
            if (en.EnumAudioEndpoints(2, 0xF, out col) != 0) return found;
            int n; col.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                IBtMMDevice d = null;
                try
                {
                    col.Item(i, out d);
                    IPropertyStore ps; if (d.OpenPropertyStore(0, out ps) != 0) continue;
                    var k = ContainerKey; PropVariant v;
                    if (ps.GetValue(ref k, out v) != 0) continue;
                    Guid g = v.vt == 72 && v.p != IntPtr.Zero ? (Guid)Marshal.PtrToStructure(v.p, typeof(Guid)) : Guid.Empty;
                    PropVariantClear(ref v);
                    Marshal.ReleaseComObject(ps);
                    if (g != container) continue;
                    object o; var tg = typeof(IDeviceTopology).GUID;
                    if (d.Activate(ref tg, 23, IntPtr.Zero, out o) != 0 || o == null) continue;
                    var topo = (IDeviceTopology)o;
                    IConnector c; string filter;
                    if (topo.GetConnector(0, out c) != 0 || c.GetDeviceIdConnectedTo(out filter) != 0 || filter == null) continue;
                    Marshal.ReleaseComObject(c); Marshal.ReleaseComObject(topo);
                    string f = filter.ToLowerInvariant();
                    if (!f.Contains("bthenum") && !f.Contains("bthhfenum")) continue;
                    if (!seen.Add(filter)) continue;
                    IBtMMDevice fd; if (en.GetDevice(filter, out fd) != 0) continue;
                    object ks; var kg = typeof(IKsControl).GUID;
                    if (fd.Activate(ref kg, 23, IntPtr.Zero, out ks) == 0 && ks is IKsControl)
                    {
                        // A2DP primero: es el que trae de vuelta todo el dispositivo
                        if (f.Contains("bthenum")) found.Insert(0, (IKsControl)ks); else found.Add((IKsControl)ks);
                    }
                    Marshal.ReleaseComObject(fd);
                }
                catch { }
                finally { if (d != null) Marshal.ReleaseComObject(d); }
            }
            Marshal.ReleaseComObject(col); Marshal.ReleaseComObject(en);
            return found;
        }

        public static bool? IsConnected(string id)
        {
            try
            {
                var op = Windows.Devices.Enumeration.DeviceInformation.CreateFromIdAsync(id,
                    new List<string> { "System.Devices.Aep.IsConnected" }, Windows.Devices.Enumeration.DeviceInformationKind.AssociationEndpoint);
                Battery.Wait(op, 3000);
                if (op.Status != Windows.Foundation.AsyncStatus.Completed) return null;
                object c;
                return op.GetResults().Properties.TryGetValue("System.Devices.Aep.IsConnected", out c) && c is bool && (bool)c;
            }
            catch { return null; }
        }

        // Devuelve null si salio bien, o el motivo en espanol. Bloquea: llamar fuera del hilo de la UI.
        public static string Toggle(BtDevice d, bool connect)
        {
            if (Battery.RadioOn == false) return "Activa el Bluetooth primero";
            if (d.Id == null || d.Container == Guid.Empty) return "Windows no da datos de este dispositivo";
            List<IKsControl> ks;
            try { ks = Filters(d.Container); }
            catch (Exception ex) { return "No se pudo leer el audio de Windows (" + ex.GetType().Name + ")"; }
            if (ks.Count == 0)
                return d.Kind == 5 ? "Los teléfonos se conectan desde el propio teléfono"
                                   : "No es de audio: Windows lo conecta solo al encenderlo";
            int ok = 0, lastHr = 0;
            foreach (var k in ks)
            {
                try
                {
                    var p = new KsProp { Set = BtAudioSet, Id = connect ? 0 : 1, Flags = 1 };
                    int ret; int hr = k.KsProperty(ref p, Marshal.SizeOf(typeof(KsProp)), IntPtr.Zero, 0, out ret);
                    if (hr >= 0) ok++; else lastHr = hr;
                }
                catch (Exception ex) { lastHr = Marshal.GetHRForException(ex); }
                finally { try { Marshal.ReleaseComObject(k); } catch { } }
            }
            if (ok == 0) return "Windows rechazó la orden (0x" + lastHr.ToString("X8") + ")";
            // Windows acepta la orden aunque el dispositivo este apagado: hay que ver si de verdad cambio
            var until = DateTime.Now.AddSeconds(connect ? 14 : 8);
            while (DateTime.Now < until)
            {
                Thread.Sleep(500);
                if (IsConnected(d.Id) == connect) return null;
            }
            return connect ? "No responde. ¿Está encendido y cerca?" : "No se pudo desconectar";
        }
    }

    // ---------------- Ventanita Bluetooth ----------------
    class BtWindow : Window
    {
        public const double BW = 240;
        Border root, focusRing, toggleTrack, toggleKnob, toggleRow, addBtn;
        TextBlock toggleText, status;
        StackPanel list;
        List<Border> rows = new List<Border>();   // rows[0] = interruptor, rows[1] = boton +, luego dispositivos
        const int First = 2;
        List<BtDevice> devices = new List<BtDevice>();
        int sel;
        bool open, focused;
        TranslateTransform slide = new TranslateTransform();
        ScaleTransform scale = new ScaleTransform(1, 1);
        public Action Poke = () => { };
        public Action<bool> PairShown = b => { };   // avisa cuando sale/se va el panel "Agregar dispositivo"

        // Estado de conectar/desconectar por dispositivo (clave: nombre)
        readonly HashSet<string> busy = new HashSet<string>();
        readonly Dictionary<string, string> notes = new Dictionary<string, string>();
        readonly HashSet<string> failed = new HashSet<string>();
        readonly Dictionary<string, int> lastPct = new Dictionary<string, int>();   // ultimo % dibujado por dispositivo
        string pulse;
        DispatcherTimer keepAlive;      // solo corre mientras hay algo en marcha con el menu abierto
        PairWindow pair;

        static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        static readonly Color Rest = Colors.Transparent;

        public BtWindow()
        {
            Title = "MineHub Bluetooth";
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
            ShowInTaskbar = false; ShowActivated = false; Topmost = true;
            Width = BW; SizeToContent = SizeToContent.Height;
            Background = Brushes.Transparent;

            // --- cabecera con interruptor ---
            var btIcon = new TextBlock { Text = "\uE702", FontFamily = Icons, FontSize = 15, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(new TextBlock { Text = "Bluetooth", Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold });
            toggleText = new TextBlock { Text = "…", Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), FontSize = 11 };
            label.Children.Add(toggleText);
            toggleKnob = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(3, 0, 0, 0), RenderTransform = new TranslateTransform() };
            toggleTrack = new Border { Width = 42, Height = 22, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)), Child = toggleKnob, VerticalAlignment = VerticalAlignment.Center };
            var head = new DockPanel();
            DockPanel.SetDock(btIcon, Dock.Left); DockPanel.SetDock(toggleTrack, Dock.Right);
            head.Children.Add(btIcon); head.Children.Add(toggleTrack); head.Children.Add(label);
            toggleRow = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(12, 8, 10, 8), Margin = new Thickness(8, 12, 8, 4), Background = new SolidColorBrush(Colors.Transparent), Child = head, Cursor = Cursors.Hand };
            toggleRow.MouseLeftButtonUp += (s, e) => { sel = 0; Highlight(); Activate(); };

            // --- "DISPOSITIVOS · n conectados" + boton para agregar ---
            status = new TextBlock { Text = "DISPOSITIVOS", Foreground = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), FontSize = 10.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var addColor = Color.FromArgb(34, 255, 255, 255);
            addBtn = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Cursor = Cursors.Hand, Tag = addColor,
                Background = new SolidColorBrush(addColor), ToolTip = "Agregar dispositivo",
                BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1),
                Child = new TextBlock { Text = "\uE710", FontFamily = Icons, FontSize = 11, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            addBtn.MouseLeftButtonUp += (s, e) => { sel = 1; Highlight(); Activate(); };
            var secHead = new DockPanel { Margin = new Thickness(20, 4, 14, 4) };
            DockPanel.SetDock(addBtn, Dock.Right);
            secHead.Children.Add(addBtn); secHead.Children.Add(status);

            list = new StackPanel { Margin = new Thickness(8, 0, 8, 0) };
            var scroller = new ScrollViewer { Content = list, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };

            var stack = new StackPanel();
            stack.Children.Add(toggleRow);
            stack.Children.Add(new Border { Height = 1, Margin = new Thickness(16, 4, 16, 2), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) });
            stack.Children.Add(secHead);
            stack.Children.Add(scroller);
            stack.Children.Add(new Border { Height = 12 });

            var gloss = new Border
            {
                CornerRadius = new CornerRadius(32), IsHitTestVisible = false,
                Background = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(70, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(10, 255, 255, 255), 0.3),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.65),
                    new GradientStop(Color.FromArgb(20, 255, 255, 255), 1) }, new Point(0, 0), new Point(0.3, 1))
            };
            focusRing = new Border { CornerRadius = new CornerRadius(30), IsHitTestVisible = false, BorderThickness = new Thickness(2), Margin = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(0, 80, 160, 255)) };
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
                Child = grid, RenderTransformOrigin = new Point(1, 0)
            };
            root.SizeChanged += (s, e) => grid.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width - 5, e.NewSize.Height - 5), 29, 29);
            var tg = new TransformGroup(); tg.Children.Add(scale); tg.Children.Add(slide);
            root.RenderTransform = tg;
            Content = root;
            SourceInitialized += (s, e) => Glass.Apply(this);
            Battery.Updated += () => Dispatcher.BeginInvoke(new Action(() => { if (open) Reload(); }));
        }

        internal static string KindGlyph(int kind, bool isBluetooth)
        {
            switch (kind)
            {
                case 1: return "\uE962";
                case 2: return "\uE7F6";
                case 3: return "\uE765";
                case 4: return "\uE7FC";
                case 5: return "\uE8EA";
                default: return isBluetooth ? "\uE702" : "\uE83E";
            }
        }

        void UpdateToggle()
        {
            bool? on = Battery.RadioOn;
            toggleText.Text = on == null ? "No disponible" : on.Value ? "Activado" : "Desactivado";
            bool isOn = on == true;
            ((TranslateTransform)toggleKnob.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(isOn ? 20 : 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = Motion.Spring });
            var tb = (SolidColorBrush)toggleTrack.Background;
            if (tb.IsFrozen) { tb = tb.Clone(); toggleTrack.Background = tb; }
            tb.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(isOn ? Color.FromArgb(235, 255, 255, 255) : Color.FromArgb(50, 255, 255, 255), TimeSpan.FromMilliseconds(220)));
            toggleKnob.Background = isOn ? (Brush)new SolidColorBrush(Color.FromRgb(20, 20, 26)) : Brushes.White;
        }

        void Reload()
        {
            UpdateToggle();
            Task.Run(() =>
            {
                var all = Battery.GetAll();
                Dispatcher.BeginInvoke(new Action(() => Build(all)));
            });
        }

        void Build(List<BtDevice> all)
        {
            string selName = sel >= First && sel - First < devices.Count ? devices[sel - First].Name : null;
            devices = all;
            list.Children.Clear();
            rows.Clear(); rows.Add(toggleRow); rows.Add(addBtn);
            if (all.Count == 0)
                list.Children.Add(new TextBlock { Text = "Sin dispositivos · pulsa + para agregar", Foreground = Brushes.White, Opacity = 0.6, Margin = new Thickness(12, 4, 12, 6), FontSize = 12, TextWrapping = TextWrapping.Wrap });
            foreach (var d in all)
            {
                bool isBusy = busy.Contains(d.Name);
                string note; notes.TryGetValue(d.Name, out note);
                var iconBg = new SolidColorBrush(Color.FromArgb(d.Connected ? (byte)45 : (byte)20, 255, 255, 255));
                var iconScale = new ScaleTransform(1, 1);
                var icon = new Border
                {
                    Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Margin = new Thickness(0, 0, 10, 0),
                    Background = iconBg, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = iconScale,
                    Child = new TextBlock { Text = KindGlyph(d.Kind, d.IsBluetooth), FontFamily = Icons, FontSize = 13, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                };
                var name = new TextBlock { Text = d.Name, Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
                string sub = !d.Connected ? "Desconectado" : (d.Percent >= 0 ? d.Percent + "%" : "Conectado");
                if (d.Charging) sub += "  ⚡";
                if (!d.IsBluetooth && d.Connected) sub += "  · " + d.Via;
                var meta = new TextBlock { Text = sub, Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
                if (note != null)
                {
                    meta.Text = note;
                    meta.TextWrapping = TextWrapping.Wrap; meta.TextTrimming = TextTrimming.None;
                    meta.Foreground = new SolidColorBrush(failed.Contains(d.Name) ? Color.FromRgb(255, 150, 150) : Color.FromArgb(225, 255, 255, 255));
                }
                if (isBusy)
                {
                    // latido suave mientras Windows trabaja
                    meta.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
                    iconBg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(20, 255, 255, 255), Color.FromArgb(90, 120, 180, 255), TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
                }
                var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(name); tx.Children.Add(meta);
                if (d.Connected && d.Percent >= 0 && note == null)
                {
                    var fill = new Border
                    {
                        CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0,
                        Background = d.Percent <= 20 ? (Brush)new SolidColorBrush(Color.FromRgb(255, 95, 95)) : new SolidColorBrush(Color.FromArgb(235, 255, 255, 255))
                    };
                    var track = new Grid { Height = 4, Margin = new Thickness(0, 4, 4, 0) };
                    track.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) });
                    track.Children.Add(fill);
                    tx.Children.Add(track);
                    // la lista se reconstruye varias veces al abrir: la barra solo se anima si el % cambio de verdad
                    double fw = (BW - 100) * d.Percent / 100.0;
                    int prev;
                    if (lastPct.TryGetValue(d.Name, out prev) && prev == d.Percent) fill.Width = fw;
                    else fill.BeginAnimation(WidthProperty, new DoubleAnimation(prev > 0 ? (BW - 100) * prev / 100.0 : 0, fw, TimeSpan.FromMilliseconds(600)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    lastPct[d.Name] = d.Percent;
                }
                var dp = new DockPanel();
                DockPanel.SetDock(icon, Dock.Left);
                dp.Children.Add(icon); dp.Children.Add(tx);
                var row = new Border
                {
                    CornerRadius = new CornerRadius(14), Padding = new Thickness(8, 6, 10, 6), Margin = new Thickness(0, 1, 0, 1),
                    Background = new SolidColorBrush(Colors.Transparent), Child = dp, Cursor = Cursors.Hand,
                    Opacity = d.Connected || isBusy || note != null ? 1 : 0.5
                };
                int idx = rows.Count;
                row.MouseLeftButtonUp += (s, e) => { sel = idx; Highlight(); Activate(); };
                rows.Add(row);
                list.Children.Add(row);
                if (pulse == d.Name)
                {
                    pulse = null;
                    var pop = new DoubleAnimation(0.85, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = Motion.Spring };
                    iconScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop); iconScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
                }
            }
            int nc = all.Count(d => d.Connected);
            status.Text = "DISPOSITIVOS · " + nc + (nc == 1 ? " conectado" : " conectados");
            if (selName != null) { int i = devices.FindIndex(x => x.Name == selName); sel = i >= 0 ? i + First : 0; }
            if (sel >= rows.Count) sel = 0;
            Highlight();
        }

        void Highlight()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                var bg = (SolidColorBrush)rows[i].Background;
                if (bg.IsFrozen) { bg = bg.Clone(); rows[i].Background = bg; }
                bool on = focused && i == sel;
                bool tinted = rows[i].Tag is Color;
                var rest = tinted ? (Color)rows[i].Tag : Rest;
                bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? Color.FromArgb(tinted ? (byte)120 : (byte)55, 255, 255, 255) : rest, TimeSpan.FromMilliseconds(180)));
            }
            var st = (ScaleTransform)addBtn.RenderTransform;
            double target = focused && sel == 1 ? 1.15 : 1;
            if (Math.Abs(st.ScaleX - target) > 0.01)
            {
                var a = new DoubleAnimation(target, TimeSpan.FromMilliseconds(280)) { EasingFunction = Motion.Spring };
                st.BeginAnimation(ScaleTransform.ScaleXProperty, a); st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }
            if (sel < rows.Count) rows[sel].BringIntoView();
        }

        public void Move(int dir)
        {
            Poke();
            if (rows.Count == 0) return;
            sel = Math.Max(0, Math.Min(rows.Count - 1, sel + dir));
            Highlight();
        }

        public void Activate()
        {
            Poke();
            if (sel == 0)
            {
                bool target = Battery.RadioOn != true;
                toggleText.Text = target ? "Activando…" : "Desactivando…";
                Task.Run(() =>
                {
                    bool ok = Battery.SetRadio(target);
                    Dispatcher.BeginInvoke(new Action(() => { UpdateToggle(); if (!ok) toggleText.Text = "No se pudo cambiar"; Battery.PollNow(); }));
                });
            }
            else if (sel == 1) OpenPair();
            else if (sel - First < devices.Count) ToggleDevice(devices[sel - First]);
        }

        // ---- conectar / desconectar ----
        void ToggleDevice(BtDevice d)
        {
            if (busy.Contains(d.Name)) return;
            if (!d.IsBluetooth) { Note(d.Name, "Va por " + d.Via + ", no por Bluetooth", true); return; }
            bool connect = !d.Connected;
            busy.Add(d.Name); failed.Remove(d.Name);
            notes[d.Name] = connect ? "Conectando…" : "Desconectando…";
            Build(devices);
            KeepAlive();
            Task.Run(() =>
            {
                string err;
                try { err = BtAudio.Toggle(d, connect); }
                catch (Exception ex) { err = "Error inesperado: " + ex.Message; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    busy.Remove(d.Name);
                    if (err == null) d.Connected = connect;
                    pulse = d.Name;
                    Note(d.Name, err ?? (connect ? "Conectado ✓" : "Desconectado"), err != null);
                    KeepAlive();
                    Battery.PollNow();
                }));
            });
        }

        void Note(string name, string text, bool bad)
        {
            notes[name] = text;
            if (bad) failed.Add(name); else failed.Remove(name);
            if (open) Build(devices);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(bad ? 6 : 3.5) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                string cur;
                if (busy.Contains(name) || !notes.TryGetValue(name, out cur) || cur != text) return;
                notes.Remove(name); failed.Remove(name);
                if (open) Build(devices);
            };
            t.Start();
        }

        // Mantiene vivo el menu mientras se conecta algo o el panel de agregar esta abierto
        void KeepAlive()
        {
            bool need = open && (busy.Count > 0 || PairOpen);
            if (need)
            {
                if (keepAlive == null)
                {
                    keepAlive = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    keepAlive.Tick += (s, e) => { if (open && (busy.Count > 0 || PairOpen)) Poke(); else keepAlive.Stop(); };
                }
                Poke();
                if (!keepAlive.IsEnabled) keepAlive.Start();
            }
            else if (keepAlive != null) keepAlive.Stop();
        }

        // ---- panel de agregar dispositivo ----
        public bool PairOpen { get { return pair != null && pair.IsOpen; } }
        public PairWindow Pair { get { return pair; } }

        public void OpenPair()
        {
            Poke();
            if (!open) return;
            if (pair == null)
            {
                pair = new PairWindow();
                pair.Poke = () => Poke();
                pair.PairedNames = () => devices.Where(x => x.IsBluetooth).Select(x => x.Name).ToList();
                pair.Paired = n => { Battery.PollNow(); };
                pair.Closed2 = () => { KeepAlive(); SetFocused(focused); PairShown(false); };
            }
            if (pair.IsOpen) { pair.Close2(); return; }
            var st = (ScaleTransform)addBtn.RenderTransform;
            var pop = new DoubleAnimation(0.88, focused && sel == 1 ? 1.15 : 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = Motion.Spring };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, pop); st.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            pair.Open2(Left - 12, Top);
            PairShown(true);
            SetFocused(focused);
            KeepAlive();
        }

        public void SetFocused(bool f)
        {
            focused = f;
            var b = (SolidColorBrush)focusRing.BorderBrush;
            if (b.IsFrozen) { b = b.Clone(); focusRing.BorderBrush = b; }
            // con el panel de agregar abierto, el aro azul pasa a ese panel
            bool ring = f && !PairOpen;
            b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(ring ? (byte)220 : (byte)0, 80, 160, 255), TimeSpan.FromMilliseconds(220)));
            if (pair != null) pair.SetFocused(f);
            Highlight();
        }

        public void Open2(double right, double top)
        {
            open = true;
            Show(); UpdateLayout();
            Left = right - BW; Top = top;
            Reload();
            Battery.PollNow();
            Motion.Show(root, scale, slide, 10, -6, 50);
        }

        public void Close2()
        {
            if (!open) return;
            open = false;
            if (pair != null) pair.Close2();
            if (keepAlive != null) keepAlive.Stop();
            Motion.Hide(root, scale, slide, 6, 0, () => { if (!open) { Hide(); list.Children.Clear(); } });
        }
    }
}
