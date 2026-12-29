// Editions, downloads and the job that ties download, write and verify together.
// A Windows port of editions.rs, util.rs and worker.rs from Omarchy Media Writer.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OmarchyMediaWriter
{
    public static class AppInfo
    {
        public const string Version = "0.2.1";
        public const string UserAgent = "omarchy-media-writer-windows/" + Version;
        public const string Author = "https://github.com/the-curious-2025";
        public const string Upstream = "https://github.com/TheLinuxITGuy/omarchy-media-writer";
        public const string Site = "https://omarchy.org/";
        public const string InstallPage = "https://omarchy.org/#install";
    }

    /// <summary>An error whose message is meant for the user.</summary>
    public class UserError : Exception
    {
        public UserError(string message) : base(message) { }
    }

    public static class Util
    {
        public static string HumanSize(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int u = 0;
            while (v >= 1000.0 && u < units.Length - 1) { v /= 1000.0; u++; }
            if (u == 0) return bytes + " B";
            return v.ToString(v >= 100.0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[u];
        }

        public static string HumanDuration(double secs)
        {
            long s = (long)Math.Round(Math.Max(0.0, secs));
            if (s < 60) return s + " s";
            if (s < 3600) return (s / 60) + " min " + (s % 60) + " s";
            return (s / 3600) + " h " + (s % 3600 / 60) + " min";
        }

        public static string Hex(byte[] b)
        {
            return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        public static string DownloadDir()
        {
            IntPtr p;
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0)
            {
                string s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return s;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    public class Edition
    {
        public string Id, Name, Arch, Summary, Hardware, Glyph, Version, Url;
        /// <summary>A macOS installer is only downloaded, never written to a drive.</summary>
        public bool MacInstaller;
        /// <summary>Size in bytes, if a HEAD request told us.</summary>
        public long? Size;

        public string FileName { get { return Url.Substring(Url.LastIndexOf('/') + 1); } }
        public string ChecksumUrl { get { return MacInstaller ? null : Url + ".sha256"; } }
    }

    public static class Editions
    {
        /// <summary>Built-in list, used before the site answers or if it can't be reached.</summary>
        public static List<Edition> Fallback()
        {
            var list = new List<Edition>
            {
                new Edition { Id = "x86", Name = "x86 PCs", Arch = "x86_64", Glyph = "\uE7F4",
                    Summary = "Intel and AMD desktops and laptops",
                    Hardware = "Full-disk or dual-boot install on any 64-bit Intel or AMD PC." },
                new Edition { Id = "aarch64", Name = "ARM PCs", Arch = "aarch64", Glyph = "\uE950",
                    Summary = "DGX Spark, RTX Spark and Raspberry Pi 4",
                    Hardware = "NVIDIA DGX Spark, RTX Spark (ASUS and Dell) and Raspberry Pi 4." },
                new Edition { Id = "snapdragon", Name = "Snapdragon PCs", Arch = "aarch64 (Snapdragon X)", Glyph = "\uE7F8",
                    Summary = "Zenbook A14/A16, Yoga Slim 7x, Surface Laptop",
                    Hardware = "ASUS Zenbook A14 and A16, Lenovo Yoga Slim 7x, Surface Laptop and more. Check your model at arewearmyet.com." },
                new Edition { Id = "apple", Name = "Apple Silicon", Arch = "arm64 (M1, M2, M3)", Glyph = "\uE896", MacInstaller = true,
                    Summary = "Installs from macOS, right next to it",
                    Hardware = "M1, M2, M3 and Neo Macs. The native installer runs on macOS and puts Omarchy next to it. No USB drive is needed.",
                    Version = "2.4.2", Url = "https://mac.omarchy.org/v1/installer/2.4.2/Omarchy-Mac-Installer-2.4.2.dmg" }
            };
            foreach (var e in list.Where(x => !x.MacInstaller))
            {
                e.Version = "4.6.3";
                e.Url = "https://iso.omarchy.org/omarchy-4.6.3-" + e.Id + ".iso";
            }
            return list;
        }

        /// <summary>Pull the current download links out of the omarchy.org page.</summary>
        public static int ParseSite(string html, List<Edition> editions)
        {
            int found = 0;
            foreach (Match m in Regex.Matches(html, "https://iso\\.omarchy\\.org/omarchy-([0-9][0-9A-Za-z.\\-]*?)-(x86|aarch64|snapdragon)\\.iso\""))
            {
                var e = editions.First(x => x.Id == m.Groups[2].Value);
                e.Version = m.Groups[1].Value;
                e.Url = "https://iso.omarchy.org/omarchy-" + e.Version + "-" + e.Id + ".iso";
                found++;
            }
            var d = Regex.Match(html, "(https://mac\\.omarchy\\.org/[^\"]*?Omarchy-Mac-Installer-([0-9][0-9A-Za-z.\\-]*)\\.dmg)\"");
            if (d.Success)
            {
                var e = editions.First(x => x.MacInstaller);
                e.Url = d.Groups[1].Value;
                e.Version = d.Groups[2].Value;
                found++;
            }
            return found;
        }

        /// <summary>Fetch the live list and the size of each download. Blocking.</summary>
        public static List<Edition> Fetch(out bool live)
        {
            var list = Fallback();
            try { live = ParseSite(Http.GetText(AppInfo.Site), list) > 0; }
            catch (Exception) { live = false; }
            Task.WaitAll(list.Select(e => Task.Run(() => { e.Size = Http.ContentLength(e.Url); })).ToArray());
            return list;
        }
    }

    public static class Http
    {
        public static HttpWebRequest Request(string url)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = AppInfo.UserAgent;
            r.Timeout = 30000;
            r.ReadWriteTimeout = 60000;
            return r;
        }

        public static string GetText(string url)
        {
            using (var resp = Request(url).GetResponse())
            using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return rd.ReadToEnd();
        }

        public static long? ContentLength(string url)
        {
            try
            {
                var r = Request(url);
                r.Method = "HEAD";
                using (var resp = r.GetResponse())
                    return resp.ContentLength > 0 ? resp.ContentLength : (long?)null;
            }
            catch (Exception) { return null; }
        }
    }

    public enum Stage { Download, CheckDownload, Prepare, Write, Verify, Restore }

    /// <summary>Carries progress out of a job, and the wish to cancel into it.</summary>
    public class Reporter
    {
        public Action<Stage> OnStage = delegate { };
        public Action<long, long, double> OnProgress = delegate { };
        public Action<string> OnNote = delegate { };
        volatile bool cancelled;
        Action onCancel;
        readonly object gate = new object();
        readonly Stopwatch started = new Stopwatch();
        long lastMs;

        public bool Cancelled { get { return cancelled; } }

        public void Cancel()
        {
            Action a;
            lock (gate) { cancelled = true; a = onCancel; }
            if (a != null) a();
        }

        /// <summary>Run a when cancelled; at once if that already happened.</summary>
        public void WhenCancelled(Action a)
        {
            bool now;
            lock (gate) { onCancel = a; now = cancelled; }
            if (now && a != null) a();
        }

        public void ThrowIfCancelled()
        {
            if (cancelled) throw new OperationCanceledException();
        }

        public void Begin(Stage s)
        {
            started.Restart();
            lastMs = -1000;
            OnStage(s);
        }

        /// <summary>baseBytes is the part of done that was already there when the stage began.</summary>
        public void Progress(long done, long total, long baseBytes)
        {
            ThrowIfCancelled();
            long ms = started.ElapsedMilliseconds;
            if (ms - lastMs < 150 && done != total) return;
            lastMs = ms;
            OnProgress(done, total, (done - baseBytes) / Math.Max(0.001, ms / 1000.0));
        }
    }

    public class Job
    {
        /// <summary>Set to download an edition; otherwise File is used.</summary>
        public Edition Edition;
        public string File;
        /// <summary>Null for a download-only job (the Mac installer).</summary>
        public Drive Target;
        public bool DeleteAfter;
        public bool Restore;

        /// <summary>Runs the job. Returns the path of the image that was used.</summary>
        public string Run(Reporter rep)
        {
            if (Restore)
            {
                rep.Begin(Stage.Restore);
                HelperClient.Run("restore", Target, "", rep);
                return null;
            }
            string image = Edition != null ? Downloader.FetchEdition(Edition, Util.DownloadDir(), rep) : File;
            if (Target == null) return image;
            rep.ThrowIfCancelled();
            rep.Begin(Stage.Prepare);
            rep.OnNote("Waiting for permission to write to the drive…");
            HelperClient.Run("write", Target, image, rep);
            if (Edition != null && DeleteAfter)
            {
                try { System.IO.File.Delete(image); } catch (Exception) { }
            }
            return image;
        }
    }

    public static class Downloader
    {
        /// <summary>Download an edition (resuming a partial download) and check it against
        /// the published SHA-256. Returns the path of the finished file.</summary>
        public static string FetchEdition(Edition e, string dir, Reporter rep)
        {
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, e.FileName), part = dest + ".part";
            string expected = null;
            if (e.ChecksumUrl != null)
            {
                string text;
                try { text = Http.GetText(e.ChecksumUrl); }
                catch (WebException x) { throw new UserError("Couldn't fetch the checksum from " + e.ChecksumUrl + ": " + x.Message); }
                expected = ParseChecksum(text);
                if (expected == null) throw new UserError(e.ChecksumUrl + " doesn't hold a SHA-256 checksum.");
            }

            if (File.Exists(dest))
            {
                if (expected != null)
                {
                    rep.Begin(Stage.CheckDownload);
                    rep.OnNote("Found " + e.FileName + " in " + dir);
                    if (HashFile(dest, rep) == expected) return dest;
                    rep.OnNote("The file on disk doesn't match; downloading it again.");
                }
                else if (e.Size == null || new FileInfo(dest).Length == e.Size.Value) return dest;
                File.Delete(dest);
            }

            rep.Begin(Stage.Download);
            Download(e.Url, part, rep);
            if (expected != null)
            {
                rep.Begin(Stage.CheckDownload);
                if (HashFile(part, rep) != expected)
                {
                    File.Delete(part);
                    throw new UserError("The download is damaged: its SHA-256 doesn't match the one omarchy.org publishes. Try again.");
                }
            }
            File.Move(part, dest);
            return dest;
        }

        public static string ParseChecksum(string text)
        {
            var m = Regex.Match(text, "^\\s*([0-9a-fA-F]{64})(\\s|$)");
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
        }

        public static void Download(string url, string part, Reporter rep)
        {
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            var req = Http.Request(url);
            if (have > 0) req.AddRange(have);
            HttpWebResponse resp;
            try { resp = (HttpWebResponse)req.GetResponse(); }
            catch (WebException x)
            {
                var r = x.Response as HttpWebResponse;
                // Nothing left to ask for: the earlier download got everything. The checksum decides.
                if (have > 0 && r != null && (int)r.StatusCode == 416) return;
                // Web filters answer with 418, or with something that isn't quite HTTP.
                if (x.Status == WebExceptionStatus.ServerProtocolViolation || (r != null && (int)r.StatusCode == 418))
                    throw new UserError("Your internet filter seems to block this download: " + url + "\n\nOnce it is allowed, try again. If you get the file another way, put it in " + Path.GetDirectoryName(part) + " under the same name and the app will check it and use it.");
                throw new UserError("Couldn't download " + url + ": " + x.Message);
            }
            using (resp)
            {
                bool resume = have > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
                if (resume) rep.OnNote("Resuming at " + Util.HumanSize(have));
                else have = 0;
                long total = resp.ContentLength > 0 ? resp.ContentLength + have : 0, done = have;
                using (var file = new FileStream(part, resume ? FileMode.Append : FileMode.Create, FileAccess.Write))
                using (var body = resp.GetResponseStream())
                {
                    var buf = new byte[256 * 1024];
                    // Closing a half-read response would drain the rest of it, so abort instead.
                    try
                    {
                        while (true)
                        {
                            int n;
                            try { n = body.Read(buf, 0, buf.Length); }
                            catch (Exception x)
                            {
                                if (!(x is IOException || x is WebException)) throw;
                                throw new UserError("The download was interrupted; start again to resume.");
                            }
                            if (n == 0) break;
                            file.Write(buf, 0, n);
                            done += n;
                            rep.Progress(done, total, have);
                        }
                    }
                    catch (Exception) { req.Abort(); throw; }
                    file.Flush(true);
                }
                if (total > 0 && done < total) throw new UserError("The download stopped early; start again to resume.");
                rep.Progress(done, done, have);
            }
        }

        public static string HashFile(string path, Reporter rep)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            using (var h = new SHA256Cng())
            {
                var buf = new byte[4 * 1024 * 1024];
                long done = 0, total = f.Length;
                int n;
                while ((n = f.Read(buf, 0, buf.Length)) > 0)
                {
                    h.TransformBlock(buf, 0, n, null, 0);
                    done += n;
                    rep.Progress(done, total, 0);
                }
                h.TransformFinalBlock(buf, 0, 0);
                return Util.Hex(h.Hash);
            }
        }
    }

    /// <summary>
    /// The window runs as the user. Only the step that touches the drive needs an
    /// administrator, so it runs in a second, elevated copy of this program that
    /// reports back over a named pipe.
    /// </summary>
    public static class HelperClient
    {
        public static void Run(string verb, Drive drive, string image, Reporter rep)
        {
            string name = "omarchy-media-writer-" + Guid.NewGuid().ToString("N");
            using (var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
            {
                var psi = new ProcessStartInfo(System.Reflection.Assembly.GetEntryAssembly().Location,
                    string.Join(" ", "--helper", name, verb, drive.Number, drive.Size, B64(drive.Id), Drives.IncludeVhd ? "1" : "0", B64(image)))
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                try { using (Process.Start(psi)) { } }
                catch (System.ComponentModel.Win32Exception x)
                {
                    if (x.NativeErrorCode == 1223) throw new UserError("Authorization was refused or cancelled.");
                    throw;
                }
                var wait = pipe.BeginWaitForConnection(null, null);
                if (!wait.AsyncWaitHandle.WaitOne(30000)) throw new UserError("The part of the app that writes to drives didn't start.");
                pipe.EndWaitForConnection(wait);

                rep.WhenCancelled(delegate
                {
                    try { pipe.WriteByte((byte)'c'); pipe.Flush(); } catch (Exception) { }
                });
                try
                {
                    var rd = new StreamReader(pipe, new UTF8Encoding(false));
                    string line;
                    while ((line = rd.ReadLine()) != null)
                    {
                        string rest = line.Substring(Math.Min(2, line.Length));
                        switch (line[0])
                        {
                            case 'S': rep.OnStage((Stage)Enum.Parse(typeof(Stage), rest)); break;
                            case 'N': rep.OnNote(rest); break;
                            case 'P':
                                var p = rest.Split(' ');
                                rep.OnProgress(long.Parse(p[0]), long.Parse(p[1]), double.Parse(p[2], CultureInfo.InvariantCulture));
                                break;
                            case 'K': return;
                            case 'C': throw new OperationCanceledException();
                            case 'E': throw new UserError(rest);
                        }
                    }
                }
                finally { rep.WhenCancelled(null); }
                throw new UserError("The part of the app that writes to drives stopped unexpectedly. Write or restore the drive again.");
            }
        }

        static string B64(string s) { return "b" + Convert.ToBase64String(Encoding.UTF8.GetBytes(s)); }
    }

    /// <summary>The elevated side of HelperClient.</summary>
    public static class HelperServer
    {
        public static int Serve(string[] a)
        {
            using (var pipe = new NamedPipeClientStream(".", a[1], PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                pipe.Connect(15000);
                var w = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                var rep = new Reporter();
                rep.OnStage = s => w.WriteLine("S " + s);
                rep.OnNote = s => w.WriteLine("N " + OneLine(s));
                rep.OnProgress = (d, t, r) => w.WriteLine("P " + d + " " + t + " " + r.ToString("0", CultureInfo.InvariantCulture));
                // Any byte means cancel, and so does the window going away.
                var watcher = new Thread(delegate()
                {
                    try { pipe.ReadByte(); } catch (Exception) { }
                    rep.Cancel();
                }) { IsBackground = true };
                watcher.Start();
                string result;
                try
                {
                    string verb = a[2], id = UnB64(a[5]), image = UnB64(a[7]);
                    int number = int.Parse(a[3]);
                    long size = long.Parse(a[4]);
                    Drives.IncludeVhd = a[6] == "1";
                    if (verb == "write") DiskWriter.WriteImage(image, number, size, id, rep);
                    else if (verb == "restore") DiskWriter.Restore(number, size, id);
                    else throw new UserError("Unknown request.");
                    result = "K";
                }
                catch (OperationCanceledException) { result = "C"; }
                catch (Exception x) { result = "E " + OneLine(x.Message); }
                try { w.WriteLine(result); pipe.WaitForPipeDrain(); } catch (Exception) { }
                return result == "K" ? 0 : 1;
            }
        }

        static string OneLine(string s) { return s.Replace('\r', ' ').Replace('\n', ' '); }
        static string UnB64(string s) { return Encoding.UTF8.GetString(Convert.FromBase64String(s.Substring(1))); }
    }
}
