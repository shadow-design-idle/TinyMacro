using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TinyMacro.Core;
using Forms = System.Windows.Forms;

namespace TinyMacro
{
    /// <summary>Entry in the "target window" list.</summary>
    public sealed class WindowItem
    {
        public IntPtr Handle;
        public string Title;
        public override string ToString() { return Title; }
    }

    /// <summary>Wires the window to the recorder, player, hotkeys and storage.</summary>
    public sealed class MainController
    {
        enum Phase { Idle, Countdown, Recording, Playing }

        readonly Window win;
        readonly Settings settings;
        readonly string settingsPath;
        readonly RecordingStore store;
        readonly InputRecorder recorder = new InputRecorder();
        readonly MacroPlayer player = new MacroPlayer(new SendInputSink());
        readonly HotkeyManager hotkeys = new HotkeyManager();
        readonly DispatcherTimer uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        readonly DispatcherTimer countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        Forms.NotifyIcon tray;
        System.Drawing.Icon appIcon;

        Phase phase = Phase.Idle;
        int countdownLeft;
        RecordingInfo playingInfo;
        Recording playingRec;
        bool loading = true;
        bool closed;
        HotkeyAction? capturing;
        string transientMessage;
        DateTime transientUntil;

        // Named elements
        System.Windows.Shapes.Ellipse statusDot;
        TextBlock statusText, statusDetail, timeText, countText, emptyHint;
        Button recordBtn, playBtn, pauseBtn, stopBtn, renameBtn, deleteBtn, importBtn, exportBtn, settingsBtn, backBtn;
        Button hkRecord, hkPlay, hkPause, hkEmergency, refreshTargets, openFolderBtn;
        CheckBox loopCheck, optTop, optTray, optMinimize, optMoves, optFocus;
        TextBox repsBox, delayBox, loopDelayBox;
        RadioButton speed05, speed1, speed2, speed5;
        ListBox recList;
        ComboBox targetCombo;
        FrameworkElement listView, settingsView, manageBar;

        T F<T>(string name) where T : class
        {
            var o = win.FindName(name) as T;
            if (o == null) throw new InvalidOperationException("UI element missing: " + name);
            return o;
        }

        public MainController(Window window)
        {
            win = window;
            settingsPath = Path.Combine(RecordingStore.AppDataFolder, "settings.ini");
            settings = Settings.Load(settingsPath);
            store = new RecordingStore(Path.Combine(RecordingStore.AppDataFolder, "Recordings"));
            BindElements();
            BuildIconsAndTray();
            WireEvents();
            ApplySettingsToUi();
            RefreshList(settings.LastRecording);
            RefreshTargetList();
            RegisterHotkeys(true);
            loading = false;
            UpdateUi();
            if (settings.MinimizeToTray) tray.Visible = true;
        }

        void BindElements()
        {
            statusDot = F<System.Windows.Shapes.Ellipse>("StatusDot");
            statusText = F<TextBlock>("StatusText"); statusDetail = F<TextBlock>("StatusDetail");
            timeText = F<TextBlock>("TimeText"); countText = F<TextBlock>("CountText"); emptyHint = F<TextBlock>("EmptyHint");
            recordBtn = F<Button>("RecordBtn"); playBtn = F<Button>("PlayBtn"); pauseBtn = F<Button>("PauseBtn"); stopBtn = F<Button>("StopBtn");
            renameBtn = F<Button>("RenameBtn"); deleteBtn = F<Button>("DeleteBtn"); importBtn = F<Button>("ImportBtn"); exportBtn = F<Button>("ExportBtn");
            settingsBtn = F<Button>("SettingsBtn"); backBtn = F<Button>("BackBtn");
            hkRecord = F<Button>("HkRecord"); hkPlay = F<Button>("HkPlay"); hkPause = F<Button>("HkPause"); hkEmergency = F<Button>("HkEmergency");
            refreshTargets = F<Button>("RefreshTargets"); openFolderBtn = F<Button>("OpenFolderBtn");
            loopCheck = F<CheckBox>("LoopCheck"); optTop = F<CheckBox>("OptTop"); optTray = F<CheckBox>("OptTray");
            optMinimize = F<CheckBox>("OptMinimize"); optMoves = F<CheckBox>("OptMoves"); optFocus = F<CheckBox>("OptFocus");
            repsBox = F<TextBox>("RepsBox"); delayBox = F<TextBox>("DelayBox"); loopDelayBox = F<TextBox>("LoopDelayBox");
            speed05 = F<RadioButton>("Speed05"); speed1 = F<RadioButton>("Speed1"); speed2 = F<RadioButton>("Speed2"); speed5 = F<RadioButton>("Speed5");
            recList = F<ListBox>("RecList"); targetCombo = F<ComboBox>("TargetCombo");
            listView = F<FrameworkElement>("ListView"); settingsView = F<FrameworkElement>("SettingsView"); manageBar = F<FrameworkElement>("ManageBar");
        }

