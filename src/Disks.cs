// Finding drives, and the raw reading and writing. The Windows counterpart of udisks.rs.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace OmarchyMediaWriter
{
    public class Drive
    {
        public int Number;
        public string Id, Label;
        public long Size;
        /// <summary>A stick or card, as opposed to an external hard disk or SSD.</summary>
        public bool Removable;
        public List<char> Letters = new List<char>();

        public string Title { get { return Label + " (" + Util.HumanSize(Size) + ")"; } }
        public string Where
        {
            get
            {
                string s = "Disk " + Number;
                return Letters.Count == 0 ? s : s + "  ·  " + string.Join(", ", Letters.Select(l => l + ":"));
            }
        }
        public string Key { get { return Number + "|" + Size + "|" + Id; } }

        public bool Holds(string path)
        {
            string root = Path.GetPathRoot(Path.GetFullPath(path));
            return root.Length >= 2 && root[1] == ':' && Letters.Contains(char.ToUpperInvariant(root[0]));
        }
    }

    public static class Drives
    {
        /// <summary>Offer mounted virtual disks too. Only for testing without a USB drive.</summary>
        public static bool IncludeVhd = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OMW_INCLUDE_VHD"))
            && Environment.GetEnvironmentVariable("OMW_INCLUDE_VHD") != "0";

        /// <summary>USB drives and memory cards. Never the disk Windows runs from.</summary>
        public static List<Drive> List()
        {
            const string ns = @"root\Microsoft\Windows\Storage";
            var letters = new Dictionary<int, List<char>>();
            foreach (var p in Query(ns, "SELECT DiskNumber, DriveLetter FROM MSFT_Partition"))
            {
                char c = p["DriveLetter"] == null ? '\0' : Convert.ToChar(p["DriveLetter"]);
                if (c == '\0') continue;
                int n = Convert.ToInt32(p["DiskNumber"]);
                if (!letters.ContainsKey(n)) letters[n] = new List<char>();
                letters[n].Add(char.ToUpperInvariant(c));
            }
            var removable = new HashSet<int>();
            foreach (var d in Query(@"root\cimv2", "SELECT Index, MediaType FROM Win32_DiskDrive"))
                if (((string)d["MediaType"] ?? "").StartsWith("Removable", StringComparison.OrdinalIgnoreCase))
                    removable.Add(Convert.ToInt32(d["Index"]));

            char system = char.ToUpperInvariant(Environment.SystemDirectory[0]);
            var list = new List<Drive>();
            foreach (var d in Query(ns, "SELECT * FROM MSFT_Disk"))
            {
                var x = new Drive
                {
                    Number = Convert.ToInt32(d["Number"]),
                    Size = Convert.ToInt64(d["Size"] ?? 0),
                    Id = (string)d["UniqueId"] ?? "",
                    Label = ((string)d["FriendlyName"] ?? "").Trim()
                };
                int bus = Convert.ToInt32(d["BusType"]);
                x.Removable = removable.Contains(x.Number);
                if (letters.ContainsKey(x.Number)) x.Letters = letters[x.Number].OrderBy(c => c).ToList();
                if (x.Size == 0 || True(d["IsBoot"]) || True(d["IsSystem"]) || x.Letters.Contains(system)) continue;
                // 7 is USB. 12 is SD, which built-in storage can also claim to be. 15 is a mounted VHD.
                bool vhd = bus == 15 && IncludeVhd;
                if (!(bus == 7 || (bus == 12 && x.Removable) || vhd)) continue;
                if (vhd) x.Removable = true;
                if (x.Label == "") x.Label = "USB drive";
                list.Add(x);
            }
            return list.OrderBy(d => d.Number).ToList();
        }

        static bool True(object o) { return o != null && Convert.ToBoolean(o); }

        static List<ManagementBaseObject> Query(string ns, string q)
        {
            using (var s = new ManagementObjectSearcher(ns, q))
            using (var r = s.Get())
                return r.Cast<ManagementBaseObject>().ToList();
        }
    }

    /// <summary>Runs elevated.</summary>
    public static class DiskWriter
    {
        const int Chunk = 4 * 1024 * 1024;
        const int Align = 4096;

        /// <summary>Disk numbers are reused, so make sure this is still the drive the user picked.</summary>
        static Drive Confirm(int number, long size, string id)
        {
            var d = Drives.List().FirstOrDefault(x => x.Number == number);
            if (d == null || d.Size != size || d.Id != id)
                throw new UserError("That drive is no longer there. Nothing was written. Plug it in and choose it again.");
            return d;
        }

        public static void WriteImage(string image, int number, long size, string id, Reporter rep)
        {
            rep.Begin(Stage.Prepare);
            if (!File.Exists(image))
                throw new UserError("Can't open " + image + ". If it is on a network drive, copy it to this computer first.");
            var volumes = new List<SafeFileHandle>();
            using (var src = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            using (var buf = new Buffer(Chunk))
            // The number can't move to another drive while this is open, so check after opening.
            using (var dev = Native.Open(@"\\.\PhysicalDrive" + number, Native.NoBuffering | Native.WriteThrough))
            {
                long total = src.Length;
                if (total == 0) throw new UserError(image + " is empty.");
                Drive drive = Confirm(number, size, id);
                if (drive.Holds(image)) throw new UserError("The image is stored on the drive you want to erase. Move it to another drive first.");
                if (Padded(total) > drive.Size)
                    throw new UserError("The image is " + Util.HumanSize(total) + " but " + drive.Label + " only holds " + Util.HumanSize(drive.Size) + ".");
                var name = DriveName.Changes(src);
                src.Position = 0;
                bool touched = false;
                try
                {
                    LockVolumes(number, volumes, rep);
                    rep.ThrowIfCancelled();

                    // The first chunk holds the partition table. It is blanked now and written
                    // last, after everything else is verified: Windows then sees nothing it
                    // could mount and change meanwhile, and a half-written drive never looks good.
                    int blocks = (int)((total + Chunk - 1) / Chunk);
                    var hashes = new byte[blocks][];
                    var first = new byte[Chunk];
                    using (var sha = new SHA256Cng())
                    {
                        rep.Begin(Stage.Write);
                        long done = 0;
                        var data = new byte[Chunk];
                        for (int i = 0; i < blocks; i++)
                        {
                            int want = (int)Math.Min(Chunk, total - done), padded = (int)Padded(want);
                            ReadFull(src, data, want);
                            Array.Clear(data, want, padded - want);
                            DriveName.Apply(name, data, want, (long)i * Chunk);
                            hashes[i] = sha.ComputeHash(data, 0, padded);
                            if (i == 0)
                            {
                                Array.Copy(data, first, padded);
                                Array.Clear(data, 0, padded);
                            }
                            buf.Fill(data, padded);
                            touched = true;
                            Native.Transfer(dev, (long)i * Chunk, buf.Ptr, padded, true);
                            done += want;
                            rep.Progress(done, total, 0);
                        }
                        rep.OnNote("Flushing the last writes…");
                        Native.Flush(dev);

                        rep.Begin(Stage.Verify);
                        done = 0;
                        for (int n = 1; n <= blocks; n++)
                        {
                            int i = n % blocks;
                            int want = (int)Math.Min(Chunk, total - (long)i * Chunk), padded = (int)Padded(want);
                            if (i == 0)
                            {
                                buf.Fill(first, padded);
                                Native.Transfer(dev, 0, buf.Ptr, padded, true);
                                Native.Flush(dev);
                            }
                            Native.Transfer(dev, (long)i * Chunk, buf.Ptr, padded, false);
                            Marshal.Copy(buf.Ptr, data, 0, padded);
                            if (!sha.ComputeHash(data, 0, padded).SequenceEqual(hashes[i]))
                                throw new UserError("What was read back from the drive doesn't match the image. The drive may be failing.");
                            done += want;
                            rep.Progress(done, total, 0);
                        }
                    }
                }
                finally
                {
                    foreach (var v in volumes) v.Dispose();
                    // Let Windows look at the drive again.
                    if (touched) Native.Control(dev, Native.DiskUpdateProperties);
                }
            }
        }

        static long Padded(long n) { return (n + Align - 1) / Align * Align; }

        static void ReadFull(Stream s, byte[] b, int count)
        {
            int n = 0;
            while (n < count)
            {
                int k = s.Read(b, n, count - n);
                if (k == 0) throw new UserError("The image got shorter while it was being read.");
                n += k;
            }
        }

        /// <summary>Lock and dismount everything on the drive. The locks last as long as the handles.</summary>
        static void LockVolumes(int number, List<SafeFileHandle> held, Reporter rep)
        {
            foreach (string v in Native.VolumesOn(number))
            {
                var h = Native.Open(v, 0);
                held.Add(h);
                bool locked = false;
                for (int i = 0; i < 40 && !locked; i++)
                {
                    rep.ThrowIfCancelled();
                    locked = Native.Control(h, Native.LockVolume);
                    if (!locked)
                    {
                        if (i == 4) rep.OnNote("Waiting for other programs to let go of the drive…");
                        Thread.Sleep(250);
                    }
                }
                if (!locked)
                    throw new UserError("Another program is using the drive. Close any files and folder windows open on it and try again. Nothing was written.");
                if (!Native.Control(h, Native.DismountVolume)) throw Native.Error("Couldn't unmount the drive");
            }
        }

        /// <summary>Wipe the drive and give it one exFAT partition spanning the disk.</summary>
        public static void Restore(int number, long size, string id)
        {
            // Kept in the Windows folder: other users can't change a script that runs elevated.
            string script = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "omw-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                using (var f = new StreamWriter(new FileStream(script, FileMode.CreateNew, FileAccess.Write), Encoding.ASCII))
                {
                    f.WriteLine("select disk " + number);
                    f.WriteLine("clean");
                    f.WriteLine("convert mbr noerr");
                    f.WriteLine("create partition primary align=1024");
                    f.WriteLine("format fs=exfat label=OMARCHY quick");
                    f.WriteLine("assign noerr");
                }
                Confirm(number, size, id);
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "diskpart.exe"), "/s \"" + script + "\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                using (var p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    if (p.ExitCode != 0)
                    {
                        var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Where(l => l.Trim() != "").ToArray();
                        throw new UserError("Windows couldn't restore the drive. " + string.Join(" ", lines.Skip(Math.Max(0, lines.Length - 2))));
                    }
                }
            }
            finally { File.Delete(script); }
        }

        /// <summary>Page-aligned memory, which unbuffered disk access requires.</summary>
        sealed class Buffer : IDisposable
        {
            public IntPtr Ptr;
            public Buffer(int size)
            {
                Ptr = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)size, 0x3000, 4);
                if (Ptr == IntPtr.Zero) throw new OutOfMemoryException();
            }
            public void Fill(byte[] data, int n) { Marshal.Copy(data, 0, Ptr, n); }
            public void Dispose() { Native.VirtualFree(Ptr, UIntPtr.Zero, 0x8000); }
        }
    }

    /// <summary>
    /// Omarchy images call the one partition Windows can show ARCHISO_EFI. Give it Omarchy's name
    /// on the way to the drive. Nothing looks for it by that name: booting goes by the name and
    /// date of the ISO itself, which stay as they are.
    /// </summary>
    public static class DriveName
    {
        const string Old = "ARCHISO_EFI", New = "OMARCHY    ";

        /// <summary>Where in the image to put the new name. Empty for anything that isn't Omarchy.</summary>
        public static List<long> Changes(Stream s)
        {
            var at = new List<long>();
            if (Text(Read(s, 32769, 5)) != "CD001" || !Text(Read(s, 32808, 32)).StartsWith("OMARCHY")) return at;
            foreach (long start in Partitions(s))
            {
                var b = Read(s, start, 512);
                int sector = BitConverter.ToUInt16(b, 11), perCluster = b[13];
                if (b[510] != 0x55 || b[511] != 0xAA || sector < 512 || perCluster == 0) continue;
                // FAT32 keeps these fields further on than FAT12 and FAT16 do.
                bool fat32 = BitConverter.ToUInt16(b, 22) == 0;
                int label = fat32 ? 71 : 43;
                if (b[label - 5] != 0x29 || Text(b, label, 11) != Old) continue;
                at.Add(start + label);

                // Windows goes by a second copy, kept as an entry in the root folder.
                long fat = fat32 ? BitConverter.ToUInt32(b, 36) : BitConverter.ToUInt16(b, 22);
                long root = BitConverter.ToUInt16(b, 14) + b[16] * fat;
                if (fat32) root += (BitConverter.ToUInt32(b, 44) - 2L) * perCluster;
                int length = fat32 ? perCluster * sector : BitConverter.ToUInt16(b, 17) * 32;
                root = start + root * sector;
                var entries = Read(s, root, length);
                for (int i = 0; i < length && entries[i] != 0; i += 32)
                    if (entries[i + 11] == 0x08 && Text(entries, i, 11) == Old) at.Add(root + i);
            }
            return at;
        }

        /// <summary>Put the name into the part of the image that starts at pos.</summary>
        public static void Apply(List<long> at, byte[] data, int count, long pos)
        {
            foreach (long a in at)
                for (int i = 0; i < New.Length; i++)
                    if (a + i >= pos && a + i < pos + count) data[a + i - pos] = (byte)New[i];
        }

        static List<long> Partitions(Stream s)
        {
            var list = new List<long>();
            var head = Read(s, 0, 1024);
            if (Text(head, 512, 8) == "EFI PART")
            {
                var table = Read(s, BitConverter.ToInt64(head, 512 + 72) * 512, 128 * 128);
                for (int i = 0; i < table.Length; i += 128) list.Add(BitConverter.ToInt64(table, i + 32) * 512);
            }
            else
                for (int i = 446; i < 510; i += 16) list.Add(BitConverter.ToUInt32(head, i + 8) * 512L);
            return list.Where(p => p > 0).ToList();
        }

        /// <summary>What lies outside the image reads as zeros.</summary>
        static byte[] Read(Stream s, long pos, int count)
        {
            var b = new byte[count];
            if (pos < 0 || pos >= s.Length) return b;
            s.Position = pos;
            int n = 0, k;
            while (n < count && (k = s.Read(b, n, count - n)) > 0) n += k;
            return b;
        }

        static string Text(byte[] b) { return Text(b, 0, b.Length); }
        static string Text(byte[] b, int from, int count) { return Encoding.ASCII.GetString(b, from, count); }
    }

    static class Native
    {
        public const uint NoBuffering = 0x20000000, WriteThrough = 0x80000000;
        public const uint LockVolume = 0x00090018, DismountVolume = 0x00090020, DiskUpdateProperties = 0x00070140;
        const uint VolumeDiskExtents = 0x00560000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr i, int il, byte[] o, int ol, out int ret, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFilePointerEx(SafeFileHandle h, long pos, IntPtr n, uint method);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadFile(SafeFileHandle h, IntPtr b, int n, out int done, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteFile(SafeFileHandle h, IntPtr b, int n, out int done, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool FlushFileBuffers(SafeFileHandle h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstVolume(StringBuilder name, int len);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool FindNextVolume(IntPtr h, StringBuilder name, int len);
        [DllImport("kernel32.dll")]
        static extern bool FindVolumeClose(IntPtr h);
        [DllImport("kernel32.dll")]
        public static extern IntPtr VirtualAlloc(IntPtr a, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll")]
        public static extern bool VirtualFree(IntPtr a, UIntPtr size, uint type);

        public static UserError Error(string what)
        {
            return new UserError(what + ": " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }

        public static SafeFileHandle Open(string path, uint flags)
        {
            var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, flags, IntPtr.Zero);
            if (h.IsInvalid) throw Error("Couldn't open the drive");
            return h;
        }

        public static bool Control(SafeFileHandle h, uint code)
        {
            int n;
            return DeviceIoControl(h, code, IntPtr.Zero, 0, null, 0, out n, IntPtr.Zero);
        }

        public static void Transfer(SafeFileHandle h, long pos, IntPtr buf, int n, bool write)
        {
            int done = 0;
            bool ok = SetFilePointerEx(h, pos, IntPtr.Zero, 0)
                && (write ? WriteFile(h, buf, n, out done, IntPtr.Zero) : ReadFile(h, buf, n, out done, IntPtr.Zero));
            if (!ok) throw Error(write ? "Writing to the drive failed (was it removed?)" : "Reading the drive back failed (was it removed?)");
            if (done != n) throw new UserError("The drive ended before the image did.");
        }

        public static void Flush(SafeFileHandle h)
        {
            if (!FlushFileBuffers(h)) throw Error("Flushing to the drive failed");
        }

        /// <summary>Every volume with a part on this disk, with or without a drive letter.</summary>
        public static List<string> VolumesOn(int disk)
        {
            var all = new List<string>();
            var name = new StringBuilder(260);
            IntPtr f = FindFirstVolume(name, name.Capacity);
            if (f == new IntPtr(-1)) throw Error("Couldn't list volumes");
            do all.Add(name.ToString().TrimEnd('\\'));
            while (FindNextVolume(f, name, name.Capacity));
            FindVolumeClose(f);

            return all.Where(v =>
            {
                using (var h = CreateFile(v, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    var o = new byte[4096];
                    int n;
                    if (h.IsInvalid || !DeviceIoControl(h, VolumeDiskExtents, IntPtr.Zero, 0, o, o.Length, out n, IntPtr.Zero)) return false;
                    int count = BitConverter.ToInt32(o, 0);
                    return Enumerable.Range(0, count).Any(i => BitConverter.ToInt32(o, 8 + 24 * i) == disk);
                }
            }).ToList();
        }
    }
}
