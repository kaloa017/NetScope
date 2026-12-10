using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace NetScope
{
    /// <summary>
    /// Updates NetScope from the GitHub Releases of the project. The flow:
    ///   1. Check: ask the GitHub API for the latest release and compare its tag with our version.
    ///   2. Stage: download NetScope.zip, check its SHA-256 against the digest GitHub reports,
    ///      extract NetScope.exe next to ours as NetScope.new.exe and check that it is a newer NetScope.
    ///   3. Apply: Windows lets a running exe be renamed, so ours becomes NetScope.exe.old and the new
    ///      one takes its place. The path stays the same, so the firewall rule and startup task still match.
    /// Apply happens on "Restart now" or when NetScope closes; the .old file is removed on next start.
    /// </summary>
    static class Updater
    {
        public const string Repo = "kaloa017/NetScope";
        const string ZipName = "NetScope.zip";

        public class Release
        {
            public Version Version;
            public string Tag, ZipUrl, Sha256, PageUrl, Notes;
        }

        public static Version Current
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        public static string CurrentText { get { return Current.ToString(3); } }

        static string ExePath { get { return Application.ExecutablePath; } }
        static string StagedPath { get { return Path.Combine(Path.GetDirectoryName(ExePath), "NetScope.new.exe"); } }
        static string OldPath { get { return ExePath + ".old"; } }

        /// <summary>The update that is downloaded and ready to apply, or null.</summary>
        public static Release Staged;

        static WebClient Client()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var wc = new WebClient { Encoding = Encoding.UTF8 };
            wc.Headers[HttpRequestHeader.UserAgent] = "NetScope-Updater";
            return wc;
        }

        static Version ParseTag(string tag)
        {
            if (tag == null) return null;
            string t = tag.Trim().TrimStart('v', 'V');
            int cut = t.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut > 0) t = t.Substring(0, cut);
            Version v;
            if (!Version.TryParse(t, out v)) return null;
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        /// <summary>Returns the latest release if it is newer than this build, otherwise null. Throws on network errors.</summary>
        public static Release Check()
        {
            string json;
            using (var wc = Client())
            {
                wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                json = wc.DownloadString("https://api.github.com/repos/" + Repo + "/releases/latest");
            }
            var root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (root == null) throw new Exception("unexpected reply from GitHub");
            var r = new Release
            {
                Tag = Str(root, "tag_name"),
                PageUrl = Str(root, "html_url"),
                Notes = Str(root, "body")
            };
            r.Version = ParseTag(r.Tag);
            if (r.Version == null) throw new Exception("release tag '" + r.Tag + "' is not a version");
            object assets;
            if (root.TryGetValue("assets", out assets) && assets is object[])
                foreach (var o in (object[])assets)
                {
                    var a = o as Dictionary<string, object>;
                    if (a == null || !string.Equals(Str(a, "name"), ZipName, StringComparison.OrdinalIgnoreCase)) continue;
                    r.ZipUrl = Str(a, "browser_download_url");
                    string d = Str(a, "digest");
                    if (d != null && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) r.Sha256 = d.Substring(7).ToLowerInvariant();
                }
            if (r.Version <= Current) return null;
            if (r.ZipUrl == null) throw new Exception("release " + r.Tag + " has no " + ZipName);
            return r;
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? v.ToString() : null;
        }

        /// <summary>Downloads, verifies and extracts the release next to the running exe.</summary>
        public static void Stage(Release r, Action<long> progress)
        {
            string zip = Path.Combine(Path.GetTempPath(), "NetScope-" + r.Version.ToString(3) + ".zip");
            try
            {
                using (var wc = Client())
                {
                    if (progress != null) wc.DownloadProgressChanged += (s, e) => progress(e.BytesReceived);
                    var done = new System.Threading.ManualResetEvent(false);
                    Exception err = null;
                    wc.DownloadFileCompleted += (s, e) => { err = e.Error; done.Set(); };
                    wc.DownloadFileAsync(new Uri(r.ZipUrl), zip);
                    done.WaitOne();
                    if (err != null) throw err;
                }

                if (r.Sha256 != null)
                {
                    string got;
                    using (var sha = SHA256.Create())
                    using (var fs = File.OpenRead(zip))
                        got = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                    if (got != r.Sha256) throw new Exception("the download is damaged (checksum mismatch)");
                }

                string staged = StagedPath;
                if (File.Exists(staged)) File.Delete(staged);
                using (var z = ZipFile.OpenRead(zip))
                {
                    ZipArchiveEntry exe = null;
                    foreach (var e in z.Entries)
                        if (string.Equals(e.Name, "NetScope.exe", StringComparison.OrdinalIgnoreCase)) { exe = e; break; }
                    if (exe == null) throw new Exception(ZipName + " does not contain NetScope.exe");
                    exe.ExtractToFile(staged, true);
                }

                AssemblyName an;
                try { an = AssemblyName.GetAssemblyName(staged); }
                catch { File.Delete(staged); throw new Exception("the downloaded file is not a valid NetScope.exe"); }
                if (an.Name != "NetScope" || new Version(an.Version.Major, an.Version.Minor, Math.Max(0, an.Version.Build)) < r.Version)
                {
                    File.Delete(staged);
                    throw new Exception("the downloaded exe is not NetScope " + r.Version.ToString(3));
                }
                Staged = r;
            }
            finally
            {
                try { File.Delete(zip); } catch { }
            }
        }

        /// <summary>Swaps the staged exe in. Returns false (and leaves everything as it was) on failure.</summary>
        public static bool Apply()
        {
            string exe = ExePath, staged = StagedPath, old = OldPath;
            if (!File.Exists(staged)) return false;
            try
            {
                if (File.Exists(old)) File.Delete(old);
                File.Move(exe, old);
                try { File.Move(staged, exe); }
                catch { File.Move(old, exe); throw; }
                Staged = null;
                return true;
            }
            catch (Exception ex)
            {
                Program.LogError("update apply", ex);
                return false;
            }
        }

        /// <summary>Starts the (updated) exe again, elevated like this one.</summary>
        public static void Relaunch(string args)
        {
            Process.Start(new ProcessStartInfo(ExePath, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(ExePath) });
        }

        /// <summary>
        /// Called at startup. Removes the previous exe, and applies an update that was staged but not applied
        /// (for example because NetScope was ended from Task Manager). Returns true if the caller should exit
        /// because the new version has been started.
        /// </summary>
        public static bool OnStartup()
        {
            try { if (File.Exists(OldPath)) File.Delete(OldPath); } catch { }
            try
            {
                string staged = StagedPath;
                if (!File.Exists(staged)) return false;
                var an = AssemblyName.GetAssemblyName(staged);
                if (an.Name == "NetScope" && new Version(an.Version.Major, an.Version.Minor, Math.Max(0, an.Version.Build)) > Current && Apply())
                {
                    Relaunch("--updated");
                    return true;
                }
                File.Delete(staged);
            }
            catch { }
            return false;
        }
    }
}