        // ---------------------------------------------------------------- icons / tray

        void BuildIconsAndTray()
        {
            try { appIcon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath); } catch { appIcon = System.Drawing.SystemIcons.Application; }
            try
            {
                win.Icon = Imaging.CreateBitmapSourceFromHIcon(appIcon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            }
            catch { }

            tray = new Forms.NotifyIcon { Icon = appIcon, Text = "TinyMacro", Visible = false };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Show TinyMacro", null, (s, e) => ShowWindow());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Start / stop recording", null, (s, e) => Safe(ToggleRecord));
            menu.Items.Add("Start / stop playback", null, (s, e) => Safe(() => TogglePlay(false)));
            menu.Items.Add("Pause / resume", null, (s, e) => Safe(TogglePause));
            menu.Items.Add("EMERGENCY STOP", null, (s, e) => EmergencyStopNow());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => win.Close());
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (s, e) => ShowWindow();
        }

        void ShowWindow()
        {
            win.Show();
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            win.Activate();
        }

        // ---------------------------------------------------------------- wiring

        void WireEvents()
        {
            win.SourceInitialized += (s, e) =>
            {
                try
                {
                    int one = 1;
                    var h = new WindowInteropHelper(win).Handle;
                    Native.DwmSetWindowAttribute(h, 20, ref one, 4);  // dark title bar (Win10 20H1+/Win11)
                    Native.DwmSetWindowAttribute(h, 19, ref one, 4);
                }
                catch { }
            };
            win.StateChanged += (s, e) =>
            {
                if (win.WindowState == WindowState.Minimized)
                {
                    if (settings.MinimizeToTray) { tray.Visible = true; win.Hide(); }
                    TrimMemorySoon();
                }
            };
            win.Closing += (s, e) => Shutdown();
            win.PreviewKeyDown += OnPreviewKeyDown;
            Microsoft.Win32.SystemEvents.SessionEnding += (s, e) => EmergencyShutdown();

            recordBtn.Click += (s, e) => Safe(ToggleRecord);
            playBtn.Click += (s, e) => Safe(() => TogglePlay(true));
            pauseBtn.Click += (s, e) => Safe(TogglePause);
            stopBtn.Click += (s, e) => Safe(StopAll);

            recList.SelectionChanged += (s, e) =>
            {
                var sel = recList.SelectedItem as RecordingInfo;
                if (sel != null && !loading) { settings.LastRecording = sel.Name; SaveSettings(); }
                UpdateUi();
            };
            recList.MouseDoubleClick += (s, e) =>
            {
                if (recList.SelectedItem != null && phase == Phase.Idle && (e.OriginalSource as DependencyObject) != null && IsOverItem(e.OriginalSource as DependencyObject))
                    Safe(() => TogglePlay(true));
            };

            renameBtn.Click += (s, e) => Safe(RenameSelected);
            deleteBtn.Click += (s, e) => Safe(DeleteSelected);
            importBtn.Click += (s, e) => Safe(ImportRecording);
            exportBtn.Click += (s, e) => Safe(ExportSelected);
            settingsBtn.Click += (s, e) => ShowSettings(true);
            backBtn.Click += (s, e) => ShowSettings(false);
            openFolderBtn.Click += (s, e) => Safe(() => Process.Start("explorer.exe", "\"" + store.Folder + "\""));
            refreshTargets.Click += (s, e) => RefreshTargetList();

            // Options
            loopCheck.Click += (s, e) => { settings.LoopForever = loopCheck.IsChecked == true; repsBox.IsEnabled = !settings.LoopForever; SaveSettings(); };
            repsBox.LostFocus += (s, e) => { settings.Repetitions = ParseInt(repsBox.Text, 1, 1, 1000000); repsBox.Text = settings.Repetitions.ToString(); SaveSettings(); };
            delayBox.LostFocus += (s, e) => { settings.StartDelaySec = ParseInt(delayBox.Text, 2, 0, 60); delayBox.Text = settings.StartDelaySec.ToString(); SaveSettings(); };
            loopDelayBox.LostFocus += (s, e) => { settings.LoopDelayMs = ParseInt(loopDelayBox.Text, 0, 0, 3600000); loopDelayBox.Text = settings.LoopDelayMs.ToString(); SaveSettings(); };
            RoutedEventHandler speedChanged = (s, e) =>
            {
                double v = speed05.IsChecked == true ? 0.5 : speed2.IsChecked == true ? 2.0 : speed5.IsChecked == true ? 5.0 : 1.0;
                settings.Speed = v;
                player.Speed = v;   // takes effect immediately, even mid-playback
                SaveSettings();
            };
            speed05.Checked += speedChanged; speed1.Checked += speedChanged; speed2.Checked += speedChanged; speed5.Checked += speedChanged;

            optTop.Click += (s, e) => { settings.AlwaysOnTop = optTop.IsChecked == true; win.Topmost = settings.AlwaysOnTop; SaveSettings(); };
            optTray.Click += (s, e) => { settings.MinimizeToTray = optTray.IsChecked == true; tray.Visible = settings.MinimizeToTray; SaveSettings(); };
            optMinimize.Click += (s, e) => { settings.MinimizeOnStart = optMinimize.IsChecked == true; SaveSettings(); };
            optMoves.Click += (s, e) => { settings.RecordMouseMoves = optMoves.IsChecked == true; SaveSettings(); };
            optFocus.Click += (s, e) => { settings.RequireTargetFocus = optFocus.IsChecked == true; SaveSettings(); };

            hkRecord.Click += (s, e) => BeginCapture(HotkeyAction.Record);
            hkPlay.Click += (s, e) => BeginCapture(HotkeyAction.Play);
            hkPause.Click += (s, e) => BeginCapture(HotkeyAction.Pause);
            hkEmergency.Click += (s, e) => BeginCapture(HotkeyAction.Emergency);

            hotkeys.Pressed += OnHotkey;
            player.StateChanged += () => Post(UpdateUi);
            player.Finished += end => Post(() => OnPlayFinished(end));
            uiTimer.Tick += (s, e) => OnTick();
            countdownTimer.Tick += (s, e) => OnCountdownTick();
        }

        /// <summary>While minimized, hand back memory the UI isn't using (WPF keeps tens of MB resident otherwise).</summary>
        void TrimMemorySoon()
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (closed || win.WindowState != WindowState.Minimized && win.IsVisible) return;
                GC.Collect();
                Native.SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
            };
            t.Start();
        }

        static bool IsOverItem(DependencyObject o)
        {
            while (o != null) { if (o is ListBoxItem) return true; o = (o is Visual || o is System.Windows.Media.Media3D.Visual3D) ? VisualTreeHelper.GetParent(o) : LogicalTreeHelper.GetParent(o); }
            return false;
        }

        void ApplySettingsToUi()
        {
            loopCheck.IsChecked = settings.LoopForever;
            repsBox.Text = settings.Repetitions.ToString(); repsBox.IsEnabled = !settings.LoopForever;
            delayBox.Text = settings.StartDelaySec.ToString();
            loopDelayBox.Text = settings.LoopDelayMs.ToString();
            speed05.IsChecked = settings.Speed == 0.5; speed2.IsChecked = settings.Speed == 2.0; speed5.IsChecked = settings.Speed == 5.0;
            speed1.IsChecked = !(speed05.IsChecked == true || speed2.IsChecked == true || speed5.IsChecked == true);
            player.Speed = settings.Speed;
            optTop.IsChecked = settings.AlwaysOnTop; win.Topmost = settings.AlwaysOnTop;
            optTray.IsChecked = settings.MinimizeToTray; optMinimize.IsChecked = settings.MinimizeOnStart;
            optMoves.IsChecked = settings.RecordMouseMoves; optFocus.IsChecked = settings.RequireTargetFocus;
            RefreshHotkeyLabels();
        }

        void SaveSettings() { if (!loading) settings.Save(settingsPath); }

        static int ParseInt(string s, int fallback, int min, int max)
        {
            int v;
            if (!int.TryParse((s ?? "").Trim(), out v)) v = fallback;
            return Math.Max(min, Math.Min(max, v));
        }

        void Post(Action a)
        {
            if (closed) return;
            try { win.Dispatcher.BeginInvoke(a); } catch { }
        }

        void Safe(Action a)
        {
            try { a(); }
            catch (Exception ex)
            {
                Log.Error("UI action", ex);
                try { player.Stop(true); } catch { }
                Notify(ex.Message, true);
                UpdateUi();
            }
        }

        // ---------------------------------------------------------------- hotkeys

        void RefreshHotkeyLabels()
        {
            hkRecord.Content = settings.HkRecord.ToString(); hkPlay.Content = settings.HkPlay.ToString();
            hkPause.Content = settings.HkPause.ToString(); hkEmergency.Content = settings.HkEmergency.ToString();
        }

        void RegisterHotkeys(bool report)
        {
            var failed = new List<string>();
            if (!hotkeys.Register(HotkeyAction.Record, settings.HkRecord)) failed.Add("Record " + settings.HkRecord);
            if (!hotkeys.Register(HotkeyAction.Play, settings.HkPlay)) failed.Add("Play " + settings.HkPlay);
            if (!hotkeys.Register(HotkeyAction.Pause, settings.HkPause)) failed.Add("Pause " + settings.HkPause);
            if (!hotkeys.Register(HotkeyAction.Emergency, settings.HkEmergency)) failed.Add("Emergency " + settings.HkEmergency);
            recorder.SetIgnoredKeys(new[] { (int)settings.HkRecord.VK, (int)settings.HkPlay.VK, (int)settings.HkPause.VK, (int)settings.HkEmergency.VK }.Where(v => v != 0));
            if (report && failed.Count > 0)
                Notify("Hotkey already in use by another program: " + string.Join(", ", failed.ToArray()) + ". Change it in Settings.", true);
        }

        void OnHotkey(HotkeyAction a)
        {
            // Runs on the hotkey thread. The emergency stop acts right here, before any UI-thread hop.
            if (a == HotkeyAction.Emergency)
            {
                player.Stop(false);
                countdownCancel = true;
                Post(() => { StopAll(); Notify("Emergency stop", true); });
                return;
            }
            Post(() => Safe(() =>
            {
                if (capturing != null) return;
                if (a == HotkeyAction.Record) ToggleRecord();
                else if (a == HotkeyAction.Play) TogglePlay(false);
                else if (a == HotkeyAction.Pause) TogglePause();
            }));
        }
        volatile bool countdownCancel;

        void BeginCapture(HotkeyAction action)
        {
            if (phase != Phase.Idle) return;
            CancelCapture();
            capturing = action;
            hotkeys.UnregisterAll(); // so the key being rebound doesn't trigger its old action
            var b = ButtonFor(action);
            b.Content = "Press a key...";
            b.Focus();
        }

        Button ButtonFor(HotkeyAction a)
        {
            return a == HotkeyAction.Record ? hkRecord : a == HotkeyAction.Play ? hkPlay : a == HotkeyAction.Pause ? hkPause : hkEmergency;
        }

        void CancelCapture()
        {
            if (capturing == null) return;
            capturing = null;
            RefreshHotkeyLabels();
            RegisterHotkeys(false);
        }

        void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (capturing == null) return;
            e.Handled = true;
            Key k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (k == Key.Escape) { CancelCapture(); return; }
            if (k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftAlt || k == Key.RightAlt || k == Key.LeftShift || k == Key.RightShift ||
                k == Key.LWin || k == Key.RWin || k == Key.None) return;
            uint mods = 0;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods |= Native.MOD_CONTROL;
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods |= Native.MOD_ALT;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods |= Native.MOD_SHIFT;
            var hk = new Hotkey(mods, (uint)KeyInterop.VirtualKeyFromKey(k));
            var action = capturing.Value;
            foreach (HotkeyAction other in Enum.GetValues(typeof(HotkeyAction)))
            {
                if (other == action) continue;
                var o = GetHotkey(other);
                if (o.VK == hk.VK) { Notify(hk + " is already used by another action.", true); CancelCapture(); return; }
            }
            SetHotkey(action, hk);
            capturing = null;
            RefreshHotkeyLabels();
            RegisterHotkeys(true);
            SaveSettings();
        }

        Hotkey GetHotkey(HotkeyAction a)
        {
            return a == HotkeyAction.Record ? settings.HkRecord : a == HotkeyAction.Play ? settings.HkPlay : a == HotkeyAction.Pause ? settings.HkPause : settings.HkEmergency;
        }
        void SetHotkey(HotkeyAction a, Hotkey h)
        {
            if (a == HotkeyAction.Record) settings.HkRecord = h; else if (a == HotkeyAction.Play) settings.HkPlay = h;
            else if (a == HotkeyAction.Pause) settings.HkPause = h; else settings.HkEmergency = h;
        }

        // ---------------------------------------------------------------- recording

        void ToggleRecord()
        {
            if (phase == Phase.Recording) { StopRecording(); return; }
            if (phase != Phase.Idle) return;
            StartRecording();
        }

        void StartRecording()
        {
            if (capturing != null) CancelCapture();
            recorder.RecordMouseMoves = settings.RecordMouseMoves;
            recorder.Start();
            phase = Phase.Recording;
            uiTimer.Start();
            if (settings.MinimizeOnStart) win.WindowState = WindowState.Minimized;
            UpdateUi();
        }

        void StopRecording()
        {
            if (phase != Phase.Recording) return;
            var rec = recorder.Stop();
            phase = Phase.Idle;
            uiTimer.Stop();
            if (rec.Events.Count == 0)
            {
                Notify("Nothing was recorded.", false);
            }
            else
            {
                var info = store.SaveNew(rec, "Recording " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));
                settings.LastRecording = info.Name;
                SaveSettings();
                RefreshList(info.Name);
                Notify("Saved \"" + info.Name + "\" (" + rec.Events.Count + " events)", false);
            }
            UpdateUi();
            OnTick();
        }

        // ---------------------------------------------------------------- playback

        void TogglePlay(bool fromButton)
        {
            if (phase == Phase.Playing || phase == Phase.Countdown) { StopAll(); return; }
            if (phase != Phase.Idle) return;
            var info = recList.SelectedItem as RecordingInfo;
            if (info == null) { Notify("Select a recording to play first.", true); return; }
            if (capturing != null) CancelCapture();
            try { playingRec = Recording.Load(info.Path); }
            catch (Exception ex) { Notify("Cannot open \"" + info.Name + "\": " + ex.Message, true); return; }
            if (playingRec.Events.Count == 0) { Notify("That recording is empty.", true); return; }
            playingInfo = info;

            settings.Repetitions = ParseInt(repsBox.Text, 1, 1, 1000000);
            settings.StartDelaySec = ParseInt(delayBox.Text, 2, 0, 60);
            settings.LoopDelayMs = ParseInt(loopDelayBox.Text, 0, 0, 3600000);
            SaveSettings();

            if (fromButton && settings.StartDelaySec > 0)
            {
                phase = Phase.Countdown;
                countdownCancel = false;
                countdownLeft = settings.StartDelaySec;
                if (settings.MinimizeOnStart) win.WindowState = WindowState.Minimized;
                countdownTimer.Start();
                uiTimer.Start();
                UpdateUi();
            }
            else BeginPlayback();
        }

        void OnCountdownTick()
        {
            if (phase != Phase.Countdown || countdownCancel) { countdownTimer.Stop(); return; }
            countdownLeft--;
            if (countdownLeft <= 0) { countdownTimer.Stop(); Safe(BeginPlayback); }
            else UpdateUi();
        }

        void BeginPlayback()
        {
            if (countdownCancel) { countdownCancel = false; phase = Phase.Idle; uiTimer.Stop(); UpdateUi(); return; }
            var target = targetCombo.SelectedItem as WindowItem;
            player.Repetitions = settings.LoopForever ? 0 : settings.Repetitions;
            player.LoopDelayMs = settings.LoopDelayMs;
            player.Speed = settings.Speed;
            player.RequireTargetFocus = settings.RequireTargetFocus;
            player.TargetWindow = target != null ? target.Handle : IntPtr.Zero;
            if (player.TargetWindow != IntPtr.Zero)
            {
                if (!Native.IsWindow(player.TargetWindow)) { phase = Phase.Idle; uiTimer.Stop(); Notify("The target window no longer exists. Refresh the list in Settings.", true); UpdateUi(); return; }
                if (Native.IsIconic(player.TargetWindow)) Native.ShowWindow(player.TargetWindow, Native.SW_RESTORE);
                Native.SetForegroundWindow(player.TargetWindow);
            }
            phase = Phase.Playing;
            uiTimer.Start();
            if (settings.MinimizeOnStart && win.WindowState != WindowState.Minimized) win.WindowState = WindowState.Minimized;
            player.Play(playingRec);
            UpdateUi();
        }

        void OnPlayFinished(PlayEnd end)
        {
            if (phase == Phase.Playing) phase = Phase.Idle;
            if (phase == Phase.Idle) uiTimer.Stop();
            if (end == PlayEnd.Completed) Notify("Playback finished.", false);
            else if (end == PlayEnd.Error) Notify("Playback stopped: " + player.LastError, true);
            else Notify("Stopped.", false);
            UpdateUi();
            OnTick();
        }

        void TogglePause()
        {
            if (phase != Phase.Playing) return;
            if (player.State == PlayState.Paused) player.Resume(); else player.Pause();
        }

        /// <summary>Stop whatever is happening: countdown, playback and recording (the recording is saved).</summary>
        void StopAll()
        {
            countdownCancel = true;
            countdownTimer.Stop();
            if (phase == Phase.Recording) StopRecording();
            if (player.IsActive) player.Stop(true);
            if (phase == Phase.Countdown || phase == Phase.Playing) { phase = Phase.Idle; uiTimer.Stop(); }
            UpdateUi();
            OnTick();
        }

        void EmergencyStopNow()
        {
            player.Stop(false);
            countdownCancel = true;
            Post(() => { StopAll(); Notify("Emergency stop", true); });
        }

        /// <summary>Last-resort cleanup used by crash handlers. Must not throw.</summary>
        public void EmergencyShutdown()
        {
            try { player.Stop(true); } catch { }
            try
            {
                if (recorder.IsRecording)
                {
                    var rec = recorder.Stop();
                    if (rec.Events.Count > 0) store.SaveNew(rec, "Recovered " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));
                }
            }
            catch { }
        }

        void Shutdown()
        {
            if (closed) return;
            EmergencyShutdown();
            closed = true;
            try { uiTimer.Stop(); countdownTimer.Stop(); } catch { }
            try { settings.Save(settingsPath); } catch { }
            try { hotkeys.UnregisterAll(); hotkeys.Dispose(); } catch { }
            try { tray.Visible = false; tray.Dispose(); } catch { }
        }

        // ---------------------------------------------------------------- status display

        void Notify(string message, bool important)
        {
            transientMessage = message;
            transientUntil = DateTime.Now.AddSeconds(important ? 8 : 5);
            // Window hidden in the tray: surface the message as a tray notification instead.
            if (tray != null && tray.Visible && (!win.IsVisible || win.WindowState == WindowState.Minimized))
            {
                try { tray.ShowBalloonTip(3000, "TinyMacro", message, important ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info); } catch { }
            }
            UpdateUi();
        }

        static string Fmt(long ms)
        {
            var t = TimeSpan.FromMilliseconds(ms);
            return string.Format("{0:00}:{1:00}.{2}", (int)t.TotalMinutes, t.Seconds, t.Milliseconds / 100);
        }

        static System.Windows.Media.Brush Brush(string hex)
        {
            return new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        }

        void OnTick()
        {
            if (closed) return;
            if (phase == Phase.Recording)
            {
                timeText.Text = Fmt(recorder.ElapsedMs);
                countText.Text = recorder.EventCount + " events";
            }
            else if (phase == Phase.Playing || player.IsActive)
            {
                timeText.Text = Fmt(player.ElapsedMs);
                string total = settings.LoopForever ? "\u221E" : settings.Repetitions.ToString();
                countText.Text = "Rep " + Math.Max(1, player.CurrentRep) + " / " + total + "  \u00B7  " + settings.Speed.ToString("0.#") + "x";
            }
            if (transientMessage != null && DateTime.Now > transientUntil) { transientMessage = null; UpdateUi(); }
            UpdateTray();
        }

        void UpdateTray()
        {
            string t = "TinyMacro - " + statusText.Text;
            tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
        }

        void UpdateUi()
        {
            if (closed) return;
            var ps = player.State;
            string st, detail = ""; string color;
            switch (phase)
            {
                case Phase.Recording: st = "RECORDING"; color = "#E5484D"; detail = "Recording all mouse and keyboard input - press " + settings.HkRecord + " to stop"; break;
                case Phase.Countdown: st = "STARTING IN " + countdownLeft; color = "#F5A524"; detail = "Switch to your target window. Press Stop or " + settings.HkEmergency + " to cancel"; break;
                case Phase.Playing:
                    if (ps == PlayState.Paused) { st = "PAUSED"; color = "#F5A524"; detail = "Press " + settings.HkPause + " to resume"; }
                    else if (ps == PlayState.WaitingForTarget) { st = "WAITING FOR WINDOW"; color = "#F5A524"; detail = "Focus the target window to continue"; }
                    else { st = "PLAYING"; color = "#30A46C"; detail = "Emergency stop: " + settings.HkEmergency; }
                    if (playingInfo != null) detail = playingInfo.Name + "  \u00B7  " + detail;
                    break;
                default:
                    st = "IDLE"; color = "#6B7080";
                    var sel = recList.SelectedItem as RecordingInfo;
                    detail = sel != null ? "Ready  \u00B7  " + sel.Name : "Record something, or select a recording to play";
                    break;
            }
            if (transientMessage != null) detail = transientMessage;
            statusText.Text = st; statusDetail.Text = detail;
            statusDot.Fill = Brush(color);
            statusDetail.Foreground = Brush(transientMessage != null ? "#E6C07B" : "#8A8F9B");

            bool idle = phase == Phase.Idle, rec = phase == Phase.Recording, playing = phase == Phase.Playing;
            bool hasSel = recList.SelectedItem != null;
            recordBtn.IsEnabled = idle || rec;
            recordBtn.Content = rec ? "\u25A0  SAVE" : "\u25CF  RECORD";
            playBtn.IsEnabled = idle && hasSel;
            pauseBtn.IsEnabled = playing;
            pauseBtn.Content = (playing && ps == PlayState.Paused) ? "\u25B6  RESUME" : "\u275A\u275A  PAUSE";
            stopBtn.IsEnabled = !idle;
            bool manage = idle;
            renameBtn.IsEnabled = manage && hasSel; deleteBtn.IsEnabled = manage && hasSel; exportBtn.IsEnabled = manage && hasSel; importBtn.IsEnabled = manage;
            repsBox.IsEnabled = !settings.LoopForever && idle;
            loopCheck.IsEnabled = idle;
            emptyHint.Visibility = recList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            hkRecord.IsEnabled = hkPlay.IsEnabled = hkPause.IsEnabled = hkEmergency.IsEnabled = idle;
            UpdateTray();
        }

        // ---------------------------------------------------------------- recordings list

        void RefreshList(string selectName)
        {
            bool was = loading; loading = true;
            var list = store.List();
            recList.ItemsSource = list;
            RecordingInfo pick = null;
            if (!string.IsNullOrEmpty(selectName)) pick = list.FirstOrDefault(i => i.Name == selectName);
            if (pick == null && list.Count > 0 && recList.SelectedItem == null) pick = list[0];
            recList.SelectedItem = pick;
            if (pick != null) recList.ScrollIntoView(pick);
            loading = was;
            emptyHint.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!loading) UpdateUi();
        }

        void RenameSelected()
        {
            var info = recList.SelectedItem as RecordingInfo;
            if (info == null) return;
            string name = PromptDialog.Show(win, "Rename recording", info.Name);
            if (name == null) return;
            try
            {
                string finalName = store.Rename(info, name);
                if (settings.LastRecording == info.Name) settings.LastRecording = finalName;
                RefreshList(finalName);
            }
            catch (Exception ex) { Notify("Rename failed: " + ex.Message, true); }
        }

        void DeleteSelected()
        {
            var info = recList.SelectedItem as RecordingInfo;
            if (info == null) return;
            if (MessageBox.Show(win, "Delete \"" + info.Name + "\"?\r\nThis cannot be undone.", "Delete recording",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try { store.Delete(info); RefreshList(null); Notify("Deleted \"" + info.Name + "\"", false); }
            catch (Exception ex) { Notify("Delete failed: " + ex.Message, true); }
        }

        void ImportRecording()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Import recording", Filter = "TinyMacro recordings (*.tmr;*.txt)|*.tmr;*.txt|All files|*.*" };
            if (dlg.ShowDialog(win) != true) return;
            try
            {
                var info = store.Import(dlg.FileName);
                RefreshList(info.Name);
                Notify("Imported \"" + info.Name + "\"", false);
            }
            catch (FormatException ex) { Notify("Not a valid recording: " + ex.Message, true); }
            catch (Exception ex) { Notify("Import failed: " + ex.Message, true); }
        }

        void ExportSelected()
        {
            var info = recList.SelectedItem as RecordingInfo;
            if (info == null) return;
            var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Export recording", FileName = info.Name + RecordingStore.Ext, Filter = "TinyMacro recording (*.tmr)|*.tmr" };
            if (dlg.ShowDialog(win) != true) return;
            try { store.Export(info, dlg.FileName); Notify("Exported to " + dlg.FileName, false); }
            catch (Exception ex) { Notify("Export failed: " + ex.Message, true); }
        }

        void ShowSettings(bool show)
        {
            if (!show) CancelCapture();
            settingsView.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            listView.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            manageBar.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            if (show) RefreshTargetList();
        }

        // ---------------------------------------------------------------- target windows

        void RefreshTargetList()
        {
            IntPtr keep = IntPtr.Zero;
            var cur = targetCombo.SelectedItem as WindowItem;
            if (cur != null) keep = cur.Handle;
            var items = new List<WindowItem> { new WindowItem { Handle = IntPtr.Zero, Title = "(none - send input to whatever is in front)" } };
            uint me = (uint)Process.GetCurrentProcess().Id;
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h)) return true;
                if ((Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return true;
                int len = Native.GetWindowTextLength(h);
                if (len == 0) return true;
                uint pid; Native.GetWindowThreadProcessId(h, out pid);
                if (pid == me) return true;
                var sb = new StringBuilder(len + 1);
                Native.GetWindowText(h, sb, sb.Capacity);
                string t = sb.ToString();
                if (t.Length > 70) t = t.Substring(0, 70) + "...";
                items.Add(new WindowItem { Handle = h, Title = t });
                return true;
            }, IntPtr.Zero);
            targetCombo.ItemsSource = items;
            targetCombo.SelectedItem = items.FirstOrDefault(i => i.Handle == keep) ?? items[0];
        }
    }

    /// <summary>Tiny dark input dialog (used for rename).</summary>
    static class PromptDialog
    {
        public static string Show(Window owner, string title, string initial)
        {
            string result = null;
            var w = new Window
            {
                Title = title, Owner = owner, Width = 380, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
                Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#17181C")),
                Foreground = System.Windows.Media.Brushes.White, FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), FontSize = 13
            };
            var box = new TextBox { Text = initial, Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(6, 5, 6, 5) };
            box.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#262930"));
            box.Foreground = System.Windows.Media.Brushes.White; box.CaretBrush = System.Windows.Media.Brushes.White;
            box.BorderBrush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3A3E48"));
            var ok = new Button { Content = "OK", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
            ok.Click += (s, e) => { result = box.Text; w.DialogResult = true; };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
            row.Children.Add(ok); row.Children.Add(cancel);
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(box); root.Children.Add(row);
            w.Content = root;
            w.SourceInitialized += (s, e) =>
            {
                int one = 1;
                Native.DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 20, ref one, 4);
            };
            w.Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
            return w.ShowDialog() == true ? result : null;
        }
    }
}
