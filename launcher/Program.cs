using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BridgeLauncher
{
    /// <summary>Settings kept in %APPDATA%\grounded-liftoff-bridge\launcher.ini (never in a game folder).</summary>
    sealed class Settings
    {
        public string SteamApps = @"D:\SteamLibrary\steamapps";
        public string GroundedSave = "";      // reserved: auto-loading a chosen save is not implemented yet
        public string LiftoffDrone = "";      // reserved: Liftoff setup is still done by hand
        public bool CloseGroundedOnStop = false;
        public bool CloseLiftoffOnStop = true;
        public int ConnectTimeoutSec = 600;

        static readonly string Path_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "grounded-liftoff-bridge", "launcher.ini");
        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                foreach (var line in File.ReadAllLines(Path_))
                {
                    int i = line.IndexOf('='); if (i < 1) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    switch (k)
                    {
                        case "SteamApps": s.SteamApps = v; break;
                        case "GroundedSave": s.GroundedSave = v; break;
                        case "LiftoffDrone": s.LiftoffDrone = v; break;
                        case "CloseGroundedOnStop": s.CloseGroundedOnStop = v == "1"; break;
                        case "CloseLiftoffOnStop": s.CloseLiftoffOnStop = v == "1"; break;
                        case "ConnectTimeoutSec": int.TryParse(v, out s.ConnectTimeoutSec); break;
                    }
                }
            }
            catch { }
            return s;
        }
        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path_));
            File.WriteAllLines(Path_, new[] {
                "SteamApps=" + SteamApps, "GroundedSave=" + GroundedSave, "LiftoffDrone=" + LiftoffDrone,
                "CloseGroundedOnStop=" + (CloseGroundedOnStop ? "1" : "0"), "CloseLiftoffOnStop=" + (CloseLiftoffOnStop ? "1" : "0"),
                "ConnectTimeoutSec=" + ConnectTimeoutSec });
        }
    }

    static class Bridge
    {
        public const int GroundedApp = 962130, LiftoffApp = 410340;
        public const string TestedGroundedBuild = "18247588", TestedLiftoffBuild = "27182096";
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "grounded-liftoff-bridge");
        public static string State => Path.Combine(Dir, "state.bin");
        public static string Flag => Path.Combine(Dir, "active.flag");
        public static string Command => Path.Combine(Dir, "command.txt");
        public static string Status => Path.Combine(Dir, "status.txt");

        public static string ManifestBuild(string steamApps, int app)
        {
            try
            {
                foreach (var l in File.ReadAllLines(Path.Combine(steamApps, "appmanifest_" + app + ".acf")))
                    if (l.Contains("\"buildid\"")) return l.Split('"').Where(x => x.Trim().Length > 0 && x.Trim() != "\t").Reverse().First();
            }
            catch { }
            return "?";
        }

        public static string GameDir(string steamApps, string name) => Path.Combine(steamApps, "common", name);

        /// <summary>Liftoff plugin heartbeat: the state file is rewritten every frame. Returns (alive, droneInFlight).</summary>
        public static bool PluginState(out bool inFlight)
        {
            inFlight = false;
            try
            {
                var fi = new FileInfo(State);
                if (!fi.Exists || (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds > 3) return false;
                using (var f = new FileStream(State, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var b = new byte[16]; if (f.Read(b, 0, 16) < 16) return false;
                    if (BitConverter.ToUInt32(b, 0) != 0x47445242u) return false;
                    inFlight = (BitConverter.ToUInt32(b, 12) & 1) == 1;
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>Grounded mod status file (written about once a second): running / world loaded.</summary>
        public static bool GroundedStatus(out bool running, out bool world)
        {
            running = world = false;
            try
            {
                var fi = new FileInfo(Status);
                if (!fi.Exists || (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds > 6) return false;
                foreach (var l in File.ReadAllLines(Status))
                {
                    if (l == "running=1") running = true;
                    if (l == "world=1") world = true;
                }
                return true;
            }
            catch { return false; }
        }

        public static void Send(string cmd) { Directory.CreateDirectory(Dir); File.WriteAllText(Command, cmd); }
        public static bool Running(string procName) => Process.GetProcessesByName(procName).Length > 0;
        public static void Steam(int app) => Process.Start(new ProcessStartInfo("steam://rungameid/" + app) { UseShellExecute = true });
    }

    sealed class MainForm : Form
    {
        readonly Settings cfg = Settings.Load();
        readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f) };
        readonly Label status = new Label { Dock = DockStyle.Top, Height = 34, Font = new Font("Segoe UI", 12f, FontStyle.Bold), Padding = new Padding(8, 6, 0, 0), Text = "Idle" };
        readonly Button go = new Button { Text = "Launch session", Width = 130, Height = 32 };
        readonly Button stop = new Button { Text = "Stop", Width = 80, Height = 32, Enabled = false };
        readonly Button rezero = new Button { Text = "Re-zero", Width = 80, Height = 32, Enabled = false };
        readonly Button logs = new Button { Text = "Open logs", Width = 90, Height = 32 };
        readonly TextBox steamApps = new TextBox { Width = 330 };
        readonly TextBox saveBox = new TextBox { Width = 330 };
        readonly TextBox droneBox = new TextBox { Width = 330 };
        readonly CheckBox closeLiftoff = new CheckBox { Text = "Close Liftoff on stop", AutoSize = true };
        readonly CheckBox osdBox = new CheckBox { Text = "Show Liftoff OSD over Grounded (windowed/borderless only)", AutoSize = true, Checked = true };
        OsdOverlay overlay;
        readonly CheckBox closeGrounded = new CheckBox { Text = "Close Grounded on stop", AutoSize = true };
        CancellationTokenSource cts;

        public MainForm()
        {
            Text = "Grounded x Liftoff launcher"; Width = 640; Height = 560; StartPosition = FormStartPosition.CenterScreen;
            var panel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(8) };
            Action<string, Control> row = (l, c) => { panel.Controls.Add(new Label { Text = l, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 8, 0) }); panel.Controls.Add(c); };
            row("Steam library (steamapps)", steamApps);
            row("Grounded save (planned)", saveBox);
            row("Liftoff drone (planned)", droneBox);
            row("", osdBox); row("", closeLiftoff); row("", closeGrounded);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 4, 0, 0) };
            buttons.Controls.AddRange(new Control[] { go, stop, rezero, logs });
            Controls.Add(log); Controls.Add(buttons); Controls.Add(panel); Controls.Add(status);
            steamApps.Text = cfg.SteamApps; saveBox.Text = cfg.GroundedSave; droneBox.Text = cfg.LiftoffDrone;
            closeLiftoff.Checked = cfg.CloseLiftoffOnStop; closeGrounded.Checked = cfg.CloseGroundedOnStop;
            go.Click += async (s, e) => await Launch();
            stop.Click += async (s, e) => await Stop();
            rezero.Click += (s, e) => { Bridge.Send("rezero"); Log("re-zero sent"); };
            logs.Click += (s, e) =>
            {
                Process.Start("explorer.exe", Bridge.Dir);
                var u = Path.Combine(Bridge_Grounded(), @"Maine\Binaries\Win64\ue4ss\UE4SS.log"); if (File.Exists(u)) Process.Start("notepad.exe", u);
                var b = Path.Combine(Bridge_Liftoff(), @"BepInEx\LogOutput.log"); if (File.Exists(b)) Process.Start("notepad.exe", b);
            };
            FormClosing += (s, e) => SaveCfg();
            var t = new System.Windows.Forms.Timer { Interval = 1000 }; t.Tick += (s, e) => Poll(); t.Start();
            Log("Ready. Launch session starts Liftoff, then Grounded.");
            Preflight();
        }

        string Bridge_Grounded() => Bridge.GameDir(steamApps.Text, "Grounded");
        string Bridge_Liftoff() => Bridge.GameDir(steamApps.Text, "Liftoff");
        void SaveCfg() { cfg.SteamApps = steamApps.Text; cfg.GroundedSave = saveBox.Text; cfg.LiftoffDrone = droneBox.Text; cfg.CloseLiftoffOnStop = closeLiftoff.Checked; cfg.CloseGroundedOnStop = closeGrounded.Checked; cfg.Save(); }
        void Log(string m) { if (InvokeRequired) { BeginInvoke(new Action(() => Log(m))); return; } log.AppendText(DateTime.Now.ToString("HH:mm:ss ") + m + "\r\n"); }
        void SetStatus(string m) { if (InvokeRequired) { BeginInvoke(new Action(() => SetStatus(m))); return; } status.Text = m; }

        void Preflight()
        {
            var g = Bridge.ManifestBuild(steamApps.Text, Bridge.GroundedApp); var l = Bridge.ManifestBuild(steamApps.Text, Bridge.LiftoffApp);
            Log($"Grounded build {g} (tested {Bridge.TestedGroundedBuild}), Liftoff build {l} (tested {Bridge.TestedLiftoffBuild})");
            if (g != Bridge.TestedGroundedBuild || l != Bridge.TestedLiftoffBuild) Log("WARNING: a game build differs from the tested one; the mod may misbehave.");
            if (!File.Exists(Path.Combine(Bridge_Liftoff(), @"BepInEx\plugins\BridgeProbe.dll"))) Log("Liftoff plugin (BridgeProbe.dll) is NOT installed.");
            if (!File.Exists(Path.Combine(Bridge_Grounded(), @"Maine\Binaries\Win64\ue4ss\Mods\BridgeMod\Scripts\main.lua"))) Log("Grounded BridgeMod is NOT installed.");
            Log("Make sure Steam is in offline mode / Liftoff is not signed in to online features.");
        }

        void Poll()
        {
            bool alive, inFlight;
            alive = Bridge.PluginState(out inFlight);
            bool gs = Bridge.GroundedStatus(out bool running, out bool world);
            stop.Enabled = running; rezero.Enabled = running;
            if (running && osdBox.Checked && overlay == null) { overlay = new OsdOverlay(); Log("OSD overlay on"); }
            if ((!running || !osdBox.Checked) && overlay != null) { overlay.Close(); overlay.Dispose(); overlay = null; }
            if (cts == null) status.Text = running ? "Flying" : (alive ? "Liftoff plugin connected" + (inFlight ? " (in flight)" : "") : "Idle");
        }

        static void Sleep(CancellationToken ct, int ms) { if (ct.WaitHandle.WaitOne(ms)) throw new OperationCanceledException(); }

        async Task Launch()
        {
            SaveCfg(); go.Enabled = false; cts = new CancellationTokenSource(); var ct = cts.Token;
            try
            {
                await Task.Run(() =>
                {
                    foreach (var f in new[] { Bridge.Command, Bridge.Status, Bridge.Flag }) try { File.Delete(f); } catch { }
                    var deadline = DateTime.UtcNow.AddSeconds(cfg.ConnectTimeoutSec);

                    SetStatus("Starting Liftoff...");
                    if (!Bridge.Running("Liftoff")) { Log("starting Liftoff through Steam"); Bridge.Steam(Bridge.LiftoffApp); }
                    else Log("Liftoff already running");
                    while (!Bridge.Running("Liftoff")) { Sleep(ct, 1000); if (DateTime.UtcNow > deadline) throw new TimeoutException("Liftoff did not start"); }

                    SetStatus("Waiting for the Liftoff plugin...");
                    bool alive, inFlight = false, hinted = false;
                    while (true)
                    {
                        alive = Bridge.PluginState(out inFlight);
                        if (alive && inFlight) break;
                        if (alive && !hinted) { hinted = true; Log("plugin connected. In Liftoff choose Free Flight (offline) so a drone is flying."); SetStatus("Waiting for you to start Free Flight in Liftoff"); }
                        Sleep(ct, 1000); if (DateTime.UtcNow > deadline) throw new TimeoutException("Liftoff never reached Free Flight");
                    }
                    Log("Liftoff is in flight");

                    SetStatus("Starting Grounded...");
                    if (!Bridge.Running("Maine-Win64-Shipping")) { Log("starting Grounded through Steam"); Bridge.Steam(Bridge.GroundedApp); }
                    else Log("Grounded already running");
                    while (!Bridge.Running("Maine-Win64-Shipping")) { Sleep(ct, 1000); if (DateTime.UtcNow > deadline) throw new TimeoutException("Grounded did not start"); }

                    SetStatus("Waiting for Grounded: load your save");
                    bool shown = false;
                    while (true)
                    {
                        bool gs = Bridge.GroundedStatus(out bool running, out bool world);
                        if (gs && world) break;
                        if (gs && !shown) { shown = true; Log("Grounded mod connected. Load a save (automatic loading is not built yet)."); }
                        Sleep(ct, 1000); if (DateTime.UtcNow > deadline) throw new TimeoutException("Grounded never reached a world");
                    }
                    Log("Grounded world is loaded; starting FPV");
                    SetStatus("Starting FPV...");
                    for (int tries = 0; tries < 20; tries++)
                    {
                        if (Bridge.GroundedStatus(out bool running, out bool w) && running) break;
                        Bridge.Send("start"); Sleep(ct, 2500);
                        if (tries == 19) throw new TimeoutException("FPV did not start");
                    }
                    Log("FPV running. Fly!");
                    SetStatus("Flying");
                });
            }
            catch (OperationCanceledException) { Log("launch cancelled"); }
            catch (Exception ex) { Log("launch stopped: " + ex.Message); SetStatus("Stopped: " + ex.Message); }
            finally { cts = null; go.Enabled = true; }
        }

        async Task Stop()
        {
            stop.Enabled = false; cts?.Cancel();
            Log("stopping FPV");
            await Task.Run(() =>
            {
                Bridge.Send("stop");
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(500);
                    if (Bridge.GroundedStatus(out bool running, out bool w) && !running) break;
                }
                Log("FPV stopped; Grounded restored");
                Action<string, bool> close = (name, wanted) =>
                {
                    if (!wanted) return;
                    foreach (var p in Process.GetProcessesByName(name))
                    {
                        try { Log("closing " + name); if (!p.CloseMainWindow() || !p.WaitForExit(15000)) { Log(name + " did not close politely; leaving it running"); } }
                        catch (Exception ex) { Log(name + ": " + ex.Message); }
                    }
                };
                close("Liftoff", cfg.CloseLiftoffOnStop = closeLiftoff.Checked);
                close("Maine-Win64-Shipping", cfg.CloseGroundedOnStop = closeGrounded.Checked);
            });
            SetStatus("Idle");
        }

        [STAThread]
        static void Main() { Application.EnableVisualStyles(); Application.Run(new MainForm()); }
    }
}
