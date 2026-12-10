// PCleaner als .exe – Startpunkt. Macht dasselbe wie start.ps1, nur ohne PowerShell.
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PCleaner
{
    public static class Program
    {
        static string LogFile()
        {
            try { string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCleaner"); Directory.CreateDirectory(d); return Path.Combine(d, "PCleaner-Fehler.log"); }
            catch { return Path.Combine(Path.GetTempPath(), "PCleaner-Fehler.log"); }
        }
        static void Log(string t) { try { File.AppendAllText(LogFile(), DateTime.Now + "  " + t + "\r\n"); } catch { } }

        static bool Has(string[] a, string f) { foreach (string x in a) if (x.Equals(f, StringComparison.OrdinalIgnoreCase)) return true; return false; }
        static string Val(string[] a, string f) { for (int i = 0; i < a.Length - 1; i++) if (a[i].Equals(f, StringComparison.OrdinalIgnoreCase)) return a[i + 1]; return null; }

        static void StartSelf(string args)
        {
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, args) { UseShellExecute = true }); } catch (Exception ex) { Log(ex.ToString()); }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            string exe = Application.ExecutablePath;
            App.ExePath = exe;
            App.Dir = Path.GetDirectoryName(exe);
            try
            {
                if (Has(args, "--autoclean")) { AutoRun(); return 0; }

                int port = 0; int.TryParse(Val(args, "--port") ?? "0", out port);
                string token = Val(args, "--token") ?? Guid.NewGuid().ToString("N");
                bool server = Has(args, "--server");

                // Läuft PCleaner schon? Dann nur das Fenster öffnen wäre schön – wir starten einfach eine neue Sitzung.
                if (Has(args, "--admin") && !Engine.IsAdmin())
                {
                    if (port == 0) port = FreePort();
                    try { Process.Start(new ProcessStartInfo(exe, "--server --port " + port + " --token " + token) { UseShellExecute = true, Verb = "runas" }); }
                    catch { return 0; }
                    if (App.WaitForPort(port, 90)) App.OpenBrowser("http://localhost:" + port + "/");
                    return 0;
                }
                if (port == 0) port = FreePort();
                App.Run(App.Dir, port, token, !server);
                return 0;
            }
            catch (Exception ex)
            {
                Log(ex.ToString());
                MessageBox.Show("PCleaner konnte nicht starten:\n\n" + ex.Message + "\n\nDetails: " + LogFile(), "PCleaner", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        static int FreePort()
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            l.Start(); int p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
        }

        // Automatik beim Windows-Start (nur wenn du sie in den Einstellungen eingeschaltet hast)
        static void AutoRun()
        {
            Thread.Sleep(90000); // PC erst in Ruhe hochfahren lassen
            string due = "";
            try { due = Engine.AutoDue(); } catch (Exception ex) { Log("Automatik: " + ex); return; }
            if (due == "clean")
            {
                try { Engine.AutoClean(); } catch (Exception ex) { Log("Automatik: " + ex); }
            }
            else if (due == "remind")
            {
                var a = MessageBox.Show(Engine.Msg("remind"), "PCleaner", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                Engine.MarkAutoRun();
                if (a == DialogResult.Yes) { StartSelf(""); return; }
            }
            string warn = null;
            try { warn = Engine.FullWarning(); } catch { }
            if (!string.IsNullOrEmpty(warn))
            {
                var a = MessageBox.Show(Engine.Msg("warnHead") + "\n\n" + warn + "\n" + Engine.Msg("warnAsk"), "PCleaner", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (a == DialogResult.Yes) StartSelf("");
            }
        }
    }
}
