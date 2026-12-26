// Checks that need no drive. Run with: build.cmd test
using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using OmarchyMediaWriter;

static class Tests
{
    static int failed;
    static void Eq(object got, object want, string what)
    {
        bool ok = Equals(got, want);
        if (!ok) failed++;
        Console.WriteLine((ok ? "ok    " : "FAIL  ") + what + (ok ? "" : ": got " + got + ", want " + want));
    }

    /// <summary>The real thing, from omarchy.org: stop partway, resume, and check the SHA-256.</summary>
    static int RealDownload(string id)
    {
        bool live;
        var e = Editions.Fetch(out live).Find(x => x.Id == id);
        Eq(live, true, "release list from omarchy.org");
        Console.WriteLine("      " + e.Url + ", " + (e.Size == null ? "unknown size" : Util.HumanSize(e.Size.Value)));
        string dir = Path.Combine(Path.GetTempPath(), "omw-real-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new Reporter();
            first.OnProgress = (done, total, rate) => { if (done > 10000000) first.Cancel(); };
            bool stopped = false;
            try { Downloader.FetchEdition(e, dir, first); } catch (OperationCanceledException) { stopped = true; }
            Eq(stopped, true, "cancelled partway");
            // A small file can be complete before the cancel lands, so always leave just the first 5 MB.
            using (var f = new FileStream(Path.Combine(dir, e.FileName + ".part"), FileMode.Open)) f.SetLength(5000000);
            bool resumed = false;
            var second = new Reporter();
            second.OnStage = x => Console.WriteLine("      " + x);
            second.OnNote = x => { Console.WriteLine("      " + x); if (x.StartsWith("Resuming at")) resumed = true; };
            string path = Downloader.FetchEdition(e, dir, second);
            Eq(resumed, true, "resumed");
            Eq((long?)new FileInfo(path).Length, e.Size, "complete" + (e.ChecksumUrl == null ? "" : ", and the SHA-256 matches"));
        }
        catch (UserError x) { failed++; Console.WriteLine("FAIL  " + x.Message); }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        return failed;
    }

    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "download") return RealDownload(args[1]);
        Eq(Util.HumanSize(512), "512 B", "size in bytes");
        Eq(Util.HumanSize(6427947008), "6.4 GB", "size in GB");
        Eq(Util.HumanSize(26133323), "26.1 MB", "size in MB");
        Eq(Util.HumanDuration(75), "1 min 15 s", "duration");

        var e = Editions.Fallback();
        string html = "<a href=\"https://iso.omarchy.org/omarchy-4.7.0-x86.iso\">x</a><a href=\"https://iso.omarchy.org/omarchy-4.7.0-x86.iso.sig\">s</a>"
            + "<a href=\"https://iso.omarchy.org/omarchy-4.7.0-aarch64.iso\">a</a><a href=\"https://iso.omarchy.org/omarchy-4.7.0-snapdragon.iso\">s</a>"
            + "<a href=\"https://mac.omarchy.org/v1/installer/2.5.0/Omarchy-Mac-Installer-2.5.0.dmg\">m</a>";
        Eq(Editions.ParseSite(html, e), 4, "links found");
        Eq(e[0].Url, "https://iso.omarchy.org/omarchy-4.7.0-x86.iso", "x86 link");
        Eq(e[2].FileName, "omarchy-4.7.0-snapdragon.iso", "file name");
        Eq(e[3].Version, "2.5.0", "installer version");
        Eq(e[3].ChecksumUrl, null, "installer has no checksum");

        string sum = "9421056d1963885737e2748ccd8e4c64776a04c335588c8dd70c97b621d4a594";
        Eq(Downloader.ParseChecksum(sum + "  omarchy.iso\n"), sum, "checksum");
        Eq(Downloader.ParseChecksum("<html>"), null, "not a checksum");

        var d = new Drive { Letters = { 'E' } };
        Eq(d.Holds(@"e:\x.iso"), true, "image on the target");
        Eq(d.Holds(@"C:\x.iso"), false, "image elsewhere");

        // Download, resume, already complete, damaged: against a small local server.
        string dir = Path.Combine(Path.GetTempPath(), "omw-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var data = new byte[1000000];
        new Random(1).NextBytes(data);
        string src = Path.Combine(dir, "src"), hash;
        File.WriteAllBytes(src, data);
        hash = Downloader.HashFile(src, new Reporter());
        var server = new HttpListener();
        server.Prefixes.Add("http://localhost:48123/");
        server.Start();
        string published = hash;
        int from = -1;
        Task.Run(delegate
        {
            while (true)
            {
                var c = server.GetContext();
                byte[] b = data;
                if (c.Request.RawUrl.EndsWith(".sha256")) b = System.Text.Encoding.ASCII.GetBytes(published + "  a.iso\n");
                else
                {
                    string r = c.Request.Headers["Range"];
                    from = r == null ? 0 : int.Parse(r.Substring(6).TrimEnd('-'));
                    if (from >= data.Length) { c.Response.StatusCode = 416; b = new byte[0]; }
                    else if (from > 0) { c.Response.StatusCode = 206; b = new byte[data.Length - from]; Array.Copy(data, from, b, 0, b.Length); }
                }
                c.Response.ContentLength64 = b.Length;
                c.Response.OutputStream.Write(b, 0, b.Length);
                c.Response.Close();
            }
        });
        var ed = new Edition { Id = "x86", Url = "http://localhost:48123/a.iso" };
        string dest = Path.Combine(dir, "a.iso"), part = dest + ".part";
        Func<string> fetch = delegate
        {
            from = -1;
            try { return Downloader.HashFile(Downloader.FetchEdition(ed, dir, new Reporter()), new Reporter()); }
            catch (UserError x) { return x.Message.Substring(0, 23); }
        };
        Eq(fetch(), hash, "fresh download");
        Eq(fetch(), hash, "found on disk"); Eq(from, -1, "not downloaded again");
        File.WriteAllText(dest, "junk");
        Eq(fetch(), hash, "bad file on disk replaced");
        File.Delete(dest);
        var half = new byte[400000]; Array.Copy(data, half, half.Length);
        File.WriteAllBytes(part, half);
        Eq(fetch(), hash, "resumed download"); Eq(from, 400000, "resumed where it stopped");
        File.Delete(dest);
        File.WriteAllBytes(part, data);
        Eq(fetch(), hash, "complete .part accepted");
        File.Delete(dest);
        published = new string('0', 64);
        Eq(fetch(), "The download is damaged", "damaged download refused"); Eq(File.Exists(part) || File.Exists(dest), false, "damaged file removed");
        Directory.Delete(dir, true);

        Console.WriteLine(failed == 0 ? "All passed." : failed + " failed.");
        return failed;
    }
}
