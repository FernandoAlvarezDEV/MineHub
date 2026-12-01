// Panelito "Agregar dispositivo" de MineHub: busca dispositivos Bluetooth cercanos y los empareja
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Windows.Devices.Enumeration;

namespace KnobMixer
{
    class PairWindow : Window
    {
        const double PW = 270;
        static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        static readonly string[] Props = {
            "System.Devices.Aep.IsPresent", "System.Devices.Aep.SignalStrength",
            "System.Devices.Aep.Bluetooth.Cod.Major", "System.Devices.Aep.ContainerId" };

        public Action Poke = () => { };
        public Func<List<string>> PairedNames = () => new List<string>();
        public Action<string> Paired = n => { };
        public Action Closed2 = () => { };

        Border root, focusRing, pinBox, yesBtn, noBtn;
        TextBlock sub, pinText, pinHint, dot;
        StackPanel list, pinButtons;
        ScrollViewer scroller;
        TranslateTransform slide = new TranslateTransform();
        ScaleTransform scale = new ScaleTransform(1, 1);
        ScaleTransform pinScale = new ScaleTransform(1, 1);
        bool open, focused, enumDone;
        int sel;

        // Dispositivos vistos (solo se tocan en el hilo de la UI)
        readonly Dictionary<string, DeviceInformation> found = new Dictionary<string, DeviceInformation>();
        readonly List<string> order = new List<string>();
        List<string> shown = new List<string>();
        readonly List<Border> rows = new List<Border>();
        readonly Dictionary<string, string> notes = new Dictionary<string, string>();
        readonly HashSet<string> bad = new HashSet<string>();
        readonly HashSet<string> done = new HashSet<string>();
        string pairingId, pulseId;
        Action<bool> confirm;                              // pendiente: "¿coincide el PIN?"
        volatile Windows.Foundation.IAsyncInfo pairOp;
        List<DeviceWatcher> watchers;                      // null = parados
        int gen;
        DispatcherTimer rebuild;

        public bool IsOpen { get { return open; } }

        public PairWindow()
        {
            Title = "MineHub Agregar dispositivo";
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
            ShowInTaskbar = false; ShowActivated = false; Topmost = true;
            Width = PW; SizeToContent = SizeToContent.Height;
            Background = Brushes.Transparent;

            // --- cabecera ---
            var title = new TextBlock { Text = "Agregar dispositivo", Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold };
            dot = new TextBlock { Text = "●", FontSize = 8, Foreground = new SolidColorBrush(Color.FromRgb(90, 170, 255)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0) };
            sub = new TextBlock { Text = "Buscando…", Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
            var subLine = new StackPanel { Orientation = Orientation.Horizontal };
            subLine.Children.Add(dot); subLine.Children.Add(sub);
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(title); label.Children.Add(subLine);
            var closeBtn = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Cursor = Cursors.Hand, ToolTip = "Cerrar (Esc)",
                Background = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
                Child = new TextBlock { Text = "", FontFamily = Icons, FontSize = 9, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            closeBtn.MouseEnter += (s, e) => closeBtn.Background = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255));
            closeBtn.MouseLeave += (s, e) => closeBtn.Background = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
            closeBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; Close2(); };
            var head = new DockPanel { Margin = new Thickness(20, 14, 14, 6) };
            DockPanel.SetDock(closeBtn, Dock.Right);
            head.Children.Add(closeBtn); head.Children.Add(label);

