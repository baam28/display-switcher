using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace TVMode
{
    static class SetupSession
    {
        static readonly Mutex gate = new Mutex(false, "TVMode_DisplaySetup_7b3f");

        public static bool TryEnter()
        {
            try { return gate.WaitOne(0); }
            catch (AbandonedMutexException) { return true; }
        }

        public static void Exit() { gate.ReleaseMutex(); }
    }

    class SetupWizard : ThemedForm
    {
        enum Step { CapturePc, ChooseTv, Preview, Finish }

        const int PreviewSeconds = 15;
        readonly System.Windows.Forms.Timer previewTimer = new System.Windows.Forms.Timer { Interval = 200 };
        readonly System.Windows.Forms.Timer identifyTimer = new System.Windows.Forms.Timer { Interval = 3500 };
        readonly Stopwatch previewClock = new Stopwatch();
        readonly HashSet<string> selected = new HashSet<string>(Settings.Tv.Keys);
        List<DisplayTarget> displays = new List<DisplayTarget>();
        List<AudioDevice> outputs = new List<AudioDevice>();
        readonly List<Form> displayNumbers = new List<Form>();
        Profile pc, tv;
        SavedLayout previousLayout;
        string previousAudio, tvAudio = Settings.Tv.AudioId;
        bool createShortcuts;
        Step step;
        Label status;
        string notice;
        bool noticeIsError;

        public string ResultMessage { get; private set; }
        public bool ResultError { get; private set; }

        public SetupWizard(int dpi) : base(dpi)
        {
            Text = Program.AppName + " setup";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            identifyTimer.Tick += delegate { CloseNumbers(); };
            previewTimer.Tick += delegate
            {
                if (previewClock.Elapsed.TotalSeconds >= PreviewSeconds)
                    ReturnToScreenSelection("The test timed out. Your previous display setup was restored.");
                else
                    SetNotice("Restoring in " + Math.Max(1, PreviewSeconds - (int)previewClock.Elapsed.TotalSeconds) + " seconds.", false);
            };
            BuildUi();
        }

        protected override void BuildUi()
        {
            ClearUi();
            const float width = 520;
            ClientSize = new Size(Sc.S(width), Sc.S(376));
            status = AddLabel(this, notice ?? "", 24, 264, width - 48, 48, Sc.Body(),
                noticeIsError ? Theme.Danger : Theme.Muted);

            switch (step)
            {
                case Step.CapturePc:
                    Heading("Save your first setup", "Arrange your screens and choose a sound output in Windows. Capture this setup as " + Modes.Name(Mode.PC) + ".");
                    Button("Capture setup", 344, 320, 152, CapturePc, true);
                    Button("Set up later", 24, 320, 112, Close);
                    break;
                case Step.ChooseTv:
                    Heading("Choose screens for " + Modes.Name(Mode.TV), "Connect and turn on your displays, then select the ones to use in this profile. Identify numbers the screens that are already on.");
                    var list = Place(this, new CheckList { Font = Sc.Body(), GlyphFont = Sc.Icons(16), RowHeight = Sc.S(32) },
                        24, 104, width - 48, 112);
                    list.SetRows(displays.Select((d, i) => new CheckList.Row
                    {
                        Key = d.Key, Text = (i + 1) + ". " + d.DisplayName, Checked = selected.Contains(d.Key),
                        Glyph = Theme.ScreenGlyph(d.Connection), Active = d.Active
                    }));
                    list.RowToggled += row => { if (row.Checked) selected.Add(row.Key); else selected.Remove(row.Key); };
                    Button("Identify", 24, 224, 92, Identify);
                    Button("Refresh", 124, 224, 92, RefreshDisplays);
                    Button("Back", 24, 320, 88, BackToPc);
                    Button("Test setup", 344, 320, 152, StartPreview, true);
                    break;
                case Step.Preview:
                    Heading("Can you see this?", "Confirm to keep testing and choose a sound output for this profile. The previous display setup returns automatically if you let the timer run out.");
                    Button("Restore now", 24, 320, 114, () => ReturnToScreenSelection("Your previous display setup was restored."));
                    Button("I can see this", 344, 320, 152, ConfirmPreview, true);
                    break;
                case Step.Finish:
                    Heading("Choose sound and shortcuts", "Choose the sound output for the second profile. Finishing saves both profiles and returns you to your previous setup.");
                    Caption(this, Modes.Name(Mode.TV) + " sound output", 24, 104, width - 48);
                    var audio = Place(this, new SoundPicker(Sc, Modes.Name(Mode.TV) + " sound output"), 24, 128, width - 48, 32);
                    audio.SetOutputs(outputs, tvAudio);
                    audio.SelectionChanged += delegate { tvAudio = audio.SelectedEntry.Id; };
                    Button("Test sound output", 24, 172, 148, TestSound);
                    Button("Refresh", 180, 172, 92, RefreshAudio);
                    var shortcuts = Place(this, new Toggle { Text = "Create three desktop shortcuts", Font = Sc.Body(), ForeColor = Theme.Fg },
                        24, 216, width - 48, 24);
                    shortcuts.SetQuietly(createShortcuts);
                    shortcuts.CheckedChanged += delegate { createShortcuts = shortcuts.Checked; };
                    Button("Back", 24, 320, 88, () => ReturnToScreenSelection(null));
                    Button("Finish and save", 344, 320, 152, Finish, true);
                    break;
            }
        }

        void Heading(string title, string description)
        {
            AddLabel(this, title, 24, 24, 472, 24, Sc.Title(), Theme.Fg);
            AddLabel(this, description, 24, 56, 472, 40, Sc.Body(), Theme.Muted);
        }

        void Button(string text, int x, int y, int width, Action action, bool primary = false)
        {
            var button = Place(this, new FlatButton { Text = text, Font = Sc.Body(primary),
                Style = primary ? FlatButton.Kind.Primary : FlatButton.Kind.Ghost }, x, y, width, 32);
            button.Click += delegate { action(); };
        }

        void SetNotice(string text, bool error)
        {
            notice = text;
            noticeIsError = error;
            status.Text = text ?? "";
            status.ForeColor = error ? Theme.Danger : Theme.Muted;
        }

        void CapturePc()
        {
            try
            {
                var layout = DisplayManager.CaptureLayout();
                displays = DisplayManager.GetDisplays();
                string audioId = "";
                string audioName = "";
                try
                {
                    audioId = AudioManager.GetDefaultId() ?? "";
                    var audio = AudioManager.GetOutputs().FirstOrDefault(d => d.Id == audioId);
                    if (audio != null) audioName = audio.Name;
                    else audioId = "";
                }
                catch { audioId = ""; }
                pc = new Profile { Layout = layout, Screens = ScreensFor(layout), AudioId = audioId, AudioName = audioName };
                step = Step.ChooseTv;
                SetNotice(null, false);
                BuildUi();
            }
            catch (Exception ex) { SetNotice("Couldn't capture " + Modes.Name(Mode.PC) + ". " + ex.Message, true); }
        }

        List<ScreenRef> ScreensFor(SavedLayout layout)
        {
            var keys = layout.Keys;
            return displays.Where(d => keys.Contains(d.Key)).Select(d => new ScreenRef { Key = d.Key, Name = d.DisplayName }).ToList();
        }

        void BackToPc()
        {
            CloseNumbers();
            step = Step.CapturePc;
            SetNotice(null, false);
            BuildUi();
        }

        void RefreshDisplays()
        {
            try
            {
                CloseNumbers();
                displays = DisplayManager.GetDisplays();
                selected.IntersectWith(displays.Select(d => d.Key));
                SetNotice(null, false);
                BuildUi();
            }
            catch (Exception ex) { SetNotice(ex.Message, true); }
        }

        void Identify()
        {
            CloseNumbers();
            try
            {
                var names = DisplayManager.ActiveScreenNames();
                foreach (var screen in Screen.AllScreens)
                {
                    var numbers = displays.Select((d, i) => new { d, Number = i + 1 })
                        .Where(item => names.ContainsKey(item.d.Key)
                            && string.Equals(names[item.d.Key], screen.DeviceName, StringComparison.OrdinalIgnoreCase))
                        .Select(item => item.Number.ToString());
                    string label = string.Join(" / ", numbers);
                    if (label.Length == 0) continue;
                    var marker = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true,
                        StartPosition = FormStartPosition.Manual, BackColor = Theme.Bg, ClientSize = new Size(220, 100) };
                    var area = screen.Bounds;
                    marker.Location = new Point(area.Left + (area.Width - marker.Width) / 2, area.Top + (area.Height - marker.Height) / 2);
                    marker.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                        Font = new Font("Segoe UI", 34, FontStyle.Bold), ForeColor = Theme.Fg });
                    displayNumbers.Add(marker);
                    marker.Show(this);
                }
                identifyTimer.Start();
            }
            catch (Exception ex) { CloseNumbers(); SetNotice(ex.Message, true); }
        }

        void CloseNumbers()
        {
            identifyTimer.Stop();
            foreach (var marker in displayNumbers) marker.Dispose();
            displayNumbers.Clear();
        }

        void StartPreview()
        {
            CloseNumbers();
            try
            {
                var connected = DisplayManager.GetDisplays();
                if (!selected.Any() || !selected.All(key => connected.Any(d => d.Key == key)))
                {
                    SetNotice("Select at least one connected screen. Refresh if you plugged in or unplugged a display.", true);
                    return;
                }
                previousLayout = DisplayManager.CaptureLayout();
                try { previousAudio = AudioManager.GetDefaultId(); } catch { previousAudio = null; }
                DisplayManager.Apply(d => selected.Contains(d.Key), false);
                step = Step.Preview;
                previewClock.Restart();
                previewTimer.Start();
                SetNotice("Restoring in " + PreviewSeconds + " seconds.", false);
                BuildUi();
                MoveToPrimary();
            }
            catch (Exception ex)
            {
                ReturnToScreenSelection("Couldn't test " + Modes.Name(Mode.TV) + ". " + ex.Message, true);
            }
        }

        void ConfirmPreview()
        {
            if (previewClock.Elapsed.TotalSeconds >= PreviewSeconds)
            {
                ReturnToScreenSelection("The test timed out. Your previous display setup was restored.");
                return;
            }
            try
            {
                var layout = DisplayManager.CaptureLayout();
                if (!layout.Keys.SetEquals(selected))
                    throw new InvalidOperationException("The active displays did not match your selection.");
                displays = DisplayManager.GetDisplays();
                tv = new Profile { Layout = layout, Screens = ScreensFor(layout) };
                previewTimer.Stop();
                step = Step.Finish;
                SetNotice(null, false);
                RefreshAudio();
            }
            catch (Exception ex) { ReturnToScreenSelection(ex.Message, true); }
        }

        void RefreshAudio()
        {
            try { outputs = AudioManager.GetOutputs().Where(d => d.Active).ToList(); }
            catch (Exception ex) { SetNotice("Couldn't list sound outputs. " + ex.Message, true); }
            if (!outputs.Any(d => d.Id == tvAudio)) tvAudio = "";
            BuildUi();
        }

        void TestSound()
        {
            if (string.IsNullOrEmpty(tvAudio) || string.IsNullOrEmpty(previousAudio))
            {
                SetNotice("Select an output to test. Windows must have a previous default output to restore.", true);
                return;
            }
            try
            {
                string error;
                bool ok = AudioManager.SetDefault(tvAudio, 0, out error);
                SetNotice(ok ? "Sound output selected. Play something to check it, then finish to restore your previous output." : error, !ok);
            }
            catch (Exception ex) { SetNotice(ex.Message, true); }
        }

        void ReturnToScreenSelection(string message, bool error = false)
        {
            string restoreWarning;
            if (!RestorePrevious(out restoreWarning))
            {
                SetNotice(restoreWarning, true);
                return;
            }
            step = Step.ChooseTv;
            SetNotice(restoreWarning ?? message, error || restoreWarning != null);
            BuildUi();
            MoveToPrimary();
        }

        bool RestorePrevious(out string warning)
        {
            previewTimer.Stop();
            warning = null;
            if (previousLayout == null) return true;
            try
            {
                bool restored;
                try { restored = DisplayManager.ApplyLayout(previousLayout, false); }
                catch { restored = false; }
                if (!restored)
                {
                    var keys = previousLayout.Keys;
                    DisplayManager.Apply(d => keys.Contains(d.Key), false);
                    warning = "Windows restored the previous screens that are still connected using its current layout.";
                }
            }
            catch (Exception ex)
            {
                warning = "Couldn't restore the previous screens. Reconnect them and try again. " + ex.Message;
                return false;
            }
            previousLayout = null;
            if (!string.IsNullOrEmpty(previousAudio))
            {
                try
                {
                    string error;
                    if (AudioManager.GetDefaultId() != previousAudio && !AudioManager.SetDefault(previousAudio, 3000, out error))
                        warning = "Couldn't restore the previous sound output. " + error;
                }
                catch (Exception ex) { warning = "Couldn't restore the previous sound output. " + ex.Message; }
            }
            return true;
        }

        void MoveToPrimary()
        {
            var area = Native.PrimaryWorkArea();
            Location = new Point(area.Left + Math.Max(0, (area.Width - Width) / 2),
                area.Top + Math.Max(0, (area.Height - Height) / 2));
            Activate();
        }

        void Finish()
        {
            string restoreWarning;
            if (!RestorePrevious(out restoreWarning))
            {
                SetNotice(restoreWarning, true);
                return;
            }
            MoveToPrimary();
            var audio = outputs.FirstOrDefault(d => d.Id == tvAudio);
            tv.AudioId = audio == null ? "" : audio.Id;
            tv.AudioName = audio == null ? "" : audio.Name;
            var oldPc = Settings.Pc;
            var oldTv = Settings.Tv;
            pc.CustomName = oldPc.CustomName;
            tv.CustomName = oldTv.CustomName;
            pc.HotkeyMods = oldPc.HotkeyMods;
            pc.HotkeyKey = oldPc.HotkeyKey;
            tv.HotkeyMods = oldTv.HotkeyMods;
            tv.HotkeyKey = oldTv.HotkeyKey;
            bool oldPending = Settings.SetupPending;
            Settings.Pc = pc;
            Settings.Tv = tv;
            Settings.SetupPending = false;
            try { Settings.Save(); }
            catch (Exception ex)
            {
                Settings.Pc = oldPc;
                Settings.Tv = oldTv;
                Settings.SetupPending = oldPending;
                SetNotice("Couldn't save the profiles. " + ex.Message, true);
                return;
            }
            ResultMessage = "Both profiles saved.";
            if (createShortcuts)
            {
                try
                {
                    DesktopShortcuts.Create(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Application.ExecutablePath);
                    ResultMessage += " Desktop shortcuts created.";
                }
                catch (Exception ex) { ResultError = true; ResultMessage += " Couldn't create desktop shortcuts. " + ex.Message; }
            }
            if (restoreWarning != null) { ResultError = true; ResultMessage += " " + restoreWarning; }
            DialogResult = DialogResult.OK;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            string warning;
            if (!RestorePrevious(out warning))
            {
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    SetNotice(warning, true);
                }
            }
            else if (warning != null)
            {
                ResultMessage = warning;
                ResultError = true;
            }
            CloseNumbers();
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { previewTimer.Dispose(); CloseNumbers(); identifyTimer.Dispose(); }
            base.Dispose(disposing);
        }
    }

    static class DesktopShortcuts
    {
        static readonly string[] names =
        {
            Program.AppName + " - Profile 1",
            Program.AppName + " - Profile 2",
            Program.AppName + " - Profile 2 without apps"
        };
        static readonly string[] arguments = { "pc", "tv", "tv-no-apps" };

        public static void Create(string desktop, string exe)
        {
            if (!Directory.Exists(desktop)) throw new IOException("Windows could not locate your Desktop folder.");
            var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            var created = new List<string>();
            try
            {
                for (int i = 0; i < names.Length; i++)
                {
                    string path = Path.Combine(desktop, names[i] + ".lnk");
                    bool exists = File.Exists(path);
                    string draft = exists ? path : Path.Combine(desktop, Guid.NewGuid().ToString("N") + ".lnk");
                    object shortcut = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { draft });
                    try
                    {
                        var type = shortcut.GetType();
                        if (exists)
                        {
                            string target = (string)type.InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null);
                            string args = (string)type.InvokeMember("Arguments", BindingFlags.GetProperty, null, shortcut, null);
                            if (!string.Equals(target, exe, StringComparison.OrdinalIgnoreCase) || args != arguments[i])
                                throw new IOException("A different shortcut already uses the name " + names[i] + ".");
                            continue;
                        }
                        type.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { exe });
                        type.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { arguments[i] });
                        type.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(exe) });
                        type.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
                        File.Move(draft, path);
                        created.Add(path);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(shortcut);
                        if (!exists && File.Exists(draft)) File.Delete(draft);
                    }
                }
            }
            catch
            {
                foreach (var path in created)
                    try { File.Delete(path); } catch { }
                throw;
            }
            finally { Marshal.ReleaseComObject(shell); }
        }
    }
}
