using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace NetScope
{
    /// <summary>
    /// Handles NetScope being started straight from inside NetScope.zip. Explorer (and 7-Zip, WinRAR) run such an
    /// exe from a temporary copy that is deleted as soon as the process exits — which happens immediately, because
    /// NetScope restarts itself elevated. The elevated copy then finds no file and .NET shows "application could
    /// not be started". Settings, the location database and updates would also be lost with the temp folder.
    /// So we offer to install to the user's Programs folder instead.
    /// </summary>
    static class Installer
    {
        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "NetScope"); }
        }

        public static bool RunningFromArchive()
        {
            try
            {
                string dir = Path.GetDirectoryName(Application.ExecutablePath) + "\\";
                string temp = Path.GetFullPath(Path.GetTempPath());
                if (!dir.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) return false;
                string rest = dir.Substring(temp.Length);
                return rest.IndexOf(".zip", StringComparison.OrdinalIgnoreCase) >= 0
                    || rest.StartsWith("7zO", StringComparison.OrdinalIgnoreCase)
                    || rest.StartsWith("Rar$", StringComparison.OrdinalIgnoreCase)
                    || rest.StartsWith("Temp1_", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>Returns the exit code for Main.</summary>
        public static int OfferInstall()
        {
            var answer = MessageBox.Show(
                "NetScope is running from inside the zip file.\n\n" +
                "Windows deletes that temporary copy as soon as it closes, so NetScope can't start with admin rights " +
                "or keep its settings, location database and updates there.\n\n" +
                "Install NetScope to your user folder and add it to the Start menu?\n\n" + InstallDir,
                "NetScope", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
            {
                MessageBox.Show("To run NetScope without installing it: right-click NetScope.zip, choose \"Extract All…\", " +
                    "then run NetScope.exe from the extracted folder.", "NetScope", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 1;
            }
            try
            {
                string src = Path.GetDirectoryName(Application.ExecutablePath);
                Directory.CreateDirectory(InstallDir);
                string exe = Path.Combine(InstallDir, "NetScope.exe");
                foreach (var p in Process.GetProcessesByName("NetScope"))
                    if (p.Id != Process.GetCurrentProcess().Id)
                        try { if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) { p.CloseMainWindow(); p.WaitForExit(5000); } } catch { }
                if (File.Exists(exe))
                {
                    // A running exe can be renamed even when it can't be overwritten.
                    try { File.Delete(exe + ".old"); } catch { }
                    try { File.Move(exe, exe + ".old"); } catch { }
                }
                File.Copy(Application.ExecutablePath, exe, true);
                foreach (var f in new[] { "README.md", "LICENSE" })
                    if (File.Exists(Path.Combine(src, f))) File.Copy(Path.Combine(src, f), Path.Combine(InstallDir, f), true);
                try { CreateShortcut(exe); } catch (Exception ex) { Program.LogError("start menu shortcut", ex); }
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = InstallDir });
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not install NetScope:\n\n" + ex.Message + "\n\nExtract the zip with \"Extract All…\" and run NetScope.exe from there instead.",
                    "NetScope", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }

        static void CreateShortcut(string exe)
        {
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NetScope.lnk");
            var type = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(type);
            object sc = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            var st = sc.GetType();
            st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { exe });
            st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(exe) });
            st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "Live network traffic map and connection monitor" });
            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }
    }
}