            // --- recuadro del PIN (aparece solo si el dispositivo lo pide) ---
            pinText = new TextBlock { Foreground = Brushes.White, FontSize = 30, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") };
            pinHint = new TextBlock { Foreground = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)), FontSize = 11, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
            yesBtn = PillButton("Coincide", true);
            noBtn = PillButton("Cancelar", false);
            yesBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; Answer(true); };
            noBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; Answer(false); };
            pinButtons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
            pinButtons.Children.Add(noBtn); pinButtons.Children.Add(yesBtn);
            var pinStack = new StackPanel();
            pinStack.Children.Add(new TextBlock { Text = "PIN", Foreground = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), FontSize = 10.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            pinStack.Children.Add(pinText); pinStack.Children.Add(pinHint); pinStack.Children.Add(pinButtons);
            pinBox = new Border
            {
                CornerRadius = new CornerRadius(20), Margin = new Thickness(12, 4, 12, 6), Padding = new Thickness(14, 10, 14, 12),
                Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
                BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(70, 120, 180, 255)),
                Child = pinStack, Visibility = Visibility.Collapsed,
                RenderTransformOrigin = new Point(0.5, 0), RenderTransform = pinScale
            };

            list = new StackPanel { Margin = new Thickness(8, 0, 8, 0) };
            scroller = new ScrollViewer { Content = list, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };

            var stack = new StackPanel();
            stack.Children.Add(head);
            stack.Children.Add(new Border { Height = 1, Margin = new Thickness(16, 2, 16, 6), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) });
            stack.Children.Add(pinBox);
            stack.Children.Add(scroller);
            stack.Children.Add(new Border { Height = 12 });

            // --- vidrio (igual que el resto de paneles) ---
            var gloss = new Border
            {
                CornerRadius = new CornerRadius(30), IsHitTestVisible = false,
                Background = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(70, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(10, 255, 255, 255), 0.3),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.65),
                    new GradientStop(Color.FromArgb(20, 255, 255, 255), 1) }, new Point(0, 0), new Point(0.3, 1))
            };
            focusRing = new Border { CornerRadius = new CornerRadius(28), IsHitTestVisible = false, BorderThickness = new Thickness(2), Margin = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(0, 80, 160, 255)) };
            var grid = new Grid();
            grid.Children.Add(gloss); grid.Children.Add(stack); grid.Children.Add(focusRing);
            root = new Border
            {
                CornerRadius = new CornerRadius(30),
                Background = new LinearGradientBrush(Color.FromArgb(205, 28, 28, 34), Color.FromArgb(215, 14, 14, 18), 90),
                BorderThickness = new Thickness(2.5),
                BorderBrush = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(120, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(55, 255, 255, 255), 0.5),
                    new GradientStop(Color.FromArgb(95, 255, 255, 255), 1) }, new Point(0, 0), new Point(1, 1)),
                Child = grid, RenderTransformOrigin = new Point(1, 0)
            };
            root.SizeChanged += (s, e) => grid.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width - 5, e.NewSize.Height - 5), 27, 27);
            var tg = new TransformGroup(); tg.Children.Add(scale); tg.Children.Add(slide);
            root.RenderTransform = tg;
            Content = root;
            SourceInitialized += (s, e) => Glass.Apply(this);

            rebuild = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            rebuild.Tick += (s, e) => { rebuild.Stop(); if (open) Build(); };
        }

        static Border PillButton(string text, bool primary)
        {
            return new Border
            {
                CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 5, 14, 6), Margin = new Thickness(4, 0, 4, 0), Cursor = Cursors.Hand,
                Background = new SolidColorBrush(primary ? Color.FromArgb(235, 255, 255, 255) : Color.FromArgb(40, 255, 255, 255)),
                Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = primary ? (Brush)new SolidColorBrush(Color.FromRgb(20, 20, 26)) : Brushes.White }
            };
        }

        // ---------------- busqueda ----------------
        void StartWatchers()
        {
            int g = ++gen;
            var ws = new List<DeviceWatcher>();
            watchers = ws;
            Task.Run(() =>
            {
                try
                {
                    foreach (var selr in new[] {
                        Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromPairingState(false),
                        Windows.Devices.Bluetooth.BluetoothLEDevice.GetDeviceSelectorFromPairingState(false) })
                    {
                        var w = DeviceInformation.CreateWatcher(selr, Props, DeviceInformationKind.AssociationEndpoint);
                        bool classic = ws.Count == 0;
                        // Windows solo emite Added si tambien hay manejadores de Updated y Removed
                        w.Added += (s, d) => Ui(g, () => { if (!found.ContainsKey(d.Id)) order.Add(d.Id); found[d.Id] = d; Dirty(); });
                        w.Updated += (s, u) => Ui(g, () => { DeviceInformation d; if (found.TryGetValue(u.Id, out d)) { d.Update(u); Dirty(); } });
                        w.Removed += (s, u) => Ui(g, () => { if (u.Id == pairingId) return; found.Remove(u.Id); order.Remove(u.Id); Dirty(); });
                        w.EnumerationCompleted += (s, o) =>
                        {
                            Ui(g, () => { enumDone = true; Dirty(); });
                            // la busqueda clasica es de una sola pasada: se repite mientras el panel siga abierto
                            if (classic) try { s.Stop(); } catch { }
                        };
                        w.Stopped += (s, o) =>
                        {
                            if (!classic) return;
                            Task.Delay(1500).ContinueWith(_ => { if (open && g == gen) try { s.Start(); } catch { } });
                        };
                        lock (ws) { if (g != gen) return; ws.Add(w); w.Start(); }
                    }
                }
                catch (Exception ex)
                {
                    Ui(g, () => { sub.Text = "No se pudo buscar: " + ex.Message; });
                }
            });
        }

        void StopWatchers()
        {
            gen++;
            var ws = watchers; watchers = null;
            if (ws == null) return;
            Task.Run(() =>
            {
                lock (ws)
                    foreach (var w in ws)
                        try { if (w.Status == DeviceWatcherStatus.Started || w.Status == DeviceWatcherStatus.EnumerationCompleted) w.Stop(); } catch { }
            });
        }

        void Ui(int g, Action a)
        {
            Dispatcher.BeginInvoke(new Action(() => { if (open && g == gen) a(); }));
        }

        void Dirty() { if (!rebuild.IsEnabled) rebuild.Start(); }

        static T Prop<T>(DeviceInformation d, string key, T def)
        {
            object v;
            try { if (d.Properties.TryGetValue(key, out v) && v is T) return (T)v; } catch { }
            return def;
        }

        int KindOf(DeviceInformation d)
        {
            int k = Battery.Guess(d.Name);
            return k != 0 ? k : Battery.KindFromCod(d);
        }

        static string KindName(int k)
        {
            switch (k)
            {
                case 1: return "Ratón";
                case 2: return "Audio";
                case 3: return "Teclado";
                case 4: return "Mando";
                case 5: return "Teléfono";
                default: return "Dispositivo";
            }
        }

        // ---------------- lista ----------------
        void Build()
        {
            string selId = sel < shown.Count ? shown[sel] : null;
            var paired = new HashSet<string>(PairedNames().Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var vis = new List<string>();
            // primero los clasicos: con audio suele ser el que hay que emparejar
            foreach (var id in order.Where(i => i.StartsWith("Bluetooth#")).Concat(order.Where(i => !i.StartsWith("Bluetooth#"))))
            {
                var d = found[id];
                string n = (d.Name ?? "").Trim();
                bool keep = notes.ContainsKey(id) || id == pairingId;
                if (!keep)
                {
                    if (n.Length == 0 || d.Pairing.IsPaired || paired.Contains(n)) continue;
                    if (!Prop(d, "System.Devices.Aep.IsPresent", true)) continue;
                }
                if (!names.Add(n) && !keep) continue;
                vis.Add(id);
            }
            vis = order.Where(vis.Contains).ToList();   // orden estable: tal como fueron apareciendo
            shown = vis;

            list.Children.Clear(); rows.Clear();
            if (vis.Count == 0)
            {
                var empty = new StackPanel { Margin = new Thickness(12, 6, 12, 8) };
                empty.Children.Add(new TextBlock { Text = Battery.RadioOn == false ? "El Bluetooth está apagado" : "Buscando dispositivos cercanos…", Foreground = Brushes.White, Opacity = 0.75, FontSize = 12 });
                empty.Children.Add(new TextBlock { Text = Battery.RadioOn == false ? "Actívalo en el panel de Bluetooth para buscar." : "Pon el dispositivo en modo emparejamiento (suele ser mantener pulsado su botón).", Foreground = Brushes.White, Opacity = 0.5, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                list.Children.Add(empty);
            }
            foreach (var id in vis)
            {
                var d = found[id];
                int kind = KindOf(d);
                string note; notes.TryGetValue(id, out note);
                bool busy = id == pairingId;
                var iconBg = new SolidColorBrush(Color.FromArgb(done.Contains(id) ? (byte)70 : (byte)30, 255, 255, 255));
                var iconScale = new ScaleTransform(1, 1);
                var icon = new Border
                {
                    Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Margin = new Thickness(0, 0, 10, 0),
                    Background = iconBg, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = iconScale,
                    Child = new TextBlock { Text = done.Contains(id) ? "" : BtWindow.KindGlyph(kind, true), FontFamily = Icons, FontSize = 13, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                };
                int rssi = Prop(d, "System.Devices.Aep.SignalStrength", int.MinValue);
                string signal = rssi == int.MinValue ? "" : rssi >= -60 ? " · señal fuerte" : rssi >= -80 ? " · señal media" : " · señal débil";
                string kindText = KindName(kind) + (id.StartsWith("BluetoothLE#") ? " LE" : "");
                var name = new TextBlock { Text = (d.Name ?? "").Trim(), Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
                var meta = new TextBlock { Text = note ?? kindText + signal, FontSize = 10.5, TextWrapping = note != null ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = note != null ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                    Foreground = new SolidColorBrush(bad.Contains(id) ? Color.FromRgb(255, 150, 150) : Color.FromArgb(note != null ? (byte)225 : (byte)150, 255, 255, 255)) };
                if (busy)
                {
                    meta.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
                    iconBg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(20, 255, 255, 255), Color.FromArgb(90, 120, 180, 255), TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
                }
                var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(name); tx.Children.Add(meta);
                var dp = new DockPanel();
                DockPanel.SetDock(icon, Dock.Left);
                dp.Children.Add(icon); dp.Children.Add(tx);
                var row = new Border
                {
                    CornerRadius = new CornerRadius(14), Padding = new Thickness(8, 6, 10, 6), Margin = new Thickness(0, 1, 0, 1),
                    Background = new SolidColorBrush(Colors.Transparent), Child = dp, Cursor = Cursors.Hand
                };
                int idx = rows.Count;
                row.MouseLeftButtonUp += (s, e) => { sel = idx; Highlight(); Activate(); };
                rows.Add(row);
                list.Children.Add(row);
                if (pulseId == id)
                {
                    pulseId = null;
                    var pop = new DoubleAnimation(0.85, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = Motion.Spring };
                    iconScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop); iconScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
                }
            }
            if (Battery.RadioOn == false) sub.Text = "Bluetooth apagado";
            else if (pairingId != null) sub.Text = "Emparejando…";
            else sub.Text = (enumDone && vis.Count == 0 ? "Sigue buscando…" : "Buscando…") + (vis.Count > 0 ? " · " + vis.Count + (vis.Count == 1 ? " encontrado" : " encontrados") : "");
            if (selId != null) { int i = shown.IndexOf(selId); if (i >= 0) sel = i; }
            if (sel >= rows.Count) sel = Math.Max(0, rows.Count - 1);
            Highlight();
        }

        void Highlight()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                var bg = (SolidColorBrush)rows[i].Background;
                if (bg.IsFrozen) { bg = bg.Clone(); rows[i].Background = bg; }
                bool on = focused && i == sel && confirm == null;
                bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? Color.FromArgb(55, 255, 255, 255) : Colors.Transparent, TimeSpan.FromMilliseconds(180)));
            }
            if (sel < rows.Count) rows[sel].BringIntoView();
        }

        // ---------------- teclado (llega por el hook del teclado de MineHub) ----------------
        public void Move(int dir)
        {
            Poke();
            if (confirm != null || rows.Count == 0) return;
            sel = Math.Max(0, Math.Min(rows.Count - 1, sel + dir));
            Highlight();
        }

        public void Activate()
        {
            Poke();
            if (confirm != null) { Answer(true); return; }
            if (pairingId != null || sel >= shown.Count) return;
            PairDevice(shown[sel]);
        }

        public void Escape()
        {
            Poke();
            if (confirm != null) Answer(false);
            else Close2();
        }

        // ---------------- emparejar ----------------
        void PairDevice(string id)
        {
            DeviceInformation d;
            if (!found.TryGetValue(id, out d) || done.Contains(id)) return;
            pairingId = id;
            bad.Remove(id);
            notes[id] = "Emparejando…";
            Build();
            string name = (d.Name ?? "").Trim();
            Task.Run(() =>
            {
                string err = null; bool ok = false;
                try
                {
                    var custom = d.Pairing.Custom;
                    Windows.Foundation.TypedEventHandler<DeviceInformationCustomPairing, DevicePairingRequestedEventArgs> h = (s, a) => OnRequest(a);
                    custom.PairingRequested += h;
                    try
                    {
                        // ProvidePin (escribir un PIN) no se ofrece: MineHub no teclea PIN por el usuario
                        var op = custom.PairAsync(DevicePairingKinds.ConfirmOnly | DevicePairingKinds.DisplayPin | DevicePairingKinds.ConfirmPinMatch,
                                                  DevicePairingProtectionLevel.Default);
                        pairOp = op;
                        var until = DateTime.Now.AddSeconds(90);
                        while (op.Status == Windows.Foundation.AsyncStatus.Started)
                        {
                            if (DateTime.Now > until) { try { op.Cancel(); } catch { } break; }
                            Thread.Sleep(50);
                        }
                        while (op.Status == Windows.Foundation.AsyncStatus.Started) Thread.Sleep(50);
                        if (op.Status == Windows.Foundation.AsyncStatus.Canceled) err = "Emparejamiento cancelado";
                        else if (op.Status == Windows.Foundation.AsyncStatus.Error) err = "Windows dio un error: " + op.ErrorCode.Message;
                        else
                        {
                            var r = op.GetResults();
                            ok = r.Status == DevicePairingResultStatus.Paired || r.Status == DevicePairingResultStatus.AlreadyPaired;
                            if (!ok) err = Why(r.Status);
                        }
                    }
                    finally { pairOp = null; try { custom.PairingRequested -= h; } catch { } }
                }
                catch (Exception ex) { err = "No se pudo emparejar: " + ex.Message; }
                Dispatcher.BeginInvoke(new Action(() => Finished(id, name, ok, err)));
            });
        }

        // Llega en un hilo de Windows, no en el de la UI
        void OnRequest(DevicePairingRequestedEventArgs a)
        {
            switch (a.PairingKind)
            {
                case DevicePairingKinds.ConfirmOnly:
                    a.Accept();   // el usuario ya eligio el dispositivo: no hay nada mas que confirmar
                    break;
                case DevicePairingKinds.DisplayPin:
                {
                    string pin = a.Pin;
                    a.Accept();
                    Dispatcher.BeginInvoke(new Action(() => ShowPin(pin, "Escribe este PIN en el dispositivo y pulsa Intro en él.", null)));
                    break;
                }
                case DevicePairingKinds.ConfirmPinMatch:
                {
                    string pin = a.Pin;
                    var def = a.GetDeferral();
                    int answered = 0;
                    Action<bool> reply = yes =>
                    {
                        if (Interlocked.Exchange(ref answered, 1) != 0) return;
                        try { if (yes) a.Accept(); } catch { }
                        try { def.Complete(); } catch { }
                    };
                    Dispatcher.BeginInvoke(new Action(() => ShowPin(pin, "¿Es el mismo número que muestra el dispositivo?", reply)));
                    break;
                }
            }
        }

        static string Why(DevicePairingResultStatus s)
        {
            switch (s)
            {
                case DevicePairingResultStatus.NotReadyToPair: return "No está listo: ponlo en modo emparejamiento";
                case DevicePairingResultStatus.NotPaired: return "No se emparejó. Vuelve a intentarlo";
                case DevicePairingResultStatus.ConnectionRejected: return "El dispositivo rechazó la conexión";
                case DevicePairingResultStatus.TooManyConnections: return "El dispositivo tiene demasiadas conexiones";
                case DevicePairingResultStatus.HardwareFailure: return "Fallo del adaptador Bluetooth";
                case DevicePairingResultStatus.AuthenticationTimeout: return "Se acabó el tiempo para confirmar";
                case DevicePairingResultStatus.AuthenticationNotAllowed: return "El dispositivo no permite autenticarse";
                case DevicePairingResultStatus.AuthenticationFailure: return "Falló la autenticación (¿PIN distinto?)";
                case DevicePairingResultStatus.NoSupportedProfiles: return "Windows no sabe usar este dispositivo";
                case DevicePairingResultStatus.ProtectionLevelCouldNotBeMet: return "No se pudo cifrar la conexión";
                case DevicePairingResultStatus.AccessDenied: return "Windows denegó el acceso";
                case DevicePairingResultStatus.InvalidCeremonyData: return "El dispositivo envió datos no válidos";
                case DevicePairingResultStatus.PairingCanceled: return "Emparejamiento cancelado";
                case DevicePairingResultStatus.OperationAlreadyInProgress: return "Ya se está emparejando otro dispositivo";
                case DevicePairingResultStatus.RequiredHandlerNotRegistered:
                    return "Pide escribir un PIN: emparéjalo desde Configuración";
                case DevicePairingResultStatus.RejectedByHandler: return "Cancelaste el emparejamiento";
                case DevicePairingResultStatus.RemoteDeviceHasAssociation: return "Ya está emparejado con otro equipo";
                case DevicePairingResultStatus.Failed: return "No se pudo emparejar";
                default: return "No se pudo emparejar (" + s + ")";
            }
        }

        void Finished(string id, string name, bool ok, string err)
        {
            if (confirm != null) { var c = confirm; confirm = null; c(false); }
            HidePin();
            pairingId = null;
            if (!open) return;
            pulseId = id;
            if (ok)
            {
                done.Add(id);
                notes[id] = "Emparejado ✓ · ya está en tu lista";
                Paired(name);
                After(2.2, () => { notes.Remove(id); found.Remove(id); order.Remove(id); done.Remove(id); Build(); });
            }
            else
            {
                bad.Add(id);
                notes[id] = err;
                After(6, () => { string cur; if (pairingId != id && notes.TryGetValue(id, out cur) && cur == err) { notes.Remove(id); bad.Remove(id); Build(); } });
            }
            Build();
        }

        void After(double seconds, Action a)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            t.Tick += (s, e) => { t.Stop(); if (open) a(); };
            t.Start();
        }

        // ---------------- PIN ----------------
        void ShowPin(string pin, string hint, Action<bool> reply)
        {
            if (!open) { if (reply != null) reply(false); return; }
            Poke();
            // 6 digitos en dos grupos, como los muestra Windows
            string p = pin ?? "";
            pinText.Text = p.Length == 6 ? p.Substring(0, 3) + " " + p.Substring(3) : p;
            pinHint.Text = hint + (reply != null ? "  (Intro = coincide · Esc = cancelar)" : "");
            confirm = reply;
            pinButtons.Visibility = reply != null ? Visibility.Visible : Visibility.Collapsed;
            bool wasHidden = pinBox.Visibility != Visibility.Visible;
            pinBox.Visibility = Visibility.Visible;
            if (wasHidden)
            {
                var ease = Motion.Spring;
                pinBox.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
                pinScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
                pinScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
            }
            Highlight();
        }

        void HidePin()
        {
            confirm = null;
            pinBox.Visibility = Visibility.Collapsed;
            Highlight();
        }

        void Answer(bool yes)
        {
            var c = confirm;
            if (c == null) return;
            confirm = null;
            pinButtons.Visibility = Visibility.Collapsed;
            pinHint.Text = yes ? "Confirmado. Termina de emparejar…" : "Cancelando…";
            c(yes);
            Highlight();
        }

        // ---------------- abrir / cerrar ----------------
        public void SetFocused(bool f)
        {
            focused = f;
            var b = (SolidColorBrush)focusRing.BorderBrush;
            if (b.IsFrozen) { b = b.Clone(); focusRing.BorderBrush = b; }
            b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(f && open ? (byte)220 : (byte)0, 80, 160, 255), TimeSpan.FromMilliseconds(220)));
            Highlight();
        }

        public void Open2(double right, double top)
        {
            open = true;
            enumDone = false;
            sel = 0;
            found.Clear(); order.Clear(); notes.Clear(); bad.Clear(); done.Clear(); shown.Clear();
            HidePin();
            Build();
            Show(); UpdateLayout();
            Left = right - PW; Top = top;
            if (Battery.RadioOn != false) StartWatchers();
            dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.2, TimeSpan.FromMilliseconds(700)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });

            Motion.Show(root, scale, slide, 10, 0, 0);
        }

        public void Close2()
        {
            if (!open) return;
            open = false;
            StopWatchers();
            rebuild.Stop();
            if (confirm != null) { var c = confirm; confirm = null; c(false); }
            var op = pairOp; if (op != null) try { op.Cancel(); } catch { }
            dot.BeginAnimation(OpacityProperty, null);
            Motion.Hide(root, scale, slide, 8, 0, () =>
            {
                if (open) return;
                Hide();
                list.Children.Clear(); rows.Clear(); found.Clear(); order.Clear(); shown.Clear();
            });
            Closed2();
        }
    }
}
