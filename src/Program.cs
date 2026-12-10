using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace NetScope
{
    static class Program
    {
        public static string BaseDir { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        public static string DataDir { get { return Path.Combine(BaseDir, "data"); } }

        public static bool IsAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--geotest") return GeoTest(args.Skip(1).ToArray());
            if (args.Length > 0 && args[0] == "--selftest") return SelfTest(args);
            if (args.Length > 0 && args[0] == "--update-now") return UpdateNow();
            if (args.Length > 0 && args[0] == "--quictest") { File.WriteAllText(Path.Combine(BaseDir, "quictest.txt"), Inspect.SelfTestQuic()); return 0; }

            if (args.Length > 0 && args[0] == "--archive-check") { File.WriteAllText(Path.Combine(BaseDir, "archive-check.txt"), Installer.RunningFromArchive().ToString()); return 0; }
            if (Installer.RunningFromArchive()) return Installer.OfferInstall();

            bool noElevate = args.Contains("--no-elevate");
            if (!IsAdmin() && !noElevate)
            {
                try
                {
                    var psi = new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", args)) { UseShellExecute = true, Verb = "runas" };
                    Process.Start(psi);
                    return 0;
                }
                catch
                {
                    MessageBox.Show("NetScope needs administrator rights to see network packets.\n\nRight-click NetScope.exe and choose \"Run as administrator\".",
                        "NetScope", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 1;
                }
            }

            if (Updater.OnStartup()) return 0;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // UI-thread errors are logged and the app keeps running; background-thread errors are logged before exit.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => LogCrash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => LogCrash(e.ExceptionObject as Exception);
            Application.Run(new MainForm(args.Contains("--updated")));
            return 0;
        }

        public static string CrashLog
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetScope", "crash.log"); }
        }

        public static void LogError(string what, Exception ex) { LogCrash(new Exception(what, ex)); }

        /// <summary>Headless update: check, download, verify and swap in place. Writes update.txt next to the exe.</summary>
        static int UpdateNow()
        {
            var sb = new StringBuilder();
            sb.AppendLine("current=" + Updater.CurrentText);
            int rc = 0;
            try
            {
                var r = Updater.Check();
                if (r == null) sb.AppendLine("up to date");
                else
                {
                    sb.AppendLine("latest=" + r.Version.ToString(3) + " sha256=" + (r.Sha256 ?? "(none)"));
                    Updater.Stage(r, null);
                    sb.AppendLine("staged ok");
                    sb.AppendLine(Updater.Apply() ? "applied" : "apply FAILED");
                }
            }
            catch (Exception ex) { sb.AppendLine("error: " + ex.Message); rc = 1; }
            File.WriteAllText(Path.Combine(BaseDir, "update.txt"), sb.ToString());
            return rc;
        }

        static void LogCrash(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CrashLog));
                File.AppendAllText(CrashLog, DateTime.Now.ToString("s") + "  " + ex + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }

        static int GeoTest(string[] ips)
        {
            var geo = new GeoService(DataDir);
            var sb = new StringBuilder();
            sb.AppendLine(geo.Status);
            foreach (var s in ips)
            {
                var a = Addr.FromIP(IPAddress.Parse(s));
                var g = geo.Lookup(a);
                var asn = geo.LookupAsn(a);
                sb.AppendLine(string.Format("{0,-40} {1} {2} | {3} | {4:0.###},{5:0.###} | {6}", s, g.CountryCode, g.CountryName, g.Place, g.Lat, g.Lon, asn));
            }
            File.WriteAllText(Path.Combine(BaseDir, "geotest.txt"), sb.ToString());
            Console.Write(sb.ToString());
            return 0;
        }

        /// <summary>--selftest seconds outfile : capture headless and write a report.</summary>
        static int SelfTest(string[] args)
        {
            int secs = args.Length > 1 ? int.Parse(args[1]) : 15;
            string outFile = args.Length > 2 ? args[2] : Path.Combine(BaseDir, "selftest.txt");
            var sb = new StringBuilder();
            try
            {
                sb.AppendLine("admin=" + IsAdmin());
                var geo = new GeoService(DataDir);
                sb.AppendLine("geo=" + geo.Status);
                var agg = new Aggregator(geo);
                var cap = new RawCapture(agg);
                cap.Start();
                var etw = new EtwNetwork(cap.IsLocal);
                sb.AppendLine("etw=" + etw.Start() + " " + etw.Error);
                var enr = new Enricher(agg, etw);
                enr.Start();
                sb.AppendLine("interfaces=" + string.Join(", ", cap.InterfaceNames) + " lastError=" + cap.LastError);
                for (int i = 0; i < secs; i++) { Thread.Sleep(1000); agg.Tick(); }
                Thread.Sleep(600);
                var flows = agg.Snapshot();
                sb.AppendLine(string.Format("flows={0} in={1} out={2} pktIn={3} pktOut={4} dns={5} err={6}",
                    flows.Count, agg.TotalIn, agg.TotalOut, agg.PktIn, agg.PktOut, agg.DnsNames.Count, cap.LastError));
                sb.AppendLine(cap.Diag());
                sb.AppendLine("apps: " + string.Join(" | ", flows.GroupBy(x => x.AppKey).OrderByDescending(g => g.Count()).Select(g => g.Key + "=" + g.Count())));
                foreach (var f in flows.OrderByDescending(x => x.Bytes).Take(60))
                    sb.AppendLine(string.Format("{0} {1,-28} {2,-44} {3,-10} {4,-20} {5,-3} {6,-16} {7,-28} in={8} out={9} p={10}/{11} host[{12}]",
                        f.Initiator, f.Proc != null ? f.Proc.Display : f.AppName, f.RemoteEndpoint, f.Service, f.Category, f.Geo.CountryCode, f.Geo.City,
                        f.Asn != null ? f.Asn.ToString() : "", f.BytesIn, f.BytesOut, f.PktsIn, f.PktsOut, f.Host + " via " + f.HostSource));
                sb.AppendLine("etwEvents=" + etw.Events + " owners=" + etw.Owners.Count);
                cap.StopAll();
                enr.Stop();
                etw.Stop();
            }
            catch (Exception ex) { sb.AppendLine("ERROR " + ex); }
            File.WriteAllText(outFile, sb.ToString());
            return 0;
        }
    }
}
