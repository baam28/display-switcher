// The app's windows: main window, settings, app picker, a small text prompt, and the on-screen switch message.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TVMode
{
    // ------------------------------------------------------------------ Main window
    class MainForm : ThemedForm
    {
        const int HOTKEY_TOGGLE = 1, HOTKEY_TEST = 2, FIRST_PROFILE_HOTKEY = 100;
        const float WindowPadding = 24, CardGap = 10, TabHeight = 56;
        const int ProfileScrollDurationMs = 165;

        bool allowShow, exiting, trayHintShown, recordingHotkey;
        readonly Dictionary<int, Mode> registeredHotkeys = new Dictionary<int, Mode>();
        Mode currentMode = Mode.Unknown;
        Mode selectedMode;
        bool showingApps;
        int visibleTabs;
        float windowWidth, tabStep;
        double profileScrollPosition;
        int profileScrollStart, profileScrollTarget;
        readonly Stopwatch profileScrollClock = new Stopwatch();
        readonly System.Windows.Forms.Timer profileScrollTimer = new System.Windows.Forms.Timer { Interval = 15 };
        List<DisplayTarget> displays;
        List<AudioDevice> audioOutputs;

        // controls (recreated on every BuildUi)
        Label activeProfile, cycleShortcut;
        readonly List<ProfileTab> tabs = new List<ProfileTab>();
        Panel profileViewport, profileStrip, editorViewport;
        HScrollBar profileScroll;
        ProfileUi editor;
        Card appCard;
        Card appRows;
        FlatButton addAppButton;
        int appCardVisibleRows;
        StatusToast statusToast;
        string statusText = "";
        bool statusError;

        NotifyIcon tray;
        ContextMenuStrip trayMenu;
        ToolStripMenuItem trayPc, trayTv;
        Icon appIcon, trayIcon;
        System.Windows.Forms.Timer refreshTimer, displayChangeTimer, statusTimer;
        SettingsDialog settingsDialog;
        ProfileHotkeyDialog profileHotkeyDialog;
        bool setupOpen;
        Thread appWorker;
        volatile int switchVersion;

        class ProfileTab
        {
            public Mode Mode;
            public FlatButton Button;
        }

        class ProfileUi
        {
            public Mode Mode;
            public Card Header, Body;
            public CheckList Screens;
            public Label Layout, State, EmptyScreens;
            public FlatButton Apply, Rename, Hotkey, Wizard, Forget, Arrange, DisplaysTab, AppsTab;
            public ToolTip LayoutTip;
            public SoundPicker Audio;
        }

        /// <summary>A switch to run as soon as the app is up (it was started by a desktop shortcut), or null.</summary>
        string startCommand;

        public MainForm(bool startHidden, string startCommand = null) : base(Native.PrimaryDpi())
        {
            this.startCommand = startCommand;
            allowShow = !startHidden;
            selectedMode = Settings.LastMode == Mode.Unknown ? Mode.PC : Settings.LastMode;
            Text = Program.AppName;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            appIcon = LoadAppIcon(0);
            trayIcon = LoadAppIcon(SystemInformation.SmallIconSize.Width);
            Icon = appIcon;

            BuildTray();

            refreshTimer = new System.Windows.Forms.Timer { Interval = 2500 };
            refreshTimer.Tick += delegate { refreshTimer.Stop(); RefreshAll(); };
            // Plugging in or turning on a screen: refresh the lists once things settle.
            displayChangeTimer = new System.Windows.Forms.Timer { Interval = 1200 };
            displayChangeTimer.Tick += delegate { displayChangeTimer.Stop(); RefreshAll(); };
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            statusTimer = new System.Windows.Forms.Timer { Interval = 6000 };
            statusTimer.Tick += delegate { DismissStatus(); };
            profileScrollTimer.Tick += AnimateProfileStrip;

            // Keep the "Start with Windows" entry pointing at this exe if it was moved.
            try { if (Settings.StartWithWindows) Settings.StartWithWindows = true; } catch { }

            BuildUi();
        }

        static Icon LoadAppIcon(int size)
        {
            try
            {
                using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("TVMode.app.ico"))
                    if (s != null) return size > 0 ? new Icon(s, size, size) : new Icon(s);
            }
            catch { }
            return SystemIcons.Application;
        }

        // ---------------- layout

        protected override void BuildUi()
        {
            profileScrollTimer.Stop();
            ClearUi();
            tabs.Clear();
            editor = null;
            appCard = null;

            var work = (IsHandleCreated ? Screen.FromHandle(Handle) : Screen.PrimaryScreen).WorkingArea;
            windowWidth = Math.Max(580, Math.Min(840, (work.Width - 24) / Sc.F));
            float width = windowWidth - 2 * WindowPadding;

            var mark = Place(this, new Panel(), WindowPadding, 19, 34, 34);
            mark.Paint += (sender, e) => e.Graphics.DrawIcon(appIcon, mark.ClientRectangle);
            AddLabel(this, Program.AppName, WindowPadding + 46, 13, width - 350, 28, Sc.Title(), Theme.Fg, ContentAlignment.MiddleLeft);
            activeProfile = AddLabel(this, "", WindowPadding + 46, 41, width - 350, 20, Sc.Body(), Theme.Muted, ContentAlignment.MiddleLeft);

            var settings = ToolbarButton("Settings", Theme.GlyphSettings, windowWidth - WindowPadding - 90, 90);
            settings.Click += delegate { OpenSettings(); };
            var refresh = ToolbarButton("Refresh", Theme.GlyphRefresh, settings.Left / Sc.F - 94, 86);
            refresh.Click += delegate
            {
                DismissStatus();
                RefreshAll();
                if (!statusError) SetStatus("Displays and sound outputs refreshed.", false);
            };
            var add = ToolbarButton("Add profile", "\uE710", refresh.Left / Sc.F - 120, 112);
            add.Click += delegate { AddProfile(); };

            AddLabel(this, "Profiles", WindowPadding, 76, 112, 22, Sc.Body(true), Theme.Fg, ContentAlignment.MiddleLeft);
            cycleShortcut = AddLabel(this, "", WindowPadding + 118, 76, width - 118, 22, Sc.Small(), Theme.Muted,
                ContentAlignment.MiddleRight);

            profileViewport = Place(this, new Panel { AccessibleName = "Profiles", AccessibleRole = AccessibleRole.PageTabList },
                WindowPadding, 104, width, TabHeight);
            profileStrip = Place(profileViewport, new Panel(), 0, 0, width, TabHeight);
            profileScroll = Place(this, new HScrollBar { AccessibleName = "Scroll profiles",
                TabStop = true }, WindowPadding, 104 + TabHeight + 5, width, 18);
            Native.ApplyScrollbarTheme(profileScroll);
            profileScroll.Scroll += OnProfileScroll;
            profileScroll.ValueChanged += delegate { SyncProfileStrip(); };
            profileViewport.MouseWheel += ScrollProfileTabs;
            profileStrip.MouseWheel += ScrollProfileTabs;

            editorViewport = Place(this, new Panel { AutoScroll = true }, WindowPadding, 0, width, 1);
            editorViewport.Width += SystemInformation.VerticalScrollBarWidth;
            Native.ApplyScrollbarTheme(editorViewport);

            statusToast = new StatusToast(Sc);
            statusToast.Dismissed += delegate { DismissStatus(); };
            Controls.Add(statusToast);

            RebuildProfileStrip();
            BuildEditor();
            RefreshAll();
            ActiveControl = tabs.First(tab => tab.Mode == selectedMode).Button;
        }

        FlatButton ToolbarButton(string text, string glyph, float x, float width)
        {
            return Place(this, new FlatButton { Text = text, Glyph = glyph, GlyphFont = Sc.Icons(13), Font = Sc.Body(true) },
                x, 23, width, 34);
        }

        void RebuildProfileStrip(bool animateSelection = false)
        {
            profileScrollTimer.Stop();
            double previousPosition = profileScrollPosition;
            var old = tabs.ToArray();
            tabs.Clear();
            foreach (var tab in old) tab.Button.Dispose();
            var modes = Settings.ProfileModes.ToList();
            float width = windowWidth - 2 * WindowPadding;
            visibleTabs = Math.Min(modes.Count, width >= 672 ? 3 : 2);
            tabStep = (width + CardGap) / visibleTabs;
            var tips = new ToolTip();
            foreach (var mode in modes)
            {
                float x = tabs.Count * tabStep;
                var button = Place(profileStrip, new FlatButton
                {
                    Style = FlatButton.Kind.ProfileTab, Text = Modes.Name(mode), AccessibleRole = AccessibleRole.PageTab,
                    Font = Sc.Body(true), SubtitleFont = Sc.Small(), Glyph = Theme.GlyphMonitor, GlyphFont = Sc.Icons(18), Radius = 9
                }, x, 0, tabStep - CardGap, TabHeight);
                tabs.Add(new ProfileTab { Mode = mode, Button = button });
                tips.SetToolTip(button, Modes.Name(mode));
                button.Click += delegate { SelectProfile(mode); };
                button.Enter += delegate { ShowProfile(mode); };
                button.MouseWheel += ScrollProfileTabs;
                button.KeyDown += (sender, e) => NavigateProfiles(mode, e);
            }
            tabs[0].Button.Disposed += delegate { tips.Dispose(); };

            profileStrip.Width = tabs.Last().Button.Right;
            profileScroll.LargeChange = profileViewport.Width;
            profileScroll.SmallChange = Sc.S(tabStep);
            profileScroll.Maximum = profileViewport.Width + MaximumProfileOffset - 1;
            profileScroll.Visible = MaximumProfileOffset > 0;
            SetProfileOffset((int)Math.Round(previousPosition * Sc.S(tabStep)));
            ShowProfile(selectedMode, animateSelection);
        }

        void NavigateProfiles(Mode mode, KeyEventArgs e)
        {
            int index = tabs.FindIndex(tab => tab.Mode == mode);
            switch (e.KeyCode)
            {
                case Keys.Left: index--; break;
                case Keys.Right: index++; break;
                case Keys.Home: index = 0; break;
                case Keys.End: index = tabs.Count - 1; break;
                default: return;
            }
            e.SuppressKeyPress = true;
            var target = tabs[Math.Max(0, Math.Min(index, tabs.Count - 1))];
            SelectProfile(target.Mode);
            target.Button.Focus();
        }

        void ScrollProfileTabs(object sender, MouseEventArgs e)
        {
            if (MaximumProfileOffset == 0 || e.Delta == 0) return;
            int distance = (int)Math.Round(e.Delta * (Sc.S(tabStep) / 120.0));
            ScrollProfilesTo(PendingProfileOffset - distance, true);
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
        }

        int MaximumProfileOffset
        {
            get { return tabs.Count > visibleTabs ? Math.Max(0, profileStrip.Width - profileViewport.Width) : 0; }
        }

        int PendingProfileOffset
        {
            get { return profileScrollTimer.Enabled ? profileScrollTarget : profileScroll.Value; }
        }

        void SyncProfileStrip()
        {
            profileStrip.Left = -profileScroll.Value;
            profileScrollPosition = profileScroll.Value / (double)Sc.S(tabStep);
        }

        void SetProfileOffset(int offset)
        {
            int value = Math.Max(0, Math.Min(offset, MaximumProfileOffset));
            if (profileScroll.Value != value) profileScroll.Value = value;
            else SyncProfileStrip();
        }

        void OnProfileScroll(object sender, ScrollEventArgs e)
        {
            if (e.Type == ScrollEventType.EndScroll) return;
            if (e.Type == ScrollEventType.ThumbTrack || e.Type == ScrollEventType.ThumbPosition || !SystemInformation.UIEffectsEnabled)
            {
                profileScrollTimer.Stop();
                return;
            }

            int target = e.NewValue;
            switch (e.Type)
            {
                case ScrollEventType.SmallIncrement: target = PendingProfileOffset + profileScroll.SmallChange; break;
                case ScrollEventType.SmallDecrement: target = PendingProfileOffset - profileScroll.SmallChange; break;
                case ScrollEventType.LargeIncrement: target = PendingProfileOffset + profileScroll.LargeChange; break;
                case ScrollEventType.LargeDecrement: target = PendingProfileOffset - profileScroll.LargeChange; break;
            }
            e.NewValue = e.OldValue;
            ScrollProfilesTo(target, true);
        }

        void ScrollProfilesTo(int offset, bool animate)
        {
            int target = Math.Max(0, Math.Min(offset, MaximumProfileOffset));
            if (animate && profileScrollTimer.Enabled && target == profileScrollTarget) return;
            profileScrollTimer.Stop();
            if (!animate || !SystemInformation.UIEffectsEnabled || target == profileScroll.Value)
            {
                SetProfileOffset(target);
                return;
            }
            profileScrollStart = profileScroll.Value;
            profileScrollTarget = target;
            profileScrollClock.Restart();
            profileScrollTimer.Start();
        }

        void AnimateProfileStrip(object sender, EventArgs e)
        {
            if (!profileScrollTimer.Enabled) return;
            double progress = Math.Min(1.0, profileScrollClock.Elapsed.TotalMilliseconds / ProfileScrollDurationMs);
            double remaining = 1.0 - progress;
            double eased = 1.0 - remaining * remaining * remaining;
            SetProfileOffset(profileScrollStart + (int)Math.Round((profileScrollTarget - profileScrollStart) * eased));
            if (progress == 1.0) profileScrollTimer.Stop();
        }

        void ShowProfile(Mode mode, bool animate = true)
        {
            var tab = tabs.Find(candidate => candidate.Mode == mode);
            if (tab == null) return;
            int left = tab.Button.Left, right = tab.Button.Right;
            int target = PendingProfileOffset;
            if (left < target) ScrollProfilesTo(left, animate);
            else if (right > target + profileViewport.Width) ScrollProfilesTo(right - profileViewport.Width, animate);
        }

        void SelectProfile(Mode mode)
        {
            if (selectedMode == mode) return;
            selectedMode = mode;
            showingApps = false;
            ShowProfile(mode);
            BuildEditor();
            UpdateModeIndicators();
        }

        void AddProfile()
        {
            Mode mode;
            try { mode = Settings.AddProfile(); }
            catch (Exception ex)
            {
                SetStatus("Couldn't add a profile: " + ex.Message, true);
                return;
            }
            DismissStatus();
            selectedMode = mode;
            showingApps = false;
            RebuildProfileStrip(true);
            BuildEditor();
            UpdateModeIndicators();
            editor.Screens.Focus();
            SetStatus(Modes.Name(mode) + " added. Choose its screens or capture the current layout.", false);
        }

        void OpenProfileHotkey(Mode mode)
        {
            if (profileHotkeyDialog != null)
            {
                if (profileHotkeyDialog.Mode == mode) { profileHotkeyDialog.Activate(); return; }
                profileHotkeyDialog.Close();
            }
            profileHotkeyDialog = new ProfileHotkeyDialog(this, mode, UiNative.DpiOf(Handle));
            profileHotkeyDialog.FormClosed += delegate { profileHotkeyDialog = null; };
            profileHotkeyDialog.Show(this);
        }

        void RenameProfile(Mode mode)
        {
            using (var dialog = new RenameProfileDialog(mode, UiNative.DpiOf(Handle)))
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

            DismissStatus();
            RebuildProfileStrip();
            BuildEditor();
            if (profileHotkeyDialog != null && profileHotkeyDialog.Mode == mode)
                profileHotkeyDialog.Text = Modes.Name(mode) + " hotkey";
            UpdateModeIndicators();
            editor.Rename.Focus();
            SetStatus("Profile renamed to " + Modes.Name(mode) + ".", false);
        }

        void ConfirmProfileDeletion(Mode mode)
        {
            string name = Modes.Name(mode);
            if (MessageBox.Show(this, "Delete " + name + " and its saved screens, layout, sound output, and hotkey?",
                "Delete profile", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK)
                DeleteProfile(mode);
        }

        void DeleteProfile(Mode mode)
        {
            string name = Modes.Name(mode);
            if (!SetupSession.TryEnter())
            {
                SetStatus("Wait for the current switch to finish before deleting a profile.", true);
                return;
            }
            try { Settings.DeleteProfile(mode); }
            catch (Exception ex)
            {
                SetStatus("Couldn't delete " + name + ": " + ex.Message, true);
                return;
            }
            finally { SetupSession.Exit(); }

            if (profileHotkeyDialog != null && profileHotkeyDialog.Mode == mode) profileHotkeyDialog.Close();
            int hotkeyId = registeredHotkeys.FirstOrDefault(entry => entry.Value == mode).Key;
            if (hotkeyId != 0)
            {
                Native.UnregisterHotKey(Handle, hotkeyId);
                registeredHotkeys.Remove(hotkeyId);
            }
            DismissStatus();
            int previousIndex = tabs.FindIndex(tab => tab.Mode == mode);
            var remaining = Settings.ProfileModes.ToList();
            selectedMode = remaining[Math.Min(Math.Max(0, previousIndex), remaining.Count - 1)];
            showingApps = false;
            RebuildProfileStrip();
            BuildEditor();
            UpdateModeIndicators();
            tabs.First(tab => tab.Mode == selectedMode).Button.Focus();
            SetStatus(name + " deleted.", false);
        }

        void BuildEditor()
        {
            if (appCard != null) { appCard.Dispose(); appCard = null; }
            if (editor != null) { editor.Header.Dispose(); editor.Body.Dispose(); }
            editorViewport.AutoScrollPosition = Point.Empty;

            Mode mode = selectedMode;
            string name = Modes.Name(mode);
            float w = windowWidth - 2 * WindowPadding;
            var ui = new ProfileUi { Mode = mode };
            editor = ui;
            ui.Header = Place(this, new Card { Radius = Sc.S(12), AccessibleName = name, AccessibleRole = AccessibleRole.Grouping },
                WindowPadding, 0, w, 112);
            var title = AddLabel(ui.Header, name, 18, 12, w - 202, 29, Sc.Title(), Theme.Fg, ContentAlignment.MiddleLeft);
            ui.State = AddLabel(ui.Header, "", 18, 42, w - 202, 22, Sc.Body(), Theme.Muted, ContentAlignment.MiddleLeft);
            ui.Apply = Place(ui.Header, new FlatButton { Text = "Switch to this profile", Style = FlatButton.Kind.Primary, Font = Sc.Body(true) },
                w - 178, 17, 160, 36);
            ui.Apply.Click += delegate { DoSwitch(mode); };

            if (Settings.SupportsApps(mode))
            {
                ui.DisplaysTab = Place(ui.Header, new FlatButton { Text = "Displays & sound", Font = Sc.Body(true) }, 18, 74, 132, 28);
                ui.DisplaysTab.Click += delegate { ShowApps(false); };
                ui.AppsTab = Place(ui.Header, new FlatButton { Font = Sc.Body(true) }, 158, 74, 72, 28);
                ui.AppsTab.Click += delegate { ShowApps(true); };
            }
            if (mode == Mode.TV)
            {
                ui.Wizard = Place(ui.Header, new FlatButton { Text = "Setup wizard", Font = Sc.Body() }, w - 294, 74, 96, 28);
                ui.Wizard.Click += delegate { OpenSetup(); };
            }

            bool additional = (int)mode > 2;
            ui.Rename = Place(ui.Header, new FlatButton { Text = "Rename", Font = Sc.Body() },
                additional ? w - 282 : w - 190, 74, 78, 28);
            ui.Rename.Click += delegate { RenameProfile(mode); };
            ui.Hotkey = Place(ui.Header, new FlatButton { Text = "Set hotkey", Font = Sc.Body() },
                additional ? w - 196 : w - 104, 74, 86, 28);
            ui.Hotkey.Click += delegate { OpenProfileHotkey(mode); };
            if (additional)
            {
                var delete = Place(ui.Header, new FlatButton { Text = "Delete profile", Style = FlatButton.Kind.Danger, Font = Sc.Body() },
                    w - 102, 74, 84, 28);
                delete.Click += delegate { ConfirmProfileDeletion(mode); };
            }

            ui.Body = Place(editorViewport, new Card { Radius = Sc.S(12), AccessibleName = name + " display and sound settings",
                AccessibleRole = AccessibleRole.Grouping }, 0, 0, w, 232);

            float rightWidth = Math.Max(214, (w - 52) * 0.40f);
            float right = w - 18 - rightWidth, leftWidth = right - 36;
            Place(ui.Body, new Panel { BackColor = Theme.CardBorder }, right - 9, 16, 1, 200);
            Caption(ui.Body, "Screens to turn on", 18, 16, leftWidth);
            ui.Screens = Place(ui.Body, new CheckList
            {
                Font = Sc.Body(), DetailFont = Sc.Small(true), GlyphFont = Sc.Icons(16), RowHeight = Sc.S(35),
                AccessibleName = name + " screens"
            }, 18, 40, leftWidth, 140);
            ui.Screens.RowToggled += delegate { SaveScreens(ui); };
            ui.EmptyScreens = AddLabel(ui.Body, "No displays detected", 28, 46, leftWidth - 20, 28,
                Sc.Body(), Theme.Muted, ContentAlignment.MiddleLeft);
            AddLabel(ui.Body, "Screen and sound selections save automatically.", 18, 194, leftWidth, 26,
                Sc.Small(), Theme.Muted, ContentAlignment.MiddleLeft);

            Caption(ui.Body, "Sound output", right, 16, rightWidth);
            ui.Audio = Place(ui.Body, new SoundPicker(Sc, name + " sound output"), right, 40, rightWidth, 34);
            ui.Audio.SelectionChanged += delegate { OnAudioChanged(ui); };

            Caption(ui.Body, "Display layout", right, 98, rightWidth);
            ui.Layout = AddLabel(ui.Body, "", right, 120, rightWidth, 28, Sc.Body(), Theme.Fg, ContentAlignment.MiddleLeft);
            var capture = Place(ui.Body, new FlatButton { Text = "Capture current layout", Font = Sc.Body(true) },
                right, 151, rightWidth - 68, 32);
            capture.Click += delegate { SaveCurrentLayout(ui); };
            ui.Forget = Place(ui.Body, new FlatButton { Text = "Forget", Font = Sc.Body() }, w - 78, 151, 60, 32);
            ui.Forget.Click += delegate { ForgetLayout(ui); };
            ui.Arrange = Place(ui.Body, new FlatButton { Text = "Arrange screens", Font = Sc.Body(true) }, right, 189, rightWidth, 32);
            ui.Arrange.Click += delegate { ArrangeScreens(ui); };

            ui.LayoutTip = new ToolTip();
            ui.Header.Disposed += delegate { ui.LayoutTip.Dispose(); };
            ui.LayoutTip.SetToolTip(title, name);
            ui.LayoutTip.SetToolTip(capture, "Save the screens and layout you are using now");
            ui.LayoutTip.SetToolTip(ui.Forget, "Use the layout Windows remembers");
            FillScreens(ui, displays ?? new List<DisplayTarget>());
            FillAudio(ui, audioOutputs ?? new List<AudioDevice>());
            UpdateLayoutLabel(ui);
        }

        void ShowApps(bool show)
        {
            if (showingApps == show) return;
            showingApps = show;
            editorViewport.AutoScrollPosition = Point.Empty;
            LayoutMain();
        }

        void LayoutMain()
        {
            if (editor == null) return;
            var work = (IsHandleCreated ? Screen.FromHandle(Handle) : Screen.PrimaryScreen).WorkingArea;
            int padding = Sc.S(WindowPadding);
            editor.Header.Top = (tabs.Count > visibleTabs ? profileScroll.Bottom : profileViewport.Bottom) + Sc.S(15);
            int contentTop = editor.Header.Bottom + Sc.S(CardGap);
            int available = Math.Max(Sc.S(90), work.Height - (Height - ClientSize.Height) - contentTop - padding - Sc.S(8));
            int bodyHeight = editor.Body.Height;

            editor.Body.Visible = !showingApps;
            if (editor.AppsTab != null)
            {
                editor.DisplaysTab.Style = showingApps ? FlatButton.Kind.Secondary : FlatButton.Kind.Primary;
                editor.DisplaysTab.Invalidate();
                editor.AppsTab.Style = showingApps ? FlatButton.Kind.Primary : FlatButton.Kind.Secondary;
                editor.AppsTab.Text = "Apps (" + Settings.AppsFor(selectedMode).Count + ")";
                editor.AppsTab.Invalidate();
            }
            if (showingApps)
            {
                int appCount = Settings.AppsFor(selectedMode).Count;
                float headH = appCount > 0 ? 72 : 48, footH = appCount > 0 ? 12 : 8;
                int visible = Math.Max(1, Math.Min(Math.Min(appCount, MaxVisibleApps), (int)((available / Sc.F - headH - footH) / AppRowH)));
                if (appCard == null || appCardVisibleRows != visible)
                {
                    if (appCard != null) appCard.Dispose();
                    float rowsHeight = appCount > 0 ? visible * AppRowH : 48;
                    appCard = BuildAppCard(0, windowWidth - 2 * WindowPadding, headH, rowsHeight, footH, visible);
                    appCardVisibleRows = visible;
                }
                appCard.Visible = true;
                bodyHeight = appCard.Height;
            }
            else if (appCard != null) appCard.Visible = false;

            editorViewport.Top = contentTop;
            editorViewport.Height = Math.Min(available, bodyHeight);
            editorViewport.AutoScrollMinSize = new Size(0, bodyHeight);
            ClientSize = new Size(Sc.S(windowWidth), editorViewport.Bottom + padding);
            statusToast.Present(statusText, statusError, ClientSize);
            KeepOnScreen();
        }

        const int MaxVisibleApps = 3;
        const float AppRowH = 48;

        // Two switch columns on every app row, under headings at the top of the list.
        const float SwitchColW = 108, RowButtonW = 24;

        /// <summary>X (in row coordinates) where the open or close switch column starts.</summary>
        static float SwitchColX(float rowWidth, int column)
        {
            float buttons = RowButtonW * 2 + 8;
            return rowWidth - 12 - buttons - 8 - SwitchColW * (2 - column);
        }

        Card BuildAppCard(float x, float w, float headH, float rowsHeight, float footH, int visible)
        {
            var apps = Settings.AppsFor(selectedMode);
            string title = "Apps for " + Modes.Name(selectedMode);
            var card = Place(editorViewport, new Card { Radius = 12 * Sc.F, AccessibleName = title, AccessibleRole = AccessibleRole.Grouping },
                x, 0, w, headH + rowsHeight + footH);
            float iw = w - 32;

            AddLabel(card, title, 16, 16, iw - 140, 24, Sc.Body(true), Theme.Fg);
            addAppButton = Place(card, new FlatButton { Text = "Add app", Glyph = "", GlyphFont = Sc.Icons(12), Font = Sc.Body(true) },
                w - 16 - 116, 12, 116, 32);
            addAppButton.Click += (sender, e) => ShowAddMenu((Control)sender);

            bool scroll = apps.Count > visible;
            var rows = Place(card, new Card { Fill = Theme.Card, Border = Theme.Card, BackColor = Theme.Card, Radius = 0, AutoScroll = scroll },
                8, headH, w - 16, rowsHeight);
            appRows = rows;
            if (scroll) Native.ApplyScrollbarTheme(rows);

            if (apps.Count == 0)
            {
                AddLabel(rows, "Add the apps you want to open when switching to this profile.", 8, 0, w - 32, rowsHeight,
                    Sc.Body(), Theme.Muted, ContentAlignment.MiddleLeft);
            }
            float rowW = w - 16 - (scroll ? SystemInformation.VerticalScrollBarWidth / Sc.F : 0);
            for (int i = 0; i < apps.Count; i++) BuildAppRow(rows, apps[i], i * AppRowH, rowW);

            if (apps.Count > 0)
            {
                // Column headings, lined up over the switches (rows sit 8 + 8 px in from the card edge).
                float rw = rowW - 16, offset = 16;
                var headFont = Sc.Small(true);
                AddLabel(card, "APP", offset + 12, 48, 120, 16, headFont, Theme.Muted);
                AddLabel(card, "OPEN ON SWITCH", offset + SwitchColX(rw, 0), 48, SwitchColW, 16, headFont, Theme.Muted, ContentAlignment.TopCenter);
                AddLabel(card, "CLOSE ON RETURN", offset + SwitchColX(rw, 1), 48, SwitchColW, 16, headFont, Theme.Muted, ContentAlignment.TopCenter);
            }
            return card;
        }

        void BuildAppRow(Card rows, TvApp app, float top, float w)
        {
            Mode mode = selectedMode;
            string name = AppLauncher.NameOf(app);
            string openProfile = Modes.Name(mode), closeProfile = Modes.Name(Settings.OtherAppProfile(mode));
            float rw = w - 16;
            var row = Place(rows, new Card { Fill = Theme.Inset, BackColor = Theme.Card, Radius = 8 * Sc.F,
                AccessibleName = name, AccessibleRole = AccessibleRole.Grouping }, 8, top + 4, rw, AppRowH - 8);

            const float textX = 48, btnW = RowButtonW, switchW = 44;
            var icon = AppCatalog.IconFor(app.Path, Sc.S(24));
            var pic = Place(row, new PictureBox { Image = icon, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Theme.Inset }, 12, 8, 24, 24);
            row.Disposed += delegate { if (icon != null) icon.Dispose(); };

            bool canClose = AppLauncher.CanClose(app.Path);
            float textW = SwitchColX(rw, 0) - textX - 8;
            var title = AddLabel(row, name, textX, 2, textW, 20, Sc.Body(true), Theme.Fg);
            var summary = AddLabel(row, "", textX, 21, textW, 18, Sc.Small(), Theme.Muted);

            var open = Place(row, new Toggle { Name = "openApp", Surface = Theme.Inset, AccessibleName = "Open " + name + " in " + openProfile },
                SwitchColX(rw, 0) + (SwitchColW - switchW) / 2, 8, switchW, 24);
            open.SetQuietly(app.OpenOnSwitch);
            var tips = new ToolTip();
            row.Disposed += delegate { tips.Dispose(); };
            tips.SetToolTip(open, "Opens automatically when switching to " + openProfile + ".");

            var close = Place(row, new Toggle { Name = "closeApp", Surface = Theme.Inset, AccessibleName = "Close " + name + " in " + closeProfile },
                SwitchColX(rw, 1) + (SwitchColW - switchW) / 2, 8, switchW, 24);
            close.SetQuietly(canClose && app.CloseOnReturn);

            Image faded = null;
            row.Disposed += delegate { if (faded != null) faded.Dispose(); };
            Action showState = delegate
            {
                title.ForeColor = app.OpenOnSwitch ? Theme.Fg : Theme.Muted;
                summary.Text = Summary(app, canClose, openProfile, closeProfile);
                summary.ForeColor = app.OpenOnSwitch ? Theme.Muted : Theme.Faint;
                if (icon != null && !app.OpenOnSwitch && faded == null) faded = Faded(icon);
                pic.Image = app.OpenOnSwitch ? icon : faded;

                // Closing only matters for an app that opens, and only some apps can be closed.
                close.Enabled = canClose && app.OpenOnSwitch;
                tips.SetToolTip(close,
                    !canClose ? "Store apps and web links can't be closed automatically - close it yourself."
                    : !app.OpenOnSwitch ? "Turn on the opening switch first."
                    : AppLauncher.IsSteam(app.Path) ? "On: leaves Big Picture when you go back to " + closeProfile + " (and quits Steam if Display Switcher started it).\nOff: Big Picture stays open."
                    : "On: closes " + name + " when you go back to " + closeProfile + " (only the copy Display Switcher opened).\nOff: it stays open.");
            };
            showState();

            open.CheckedChanged += delegate
            {
                bool before = app.OpenOnSwitch;
                app.OpenOnSwitch = open.Checked;
                if (!SaveQuietly())
                {
                    app.OpenOnSwitch = before;
                    open.SetQuietly(before);
                    return;
                }
                DismissStatus();
                showState();
                SetStatus(app.OpenOnSwitch ? name + " will open in " + openProfile + "." : name + " won't open in " + openProfile + ". It stays in the list.", false);
            };
            close.CheckedChanged += delegate
            {
                bool before = app.CloseOnReturn;
                app.CloseOnReturn = close.Checked;
                if (!SaveQuietly())
                {
                    app.CloseOnReturn = before;
                    close.SetQuietly(before);
                    return;
                }
                DismissStatus();
                showState();
                SetStatus(close.Checked ? name + " will close when you go back to " + closeProfile + "." : name + " will stay open in " + closeProfile + ".", false);
            };

            var options = Place(row, new FlatButton { Name = "appOptions", Style = FlatButton.Kind.Icon, Glyph = "", GlyphFont = Sc.Icons(13),
                Text = "Start options", AccessibleName = "Start options for " + name },
                rw - 12 - btnW * 2 - 8, 8, btnW, 24);
            options.Click += delegate { EditAppOptions(app); };
            tips.SetToolTip(options, string.IsNullOrEmpty(app.Args) ? "Start options" : "Start options: " + app.Args);

            var remove = Place(row, new FlatButton { Name = "removeApp", Style = FlatButton.Kind.Icon, Glyph = "", GlyphFont = Sc.Icons(12),
                Text = "Remove " + name },
                rw - 12 - btnW, 8, btnW, 24);
            remove.Click += delegate { BeginInvoke((MethodInvoker)delegate { RemoveApp(mode, app); }); };
            tips.SetToolTip(remove, "Remove from the list");

            foreach (var action in new Control[] { open, close, options, remove })
                action.Enter += delegate { rows.ScrollControlIntoView(row); };
        }

        /// <summary>Grey, see-through copy of an icon, for apps that are switched off.</summary>
        static Image Faded(Image source)
        {
            var bmp = new Bitmap(source.Width, source.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var m = new System.Drawing.Imaging.ColorMatrix(new[]
            {
                new[] { 0.30f, 0.30f, 0.30f, 0, 0 },
                new[] { 0.59f, 0.59f, 0.59f, 0, 0 },
                new[] { 0.11f, 0.11f, 0.11f, 0, 0 },
                new[] { 0f, 0, 0, 0.45f, 0 },
                new[] { 0f, 0, 0, 0, 1 }
            });
            using (var g = Graphics.FromImage(bmp))
            using (var attrs = new System.Drawing.Imaging.ImageAttributes())
            {
                attrs.SetColorMatrix(m);
                g.DrawImage(source, new Rectangle(0, 0, bmp.Width, bmp.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attrs);
            }
            return bmp;
        }

        /// <summary>What happens to this app, in one plain sentence that follows the two switches.</summary>
        static string Summary(TvApp app, bool canClose, string openProfile, string closeProfile)
        {
            // Kept short so it fits beside the switches; the column headings carry the rest.
            if (!app.OpenOnSwitch) return "Won't open in " + openProfile;
            if (!canClose) return "Opens in " + openProfile + " · you close it";
            if (!app.CloseOnReturn) return "Opens in " + openProfile + " · stays open";
            return "Opens in " + openProfile + " · closes in " + closeProfile;
        }

        void ShowAddMenu(Control anchor)
        {
            Mode mode = selectedMode;
            var apps = Settings.AppsFor(mode);
            var menu = new ContextMenuStrip { Renderer = new ThemedMenuRenderer(), Font = Sc.Body(), ImageScalingSize = new Size(Sc.S(18), Sc.S(18)) };
            int added = 0;
            foreach (var preset in AppCatalog.Presets(Sc.S(18)))
            {
                if (apps.Any(a => a.Key == preset.Path.ToLowerInvariant())) continue;
                var c = preset;
                var item = new ToolStripMenuItem(c.Name, c.Image, delegate { BeginInvoke((MethodInvoker)delegate { AddApp(mode, c); }); });
                item.Padding = new Padding(Sc.S(2));
                menu.Items.Add(item);
                added++;
            }
            if (added > 0) menu.Items.Add(new ToolStripSeparator());
            var other = new ToolStripMenuItem("Choose another app...", null, delegate { BeginInvoke((MethodInvoker)delegate { PickApp(mode); }); });
            other.Padding = new Padding(Sc.S(2));
            menu.Items.Add(other);
            menu.Closed += delegate { BeginInvoke((MethodInvoker)delegate { menu.Dispose(); }); };
            menu.Show(anchor, new Point(anchor.Width - menu.PreferredSize.Width, anchor.Height + Sc.S(4)));
        }

        void PickApp(Mode mode)
        {
            AppChoice picked = null;
            using (var picker = new AppPicker(UiNative.DpiOf(Handle)))
                if (picker.ShowDialog(this) == DialogResult.OK) picked = picker.Result;
            if (picked != null) AddApp(mode, picked);
        }

        void AddApp(Mode mode, AppChoice c)
        {
            var apps = Settings.AppsFor(mode);
            if (apps.Any(a => a.Key == c.Path.Trim().ToLowerInvariant()))
            {
                SetStatus(c.Name + " is already in the list.", false);
                return;
            }
            var app = new TvApp { Name = c.Name, Path = c.Path, Args = c.Args ?? "", CloseOnReturn = AppLauncher.CanClose(c.Path) };
            apps.Add(app);
            if (!SaveQuietly()) { apps.Remove(app); return; }
            DismissStatus();
            if (mode == selectedMode) RebuildAppCard(-1, null);
            SetStatus(Modes.Name(mode) + " will open " + c.Name + ".", false);
        }

        void RemoveApp(Mode mode, TvApp app)
        {
            var apps = Settings.AppsFor(mode);
            int index = apps.IndexOf(app);
            if (index < 0) return;
            apps.RemoveAt(index);
            if (!SaveQuietly()) { apps.Insert(index, app); return; }
            DismissStatus();
            if (mode == selectedMode) RebuildAppCard(Math.Min(index, apps.Count - 1), "openApp");
            SetStatus("Removed " + AppLauncher.NameOf(app) + ".", false);
        }

        void EditAppOptions(TvApp app)
        {
            string previousArgs = app.Args;
            bool previousPrimary = app.WaitForPrimary, previousAudio = app.WaitForAudio;
            using (var dialog = new AppStartOptions(UiNative.DpiOf(Handle), app))
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            if (!SaveQuietly())
            {
                app.Args = previousArgs;
                app.WaitForPrimary = previousPrimary;
                app.WaitForAudio = previousAudio;
                return;
            }
            DismissStatus();
            RebuildAppCard(Settings.AppsFor(selectedMode).IndexOf(app), "appOptions");
        }

        void RebuildAppCard(int index, string action)
        {
            if (appCard != null) appCard.Dispose();
            appCard = null;
            LayoutMain();
            if (showingApps) FocusAppAction(index, action);
        }

        void FocusAppAction(int index, string action)
        {
            var target = index >= 0 && index < appRows.Controls.Count && action != null
                ? appRows.Controls[index].Controls[action] : null;
            (target ?? addAppButton).Focus();
        }

        /// <summary>After the window grows (more apps), keep it fully on its screen.</summary>
        void KeepOnScreen()
        {
            if (!IsHandleCreated || !Visible) return;
            var area = Screen.FromHandle(Handle).WorkingArea;
            int top = Math.Max(area.Top, Math.Min(Top, area.Bottom - Height));
            if (top != Top) Top = top;
            int left = Math.Max(area.Left, Math.Min(Left, area.Right - Width));
            if (left != Left) Left = left;
        }

        // ---------------- tray

        void BuildTray()
        {
            trayMenu = new ContextMenuStrip { Renderer = new ThemedMenuRenderer(), ShowImageMargin = true };
            var scale = new Scaler(Native.PrimaryDpi());
            trayMenu.Font = scale.Body();
            trayPc = new ToolStripMenuItem(null, null, delegate { DoSwitch(Mode.PC); });
            trayTv = new ToolStripMenuItem(null, null, delegate { DoSwitch(Mode.TV); });
            trayMenu.Items.Add(trayPc);
            trayMenu.Items.Add(trayTv);
            var more = new ToolStripMenuItem("Additional profiles");
            trayMenu.Items.Add(more);
            var withoutApps = trayMenu.Items.Add("", null, delegate { DoSwitch(Mode.TV, false); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Open " + Program.AppName, null, delegate { ShowWindow(); });
            trayMenu.Items.Add("Settings...", null, delegate { ShowWindow(); OpenSettings(); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Exit", null, delegate { exiting = true; Close(); });
            foreach (ToolStripItem it in trayMenu.Items) it.Padding = new Padding(scale.S(4));
            trayMenu.Opening += delegate
            {
                trayPc.Text = Modes.Name(Mode.PC).Replace("&", "&&");
                trayTv.Text = Modes.Name(Mode.TV).Replace("&", "&&");
                withoutApps.Text = trayTv.Text + " without apps";
                trayPc.Checked = currentMode == Mode.PC;
                trayTv.Checked = currentMode == Mode.TV;
                trayPc.ShortcutKeyDisplayString = Settings.FormatHotkey(Settings.Pc.HotkeyMods, Settings.Pc.HotkeyKey);
                trayTv.ShortcutKeyDisplayString = Settings.FormatHotkey(Settings.Tv.HotkeyMods, Settings.Tv.HotkeyKey);
                while (more.DropDownItems.Count > 0)
                {
                    var item = more.DropDownItems[0];
                    more.DropDownItems.RemoveAt(0);
                    item.Dispose();
                }
                more.Available = Settings.HasAdditionalProfiles;
                foreach (var mode in Settings.ProfileModes.Where(mode => (int)mode > 2))
                {
                    var profile = Settings.For(mode);
                    var item = new ToolStripMenuItem(Modes.Name(mode).Replace("&", "&&"))
                    {
                        Checked = currentMode == mode,
                        ShortcutKeyDisplayString = Settings.FormatHotkey(profile.HotkeyMods, profile.HotkeyKey)
                    };
                    item.Click += delegate { DoSwitch(mode); };
                    more.DropDownItems.Add(item);
                }
            };

            tray = new NotifyIcon { Icon = trayIcon, Text = Program.AppName, Visible = true, ContextMenuStrip = trayMenu };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        }

        // ---------------- window plumbing

        protected override void SetVisibleCore(bool value)
        {
            if (!allowShow)
            {
                value = false;
                if (!IsHandleCreated) CreateHandle();
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterHotkeys();
            if (startCommand != null)
            {
                string cmd = startCommand;
                startCommand = null;
                BeginInvoke((MethodInvoker)delegate { RunCommand(cmd); });
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            UnregisterHotkeys();
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) profileScrollTimer.Dispose();
            base.Dispose(disposing);
        }

        /// <summary>Runs a switch asked for by a desktop shortcut, exactly as the hotkey or buttons would.</summary>
        void RunCommand(string cmd)
        {
            if (cmd == null) return;
            if (setupOpen) { SetStatus("Finish or close the setup wizard before switching modes.", true); return; }
            int code = Program.CommandCode(cmd);
            try { DoSwitch(Program.ResolveSwitch(code), code != 3); }
            catch (Exception ex)
            {
                SetStatus(ex.Message, true);
                Osd.ShowMessage(Mode.Unknown, "Couldn't switch", ex.Message, true);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (Settings.SetupPending) BeginInvoke((MethodInvoker)OpenSetup);
        }

        protected override void WndProc(ref Message m)
        {
            Mode destination;
            if (m.Msg == Native.WM_HOTKEY && registeredHotkeys.TryGetValue(m.WParam.ToInt32(), out destination))
            {
                if (pendingConfirmation != null && (destination == Mode.Unknown || destination == osdMode))
                {
                    Osd.Dismiss();
                    pendingConfirmation.Keep();
                }
                else if (destination == Mode.Unknown) RunCommand("toggle");
                else DoSwitch(destination);
                return;
            }
            else if (m.Msg == Program.ShowWindowMessage && Program.ShowWindowMessage != 0)
            {
                ShowWindow();
                return;
            }
            else if (m.Msg == Program.SwitchCommandMessage && Program.SwitchCommandMessage != 0)
            {
                string cmd = Program.CommandName(m.WParam.ToInt32());
                BeginInvoke((MethodInvoker)delegate { RunCommand(cmd); });
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F5) { RefreshAll(); e.Handled = true; }
            if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; } // hides to tray
            base.OnKeyDown(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (!trayHintShown)
                {
                    trayHintShown = true;
                    tray.ShowBalloonTip(3000, Program.AppName + " is still running",
                        "Press " + Settings.HotkeyText + " any time to switch between profiles.", ToolTipIcon.Info);
                }
                return;
            }
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            UnregisterHotkeys();
            tray.Visible = false;
            tray.Dispose();
            base.OnFormClosing(e);
        }

        void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            try { BeginInvoke((MethodInvoker)delegate { displayChangeTimer.Stop(); displayChangeTimer.Start(); }); } catch { }
        }

        void ShowWindow()
        {
            allowShow = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            RefreshAll();
        }

        // ---------------- hotkeys

        void RegisterHotkeys()
        {
            if (!IsHandleCreated || recordingHotkey || exiting) return;
            var unavailable = new List<string>();
            if (!RegisterHotkey(HOTKEY_TOGGLE, Mode.Unknown, Settings.HotkeyMods, Settings.HotkeyKey))
                unavailable.Add("switch hotkey");
            int id = FIRST_PROFILE_HOTKEY;
            foreach (var mode in Settings.ProfileModes)
            {
                var profile = Settings.For(mode);
                if (profile.HotkeyKey == 0) continue;
                if (!RegisterHotkey(id++, mode, profile.HotkeyMods, profile.HotkeyKey))
                    unavailable.Add(Modes.Name(mode));
            }
            if (unavailable.Count > 0)
                SetStatus("Couldn't register the hotkey for " + string.Join(", ", unavailable) + ". Choose another combination.", true);
        }

        bool RegisterHotkey(int id, Mode mode, uint mods, uint key)
        {
            if (id > 0xBFFF || !Native.RegisterHotKey(Handle, id, mods | Native.MOD_NOREPEAT, key)) return false;
            registeredHotkeys.Add(id, mode);
            return true;
        }

        void UnregisterHotkeys()
        {
            if (IsHandleCreated)
                foreach (int id in registeredHotkeys.Keys) Native.UnregisterHotKey(Handle, id);
            registeredHotkeys.Clear();
        }

        public void SetHotkeyRecording(bool recording)
        {
            if (recordingHotkey == recording) return;
            recordingHotkey = recording;
            if (recording) UnregisterHotkeys();
            else RegisterHotkeys();
        }

        /// <summary>During recording, test the new combination before saving it. None removes a direct shortcut.</summary>
        public string TryChangeHotkey(Mode mode, uint mods, Keys key)
        {
            bool cycle = mode == Mode.Unknown;
            var profile = cycle ? null : Settings.For(mode);
            uint oldMods = cycle ? Settings.HotkeyMods : profile.HotkeyMods;
            uint oldKey = cycle ? Settings.HotkeyKey : profile.HotkeyKey;
            if (key != Keys.None)
            {
                bool isFKey = key >= Keys.F1 && key <= Keys.F24;
                if ((mods & (Native.MOD_CONTROL | Native.MOD_ALT)) == 0 && !isFKey)
                    return "Use Ctrl or Alt with a key, or use an F-key.";
                if (!cycle && Settings.HotkeyMods == mods && Settings.HotkeyKey == (uint)key)
                    return "That combination is already assigned to the cycle hotkey.";
                foreach (var otherMode in Settings.ProfileModes.Where(value => value != mode))
                {
                    var other = Settings.For(otherMode);
                    if (other.HotkeyMods == mods && other.HotkeyKey == (uint)key)
                        return "That combination is already assigned to " + Modes.Name(otherMode) + ".";
                }
                if (!Native.RegisterHotKey(Handle, HOTKEY_TEST, mods | Native.MOD_NOREPEAT, (uint)key))
                    return "That combination is unavailable. Try another one.";
                Native.UnregisterHotKey(Handle, HOTKEY_TEST);
            }

            if (cycle) { Settings.HotkeyMods = mods; Settings.HotkeyKey = (uint)key; }
            else { profile.HotkeyMods = mods; profile.HotkeyKey = (uint)key; }
            try { Settings.Save(); }
            catch (Exception ex)
            {
                if (cycle) { Settings.HotkeyMods = oldMods; Settings.HotkeyKey = oldKey; }
                else { profile.HotkeyMods = oldMods; profile.HotkeyKey = oldKey; }
                return "Couldn't save the hotkey: " + ex.Message;
            }
            if (!recordingHotkey)
            {
                UnregisterHotkeys();
                RegisterHotkeys();
            }
            UpdateModeIndicators();
            return null;
        }

        void OpenSettings()
        {
            if (settingsDialog != null && !settingsDialog.IsDisposed) { settingsDialog.Activate(); return; }
            settingsDialog = new SettingsDialog(this, UiNative.DpiOf(Handle));
            settingsDialog.FormClosed += delegate { settingsDialog = null; };
            settingsDialog.Show(this);
        }

        public void OpenSetup()
        {
            if (setupOpen) return;
            if ((appWorker != null && appWorker.IsAlive) || !SetupSession.TryEnter())
            {
                SetStatus("Wait for the current mode switch to finish before opening setup.", true);
                return;
            }
            setupOpen = true;
            try
            {
                using (var wizard = new SetupWizard(UiNative.DpiOf(Handle)))
                {
                    wizard.ShowDialog(this);
                    if (Settings.SetupPending)
                    {
                        Settings.SetupPending = false;
                        SaveQuietly();
                    }
                    RefreshAll();
                    if (!string.IsNullOrEmpty(wizard.ResultMessage))
                        SetStatus(wizard.ResultMessage, wizard.ResultError);
                }
            }
            finally
            {
                setupOpen = false;
                SetupSession.Exit();
            }
        }

        // ---------------- switching

        /// <summary>The setup to restore if the display change isn't confirmed.</summary>
        Osd.Confirm pendingConfirmation;

        void DoSwitch(Mode mode, bool launchApps = true)
        {
            if (setupOpen) return;
            if (!SetupSession.TryEnter())
            {
                SetStatus("Another mode switch is in progress.", true);
                return;
            }
            string title = Modes.Name(mode).ToUpperInvariant();
            try
            {
                SetStatus("Switching to " + Modes.Name(mode) + "...", false);
                statusToast.Update();

                // Additional profiles use the same confirmation as Profile 2.
                PreviousSetup before = null;
                if (mode != Mode.PC && Settings.ConfirmTvSwitch && currentMode != mode)
                    before = PreviousSetup.Capture();

                string refreshNote;
                bool usedLayout = Modes.Switch(mode, out refreshNote);
                Osd.Dismiss();
                pendingConfirmation = null;
                switchVersion++;
                string prefix = "Switched to " + Modes.Name(mode) + (usedLayout ? " (saved layout)" : "") + ". "
                    + (refreshNote != null ? refreshNote + ". " : "");
                SetStatus(prefix, false);

                var p = Settings.For(mode);
                bool audio = !string.IsNullOrEmpty(p.AudioId);
                var appsToOpen = new List<TvApp>();
                var appsToClose = new List<TvApp>();
                if (launchApps && Settings.SupportsApps(mode))
                {
                    appsToOpen = Settings.AppsFor(mode).Where(a => a.OpenOnSwitch).Select(a => a.Copy()).ToList();
                    appsToClose = Settings.AppsFor(Settings.OtherAppProfile(mode)).Where(a => a.CloseOnReturn).Select(a => a.Copy()).ToList();
                }
                bool hasAppActions = appsToOpen.Count > 0 || appsToClose.Count > 0;

                // Ask "Keep this setup?" on the new screen. Apps wait for the answer: a full-screen app like Steam Big
                // Picture would cover the question, and there's no point opening apps on a screen with no picture.
                Osd.Confirm question = null;
                if (before != null)
                {
                    question = new Osd.Confirm
                    {
                        Keep = delegate
                        {
                            if (pendingConfirmation != question) return;
                            pendingConfirmation = null;
                            SetStatus("Kept " + Modes.Name(mode) + ".", false);
                            if (hasAppActions) RunAppsInBackground(p, appsToOpen, appsToClose);
                        },
                        Revert = delegate
                        {
                            if (pendingConfirmation != question) return;
                            pendingConfirmation = null;
                            RevertSwitch(before);
                        }
                    };
                    pendingConfirmation = question;
                }

                // Screens go blank for a moment during the switch; show the message once they're back.
                ShowOsdSoon(mode, title, refreshNote ?? (usedLayout ? "Saved layout restored" : ""), question);
                if (!launchApps) SetOsdLine(1, "App actions skipped", false);
                if (audio)
                {
                    SetOsdLine(0, "Sound: " + p.AudioName + "...", false);
                    SwitchAudioInBackground(p.AudioId, p.AudioName, prefix, true);
                }
                if (hasAppActions)
                {
                    if (question != null)
                        SetOsdLine(1, "App actions run when you keep this", false);
                    else
                    {
                        if (appsToClose.Count > 0) SetOsdLine(1, "Closing apps...", false);
                        else
                        {
                            string names = appsToOpen.Count == 1 ? AppLauncher.NameOf(appsToOpen[0]) : appsToOpen.Count + " apps";
                            SetOsdLine(1, "Opening " + names + "...", false);
                        }
                        RunAppsInBackground(p, appsToOpen, appsToClose);
                    }
                }
            }
            catch (Exception ex)
            {
                bool refused = ex is DisplayManager.SwitchRefusedException;
                SetStatus(ex.Message + (refused ? " Details: " + SwitchLog.FilePath : ""), true);
                if (pendingConfirmation == null) Osd.ShowMessage(Mode.Unknown, "Couldn't switch", ex.Message, true);
            }
            finally { SetupSession.Exit(); }
            RefreshAll();
            refreshTimer.Stop();
            refreshTimer.Start();
        }

        // The message waits ~1s for the screens to come back; results arriving meanwhile are folded into it.
        // Below the title it has up to two lines: [0] sound, [1] TV app. With neither, it shows osdBase.
        System.Windows.Forms.Timer osdDelay;
        string osdTitle, osdBase;
        Mode osdMode;
        readonly string[] osdLines = new string[2];
        bool osdError;

        string OsdDetail()
        {
            var lines = osdLines.Where(l => !string.IsNullOrEmpty(l)).ToList();
            return lines.Count > 0 ? string.Join("\n", lines) : osdBase;
        }

        void ShowOsdSoon(Mode mode, string title, string baseDetail, Osd.Confirm question = null)
        {
            if (osdDelay != null) { osdDelay.Stop(); osdDelay.Dispose(); }
            osdMode = mode;
            osdTitle = title;
            osdBase = baseDetail;
            osdLines[0] = osdLines[1] = null;
            osdError = false;
            osdDelay = new System.Windows.Forms.Timer { Interval = 900 };
            osdDelay.Tick += delegate
            {
                osdDelay.Stop();
                osdDelay.Dispose();
                osdDelay = null;
                Osd.ShowMessage(osdMode, osdTitle, OsdDetail(), osdError, pendingConfirmation == question ? question : null);
            };
            osdDelay.Start();
        }

        /// <summary>"Go back" (or no answer): restores the previous screens, sound and mode.</summary>
        void RevertSwitch(PreviousSetup before)
        {
            if (!SetupSession.TryEnter())
            {
                SetStatus("Couldn't go back: another switch is in progress.", true);
                return;
            }
            try
            {
                switchVersion++; // stops a TV sound switch that's still waiting in the background
                string warning = before.Restore();
                Settings.LastMode = before.LastProfile != null && Settings.FindProfile(before.LastMode) == before.LastProfile
                    ? before.LastMode : Mode.Unknown;
                SaveQuietly();
                if (Settings.LaptopRefreshFollowsPower)
                {
                    try { DisplayManager.ApplyLaptopRefreshForPower(); } catch { }
                }
                string msg = "Your previous screens are back." + (warning != null ? " " + warning : "");
                SetStatus(msg, warning != null);
                Osd.ShowMessage(Settings.LastMode, "Went back", msg, warning != null);
            }
            catch (Exception ex)
            {
                SetStatus("Couldn't go back: " + ex.Message, true);
                Osd.ShowMessage(Mode.Unknown, "Couldn't go back", ex.Message, true);
            }
            finally { SetupSession.Exit(); }
            RefreshAll();
        }

        /// <summary>Sets one line of the message, whether it is still waiting to appear or already up. False if it already closed.</summary>
        bool SetOsdLine(int index, string text, bool error)
        {
            osdLines[index] = text;
            osdError |= error;
            if (osdDelay != null) return true;
            return Osd.UpdateDetail(OsdDetail(), osdError);
        }

        void SwitchAudioInBackground(string id, string name, string prefix, bool fromSwitch)
        {
            SetStatus(prefix + "Waiting for sound output: " + name + "...", false);
            int version = switchVersion;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err;
                bool ok;
                // Gives up quietly if the switch is undone or replaced meanwhile ("Go back" restores the old sound).
                Func<bool> undone = () => fromSwitch && version != switchVersion;
                try { ok = AudioManager.SetDefault(id, 10000, out err, undone); }
                catch (Exception ex) { ok = false; err = ex.Message; }
                if (!ok && err == null) return;
                if (err != null && !ok) err = err + " (" + name + ")";
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (ok)
                        {
                            SetStatus(prefix + "Sound: " + name, false);
                            if (fromSwitch) SetOsdLine(0, "Sound: " + name, false);
                        }
                        else
                        {
                            SetStatus(prefix + err, true);
                            if (!fromSwitch || !SetOsdLine(0, err, true))
                                Osd.ShowMessage(Mode.Unknown, "Sound not switched", err, true);
                        }
                        RefreshAudio();
                    });
                }
                catch { } // window closed meanwhile
            });
        }

        void RunAppsInBackground(Profile profile, List<TvApp> opening, List<TvApp> closing)
        {
            int version = switchVersion;
            var screenKeys = profile.Keys;
            string audioId = profile.AudioId;
            var previous = appWorker;
            var results = new List<AppLauncher.Result>();
            appWorker = new Thread(delegate ()
            {
                if (previous != null) previous.Join();
                if (version != switchVersion) return;
                AppLauncher.RunAll(opening, closing, screenKeys, audioId, r =>
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (version == switchVersion) OnAppResult(results, r);
                        });
                    }
                    catch { } // window closed meanwhile
                }, () => version != switchVersion);
            });
            appWorker.IsBackground = true;
            appWorker.Start();
        }

        void OnAppResult(List<AppLauncher.Result> results, AppLauncher.Result r)
        {
            results.Add(r);
            AppendStatus(r.Message + ".", r.Error);

            // One short line on screen for all apps: the first problem, or what was opened/closed.
            var errors = results.Where(x => x.Error).ToList();
            string line;
            if (errors.Count > 0)
                line = errors[0].Message + (results.Count > 1 ? "  (+" + (results.Count - 1) + " more)" : "");
            else if (results.Count == 1)
                line = r.Message;
            else
            {
                int opened = results.Count(result => result.Opening);
                int closed = results.Count - opened;
                if (opened == 0) line = "Closed " + closed + " apps";
                else if (closed == 0) line = "Opened " + opened + " apps";
                else line = "Opened " + opened + " · closed " + closed;
            }
            if (!SetOsdLine(1, line, errors.Count > 0) && r.Error)
                Osd.ShowMessage(Mode.Unknown, r.Opening ? "App not opened" : "App still open", r.Message, true);
        }

        void SetStatus(string text, bool error)
        {
            if (statusError && !error) return;
            string message = text.Trim();
            bool changed = message != statusText || error != statusError;
            statusText = message;
            statusError = error;
            statusTimer.Stop();
            if (!error && message.Length > 0) statusTimer.Start();
            statusToast.Present(statusText, statusError, ClientSize);
            if (changed) statusToast.Announce();
        }

        void AppendStatus(string text, bool error)
        {
            SetStatus(statusText + " " + text, error || statusError);
        }

        void DismissStatus()
        {
            statusTimer.Stop();
            statusText = "";
            statusError = false;
            statusToast.Present(statusText, statusError, ClientSize);
        }

        bool SaveQuietly()
        {
            try { Settings.Save(); return true; }
            catch (Exception ex)
            {
                SetStatus("Couldn't save settings: " + ex.Message, true);
                return false;
            }
        }

        // ---------------- profile editing

        void SaveScreens(ProfileUi ui)
        {
            var p = Settings.For(ui.Mode);
            var previousScreens = p.Screens;
            var previousLayout = p.Layout;
            var previousPositions = p.Positions;
            p.Screens = ui.Screens.Rows.Where(r => r.Checked).Select(r => new ScreenRef { Key = r.Key, Name = r.SaveName }).ToList();
            // A saved layout only makes sense for the exact screens it was saved with.
            bool layoutDropped = p.Layout != null && !p.Layout.Keys.SetEquals(p.Keys);
            if (layoutDropped) p.Layout = null;
            bool positionsDropped = p.Positions.Count > 0 && !p.Keys.SetEquals(p.Positions.Keys);
            if (positionsDropped) p.Positions = new Dictionary<string, Rectangle>();
            if (!SaveQuietly())
            {
                p.Screens = previousScreens;
                p.Layout = previousLayout;
                p.Positions = previousPositions;
                FillScreens(ui, displays ?? new List<DisplayTarget>());
                return;
            }
            DismissStatus();
            if (layoutDropped || positionsDropped) SetStatus("The saved layout was cleared because the screen selection changed.", false);
            UpdateLayoutLabel(ui);
            UpdateModeIndicators();
        }

        void SaveCurrentLayout(ProfileUi ui)
        {
            List<DisplayTarget> displays;
            SavedLayout layout;
            try
            {
                displays = DisplayManager.GetDisplays();
                layout = DisplayManager.CaptureLayout();
            }
            catch (Exception ex) { SetStatus(ex.Message, true); return; }

            var p = Settings.For(ui.Mode);
            var previousScreens = p.Screens;
            var previousLayout = p.Layout;
            var previousPositions = p.Positions;
            var keys = layout.Keys;
            var captured = displays.Where(d => keys.Contains(d.Key)).Select(d => new ScreenRef { Key = d.Key, Name = d.DisplayName }).ToList();
            if (captured.Count == 0 || captured.Count != keys.Count)
            {
                SetStatus("The connected displays changed while capturing. Try again.", true);
                return;
            }
            p.Screens = captured;
            p.Layout = layout;
            p.Positions = new Dictionary<string, Rectangle>();
            if (!SaveQuietly())
            {
                p.Screens = previousScreens;
                p.Layout = previousLayout;
                p.Positions = previousPositions;
                return;
            }
            DismissStatus();
            RefreshAll();
            SetStatus("Captured the current layout for " + Modes.Name(ui.Mode) + ".", false);
        }

        void ForgetLayout(ProfileUi ui)
        {
            var p = Settings.For(ui.Mode);
            var previousLayout = p.Layout;
            var previousPositions = p.Positions;
            p.Layout = null;
            p.Positions = new Dictionary<string, Rectangle>();
            if (!SaveQuietly())
            {
                p.Layout = previousLayout;
                p.Positions = previousPositions;
                return;
            }
            DismissStatus();
            UpdateLayoutLabel(ui);
            SetStatus(Modes.Name(ui.Mode) + " will use the layout Windows remembers.", false);
        }

        void UpdateLayoutLabel(ProfileUi ui)
        {
            var profile = Settings.For(ui.Mode);
            bool arranged = profile.Positions.Count > 1 && profile.Keys.SetEquals(profile.Positions.Keys);
            bool saved = arranged || profile.Layout != null;
            ui.Layout.ForeColor = saved ? Theme.Fg : Theme.Muted;
            ui.Layout.Text = arranged ? "Custom screen positions" : saved ? profile.Layout.CompactSummary : "Windows picks the layout";
            ui.Forget.Enabled = saved;
            ui.Arrange.Visible = profile.Keys.Count > 1;
            ui.LayoutTip.SetToolTip(ui.Layout, profile.Layout != null ? profile.Layout.Summary : "");
        }

        void ArrangeScreens(ProfileUi ui)
        {
            var profile = Settings.For(ui.Mode);
            var screens = profile.Screens.GroupBy(screen => screen.Key).Select(group => group.First()).ToList();
            if (screens.Count < 2) return;
            var initial = GetArrangementPreview(profile, screens);
            using (var dialog = new ArrangeDisplaysDialog(Modes.Name(ui.Mode), UiNative.DpiOf(Handle), screens, initial))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var previous = profile.Positions;
                profile.Positions = dialog.Positions;
                if (!SaveQuietly()) { profile.Positions = previous; return; }
            }
            DismissStatus();
            UpdateLayoutLabel(ui);
            SetStatus(ui.Mode == currentMode ? "Arrangement saved. Reapply the profile to use it."
                : "Arrangement saved. Switch to this profile to use it.", false);
        }

        Dictionary<string, Rectangle> GetArrangementPreview(Profile profile, List<ScreenRef> screens)
        {
            var keys = profile.Keys;
            if (keys.SetEquals(profile.Positions.Keys) && DisplayArrangement.IsValid(profile.Positions.Values)) return profile.Positions;
            var bounds = profile.Layout == null ? new Dictionary<string, Rectangle>() : profile.Layout.ScreenBounds();
            if (keys.SetEquals(bounds.Keys) && DisplayArrangement.IsValid(bounds.Values)) return bounds;

            var active = new Dictionary<string, Rectangle>();
            try { active = DisplayManager.CaptureLayout().ScreenBounds(); } catch { }
            var selected = active.Where(pair => keys.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value);
            if (keys.SetEquals(selected.Keys) && DisplayArrangement.IsValid(selected.Values)) return selected;

            var sizes = new Dictionary<string, Rectangle>();
            foreach (var screen in screens)
            {
                Rectangle known;
                if (bounds.TryGetValue(screen.Key, out known) || active.TryGetValue(screen.Key, out known))
                {
                    sizes.Add(screen.Key, known);
                    continue;
                }
                var target = displays == null ? null : displays.FirstOrDefault(display => display.Key == screen.Key);
                Size preferred = target == null ? Size.Empty : DisplayManager.PreferredSize(target);
                var size = preferred.Width > 0 && preferred.Height > 0 ? preferred : new Size(1920, 1080);
                sizes.Add(screen.Key, new Rectangle(Point.Empty, size));
            }
            return DisplayArrangement.InRow(screens.Select(screen => screen.Key), sizes);
        }

        static string ShortName(string displayName)
        {
            int i = displayName.LastIndexOf("  (", StringComparison.Ordinal);
            return i > 0 ? displayName.Substring(0, i) : displayName;
        }

        void OnAudioChanged(ProfileUi ui)
        {
            var item = ui.Audio.SelectedEntry;
            string id = item.Id;
            string name = id == "" ? "" : item.Name;
            var p = Settings.For(ui.Mode);
            string previousId = p.AudioId, previousName = p.AudioName;
            p.AudioId = id;
            p.AudioName = name;
            if (!SaveQuietly())
            {
                p.AudioId = previousId;
                p.AudioName = previousName;
                FillAudio(ui, audioOutputs ?? new List<AudioDevice>());
                return;
            }
            DismissStatus();

            if (id == "")
            {
                SetStatus(Modes.Name(ui.Mode) + " will leave the sound output as it is.", false);
                return;
            }
            // If we're already in that mode, apply the choice right away.
            if (currentMode == ui.Mode) SwitchAudioInBackground(id, name, "", false);
            else SetStatus("Saved: " + Modes.Name(ui.Mode) + " will play sound on " + name + ".", false);
        }

        // ---------------- refresh

        void FillScreens(ProfileUi ui, List<DisplayTarget> displays)
        {
            var p = Settings.For(ui.Mode);
            var keys = p.Keys;
            var rows = new List<CheckList.Row>();
            foreach (var d in displays)
                rows.Add(new CheckList.Row
                {
                    Key = d.Key, SaveName = d.DisplayName, Text = ShortName(d.DisplayName) + "  ·  " + d.Connection,
                    Checked = keys.Contains(d.Key), Glyph = Theme.GlyphMonitor, Active = d.Active
                });
            // Screens saved in the profile but not plugged in right now (e.g. the TV while it's off).
            foreach (var s in p.Screens)
            {
                if (displays.Any(d => d.Key == s.Key)) continue;
                rows.Add(new CheckList.Row
                {
                    Key = s.Key, SaveName = s.Name, Text = ShortName(s.Name), Checked = true, Dim = true,
                    Glyph = Theme.GlyphMonitor, Detail = "NOT CONNECTED"
                });
            }
            ui.Screens.SetRows(rows);
            ui.EmptyScreens.Visible = rows.Count == 0;
        }

        void FillAudio(ProfileUi ui, List<AudioDevice> outputs)
        {
            var p = Settings.For(ui.Mode);
            ui.Audio.SetOutputs(outputs, p.AudioId, p.AudioName);
        }

        void RefreshAudio()
        {
            if (editor == null || editor.Audio.DroppedDown) return;
            try
            {
                audioOutputs = AudioManager.GetOutputs();
                FillAudio(editor, audioOutputs);
            }
            catch (Exception ex) { SetStatus("Couldn't read sound devices: " + ex.Message, true); }
        }

        void RefreshAll()
        {
            if (editor == null) return;
            string error = null;
            try { displays = DisplayManager.GetDisplays(); }
            catch (Exception ex) { displays = null; error = ex.Message; }
            RefreshAudio();
            FillScreens(editor, displays ?? new List<DisplayTarget>());
            UpdateLayoutLabel(editor);
            UpdateModeIndicators();
            if (error != null) SetStatus(error, true);
        }

        void UpdateModeIndicators()
        {
            if (editor == null) return;
            bool? surround = NvidiaSurround.IsEnabled();
            currentMode = displays == null ? Mode.Unknown : Modes.Current(displays, surround);
            var connected = displays == null ? null : new HashSet<string>(displays.Select(display => display.Key));
            foreach (var tab in tabs)
            {
                var profile = Settings.For(tab.Mode);
                var button = tab.Button;
                button.Selected = tab.Mode == selectedMode;
                button.Active = tab.Mode == currentMode;
                if (button.Active) button.Subtitle = "Active";
                else if (profile.Screens.Count == 0) button.Subtitle = "No screens selected";
                else if (profile.ChangesSurround(surround)) button.Subtitle = profile.Layout.SurroundEnabled.Value ? "Enables NVIDIA Surround" : "Disables NVIDIA Surround";
                else if (connected != null && !profile.Keys.Overlaps(connected)) button.Subtitle = "Displays disconnected";
                else button.Subtitle = profile.Screens.Count + (profile.Screens.Count == 1 ? " screen" : " screens");
                string profileShortcut = Settings.FormatHotkey(profile.HotkeyMods, profile.HotkeyKey);
                if (profileShortcut.Length > 0) button.Subtitle += "  ·  " + profileShortcut;
                button.AccessibleDescription = button.Subtitle;
                button.Invalidate();
            }

            var selected = Settings.For(selectedMode);
            int total = selected.Screens.Count;
            int available = connected == null ? 0 : selected.Keys.Count(connected.Contains);
            bool changesSurround = selected.ChangesSurround(surround);
            editor.State.Text = total == 0 ? "Choose the screens this profile should turn on."
                : changesSurround ? "Screen availability updates after NVIDIA Surround switches."
                : connected == null ? "Display availability is unknown. Use Refresh to try again."
                : available == 0 ? "Connect a screen in this profile to switch."
                : available == total ? (available == 1 ? "1 screen connected" : available + " screens connected")
                : available + " of " + total + " screens connected";
            editor.Apply.Enabled = total > 0 && (connected == null || available > 0 || changesSurround);
            editor.Apply.Text = selectedMode == currentMode ? "Reapply profile" : "Switch to this profile";
            if (editor.Wizard != null) editor.Wizard.Visible = total == 0;
            string shortcut = Settings.FormatHotkey(selected.HotkeyMods, selected.HotkeyKey);
            editor.Hotkey.Text = shortcut.Length == 0 ? "Set hotkey" : "Edit hotkey";
            editor.LayoutTip.SetToolTip(editor.Hotkey, shortcut.Length == 0 ? "Assign a direct switch shortcut" : shortcut);

            string hk = Settings.HotkeyText;
            cycleShortcut.Text = "Cycle profiles  ·  " + hk;
            string mode = currentMode == Mode.Unknown ? "Custom setup" : Modes.Name(currentMode);
            activeProfile.Text = currentMode == Mode.Unknown ? mode : "Active: " + mode;
            string trayText = Program.AppName + " - " + mode + " (" + hk + ")";
            tray.Text = trayText.Length <= 63 ? trayText : Program.AppName + " - " + mode;
            LayoutMain();
        }

        class RenameProfileDialog : ThemedForm
        {
            readonly Mode mode;
            TextBox input;
            Label error;

            public RenameProfileDialog(Mode mode, int dpi) : base(dpi)
            {
                this.mode = mode;
                Text = "Rename profile";
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = MinimizeBox = false;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.CenterParent;
                KeyPreview = true;
                BuildUi();
            }

            protected override void BuildUi()
            {
                string value = input == null ? Modes.Name(mode) : input.Text;
                ClearUi();
                const float width = 416;
                ClientSize = new Size(Sc.S(width), Sc.S(172));
                Caption(this, "Profile name", 16, 16, width - 32);
                input = Place(this, new TextField(Sc, value, "Profile name"), 16, 36, width - 32, 36).Input;
                input.MaxLength = Settings.MaxProfileNameLength;
                error = AddLabel(this, "Leave blank to restore " + Modes.DefaultName(mode) + ".", 16, 80, width - 32, 38, Sc.Body(), Theme.Muted);
                var save = Place(this, new FlatButton { Text = "Save", Font = Sc.Body(true), Style = FlatButton.Kind.Primary },
                    width - 104, 124, 88, 32);
                save.Click += delegate { SaveName(); };
                var cancel = Place(this, new FlatButton { Text = "Cancel", Font = Sc.Body() },
                    width - 200, 124, 88, 32);
                cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
                ActiveControl = input;
                input.SelectAll();
            }

            void SaveName()
            {
                try { Settings.RenameProfile(mode, input.Text); }
                catch (Exception ex)
                {
                    error.Text = "Couldn't rename the profile. " + ex.Message;
                    error.ForeColor = Theme.Danger;
                    return;
                }
                DialogResult = DialogResult.OK;
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; e.SuppressKeyPress = true; }
                if (e.KeyCode == Keys.Enter && input.Focused) { SaveName(); e.SuppressKeyPress = true; }
                base.OnKeyDown(e);
            }
        }

        class ProfileHotkeyDialog : ThemedForm
        {
            const float WidthLogical = 460;
            readonly MainForm main;
            public readonly Mode Mode;
            HotkeyBox hotkey;
            Label status;
            FlatButton removeHotkey;

            public ProfileHotkeyDialog(MainForm main, Mode mode, int dpi) : base(dpi)
            {
                this.main = main;
                Mode = mode;
                Text = Modes.Name(mode) + " hotkey";
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = MinimizeBox = false;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.CenterParent;
                KeyPreview = true;
                BuildUi();
            }

            protected override void BuildUi()
            {
                if (hotkey != null) hotkey.SetRecording(false);
                ClearUi();
                ClientSize = new Size(Sc.S(WidthLogical), Sc.S(184));
                Caption(this, "Direct switch hotkey", 16, 16, WidthLogical - 32);
                hotkey = Place(this, new HotkeyBox { Font = Sc.Body(true), AccessibleName = "Direct switch hotkey" },
                    16, 40, WidthLogical - 144, 40);
                hotkey.RecordingChanged += delegate
                {
                    main.SetHotkeyRecording(hotkey.Recording);
                    Report(hotkey.Recording ? "Press Ctrl or Alt with a key, or use an F-key. Esc cancels." : "", false);
                };
                hotkey.Recorded += (mods, key) => ChangeHotkey(mods, key);
                removeHotkey = Place(this, new FlatButton { Text = "Clear hotkey", Font = Sc.Body() },
                    WidthLogical - 116, 40, 100, 40);
                removeHotkey.Click += delegate { ChangeHotkey(0, Keys.None); };
                status = AddLabel(this, "", 16, 88, WidthLogical - 32, 40, Sc.Body(), Theme.Muted);
                var done = Place(this, new FlatButton { Text = "Done", Style = FlatButton.Kind.Primary, Font = Sc.Body(true) },
                    WidthLogical - 96, 136, 80, 32);
                done.Click += delegate { Close(); };
                UpdateHotkey();
            }

            void ChangeHotkey(uint mods, Keys key)
            {
                string error = main.TryChangeHotkey(Mode, mods, key);
                if (error != null) { Report(error, true); return; }
                UpdateHotkey();
                hotkey.SetRecording(false);
                Report(key == Keys.None ? "Hotkey cleared." : "Press " + hotkey.Combo + " to switch to " + Modes.Name(Mode) + ".", false);
            }

            void UpdateHotkey()
            {
                var profile = Settings.For(Mode);
                hotkey.Combo = Settings.FormatHotkey(profile.HotkeyMods, profile.HotkeyKey);
                hotkey.Invalidate();
                removeHotkey.Enabled = profile.HotkeyKey != 0;
            }

            void Report(string message, bool error)
            {
                status.Text = message;
                status.ForeColor = error ? Theme.Danger : Theme.Muted;
            }

            protected override void OnFormClosed(FormClosedEventArgs e)
            {
                hotkey.SetRecording(false);
                base.OnFormClosed(e);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape && !hotkey.Recording) { Close(); e.Handled = true; }
                base.OnKeyDown(e);
            }
        }
    }

    /// <summary>The screens, sound output and mode in use before a switch, so "Go back" can restore them.</summary>
    class PreviousSetup
    {
        public SavedLayout Layout;
        public string AudioId;
        public Mode LastMode;
        public Profile LastProfile;

        /// <summary>Snapshot of what's on now, or null if it can't be read (then the switch simply isn't confirmed).</summary>
        public static PreviousSetup Capture()
        {
            try
            {
                var p = new PreviousSetup
                {
                    Layout = DisplayManager.CaptureLayout(),
                    LastMode = Settings.LastMode,
                    LastProfile = Settings.FindProfile(Settings.LastMode)
                };
                try { p.AudioId = AudioManager.GetDefaultId(); } catch { }
                return p;
            }
            catch (Exception ex)
            {
                SwitchLog.Write("Couldn't remember the current setup before switching, so the switch won't ask to confirm: " + ex.Message);
                return null;
            }
        }

        /// <summary>Puts the screens and sound back (same way the setup wizard does). Returns a warning, or null if all went back.</summary>
        public string Restore()
        {
            string warning = null;
            bool restored;
            try { restored = DisplayManager.ApplyLayout(Layout, false); }
            catch { restored = false; }
            if (!restored)
            {
                // The exact layout no longer fits (a screen was unplugged): turn the same screens back on, Windows picks the layout.
                var keys = Layout.Keys;
                DisplayManager.Apply(d => keys.Contains(d.Key), false);
                warning = "Windows chose the layout for the screens that are still connected.";
            }
            if (!string.IsNullOrEmpty(AudioId))
            {
                try
                {
                    string error;
                    if (AudioManager.GetDefaultId() != AudioId && !AudioManager.SetDefault(AudioId, 3000, out error))
                        warning = (warning != null ? warning + " " : "") + "Couldn't restore the sound output. " + error;
                }
                catch (Exception ex) { warning = (warning != null ? warning + " " : "") + "Couldn't restore the sound output. " + ex.Message; }
            }
            return warning;
        }
    }

    // ------------------------------------------------------------------ Settings
    class SettingsDialog : ThemedForm
    {
        readonly MainForm main;
        HotkeyBox hotkey;
        Toggle darkMode;
        Label hint, logStatus;

        public SettingsDialog(MainForm main, int dpi) : base(dpi)
        {
            this.main = main;
            Text = "Settings";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;
            BuildUi();
        }

        protected override void BuildUi()
        {
            if (hotkey != null) hotkey.SetRecording(false);
            ClearUi();
            const float w = 460;
            ClientSize = new Size(Sc.S(w), Sc.S(408));

            var tips = new ToolTip();
            Caption(this, "Cycle profiles hotkey", 24, 24, w - 48);
            hotkey = Place(this, new HotkeyBox { Font = Sc.Body(true), Combo = Settings.HotkeyText }, 24, 48, w - 48, 40);
            hotkey.Disposed += delegate { tips.Dispose(); };
            tips.SetToolTip(hotkey, "Cycles through profiles from anywhere. Click to change it.");
            hotkey.RecordingChanged += delegate
            {
                main.SetHotkeyRecording(hotkey.Recording);
                SetHint(hotkey.Recording ? "Press Ctrl and/or Alt with a key. Esc cancels." : "", false);
            };
            hotkey.Recorded += (mods, key) =>
            {
                string err = main.TryChangeHotkey(Mode.Unknown, mods, key);
                if (err != null) { SetHint(err, true); return; }
                hotkey.Combo = Settings.HotkeyText;
                hotkey.SetRecording(false);
                SetHint("Saved. Press " + Settings.HotkeyText + " to switch.", false);
            };
            hint = AddLabel(this, "", 24, 96, w - 48, 24, Sc.Small(), Theme.Muted);

            Caption(this, "General", 24, 128, w - 48);
            var startup = Place(this, new Toggle { Text = "Start with Windows", Font = Sc.Body(), ForeColor = Theme.Fg }, 24, 152, w - 48, 24);
            try { startup.SetQuietly(Settings.StartWithWindows); } catch { }
            startup.CheckedChanged += delegate
            {
                try { Settings.StartWithWindows = startup.Checked; }
                catch (Exception ex) { SetHint("Couldn't change startup setting: " + ex.Message, true); }
            };
            tips.SetToolTip(startup, "Runs quietly in the tray, so the hotkey always works.");

            var refresh = Place(this, new Toggle { Text = "Laptop refresh rate follows charger / battery", Font = Sc.Body(), ForeColor = Theme.Fg }, 24, 184, w - 48, 24);
            refresh.SetQuietly(Settings.LaptopRefreshFollowsPower);
            refresh.CheckedChanged += delegate
            {
                Settings.LaptopRefreshFollowsPower = refresh.Checked;
                try { Settings.Save(); } catch (Exception ex) { SetHint("Couldn't save settings: " + ex.Message, true); return; }
                if (!refresh.Checked) return;
                try
                {
                    string note = DisplayManager.ApplyLaptopRefreshForPower();
                    if (note != null) SetHint(note, false);
                }
                catch (Exception ex) { SetHint(ex.Message, true); }
            };
            tips.SetToolTip(refresh, "Uses the highest rate on the charger and " + DisplayManager.BatteryRefreshHz
                + " Hz on battery. Applied after every profile switch.");

            var confirm = Place(this, new Toggle { Text = "Confirm switches to secondary profiles", Font = Sc.Body(), ForeColor = Theme.Fg }, 24, 216, w - 48, 24);
            confirm.SetQuietly(Settings.ConfirmTvSwitch);
            confirm.CheckedChanged += delegate
            {
                Settings.ConfirmTvSwitch = confirm.Checked;
                try { Settings.Save(); } catch (Exception ex) { SetHint("Couldn't save settings: " + ex.Message, true); }
            };
            tips.SetToolTip(confirm, "Select Keep or press Enter within 15 seconds. If the timer runs out, your previous screens come back.");

            darkMode = Place(this, new Toggle { Text = "Dark mode", Font = Sc.Body(), ForeColor = Theme.Fg }, 24, 248, w - 48, 24);
            tips.SetToolTip(darkMode, "Switches Display Switcher between dark and light.");
            darkMode.SetQuietly(Theme.IsDark);
            darkMode.CheckedChanged += delegate
            {
                bool? previous = Settings.DarkMode;
                Settings.DarkMode = darkMode.Checked;
                try { Settings.Save(); }
                catch (Exception ex)
                {
                    Settings.DarkMode = previous;
                    darkMode.SetQuietly(Theme.IsDark);
                    SetHint("Couldn't save settings: " + ex.Message, true);
                    return;
                }
                BeginInvoke((MethodInvoker)delegate
                {
                    Theme.Refresh();
                    foreach (var form in Application.OpenForms.OfType<ThemedForm>().ToArray())
                        form.ApplyTheme();
                    darkMode.Focus();
                });
            };

            var setup = Place(this, new FlatButton { Text = "Setup wizard", Font = Sc.Body() }, 24, 296, 128, 32);
            setup.Click += delegate
            {
                Close();
                main.BeginInvoke((MethodInvoker)main.OpenSetup);
            };
            var log = Place(this, new FlatButton { Text = "Open switch log", Font = Sc.Body() }, 164, 296, 132, 32);
            log.Click += delegate { OpenSwitchLog(); };
            logStatus = AddLabel(this, "", 24, 336, w - 48, 24, Sc.Small(), Theme.Muted);
            AddLabel(this, "About " + Program.AppName + " · Version " + Application.ProductVersion,
                24, 360, w - 48, 24, Sc.Small(), Theme.Muted, ContentAlignment.MiddleLeft);
            var done = Place(this, new FlatButton { Style = FlatButton.Kind.Primary, Text = "Done", Font = Sc.Body(true) }, w - 24 - 96, 296, 96, 32);
            done.Click += delegate { Close(); };
            ActiveControl = done;
        }

        void OpenSwitchLog()
        {
            logStatus.ForeColor = Theme.Muted;
            logStatus.Text = "";
            if (!File.Exists(SwitchLog.FilePath))
            {
                logStatus.Text = "No switch log has been written yet.";
                return;
            }
            try
            {
                using (var process = System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(SwitchLog.FilePath) { UseShellExecute = true })) { }
            }
            catch (Exception ex)
            {
                logStatus.ForeColor = Theme.Danger;
                logStatus.Text = "Couldn't open the switch log. " + ex.Message;
            }
        }

        void SetHint(string text, bool error)
        {
            hint.Text = text;
            hint.ForeColor = error ? Theme.Danger : Theme.Muted;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            hotkey.SetRecording(false);
            base.OnFormClosed(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape && !hotkey.Recording) { Close(); e.Handled = true; }
            base.OnKeyDown(e);
        }
    }

    // ------------------------------------------------------------------ App picker
    class AppPicker : ThemedForm
    {
        List<AppChoice> all = new List<AppChoice>();
        bool loaded;
        ListView list;
        TextBox search;
        ImageList images;
        public AppChoice Result;

        public AppPicker(int dpi) : base(dpi)
        {
            Text = "Choose an app for " + Modes.Name(Mode.TV);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BuildUi();
            Shown += delegate { search.Focus(); LoadInBackground(); };
        }

        protected override void BuildUi()
        {
            string query = search != null ? search.Text : "";
            ClearUi();
            if (images != null) images.Dispose();
            const float w = 480;
            ClientSize = new Size(Sc.S(w), Sc.S(560));

            var box = Place(this, new TextField(Sc, query, "Search apps"), 16, 16, w - 32, 40);
            search = box.Input;
            Native.SetPlaceholder(search, "Search apps");
            search.TextChanged += delegate { Fill(); };
            search.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Down && list.Items.Count > 0) { list.Focus(); e.Handled = true; }
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Choose(); }
            };

            int iconPx = Sc.S(20);
            images = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(iconPx, iconPx) };
            images.Images.Add("blank", new Bitmap(iconPx, iconPx));
            // A taller row image gives the rows some breathing room (rows are as tall as the image list).
            var rowSpacer = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(1, Sc.S(30)) };
            list = Place(this, new ListView
            {
                View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true, MultiSelect = false,
                HideSelection = false, SmallImageList = rowSpacer, BackColor = Theme.Card, ForeColor = Theme.Fg,
                BorderStyle = BorderStyle.None, Font = Sc.Body(), AccessibleName = "Available apps"
            }, 16, 68, w - 32, 420);
            list.Columns.Add("App", list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
            Native.ApplyScrollbarTheme(list);
            // Draw rows ourselves: Windows' own selection is a light bar that clashes with the dark theme.
            list.OwnerDraw = true;
            list.DrawColumnHeader += (s, e) => { e.DrawDefault = true; };
            ListViewItem hovered = null;
            list.MouseMove += (s, e) =>
            {
                var item = list.GetItemAt(e.X, e.Y);
                if (hovered == item) return;
                hovered = item;
                list.Invalidate();
            };
            list.MouseLeave += delegate { hovered = null; list.Invalidate(); };
            list.DrawItem += (s, e) =>
            {
                bool sel = e.Item.Selected;
                var bounds = new Rectangle(0, e.Bounds.Top, list.ClientSize.Width, e.Bounds.Height);
                var fill = e.Item == hovered && e.Item.Tag != null ? Theme.Hover : sel ? Theme.AccentSoft : Theme.Card;
                using (var b = new SolidBrush(fill)) e.Graphics.FillRectangle(b, bounds);
                if (sel) using (var bar = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(bar, 0, bounds.Top + Sc.S(6), Sc.S(3), bounds.Height - Sc.S(12));
                int x = Sc.S(12);
                Image img = e.Item.ImageKey != null && images.Images.ContainsKey(e.Item.ImageKey) ? images.Images[e.Item.ImageKey] : null;
                if (img != null && e.Item.Tag != null)
                {
                    e.Graphics.DrawImage(img, x, bounds.Top + (bounds.Height - img.Height) / 2, img.Width, img.Height);
                    x += img.Width + Sc.S(12);
                }
                TextRenderer.DrawText(e.Graphics, e.Item.Text, list.Font, new Rectangle(x, bounds.Top, bounds.Width - x, bounds.Height),
                    e.Item.Tag != null ? Theme.Fg : Theme.Muted, fill,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (list.Focused && e.Item.Focused)
                {
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    Theme.DrawFocus(e.Graphics, bounds, Sc.F);
                }
            };
            list.DrawSubItem += (s, e) => { };
            list.ItemSelectionChanged += delegate { list.Invalidate(); };
            list.GotFocus += delegate { list.Invalidate(); };
            list.LostFocus += delegate { list.Invalidate(); };
            list.DoubleClick += delegate { Choose(); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) Choose(); };

            var browse = Place(this, new FlatButton { Style = FlatButton.Kind.Ghost, Text = "Not listed? Browse for a file...", Font = Sc.Body(), TextAlignLeft = true, Radius = 6 },
                16, 504, 230, 34);
            browse.Click += delegate { Browse(); };
            var ok = Place(this, new FlatButton { Style = FlatButton.Kind.Primary, Text = "Choose", Font = Sc.Body(true) }, w - 16 - 100 - 8 - 88, 504, 100, 32);
            ok.Click += delegate { Choose(); };
            var cancel = Place(this, new FlatButton { Text = "Cancel", Font = Sc.Body() }, w - 16 - 88, 504, 88, 32);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            CancelButton = null;
            KeyPreview = true;

            if (loaded) { AddImages(); Fill(); }
            else list.Items.Add(new ListViewItem("Loading apps...") { ForeColor = Theme.Muted });
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; e.Handled = true; }
            base.OnKeyDown(e);
        }

        /// <summary>Reading the Start menu and icons takes a few seconds, so do it without freezing the window.</summary>
        void LoadInBackground()
        {
            int iconPx = Sc.S(20);
            var worker = new Thread(delegate ()
            {
                List<AppChoice> apps;
                try { apps = AppCatalog.AllApps(iconPx); }
                catch { apps = new List<AppChoice>(); }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        all = apps;
                        loaded = true;
                        AddImages();
                        Fill();
                    });
                }
                catch { } // picker closed before loading finished
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA); // the Shell objects used for Store apps want STA
            worker.Start();
        }

        void AddImages()
        {
            for (int i = 0; i < all.Count; i++)
                if (all[i].Image != null) images.Images.Add("i" + i, all[i].Image);
        }

        void Fill()
        {
            if (!loaded) return;
            string q = search.Text.Trim();
            list.BeginUpdate();
            list.Items.Clear();
            for (int i = 0; i < all.Count; i++)
            {
                if (q.Length > 0 && all[i].Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                list.Items.Add(new ListViewItem(all[i].Name, all[i].Image != null ? "i" + i : "blank") { Tag = all[i] });
            }
            if (list.Items.Count == 0)
                list.Items.Add(new ListViewItem("No apps match \"" + q + "\"") { ForeColor = Theme.Muted });
            list.EndUpdate();
            if (list.Items.Count > 0 && list.Items[0].Tag != null)
            {
                list.Items[0].Selected = true;
                list.Items[0].Focused = true;
            }
            // Start at the top. Done after layout, otherwise the list keeps the scroll position of the last added row.
            BeginInvoke((MethodInvoker)delegate
            {
                if (list.IsDisposed || list.Items.Count == 0) return;
                list.TopItem = list.Items[0];
                list.EnsureVisible(0);
            });
        }

        void Choose()
        {
            if (list.SelectedItems.Count == 0 || !(list.SelectedItems[0].Tag is AppChoice)) return;
            Result = (AppChoice)list.SelectedItems[0].Tag;
            DialogResult = DialogResult.OK;
        }

        void Browse()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "App to open in " + Modes.Name(Mode.TV),
                Filter = "Apps and shortcuts (*.exe;*.lnk;*.url;*.bat;*.cmd)|*.exe;*.lnk;*.url;*.bat;*.cmd|All files (*.*)|*.*",
                DereferenceLinks = false
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                Result = new AppChoice
                {
                    Name = Path.GetFileNameWithoutExtension(dlg.FileName),
                    Path = dlg.FileName,
                    Image = AppCatalog.IconFor(dlg.FileName, Sc.S(20))
                };
                DialogResult = DialogResult.OK;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && images != null) images.Dispose();
            base.Dispose(disposing);
        }
    }

    // ------------------------------------------------------------------ App start options
    class AppStartOptions : ThemedForm
    {
        TextBox box;
        Toggle primary, audio;
        readonly TvApp app;
        readonly bool hasArguments;
        string value;
        bool waitForPrimary, waitForAudio;

        public AppStartOptions(int dpi, TvApp app) : base(dpi)
        {
            this.app = app;
            hasArguments = AppLauncher.CanClose(app.Path) && !AppLauncher.IsSteam(app.Path);
            value = app.Args;
            waitForPrimary = app.WaitForPrimary;
            waitForAudio = app.WaitForAudio;
            Text = "Start options for " + AppLauncher.NameOf(app);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;
            BuildUi();
        }

        protected override void BuildUi()
        {
            if (box != null) value = box.Text;
            if (primary != null) waitForPrimary = primary.Checked;
            if (audio != null) waitForAudio = audio.Checked;
            ClearUi();
            const float w = 470;
            float y = 16;
            if (hasArguments)
            {
                AddLabel(this, "Command-line arguments", 16, y, w - 32, 16, Sc.Body(), Theme.Muted);
                var frame = Place(this, new TextField(Sc, value ?? "", "Command-line arguments"), 16, y + 24, w - 32, 32);
                box = frame.Input;
                Native.SetPlaceholder(box, "For example, --fullscreen");
                y += 72;
            }
            else
            {
                // Explain why there's no arguments box, rather than leaving it to look missing.
                AddLabel(this, AppLauncher.IsSteam(app.Path) ? "Steam Big Picture doesn't take command-line arguments."
                    : "Store apps and web links don't take command-line arguments.", 16, y, w - 32, 24, Sc.Body(), Theme.Muted);
                y += 32;
            }

            primary = Place(this, new Toggle { Text = "Wait for a screen in this profile to become the main display",
                Font = Sc.Body(), ForeColor = Theme.Fg, Surface = BackColor }, 16, y, w - 32, 24);
            primary.SetQuietly(waitForPrimary);
            audio = Place(this, new Toggle { Text = "Wait for this profile’s sound output to become the default",
                Font = Sc.Body(), ForeColor = Theme.Fg, Surface = BackColor }, 16, y + 32, w - 32, 24);
            audio.SetQuietly(waitForAudio);
            AddLabel(this, "Apps are skipped after 12 seconds if a selected check is still pending.",
                16, y + 64, w - 32, 16, Sc.Small(), Theme.Muted);
            AddLabel(this, "Choose a sound output in the profile to use this check.",
                16, y + 88, w - 32, 16, Sc.Small(), Theme.Muted);
            y += 120;
            ClientSize = new Size(Sc.S(w), Sc.S(y + 48));
            var ok = Place(this, new FlatButton { Style = FlatButton.Kind.Primary, Text = "Save", Font = Sc.Body(true) }, w - 200, y, 88, 32);
            ok.Click += delegate { SaveOptions(); };
            var cancel = Place(this, new FlatButton { Text = "Cancel", Font = Sc.Body() }, w - 104, y, 88, 32);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            ActiveControl = (Control)box ?? primary;
        }

        void SaveOptions()
        {
            if (box != null) app.Args = box.Text.Trim();
            app.WaitForPrimary = primary.Checked;
            app.WaitForAudio = audio.Checked;
            DialogResult = DialogResult.OK;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter) { SaveOptions(); e.Handled = e.SuppressKeyPress = true; }
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; e.Handled = true; }
            base.OnKeyDown(e);
        }
    }

    // ------------------------------------------------------------------ On-screen message
    /// <summary>
    /// A large message shown briefly in the middle of the main screen, then faded out. Click-through, never steals focus.
    /// With a <see cref="Confirm"/> it instead asks "Keep this setup?" with a countdown, and takes focus so
    /// Enter keeps and Esc goes back; if nobody answers (e.g. the TV shows no picture), it goes back by itself.
    /// </summary>
    class Osd : Form
    {
        public class Confirm
        {
            public int Seconds = 15;
            public Action Keep, Revert;
        }

        static Osd current;

        readonly Label lblDetail;
        readonly System.Windows.Forms.Timer timer;
        int elapsed;
        const int TickMs = 30;
        int holdMs = 2200; // how long the message stays before fading (longer for errors)

        readonly Confirm confirm;
        Label lblCountdown;
        bool decided;

        public static void ShowMessage(Mode mode, string title, string detail, bool error, Confirm confirm = null)
        {
            // A message replaced by a newer one is not an answer: its Keep/Revert simply never run.
            if (current != null && !current.IsDisposed) current.Close();
            current = new Osd(mode, title, detail, error, confirm);
            current.Show();
            if (confirm != null)
            {
                current.Activate();
                Native.SetForegroundWindow(current.Handle);
            }
        }

        /// <summary>Closes a pending "Keep this setup?" question without answering it.</summary>
        public static void Dismiss()
        {
            if (current != null && !current.IsDisposed && current.confirm != null) { current.decided = true; current.Close(); }
        }

        /// <summary>Updates the second line if the message is still up. Returns false if it already closed.</summary>
        public static bool UpdateDetail(string detail, bool error)
        {
            if (current == null || current.IsDisposed) return false;
            current.lblDetail.Text = detail;
            if (error) current.lblDetail.ForeColor = Theme.Danger;
            if (current.confirm == null) current.elapsed = 0; // don't restart a countdown
            current.Opacity = 0.97;
            return true;
        }

        Osd(Mode mode, string title, string detail, bool error, Confirm confirm)
        {
            this.confirm = confirm;
            var sc = new Scaler(Native.PrimaryDpi()); // sized for the main screen, where it appears
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Card;
            Opacity = 0.97;
            // Errors carry a plain-language explanation: give them more room, size the box to the text,
            // and keep them up longer so there's time to read.
            var detailFont = sc.Body();
            int width = sc.S(error ? 470 : 380);
            int textH = Math.Max(sc.S(60), TextRenderer.MeasureText(detail ?? "", detailFont, new Size(width - sc.S(40), 0),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + sc.S(6));
            int questionH = confirm != null ? sc.S(100) : 0; // countdown line + buttons
            Size = new Size(width, sc.S(122) + textH + questionH + sc.S(16));
            if (error) holdMs = 6000;

            var area = Native.PrimaryWorkArea();
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            Region = Region.FromHrgn(Native.CreateRoundRectRgn(0, 0, Width + 1, Height + 1, sc.S(24), sc.S(24)));

            Color accent = error ? Theme.Danger : Theme.Accent;
            Controls.Add(new Panel { Left = 0, Top = 0, Width = Width, Height = sc.S(4), BackColor = accent });

            string glyph = error ? Theme.GlyphWarning : mode == Mode.Unknown ? Theme.GlyphRefresh : Theme.GlyphMonitor;
            Controls.Add(new Label
            {
                Text = glyph, Left = 0, Top = sc.S(22), Width = Width, Height = sc.S(48), TextAlign = ContentAlignment.MiddleCenter,
                Font = sc.Icons(38), ForeColor = accent, BackColor = Theme.Card, UseMnemonic = false
            });
            Controls.Add(new Label
            {
                Text = title, Left = 0, Top = sc.S(74), Width = Width, Height = sc.S(42), TextAlign = ContentAlignment.MiddleCenter,
                Font = sc.Title(), ForeColor = Theme.Fg, BackColor = Theme.Card, UseMnemonic = false
            });
            lblDetail = new Label
            {
                Text = detail, Left = sc.S(20), Top = sc.S(122), Width = Width - sc.S(40), Height = textH, TextAlign = ContentAlignment.TopCenter,
                Font = detailFont, ForeColor = error ? Theme.Danger : Theme.Muted, BackColor = Theme.Card, UseMnemonic = false
            };
            Controls.Add(lblDetail);

            if (confirm != null)
            {
                int top = sc.S(122) + textH + sc.S(4);
                lblCountdown = new Label
                {
                    Left = sc.S(20), Top = top, Width = Width - sc.S(40), Height = sc.S(24), TextAlign = ContentAlignment.MiddleCenter,
                    Font = sc.Body(true), ForeColor = Theme.Fg, BackColor = Theme.Card, UseMnemonic = false
                };
                Controls.Add(lblCountdown);
                int bw = sc.S(140), bh = sc.S(40), gap = sc.S(12), by = top + sc.S(38);
                var back = new FlatButton { Text = "Go back", Font = sc.Body(), Radius = 10 };
                back.SetBounds(Width / 2 - gap / 2 - bw, by, bw, bh);
                back.Click += delegate { Decide(false); };
                var keep = new FlatButton { Style = FlatButton.Kind.Primary, Text = "Keep", Font = sc.Body(true), Radius = 10 };
                keep.SetBounds(Width / 2 + gap / 2, by, bw, bh);
                keep.Click += delegate { Decide(true); };
                Controls.Add(back);
                Controls.Add(keep);
                KeyPreview = true;
                ActiveControl = keep;
                ShowCountdown();
            }

            timer = new System.Windows.Forms.Timer { Interval = TickMs };
            timer.Tick += delegate
            {
                elapsed += TickMs;
                if (confirm != null && !decided)
                {
                    ShowCountdown();
                    if (elapsed >= confirm.Seconds * 1000) Decide(false); // nobody answered: probably no picture
                    return;
                }
                if (elapsed < holdMs) return;
                Opacity -= 0.07;
                if (Opacity <= 0.05) { timer.Stop(); Close(); }
            };
            timer.Start();
        }

        void ShowCountdown()
        {
            int left = Math.Max(0, confirm.Seconds - elapsed / 1000);
            lblCountdown.Text = "Keep this setup?  Going back in " + left + " s";
        }

        void Decide(bool keep)
        {
            if (decided) return;
            decided = true;
            timer.Stop();
            Close();
            var action = keep ? confirm.Keep : confirm.Revert;
            if (action != null) action();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (confirm != null && !decided)
            {
                if (e.KeyCode == Keys.Escape) { Decide(false); e.Handled = true; }
                else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { Decide(true); e.Handled = e.SuppressKeyPress = true; }
            }
            base.OnKeyDown(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UiNative.RoundCorners(Handle);
        }

        // A plain message never takes focus; the "Keep this setup?" question does, so Enter / Esc work.
        protected override bool ShowWithoutActivation { get { return confirm == null; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x8;     // WS_EX_TOOLWINDOW (no taskbar / Alt+Tab entry), WS_EX_TOPMOST
                if (confirm == null)
                    cp.ExStyle |= 0x08000000  // WS_EX_NOACTIVATE: never takes focus from a game or video
                                | 0x20;       // WS_EX_TRANSPARENT: clicks go through
                return cp;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
