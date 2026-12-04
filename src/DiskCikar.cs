// Disk Çıkar — harici diskler için ekranın üstünde duran güvenli çıkarma düğmesi.
// .NET Framework 4.x csc ile derlenir (C# 5).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Management;
using System.Media;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Linq;
using Microsoft.Win32;

namespace DiskCikar
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // Lets an elevated instance inspect handles of the System process and other services.
            Native.EnableDebugPrivilege();

            // Diagnostic mode: DiskCikar.exe --tani F,H rapor.txt  (lists everything holding the drives, no eject)
            if (args.Length >= 3 && args[0] == "--tani")
            {
                Diagnostics.Run(args[1], args[2], false);
                return;
            }

            // Test mode: same as --tani, then tries to eject (closes nothing) and logs every attempt.
            if (args.Length >= 3 && (args[0] == "--test-cikar" || args[0] == "--test-zorla"))
            {
                Diagnostics.Run(args[1], args[2], true, args[0] == "--test-zorla");
                return;
            }

            bool created;
            using (var mutex = new Mutex(true, "Local\\DiskCikar_TekKopya", out created))
            {
                if (!created) return;
                try { Native.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Write(e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Write(e.ExceptionObject as Exception); };
                Application.Run(new FloatBar());
            }
        }
    }

    static class Log
    {
        public static string Dir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiskCikar");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static void Write(Exception ex)
        {
            try { File.AppendAllText(Path.Combine(Dir, "hata.log"), DateTime.Now.ToString("s") + " " + (ex == null ? "?" : ex.ToString()) + Environment.NewLine); }
            catch { }
        }
    }

    static class HiddenStore
    {
        static string FilePath { get { return Path.Combine(Log.Dir, "gizli-diskler.txt"); } }

        public static HashSet<string> Load()
        {
            var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(FilePath))
                    foreach (string l in File.ReadAllLines(FilePath))
                        if (l.Trim().Length > 0) s.Add(l.Trim());
            }
            catch { }
            return s;
        }

        public static void Save(HashSet<string> s)
        {
            try { File.WriteAllLines(FilePath, s.ToArray()); } catch { }
        }
    }

    // Where the user dragged the bar: its top-center point in screen pixels.
    static class PositionStore
    {
        static string FilePath { get { return Path.Combine(Log.Dir, "konum.txt"); } }

        public static Point? Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                string[] p = File.ReadAllText(FilePath).Trim().Split(',');
                return new Point(int.Parse(p[0]), int.Parse(p[1]));
            }
            catch { return null; }
        }

        public static void Save(Point? p)
        {
            try
            {
                if (p == null) File.Delete(FilePath);
                else File.WriteAllText(FilePath, p.Value.X + "," + p.Value.Y);
            }
            catch { }
        }
    }

    // Disks that force eject took offline. Windows remembers the offline state, so the next time
    // such a disk is plugged in it would show up without drive letters. We bring it back online then.
    static class OfflineStore
    {
        static string FilePath { get { return Path.Combine(Log.Dir, "cevrimdisi-diskler.txt"); } }
        static readonly object gate = new object();
        static int restoring;

        static ManagementObject FindDisk(string where)
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_Disk WHERE " + where)))
                foreach (ManagementObject o in s.Get()) return o;
            return null;
        }

        // Takes the disk offline so Windows tears down its volumes. Returns the disk's unique id, or null.
        public static string TakeOffline(int diskNumber, Action<string> log)
        {
            try
            {
                using (ManagementObject disk = FindDisk("Number = " + diskNumber))
                {
                    if (disk == null) { if (log != null) log("Disk " + diskNumber + " depolama listesinde yok"); return null; }
                    string id = Convert.ToString(disk["UniqueId"]);
                    lock (gate)
                    {
                        var ids = new HashSet<string>(Load(), StringComparer.OrdinalIgnoreCase);
                        ids.Add(id);
                        File.WriteAllLines(FilePath, ids.ToArray());
                    }
                    // The 3-argument overload is needed: the 2-argument one throws on methods with out parameters.
                    using (ManagementBaseObject r = disk.InvokeMethod("Offline", null, null))
                        if (log != null) log("Disk " + diskNumber + " çevrimdışı yapıldı (sonuç " + (r == null ? "?" : Convert.ToString(r["ReturnValue"])) + ")");
                    return id;
                }
            }
            catch (Exception ex) { Log.Write(ex); if (log != null) log("Çevrimdışı yapılamadı: " + ex.Message); return null; }
        }

        public static void BringOnline(string uniqueId)
        {
            try
            {
                using (ManagementObject disk = FindDisk("UniqueId = '" + uniqueId.Replace("\\", "\\\\").Replace("'", "\\'") + "'"))
                {
                    if (disk == null) return;
                    if (Convert.ToBoolean(disk["IsOffline"])) using (disk.InvokeMethod("Online", null, null)) { }
                    Forget(uniqueId);
                }
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        static string[] Load()
        {
            try { return File.Exists(FilePath) ? File.ReadAllLines(FilePath).Where(l => l.Trim().Length > 0).ToArray() : new string[0]; }
            catch { return new string[0]; }
        }

        static void Forget(string id)
        {
            lock (gate)
            {
                var ids = Load().Where(x => !string.Equals(x, id, StringComparison.OrdinalIgnoreCase)).ToArray();
                try { if (ids.Length == 0) File.Delete(FilePath); else File.WriteAllLines(FilePath, ids); } catch { }
            }
        }

        // Called at startup and on device arrival: brings back online any remembered disk that is connected again.
        public static void RestoreAsync()
        {
            if (Thread.VolatileRead(ref FloatBar.PauseCount) > 0) return; // an eject is running; it handles its own disk
            if (Load().Length == 0 || Interlocked.Exchange(ref restoring, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { foreach (string id in Load()) BringOnline(id); }
                finally { Interlocked.Exchange(ref restoring, 0); }
            });
        }
    }

    // ------------------------------------------------------------------ Native

    [StructLayout(LayoutKind.Sequential)]
    struct STORAGE_DEVICE_NUMBER
    {
        public int DeviceType;
        public int DeviceNumber;
        public int PartitionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public int DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HANDLE_ENTRY
    {
        public IntPtr Object;
        public IntPtr UniqueProcessId;
        public IntPtr HandleValue;
        public uint GrantedAccess;
        public ushort CreatorBackTraceIndex;
        public ushort ObjectTypeIndex;
        public uint HandleAttributes;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORY_BASIC_INFORMATION // 64-bit layout
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public uint Pad1;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
        public uint Pad2;
    }

    static class Native
    {
        public static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
        public static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(IntPtr h, uint code, IntPtr inBuf, int inSize, out STORAGE_DEVICE_NUMBER outBuf, int outSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
        public static extern bool DeviceIoControlRaw(IntPtr h, uint code, IntPtr inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool FlushFileBuffers(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryDosDeviceW")]
        public static extern int QueryDosDevice(string device, StringBuilder target, int max);
        [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DuplicateHandle(IntPtr srcProc, IntPtr src, IntPtr dstProc, out IntPtr dst, uint access, bool inherit, uint options);
        [DllImport("kernel32.dll")] public static extern uint GetFileType(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetVolumeInformationByHandleW")]
        public static extern bool GetVolumeInformationByHandle(IntPtr h, StringBuilder name, int nameSize, out uint serial, out uint maxComp, out uint flags, StringBuilder fs, int fsSize);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetVolumeInformationW")]
        public static extern bool GetVolumeInformation(string root, StringBuilder name, int nameSize, out uint serial, out uint maxComp, out uint flags, StringBuilder fs, int fsSize);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW")]
        public static extern int GetFinalPathNameByHandle(IntPtr h, StringBuilder buf, int len, int flags);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
        public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder buf, ref int size);
        [DllImport("ntdll.dll")] public static extern uint NtQuerySystemInformation(int cls, IntPtr buf, int len, out int returned);
        [DllImport("kernel32.dll")]
        public static extern IntPtr VirtualQueryEx(IntPtr process, IntPtr address, out MEMORY_BASIC_INFORMATION info, IntPtr length);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "K32GetMappedFileNameW")]
        public static extern int GetMappedFileName(IntPtr process, IntPtr address, StringBuilder name, int size);

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
        public delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder buf, int max);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string system, string name, out long luid);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES newState, int len, IntPtr prev, IntPtr retLen);
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct TOKEN_PRIVILEGES { public int Count; public long Luid; public int Attributes; }

        public static void EnableDebugPrivilege()
        {
            try
            {
                IntPtr token;
                if (!OpenProcessToken(GetCurrentProcess(), 0x0028, out token)) return; // ADJUST_PRIVILEGES | QUERY
                try
                {
                    long luid;
                    if (!LookupPrivilegeValue(null, "SeDebugPrivilege", out luid)) return;
                    var tp = new TOKEN_PRIVILEGES();
                    tp.Count = 1;
                    tp.Luid = luid;
                    tp.Attributes = 2; // SE_PRIVILEGE_ENABLED
                    AdjustTokenPrivileges(token, false, ref tp, Marshal.SizeOf(typeof(TOKEN_PRIVILEGES)), IntPtr.Zero, IntPtr.Zero);
                }
                finally { CloseHandle(token); }
            }
            catch { }
        }

        [DllImport("setupapi.dll", SetLastError = true, EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, int index, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, ref SP_DEVINFO_DATA info);
        [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("cfgmgr32.dll")] public static extern int CM_Get_Parent(out int parent, int dev, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Get_Device_IDW(int dev, StringBuilder buf, int len, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Locate_DevNodeW(out int dev, string id, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern int CM_Get_DevNode_Registry_PropertyW(int dev, int prop, out int type, byte[] buf, ref int len, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern int CM_Request_Device_EjectW(int dev, out int vetoType, [Out] char[] vetoName, int len, int flags);
    }

    // ------------------------------------------------------------------ Disk model

    class ExtDisk
    {
        public int DiskNumber;
        public string InstanceId;
        public string FriendlyName;
        public string EjectInstanceId;
        public string Label;
        public List<char> Letters = new List<char>();

        public string LettersText { get { return string.Join(", ", Letters.Select(c => c + ":").ToArray()); } }
        public string ShortName { get { return string.IsNullOrEmpty(Label) ? FriendlyName : Label; } }
        public string DisplayName { get { return ShortName + " (" + LettersText + ")"; } }
        public string Signature { get { return InstanceId + "|" + LettersText + "|" + Label; } }
    }

    static class DiskScanner
    {
        static Guid DiskInterface = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b");
        const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x2D1080;
        const int CM_DRP_DEVICEDESC = 0x01, CM_DRP_FRIENDLYNAME = 0x0D, CM_DRP_CAPABILITIES = 0x10;
        const int CM_DEVCAP_REMOVABLE = 0x4;

        public static List<ExtDisk> Scan()
        {
            var byNum = new Dictionary<int, ExtDisk>();
            char sys = char.ToUpperInvariant(Environment.GetFolderPath(Environment.SpecialFolder.Windows)[0]);
            foreach (DriveInfo di in DriveInfo.GetDrives())
            {
                if (di.DriveType != DriveType.Fixed && di.DriveType != DriveType.Removable) continue;
                char l = char.ToUpperInvariant(di.Name[0]);
                int n = GetDiskNumber("\\\\.\\" + l + ":");
                if (n < 0) continue;
                ExtDisk d;
                if (!byNum.TryGetValue(n, out d)) { d = new ExtDisk(); d.DiskNumber = n; byNum[n] = d; }
                d.Letters.Add(l);
                if (string.IsNullOrEmpty(d.Label)) { try { if (di.IsReady) d.Label = di.VolumeLabel; } catch { } }
            }

            var result = new List<ExtDisk>();
            if (byNum.Count == 0) return result;
            Dictionary<int, int> devs = EnumDiskDevices();
            foreach (ExtDisk d in byNum.Values)
            {
                if (d.Letters.Contains(sys)) continue;
                int devInst;
                if (!devs.TryGetValue(d.DiskNumber, out devInst)) continue;
                int ej = FindRemovable(devInst);
                if (ej == 0) continue;
                d.InstanceId = GetDeviceId(devInst);
                d.EjectInstanceId = GetDeviceId(ej);
                d.FriendlyName = GetStringProp(devInst, CM_DRP_FRIENDLYNAME) ?? GetStringProp(devInst, CM_DRP_DEVICEDESC) ?? ("Disk " + d.DiskNumber);
                if (d.InstanceId == null || d.EjectInstanceId == null) continue;
                d.Letters.Sort();
                result.Add(d);
            }
            result.Sort((a, b) => a.Letters[0].CompareTo(b.Letters[0]));
            return result;
        }

        static int GetDiskNumber(string path)
        {
            IntPtr h = Native.CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h == Native.INVALID_HANDLE_VALUE) return -1;
            try
            {
                STORAGE_DEVICE_NUMBER sdn;
                int ret;
                if (!Native.DeviceIoControl(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0, out sdn, Marshal.SizeOf(typeof(STORAGE_DEVICE_NUMBER)), out ret, IntPtr.Zero)) return -1;
                if (sdn.DeviceType != 7) return -1; // FILE_DEVICE_DISK
                return sdn.DeviceNumber;
            }
            finally { Native.CloseHandle(h); }
        }

        static Dictionary<int, int> EnumDiskDevices()
        {
            var res = new Dictionary<int, int>();
            Guid g = DiskInterface;
            IntPtr set = Native.SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
            if (set == Native.INVALID_HANDLE_VALUE) return res;
            try
            {
                for (int i = 0; i < 256; i++)
                {
                    var ifd = new SP_DEVICE_INTERFACE_DATA();
                    ifd.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref ifd)) break;
                    var info = new SP_DEVINFO_DATA();
                    info.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    int req;
                    Native.SetupDiGetDeviceInterfaceDetail(set, ref ifd, IntPtr.Zero, 0, out req, ref info);
                    if (req <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref ifd, buf, req, out req, ref info)) continue;
                        string path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                        int n = GetDiskNumber(path);
                        if (n >= 0) res[n] = info.DevInst;
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
            return res;
        }

        static int FindRemovable(int devInst)
        {
            int cur = devInst;
            for (int i = 0; i < 16; i++)
            {
                int caps = GetDwordProp(cur, CM_DRP_CAPABILITIES);
                if (caps >= 0 && (caps & CM_DEVCAP_REMOVABLE) != 0) return cur;
                int parent;
                if (Native.CM_Get_Parent(out parent, cur, 0) != 0) return 0;
                cur = parent;
            }
            return 0;
        }

        public static string GetDeviceId(int devInst)
        {
            var sb = new StringBuilder(512);
            return Native.CM_Get_Device_IDW(devInst, sb, sb.Capacity, 0) == 0 ? sb.ToString() : null;
        }

        static int GetDwordProp(int dev, int prop)
        {
            byte[] buf = new byte[4];
            int len = 4, type;
            if (Native.CM_Get_DevNode_Registry_PropertyW(dev, prop, out type, buf, ref len, 0) != 0) return -1;
            return BitConverter.ToInt32(buf, 0);
        }

        static string GetStringProp(int dev, int prop)
        {
            byte[] buf = new byte[1024];
            int len = buf.Length, type;
            if (Native.CM_Get_DevNode_Registry_PropertyW(dev, prop, out type, buf, ref len, 0) != 0) return null;
            string s = Encoding.Unicode.GetString(buf, 0, Math.Max(0, len)).TrimEnd('\0');
            return s.Length == 0 ? null : s;
        }
    }

    // ------------------------------------------------------------------ Who is using the disk

    class Holder
    {
        public int Pid;
        public string Name = "?";
        public List<string> Files = new List<string>();
        public bool IsExplorer, IsSystem, IsSelf, Gone;
        public string Services, ServiceToStop, ServiceDisplay;

        public bool CanAct { get { return !Gone && !IsSelf && (!IsSystem || ServiceToStop != null); } }

        public string Detail
        {
            get
            {
                string files = Files.Count == 0 ? "" : Files[0] + (Files.Count > 1 ? "   (+" + (Files.Count - 1) + " dosya daha)" : "");
                if (IsSelf) return "Disk Çıkar'ın kendisi (çıkarmadan önce serbest bırakılır) · " + files;
                if (Pid == 4) return "Windows çekirdeği, kapatılamaz · " + files;
                if (IsExplorer) return "Dosya Gezgini · " + files;
                if (IsSystem)
                {
                    if (ServiceToStop != null) return "Windows hizmeti: " + ServiceDisplay + " (durdurulabilir) · " + files;
                    return "Sistem süreci" + (Services != null ? " (" + Services + ")" : "") + ", kapatılamaz · " + files;
                }
                return files;
            }
        }
    }

    class PathWorker
    {
        readonly object sync = new object();
        readonly AutoResetEvent go = new AutoResetEvent(false);
        public readonly AutoResetEvent Done = new AutoResetEvent(false);
        IntPtr handle;
        string result;
        bool finished, abandoned;
        volatile bool stop;

        public PathWorker()
        {
            var t = new Thread(Loop);
            t.IsBackground = true;
            t.Start();
        }

        public string Result { get { lock (sync) return result; } }

        public void Run(IntPtr h)
        {
            lock (sync) { handle = h; result = null; finished = false; }
            go.Set();
        }

        public bool TryAbandon()
        {
            lock (sync)
            {
                if (finished) return false;
                abandoned = true;
                return true;
            }
        }

        public void Stop() { stop = true; go.Set(); }

        void Loop()
        {
            while (true)
            {
                go.WaitOne();
                if (stop) return;
                IntPtr mine;
                lock (sync) mine = handle;
                string p = null;
                try
                {
                    if (Native.GetFileType(mine) == 1) // FILE_TYPE_DISK
                    {
                        var sb = new StringBuilder(1024);
                        int n = Native.GetFinalPathNameByHandle(mine, sb, sb.Capacity, 2); // VOLUME_NAME_NT
                        if (n > 0 && n < sb.Capacity) p = sb.ToString();
                        else
                        {
                            // Raw volume handles (e.g. indexers reading the NTFS journal) have no file path;
                            // identify their volume by serial number instead.
                            uint serial, maxComp, flags;
                            if (Native.GetVolumeInformationByHandle(mine, null, 0, out serial, out maxComp, out flags, null, 0))
                                p = "VOLSERIAL:" + serial.ToString("X8");
                        }
                    }
                }
                catch { }
                bool quit = false;
                lock (sync)
                {
                    result = p;
                    finished = true;
                    if (abandoned) { Native.CloseHandle(mine); quit = true; }
                }
                if (quit) return;
                Done.Set();
            }
        }
    }

    static class HandleScanner
    {
        static readonly string[] Critical = {
            "system", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "dwm",
            "fontdrvhost", "registry", "memory compression", "msmpeng", "nissrv", "mssense", "securityhealthservice", "audiodg"
        };

        public static List<Holder> Scan(List<char> letters)
        {
            List<string> unused;
            return Scan(letters, out unused);
        }

        // inaccessible: names of processes whose handles could not be inspected (e.g. protected processes).
        public static List<Holder> Scan(List<char> letters, out List<string> inaccessible)
        {
            var blocked = new HashSet<int>();
            var holders = new Dictionary<int, Holder>();
            var prefixes = new List<KeyValuePair<string, char>>();
            foreach (char l in letters)
            {
                var sb = new StringBuilder(1024);
                if (Native.QueryDosDevice(l + ":", sb, sb.Capacity) > 0) prefixes.Add(new KeyValuePair<string, char>(sb.ToString(), l));
            }
            int self = Process.GetCurrentProcess().Id;

            // 1) Programs started from this disk.
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == self || p.Id <= 4) continue;
                    string img = ImagePath(p.Id);
                    if (img != null && img.Length > 2 && img[1] == ':' && letters.Contains(char.ToUpperInvariant(img[0])))
                        Add(holders, p.Id, img + "  (program bu diskten çalışıyor)");
                }
                catch { }
                finally { p.Dispose(); }
            }

            // 2) Open file and folder handles on the disk (including the System process and this program).
            try { ScanHandles(prefixes, holders, self, blocked); }
            catch (Exception ex) { Log.Write(ex); }

            // 3) Files mapped into memory (previews, thumbnails, loaded DLLs) – these hold a disk without a handle.
            try { ScanMappedFiles(prefixes, holders, self); }
            catch (Exception ex) { Log.Write(ex); }

            var list = holders.Values.ToList();
            foreach (Holder h in list) Enrich(h);

            inaccessible = new List<string>();
            foreach (int pid in blocked)
            {
                try { using (Process p = Process.GetProcessById(pid)) inaccessible.Add(p.ProcessName + " (" + pid + ")"); }
                catch { }
            }
            inaccessible.Sort(StringComparer.OrdinalIgnoreCase);
            return list.Where(h => !h.Gone).OrderBy(h => h.IsSystem).ThenBy(h => h.Name).ToList();
        }

        static void ScanMappedFiles(List<KeyValuePair<string, char>> prefixes, Dictionary<int, Holder> holders, int self)
        {
            if (prefixes.Count == 0) return;
            int mbiSize = Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION));
            foreach (Process p in Process.GetProcesses())
            {
                int pid = p.Id;
                p.Dispose();
                if (pid <= 4) continue;
                IntPtr ph = Native.OpenProcess(0x0400 | 0x0010, false, pid); // QUERY_INFORMATION | VM_READ
                if (ph == IntPtr.Zero) continue;
                try
                {
                    long addr = 0;
                    var name = new StringBuilder(1024);
                    for (int guard = 0; guard < 400000; guard++)
                    {
                        MEMORY_BASIC_INFORMATION mbi;
                        if (Native.VirtualQueryEx(ph, new IntPtr(addr), out mbi, new IntPtr(mbiSize)) == IntPtr.Zero) break;
                        bool mapped = mbi.State == 0x1000 && (mbi.Type == 0x40000 || mbi.Type == 0x1000000); // COMMIT, MAPPED|IMAGE
                        if (mapped && mbi.BaseAddress == mbi.AllocationBase)
                        {
                            name.Length = 0;
                            if (Native.GetMappedFileName(ph, mbi.BaseAddress, name, name.Capacity) > 0)
                            {
                                string path = name.ToString();
                                foreach (var pre in prefixes)
                                {
                                    if (path.StartsWith(pre.Key + "\\", StringComparison.OrdinalIgnoreCase))
                                    {
                                        Add(holders, pid, pre.Value + ":" + path.Substring(pre.Key.Length) + "  (bellekte açık)");
                                        break;
                                    }
                                }
                            }
                        }
                        long next = mbi.BaseAddress.ToInt64() + mbi.RegionSize.ToInt64();
                        if (next <= addr) break;
                        addr = next;
                    }
                }
                finally { Native.CloseHandle(ph); }
            }
        }

        public static void Add(Dictionary<int, Holder> holders, int pid, string file)
        {
            Holder h;
            if (!holders.TryGetValue(pid, out h)) { h = new Holder(); h.Pid = pid; holders[pid] = h; }
            if (file != null && h.Files.Count < 50 && !h.Files.Contains(file)) h.Files.Add(file);
        }

        static string ImagePath(int pid)
        {
            IntPtr h = Native.OpenProcess(0x1000, false, pid); // QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return Native.QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { Native.CloseHandle(h); }
        }

        static IntPtr QueryHandles()
        {
            int len = 4 * 1024 * 1024;
            IntPtr buf = Marshal.AllocHGlobal(len);
            for (int tries = 0; tries < 10; tries++)
            {
                int ret;
                uint st = Native.NtQuerySystemInformation(64, buf, len, out ret); // SystemExtendedHandleInformation
                if (st == 0) return buf;
                Marshal.FreeHGlobal(buf);
                if (st != 0xC0000004) throw new InvalidOperationException("NtQuerySystemInformation: 0x" + st.ToString("X"));
                len = Math.Max(len * 2, ret + 1024 * 1024);
                buf = Marshal.AllocHGlobal(len);
            }
            Marshal.FreeHGlobal(buf);
            throw new InvalidOperationException("Tanıtıcı listesi alınamadı.");
        }

        static void ScanHandles(List<KeyValuePair<string, char>> prefixes, Dictionary<int, Holder> holders, int self, HashSet<int> blocked)
        {
            if (prefixes.Count == 0) return;
            var serials = new Dictionary<string, char>();
            foreach (var pre in prefixes)
            {
                uint serial, maxComp, flags;
                if (Native.GetVolumeInformation(pre.Value + ":\\", null, 0, out serial, out maxComp, out flags, null, 0))
                    serials["VOLSERIAL:" + serial.ToString("X8")] = pre.Value;
            }
            using (var fs = new FileStream(Application.ExecutablePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                IntPtr mine = fs.SafeFileHandle.DangerousGetHandle();
                IntPtr buf = QueryHandles();
                var procs = new Dictionary<long, IntPtr>();
                var worker = new PathWorker();
                try
                {
                    long count = Marshal.ReadIntPtr(buf).ToInt64();
                    int esz = Marshal.SizeOf(typeof(HANDLE_ENTRY));
                    long baseAddr = buf.ToInt64() + 2 * IntPtr.Size;

                    int fileType = -1;
                    for (long i = 0; i < count; i++)
                    {
                        var e = (HANDLE_ENTRY)Marshal.PtrToStructure(new IntPtr(baseAddr + i * esz), typeof(HANDLE_ENTRY));
                        if (e.UniqueProcessId.ToInt64() == self && e.HandleValue == mine) { fileType = e.ObjectTypeIndex; break; }
                    }
                    if (fileType < 0) return;

                    IntPtr me = Native.GetCurrentProcess();
                    for (long i = 0; i < count; i++)
                    {
                        var e = (HANDLE_ENTRY)Marshal.PtrToStructure(new IntPtr(baseAddr + i * esz), typeof(HANDLE_ENTRY));
                        if (e.ObjectTypeIndex != fileType) continue;
                        long pid = e.UniqueProcessId.ToInt64();
                        if (pid == 0) continue;

                        IntPtr ph;
                        if (!procs.TryGetValue(pid, out ph))
                        {
                            ph = Native.OpenProcess(0x40, false, (int)pid); // PROCESS_DUP_HANDLE
                            procs[pid] = ph;
                        }
                        if (ph == IntPtr.Zero) { blocked.Add((int)pid); continue; }

                        IntPtr dup;
                        if (!Native.DuplicateHandle(ph, e.HandleValue, me, out dup, 0, false, 2)) continue; // SAME_ACCESS

                        worker.Run(dup);
                        if (!worker.Done.WaitOne(300))
                        {
                            if (worker.TryAbandon()) { worker = new PathWorker(); continue; } // worker owns dup now
                            worker.Done.WaitOne();
                        }
                        string path = worker.Result;
                        Native.CloseHandle(dup);
                        if (path == null) continue;

                        if (path.StartsWith("VOLSERIAL:"))
                        {
                            char letter;
                            if (serials.TryGetValue(path, out letter))
                                Add(holders, (int)pid, letter + ":  (birimin tamamı doğrudan açık — ör. dizin oluşturucu, yedekleme, disk aracı)");
                            continue;
                        }

                        foreach (var pre in prefixes)
                        {
                            if (path.Equals(pre.Key, StringComparison.OrdinalIgnoreCase) ||
                                path.StartsWith(pre.Key + "\\", StringComparison.OrdinalIgnoreCase))
                            {
                                string rest = path.Substring(pre.Key.Length);
                                Add(holders, (int)pid, pre.Value + ":" + (rest.Length == 0 ? "\\" : rest));
                                break;
                            }
                        }
                    }
                }
                finally
                {
                    worker.Stop();
                    foreach (IntPtr ph in procs.Values) if (ph != IntPtr.Zero) Native.CloseHandle(ph);
                    Marshal.FreeHGlobal(buf);
                }
            }
        }

        public static void Enrich(Holder h)
        {
            int session = -1;
            try
            {
                using (Process p = Process.GetProcessById(h.Pid)) { h.Name = p.ProcessName; session = p.SessionId; }
            }
            catch { h.Name = "PID " + h.Pid; h.Gone = true; return; }

            if (h.Pid == Process.GetCurrentProcess().Id) { h.IsSelf = true; h.IsSystem = true; return; }
            string lower = h.Name.ToLowerInvariant();
            bool critical = Critical.Contains(lower) || h.Pid == 4;
            h.IsExplorer = lower == "explorer" && session > 0;
            if (session == 0 || critical)
            {
                h.IsSystem = true;
                List<SvcInfo> svcs = ServicesForPid(h.Pid);
                if (svcs.Count > 0) h.Services = string.Join(", ", svcs.Select(s => s.DisplayName).ToArray());
                if (!critical && svcs.Count == 1 && svcs[0].AcceptStop)
                {
                    h.ServiceToStop = svcs[0].Name;
                    h.ServiceDisplay = svcs[0].DisplayName;
                }
            }
        }

        public class SvcInfo { public string Name, DisplayName; public bool AcceptStop; public int Pid; }

        public static List<SvcInfo> ServicesForPid(int pid)
        {
            return QueryServices("SELECT Name, DisplayName, AcceptStop, ProcessId FROM Win32_Service WHERE ProcessId = " + pid);
        }

        public static List<SvcInfo> ServiceByName(string name)
        {
            return QueryServices("SELECT Name, DisplayName, AcceptStop, ProcessId FROM Win32_Service WHERE Name = '" + name.Replace("'", "") + "'");
        }

        static List<SvcInfo> QueryServices(string wql)
        {
            var l = new List<SvcInfo>();
            try
            {
                using (var s = new ManagementObjectSearcher(wql))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject o in col)
                    {
                        using (o)
                        {
                            var si = new SvcInfo();
                            si.Name = (string)o["Name"];
                            si.DisplayName = (string)o["DisplayName"];
                            si.AcceptStop = o["AcceptStop"] is bool && (bool)o["AcceptStop"];
                            si.Pid = o["ProcessId"] == null ? 0 : Convert.ToInt32(o["ProcessId"]);
                            l.Add(si);
                        }
                    }
                }
            }
            catch { }
            return l;
        }
    }

    // ------------------------------------------------------------------ Eject

    class EjectResult
    {
        public bool Success;
        public int VetoType;
        public string VetoName;
        public List<Holder> Holders = new List<Holder>();
        public List<string> Inaccessible = new List<string>();
    }

    static class Ejector
    {
        public static EjectResult Eject(ExtDisk d)
        {
            return Eject(d, null);
        }

        public static EjectResult Eject(ExtDisk d, Action<string> log)
        {
            var res = new EjectResult();
            Interlocked.Increment(ref FloatBar.PauseCount);
            try
            {
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    int dev;
                    if (Native.CM_Locate_DevNodeW(out dev, d.EjectInstanceId, 0) != 0)
                    {
                        if (log != null) log("Aygıt artık yok: " + d.EjectInstanceId);
                        res.Success = true;
                        return res;
                    }
                    int veto;
                    var name = new char[520]; // zero-filled, so the name always ends in a terminator
                    int cr = Native.CM_Request_Device_EjectW(dev, out veto, name, name.Length - 1, 0);
                    string vetoName = new string(name.TakeWhile(c => c != '\0').ToArray());
                    if (log != null) log("Deneme " + (attempt + 1) + ": CR=" + cr + " veto=" + veto + " (" + VetoText(veto) + ") ad=" + vetoName);
                    if ((cr == 0 && veto == 0) || veto == 13) { res.Success = true; return res; } // 13 = already removed
                    res.VetoType = veto;
                    res.VetoName = vetoName;
                    if (attempt < 3) Thread.Sleep(1000 * (attempt + 1)); // components often let go within a few seconds
                }
                return res;
            }
            finally { Interlocked.Decrement(ref FloatBar.PauseCount); }
        }

        public static string VetoText(int t)
        {
            switch (t)
            {
                case 3: return "bir uygulama engelledi";
                case 4: return "bir Windows hizmeti engelledi";
                case 5: return "diskte hâlâ açık dosyalar var";
                case 6: return "başka bir aygıt engelledi";
                case 7: return "bir sürücü engelledi";
                case 12: return "yetki yetersiz";
                case 0: return "sebep bildirilmedi";
                default: return "engel kodu " + t;
            }
        }

        const uint FSCTL_LOCK_VOLUME = 0x00090018, FSCTL_DISMOUNT_VOLUME = 0x00090020;

        // Force eject: write cached data to disk, lock and dismount every volume of the disk,
        // then eject right away. Programs that still have files open on the disk lose access to them.
        public static EjectResult ForceEject(ExtDisk d, Action<string> log)
        {
            Interlocked.Increment(ref FloatBar.PauseCount);
            var handles = new List<IntPtr>();
            try
            {
                foreach (char l in d.Letters)
                {
                    IntPtr h = Native.CreateFile("\\\\.\\" + l + ":", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); // READ|WRITE, share R|W
                    if (h == Native.INVALID_HANDLE_VALUE)
                    {
                        if (log != null) log(l + ": açılamadı (hata " + Marshal.GetLastWin32Error() + ")");
                        continue;
                    }
                    handles.Add(h);
                    bool flushed = Native.FlushFileBuffers(h);
                    int ret;
                    bool locked = false;
                    for (int i = 0; i < 10 && !locked; i++)
                    {
                        locked = Native.DeviceIoControlRaw(h, FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out ret, IntPtr.Zero);
                        if (!locked) Thread.Sleep(200);
                    }
                    int lockErr = locked ? 0 : Marshal.GetLastWin32Error();
                    bool dismounted = Native.DeviceIoControlRaw(h, FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out ret, IntPtr.Zero);
                    if (log != null)
                        log(l + ": önbellek yazıldı=" + flushed + " kilit=" + (locked ? "evet" : "hayır (hata " + lockErr + ")") + " birim kapatıldı=" + dismounted);
                }
            }
            finally
            {
                foreach (IntPtr h in handles) Native.CloseHandle(h);
            }
            try
            {
                // Some kernel components keep a reference to the volume even after it is dismounted.
                // Taking the disk offline makes Windows remove the volumes completely.
                string offlineId = OfflineStore.TakeOffline(d.DiskNumber, log);
                if (offlineId != null) Thread.Sleep(1500);
                EjectResult r = Eject(d, log);
                if (!r.Success && offlineId != null)
                {
                    OfflineStore.BringOnline(offlineId);
                    if (log != null) log("Çıkarılamadı, disk yeniden çevrimiçi yapıldı");
                }
                return r;
            }
            finally { Interlocked.Decrement(ref FloatBar.PauseCount); }
        }

        public static List<string> RecentPnpEvents(DateTime since)
        {
            var list = new List<string>();
            long ms = (long)(DateTime.Now - since).TotalMilliseconds + 5000;
            foreach (string logName in new[] { "System", "Microsoft-Windows-Kernel-PnP/Configuration" })
            {
                try
                {
                    string q = "*[System[Provider[@Name='Microsoft-Windows-Kernel-PnP'] and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]";
                    using (var reader = new EventLogReader(new EventLogQuery(logName, PathType.LogName, q)))
                    {
                        EventRecord rec;
                        while ((rec = reader.ReadEvent()) != null)
                        {
                            using (rec)
                            {
                                string msg = null;
                                try { msg = rec.FormatDescription(); } catch { }
                                if (string.IsNullOrEmpty(msg)) msg = rec.ToXml();
                                list.Add(logName + " #" + rec.Id + ": " + msg.Replace("\r", " ").Replace("\n", " "));
                            }
                        }
                    }
                }
                catch (Exception ex) { list.Add(logName + ": okunamadı (" + ex.Message + ")"); }
            }
            return list;
        }

        // Kernel-PnP event 225: "the application ... with process id N stopped the removal".
        public static List<int> VetoPidsSince(DateTime since)
        {
            var pids = new List<int>();
            try
            {
                long ms = (long)(DateTime.Now - since).TotalMilliseconds + 5000;
                string q = "*[System[Provider[@Name='Microsoft-Windows-Kernel-PnP'] and (EventID=225) and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]";
                using (var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, q)))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null)
                    {
                        using (rec)
                        {
                            XDocument x = XDocument.Parse(rec.ToXml());
                            foreach (XElement data in x.Descendants().Where(el => el.Name.LocalName == "Data"))
                            {
                                var nameAttr = data.Attribute("Name");
                                string n = nameAttr == null ? "" : nameAttr.Value;
                                int pid;
                                if (n.IndexOf("Process", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                    n.IndexOf("Length", StringComparison.OrdinalIgnoreCase) < 0 &&
                                    int.TryParse(data.Value.Trim(), out pid) && pid > 4 && !pids.Contains(pid))
                                    pids.Add(pid);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Write(ex); }
            return pids;
        }
    }

    static class Diagnostics
    {
        // Writes a plain-text report of everything holding the given drives. Never ejects.
        public static void Run(string lettersArg, string outFile, bool eject)
        {
            Run(lettersArg, outFile, eject, false);
        }

        public static void Run(string lettersArg, string outFile, bool eject, bool force)
        {
            var sb = new StringBuilder();
            try
            {
                List<char> letters = lettersArg.Split(',', ';', ' ')
                    .Where(s => s.Trim().Length > 0).Select(s => char.ToUpperInvariant(s.Trim()[0])).Distinct().ToList();
                sb.AppendLine("Disk Çıkar tanı raporu · " + DateTime.Now.ToString("s"));
                sb.AppendLine("Sürücüler: " + string.Join(", ", letters.Select(c => c + ":").ToArray()));
                bool admin = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
                sb.AppendLine("Yönetici: " + (admin ? "evet" : "hayır"));
                foreach (ExtDisk d in DiskScanner.Scan().Where(d => d.Letters.Any(letters.Contains)))
                    sb.AppendLine("Disk: " + d.FriendlyName + " | çıkarılacak aygıt: " + d.EjectInstanceId);
                sb.AppendLine("Açık Dosya Gezgini pencereleri: " + ShellHelper.ExplorerFolderWindows().Count);
                sb.AppendLine();

                List<string> inaccessible;
                var sw = Stopwatch.StartNew();
                List<Holder> holders = HandleScanner.Scan(letters, out inaccessible);
                sb.AppendLine("Tarama süresi: " + sw.ElapsedMilliseconds + " ms");
                sb.AppendLine("Diski kullananlar: " + holders.Count);
                foreach (Holder h in holders)
                {
                    sb.AppendLine("  " + h.Name + " (PID " + h.Pid + ") · " + (h.IsSelf ? "kendisi" : h.IsSystem ? "sistem" : h.IsExplorer ? "gezgin" : "program") +
                                  (h.Services != null ? " · hizmetler: " + h.Services : ""));
                    foreach (string f in h.Files) sb.AppendLine("      " + f);
                }
                sb.AppendLine();
                sb.AppendLine("İçine bakılamayan süreçler: " + (inaccessible.Count == 0 ? "yok" : string.Join(", ", inaccessible.ToArray())));

                if (eject)
                {
                    sb.AppendLine();
                    ExtDisk disk = DiskScanner.Scan().FirstOrDefault(d => d.Letters.Any(letters.Contains));
                    if (disk == null) sb.AppendLine("Çıkarılabilir disk bulunamadı.");
                    else
                    {
                        DateTime start = DateTime.Now;
                        sw.Restart();
                        Action<string> logLine = line => sb.AppendLine("  [" + sw.ElapsedMilliseconds + " ms] " + line);
                        EjectResult r = force ? Ejector.ForceEject(disk, logLine) : Ejector.Eject(disk, logLine);
                        sb.AppendLine("Çıkarma sonucu: " + (r.Success ? "BAŞARILI" : "BAŞARISIZ · " + Ejector.VetoText(r.VetoType) + " · " + r.VetoName));
                        if (!r.Success)
                        {
                            Thread.Sleep(600);
                            List<string> inacc2;
                            List<Holder> after = HandleScanner.Scan(letters, out inacc2);
                            sb.AppendLine("Başarısız denemeden sonra diski kullananlar: " + after.Count);
                            foreach (Holder h in after)
                            {
                                sb.AppendLine("  " + h.Name + " (PID " + h.Pid + ")");
                                foreach (string f in h.Files) sb.AppendLine("      " + f);
                            }
                            List<int> veto = Ejector.VetoPidsSince(start);
                            sb.AppendLine("Olay günlüğünde engelleyen PID'ler: " + (veto.Count == 0 ? "yok" : string.Join(", ", veto.Select(p => p.ToString()).ToArray())));
                            foreach (string ev in Ejector.RecentPnpEvents(start)) sb.AppendLine("  olay: " + ev);
                        }
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine("HATA: " + ex); }
            try { File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(true)); } catch { }
        }
    }

    static class ShellHelper
    {
        // Closes File Explorer windows that show a folder on the given drives. Must run on an STA thread.
        public static int CloseExplorerWindows(List<char> letters)
        {
            int closed = 0;
            try
            {
                Type t = Type.GetTypeFromProgID("Shell.Application");
                dynamic shell = Activator.CreateInstance(t);
                dynamic windows = shell.Windows();
                int count = windows.Count;
                var toClose = new List<object>();
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        dynamic w = windows.Item(i);
                        if (w == null) continue;
                        string path = null;
                        try { path = (string)w.Document.Folder.Self.Path; } catch { }
                        if (path != null && path.Length >= 2 && path[1] == ':' && letters.Contains(char.ToUpperInvariant(path[0])))
                            toClose.Add(w);
                    }
                    catch { }
                }
                foreach (dynamic w in toClose)
                {
                    try { w.Quit(); closed++; } catch { }
                }
                foreach (object w in toClose) { try { Marshal.FinalReleaseComObject(w); } catch { } }
                try { Marshal.FinalReleaseComObject(windows); Marshal.FinalReleaseComObject(shell); } catch { }
            }
            catch (Exception ex) { Log.Write(ex); }
            ReleaseComLeftovers();
            return closed;
        }

        // An elevated process usually cannot see Explorer windows through Shell.Application,
        // so this fallback closes every File Explorer folder window instead (WM_CLOSE, like clicking X).
        public static List<IntPtr> ExplorerFolderWindows()
        {
            var explorerPids = new HashSet<int>();
            foreach (Process p in Process.GetProcessesByName("explorer")) { explorerPids.Add(p.Id); p.Dispose(); }
            var found = new List<IntPtr>();
            Native.EnumWindows((h, l) =>
            {
                var cls = new StringBuilder(64);
                Native.GetClassName(h, cls, cls.Capacity);
                string c = cls.ToString();
                if (c == "CabinetWClass" || c == "ExploreWClass")
                {
                    int pid;
                    Native.GetWindowThreadProcessId(h, out pid);
                    if (explorerPids.Contains(pid)) found.Add(h);
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static int CloseAllExplorerFolderWindows()
        {
            List<IntPtr> wins = ExplorerFolderWindows();
            foreach (IntPtr h in wins) Native.PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
            return wins.Count;
        }

        // Shell objects can keep folders on the disk open inside this process until they are collected.
        public static void ReleaseComLeftovers()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    // ------------------------------------------------------------------ Floating bar

    class FloatBar : Form
    {
        public static int PauseCount;

        List<ExtDisk> disks = new List<ExtDisk>();
        readonly List<Rectangle> rects = new List<Rectangle>();
        readonly HashSet<string> busy = new HashSet<string>();
        readonly HashSet<string> hidden;
        readonly Dictionary<string, EjectForm> forms = new Dictionary<string, EjectForm>();
        int hover = -1, menuIndex = -1;
        bool allowShow;
        readonly float sc = 1f;
        readonly System.Windows.Forms.Timer poll, debounce, topmostTimer;
        readonly ToolTip tip;
        readonly ContextMenuStrip menu;
        readonly ToolStripMenuItem miHide;

        static readonly Color cBg = Color.FromArgb(28, 33, 45);
        static readonly Color cHover = Color.FromArgb(50, 59, 80);
        static readonly Color cAccent = Color.FromArgb(94, 172, 255);
        static readonly Color cText = Color.FromArgb(240, 243, 248);
        static readonly Color cDivider = Color.FromArgb(62, 70, 92);
        static readonly Color cBusy = Color.FromArgb(255, 196, 86);

        public FloatBar()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = cBg;
            DoubleBuffered = true;
            Text = "Disk Çıkar";
            Font = new Font("Segoe UI Semibold", 10F);
            using (Graphics g = CreateGraphics()) sc = g.DpiX / 96F;
            hidden = HiddenStore.Load();

            tip = new ToolTip();
            tip.InitialDelay = 400;

            menu = new ContextMenuStrip();
            miHide = new ToolStripMenuItem("Bu diskin düğmesini gizle", null, delegate { HideCurrent(); });
            menu.Items.Add(miHide);
            menu.Items.Add(new ToolStripMenuItem("Gizlenen diskleri tekrar göster", null, delegate { hidden.Clear(); HiddenStore.Save(hidden); RefreshDisks(); }));
            menu.Items.Add(new ToolStripMenuItem("Düğmeyi ekranın üst ortasına geri al", null, delegate { ResetPosition(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Disk Çıkar'ı kapat (oturum açınca yeniden başlar)", null, delegate { Application.Exit(); }));

            poll = new System.Windows.Forms.Timer();
            poll.Interval = 400;
            poll.Tick += delegate { poll.Interval = 3000; RefreshDisks(); };
            poll.Start();

            debounce = new System.Windows.Forms.Timer();
            debounce.Interval = 900;
            debounce.Tick += delegate { debounce.Stop(); OfflineStore.RestoreAsync(); RefreshDisks(); };
            OfflineStore.RestoreAsync();

            // On the taskbar, clicking the taskbar raises it above us; put the bar back on top right away.
            topmostTimer = new System.Windows.Forms.Timer();
            topmostTimer.Interval = 250;
            topmostTimer.Tick += delegate
            {
                if (Visible && !dragging && !menu.Visible)
                    Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            };
            VisibleChanged += delegate { topmostTimer.Enabled = docked && Visible; };

            SystemEvents.DisplaySettingsChanged += delegate
            {
                try { if (IsHandleCreated) BeginInvoke(new Action(Relayout)); } catch { }
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x8; // TOOLWINDOW | TOPMOST
                return cp;
            }
        }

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
            try
            {
                int round = 2; // DWMWCP_ROUND
                Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
                int border = cDivider.R | (cDivider.G << 8) | (cDivider.B << 16);
                Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0219 && debounce != null) { debounce.Stop(); debounce.Start(); } // WM_DEVICECHANGE
            base.WndProc(ref m);
        }

        public void RequestRefresh()
        {
            debounce.Stop();
            debounce.Start();
        }

        public void SetBusy(string key, bool on)
        {
            if (on) busy.Add(key); else busy.Remove(key);
            Relayout();
        }

        void RefreshDisks()
        {
            if (Thread.VolatileRead(ref PauseCount) > 0) return;
            List<ExtDisk> found;
            try { found = DiskScanner.Scan(); }
            catch (Exception ex) { Log.Write(ex); return; }
            found = found.Where(d => !hidden.Contains(d.InstanceId)).ToList();

            string newSig = string.Join("||", found.Select(d => d.Signature).ToArray());
            string oldSig = string.Join("||", disks.Select(d => d.Signature).ToArray());
            disks = found;
            if (newSig != oldSig) { hover = -1; Relayout(); }

            if (disks.Count > 0)
            {
                if (!Visible) { allowShow = true; Show(); }
                Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // TOPMOST, NOSIZE|NOMOVE|NOACTIVATE
            }
            else if (Visible) Hide();
        }

        int S(float v) { return (int)Math.Round(v * sc); }

        string ItemText(ExtDisk d)
        {
            return busy.Contains(d.InstanceId) ? d.ShortName + "  ·  çıkarılıyor…" : d.ShortName + "  (" + d.LettersText + ")";
        }

        const TextFormatFlags TextFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        // ---- position: the bar is anchored by its top-center point, so it stays put when its width changes.
        // A null anchor means the default place (top center of the primary screen).

        Point? anchor = PositionStore.Load();
        bool docked; // sitting on the taskbar

        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        struct RECT { public int Left, Top, Right, Bottom; }

        // Primary and secondary taskbars that are currently shown.
        static List<Rectangle> Taskbars()
        {
            var list = new List<Rectangle>();
            foreach (string cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            {
                IntPtr h = IntPtr.Zero;
                while ((h = FindWindowEx(IntPtr.Zero, h, cls, null)) != IntPtr.Zero)
                {
                    RECT r;
                    if (IsWindowVisible(h) && GetWindowRect(h, out r) && r.Right > r.Left && r.Bottom > r.Top)
                        list.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                }
            }
            return list;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);

        int BarHeight(Rectangle? taskbar)
        {
            int h = S(38);
            if (taskbar.HasValue && taskbar.Value.Width > taskbar.Value.Height) h = Math.Min(h, taskbar.Value.Height - S(6));
            return Math.Max(S(26), h);
        }

        // Where the bar goes for a given top-center anchor and width. Snaps into a taskbar it overlaps.
        Rectangle Place(Point a, int width, out bool onTaskbar)
        {
            int h = S(38);
            var probe = new Rectangle(a.X - width / 2, a.Y, width, h);
            Point mid = new Point(a.X, a.Y + h / 2);
            foreach (Rectangle tb in Taskbars())
            {
                if (tb.Width <= tb.Height || !tb.Contains(mid)) continue; // horizontal taskbars only
                int bh = BarHeight(tb);
                int x = Math.Max(tb.Left + S(2), Math.Min(tb.Right - width - S(2), probe.Left));
                onTaskbar = true;
                return new Rectangle(x, tb.Top + (tb.Height - bh) / 2, width, bh);
            }
            onTaskbar = false;
            Rectangle sb = Screen.FromPoint(mid).Bounds;
            int px = Math.Max(sb.Left, Math.Min(sb.Right - width, probe.Left));
            int py = Math.Max(sb.Top, Math.Min(sb.Bottom - h, probe.Top));
            return new Rectangle(px, py, width, h);
        }

        void Relayout()
        {
            if (dragging) return;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Point a = anchor ?? new Point(wa.Left + wa.Width / 2, wa.Top + S(8));
            if (!SystemInformation.VirtualScreen.Contains(a)) a = new Point(wa.Left + wa.Width / 2, wa.Top + S(8));

            // Lay out the items once to learn the width, then again for the final height.
            int width = LayoutItems(S(38));
            bool onTb;
            Rectangle b = Place(a, width, out onTb);
            if (b.Height != S(38)) { width = LayoutItems(b.Height); b = Place(a, width, out onTb); }
            docked = onTb;
            if (topmostTimer != null) topmostTimer.Enabled = docked && Visible;
            Bounds = b;
            Invalidate();
        }

        int LayoutItems(int h)
        {
            rects.Clear();
            int pad = S(4), x = pad, inset = h >= S(34) ? S(4) : S(2);
            foreach (ExtDisk d in disks)
            {
                int tw = TextRenderer.MeasureText(ItemText(d), Font, Size.Empty, TextFlags).Width;
                int w = S(12) + S(14) + S(9) + tw + S(12);
                rects.Add(new Rectangle(x, inset, w, h - inset * 2));
                x += w + S(3);
            }
            return Math.Max(S(60), x - S(3) + pad);
        }

        // ---- dragging

        bool dragging, pressed;
        Point pressScreen, pressOrigin;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            pressed = true;
            pressScreen = Cursor.Position;
            pressOrigin = Location;
        }

        void DragTo(Point cursor)
        {
            Point loc = new Point(pressOrigin.X + cursor.X - pressScreen.X, pressOrigin.Y + cursor.Y - pressScreen.Y);
            int width = LayoutItems(S(38));
            Point a = new Point(loc.X + width / 2, loc.Y);
            bool onTb;
            Rectangle b = Place(a, width, out onTb); // snaps into the taskbar while dragging, so you see where it lands
            if (onTb) { width = LayoutItems(b.Height); b = Place(a, width, out onTb); }
            Bounds = b;
            Invalidate();
        }

        void EndDrag()
        {
            dragging = false;
            anchor = new Point(Left + Width / 2, Top);
            PositionStore.Save(anchor);
            Relayout();
        }

        void ResetPosition()
        {
            anchor = null;
            PositionStore.Save(null);
            Relayout();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(cBg);
            for (int i = 0; i < disks.Count && i < rects.Count; i++)
            {
                Rectangle r = rects[i];
                ExtDisk d = disks[i];
                bool b = busy.Contains(d.InstanceId);
                if (i == hover && !b)
                    using (var br = new SolidBrush(cHover))
                    using (GraphicsPath p = RoundRect(r, S(8)))
                        g.FillPath(br, p);
                if (i > 0)
                    using (var pen = new Pen(cDivider))
                        g.DrawLine(pen, r.Left - S(2), r.Top + S(6), r.Left - S(2), r.Bottom - S(6));
                DrawEject(g, new RectangleF(r.Left + S(12), r.Top + (r.Height - S(14)) / 2f, S(14), S(14)), b ? cBusy : cAccent);
                int tx = r.Left + S(12) + S(14) + S(9);
                TextRenderer.DrawText(g, ItemText(d), Font, new Rectangle(tx, r.Top, r.Right - tx, r.Height), cText, cBg, TextFlags);
            }
        }

        static void DrawEject(Graphics g, RectangleF r, Color c)
        {
            using (var br = new SolidBrush(c))
            {
                g.FillPolygon(br, new[] {
                    new PointF(r.Left + r.Width / 2f, r.Top),
                    new PointF(r.Right, r.Top + r.Height * 0.62f),
                    new PointF(r.Left, r.Top + r.Height * 0.62f) });
                g.FillRectangle(br, r.Left, r.Top + r.Height * 0.78f, r.Width, r.Height * 0.2f);
            }
        }

        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        int HitTest(Point pt)
        {
            for (int i = 0; i < rects.Count && i < disks.Count; i++) if (rects[i].Contains(pt)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (pressed && (e.Button & MouseButtons.Left) != 0)
            {
                Point c = Cursor.Position;
                if (!dragging && (Math.Abs(c.X - pressScreen.X) > S(5) || Math.Abs(c.Y - pressScreen.Y) > S(5)))
                {
                    dragging = true;
                    Cursor = Cursors.SizeAll;
                    tip.SetToolTip(this, null);
                    hover = -1;
                }
                if (dragging) { DragTo(c); return; }
            }
            int h = HitTest(e.Location);
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            if (h == hover) return;
            hover = h;
            Invalidate();
            if (h >= 0) tip.SetToolTip(this, disks[h].FriendlyName + "\nGüvenle çıkarmak için tıkla · taşımak için sürükle · seçenekler için sağ tıkla");
            else tip.SetToolTip(this, null);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = -1;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                pressed = false;
                if (dragging) { EndDrag(); Cursor = Cursors.Default; return; }
            }
            int h = HitTest(e.Location);
            if (h < 0) return;
            if (e.Button == MouseButtons.Left)
            {
                if (!busy.Contains(disks[h].InstanceId)) OpenEject(disks[h]);
            }
            else if (e.Button == MouseButtons.Right)
            {
                menuIndex = h;
                miHide.Text = "“" + disks[h].ShortName + "” düğmesini gizle";
                menu.Show(this, e.Location);
            }
        }

        void HideCurrent()
        {
            if (menuIndex < 0 || menuIndex >= disks.Count) return;
            hidden.Add(disks[menuIndex].InstanceId);
            HiddenStore.Save(hidden);
            RefreshDisks();
        }

        void OpenEject(ExtDisk d)
        {
            EjectForm f;
            if (forms.TryGetValue(d.InstanceId, out f) && !f.IsDisposed) { f.Activate(); return; }
            f = new EjectForm(d, this);
            forms[d.InstanceId] = f;
            string key = d.InstanceId;
            f.FormClosed += delegate { forms.Remove(key); };
            f.Show();
            f.Activate();
        }
    }

    // ------------------------------------------------------------------ Eject dialog

    class EjectForm : Form
    {
        readonly ExtDisk disk;
        readonly FloatBar bar;
        readonly Label lblTitle, lblStatus;
        readonly ListView list;
        readonly Button btnCloseApps, btnRescan, btnForce, btnEject, btnCancel;
        readonly Panel success;
        List<Holder> holders = new List<Holder>();
        int opId;
        bool working;
        System.Windows.Forms.Timer watchdog, autoClose;

        public EjectForm(ExtDisk d, FloatBar b)
        {
            disk = d;
            bar = b;
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9.75F);
            Text = "Disk Çıkar · " + disk.DisplayName;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            BackColor = Color.White;
            ClientSize = new Size(680, 430);

            lblTitle = new Label();
            lblTitle.AutoSize = true;
            lblTitle.Location = new Point(18, 16);
            lblTitle.Font = new Font("Segoe UI Semibold", 13F);
            lblTitle.Text = disk.DisplayName + " çıkarılıyor";

            lblStatus = new Label();
            lblStatus.Location = new Point(20, 52);
            lblStatus.Size = new Size(640, 46);
            lblStatus.ForeColor = Color.FromArgb(70, 70, 70);

            list = new ListView();
            list.Location = new Point(18, 102);
            list.Size = new Size(644, 256);
            list.View = View.Details;
            list.CheckBoxes = true;
            list.FullRowSelect = true;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.Columns.Add("Program", 150);
            list.Columns.Add("PID", 60);
            list.Columns.Add("Diskte kullandığı / durum", 410);
            list.ItemCheck += List_ItemCheck;

            btnCloseApps = MakeButton("Seçilenleri kapat", 18, 374, 150);
            btnRescan = MakeButton("Yeniden tara", 176, 374, 120);
            btnForce = MakeButton("Zorla çıkar", 316, 374, 120);
            btnForce.ForeColor = Color.FromArgb(170, 40, 30);
            btnForce.Visible = false; // offered only after a normal eject fails
            btnEject = MakeButton("Diski çıkar", 444, 374, 110);
            btnCancel = MakeButton("Vazgeç", 562, 374, 100);
            btnCloseApps.Click += delegate { CloseSelected(); };
            btnRescan.Click += delegate { StartScan(false); };
            btnForce.Click += delegate { ConfirmForce(); };
            btnEject.Click += delegate { StartEject(false); };
            btnCancel.Click += delegate { Close(); };
            CancelButton = btnCancel;

            success = BuildSuccessPanel();

            Controls.Add(success);
            Controls.Add(lblTitle);
            Controls.Add(lblStatus);
            Controls.Add(list);
            Controls.Add(btnCloseApps);
            Controls.Add(btnRescan);
            Controls.Add(btnForce);
            Controls.Add(btnEject);
            Controls.Add(btnCancel);
            ResumeLayout(false);
            PerformLayout();
        }

        Button MakeButton(string text, int x, int y, int w)
        {
            var btn = new Button();
            btn.Text = text;
            btn.Location = new Point(x, y);
            btn.Size = new Size(w, 34);
            btn.UseVisualStyleBackColor = true;
            return btn;
        }

        Panel BuildSuccessPanel()
        {
            var p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Color.White;
            p.Visible = false;
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float k = g.DpiX / 96f;
                float size = 84 * k;
                var circle = new RectangleF((p.ClientSize.Width - size) / 2f, 40 * k, size, size);
                using (var br = new SolidBrush(Color.FromArgb(34, 160, 90))) g.FillEllipse(br, circle);
                using (var pen = new Pen(Color.White, 8 * k))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, new[] {
                        new PointF(circle.Left + size * 0.27f, circle.Top + size * 0.52f),
                        new PointF(circle.Left + size * 0.44f, circle.Top + size * 0.68f),
                        new PointF(circle.Left + size * 0.74f, circle.Top + size * 0.36f) });
                }
            };

            var big = new Label();
            big.Text = "Diski artık fiziksel olarak çıkarabilirsin.";
            big.Font = new Font("Segoe UI Semibold", 16F);
            big.ForeColor = Color.FromArgb(20, 110, 60);
            big.TextAlign = ContentAlignment.MiddleCenter;
            big.Location = new Point(0, 150);
            big.Size = new Size(680, 44);

            var small = new Label();
            small.Text = disk.DisplayName + " güvenle çıkarıldı. Önbellekteki tüm veriler diske yazıldı.";
            small.ForeColor = Color.FromArgb(80, 80, 80);
            small.TextAlign = ContentAlignment.MiddleCenter;
            small.Location = new Point(0, 198);
            small.Size = new Size(680, 26);

            var ok = MakeButton("Tamam", 290, 260, 100);
            ok.Click += delegate { Close(); };

            p.Controls.Add(big);
            p.Controls.Add(small);
            p.Controls.Add(ok);
            return p;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            StartScan(true);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            opId++; // ignore late results
            if (watchdog != null) watchdog.Stop();
            if (autoClose != null) autoClose.Stop();
            base.OnFormClosing(e);
        }

        void SetWorking(bool w, string msg)
        {
            working = w;
            btnCloseApps.Enabled = !w && holders.Any(h => h.CanAct);
            btnRescan.Enabled = !w;
            btnEject.Enabled = !w;
            btnForce.Enabled = !w;
            list.Enabled = !w;
            UseWaitCursor = w;
            if (msg != null) lblStatus.Text = msg;
        }

        void RunBg<T>(Func<T> work, Action<T, Exception> done)
        {
            int my = opId;
            var t = new Thread(() =>
            {
                T r = default(T);
                Exception ex = null;
                try { r = work(); }
                catch (Exception e2) { ex = e2; Log.Write(e2); }
                try
                {
                    if (!IsDisposed)
                        BeginInvoke(new Action(() => { if (my == opId && !IsDisposed) done(r, ex); }));
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        void StartWatchdog(int seconds, string message)
        {
            if (watchdog != null) watchdog.Stop();
            int my = opId;
            var dog = new System.Windows.Forms.Timer();
            watchdog = dog;
            dog.Interval = seconds * 1000;
            dog.Tick += delegate
            {
                dog.Stop();
                dog.Dispose();
                if (my == opId && working)
                {
                    opId++;
                    SetWorking(false, message);
                }
            };
            dog.Start();
        }

        void StartScan(bool autoEject)
        {
            opId++;
            SetWorking(true, "Diski kullanan programlar aranıyor…");
            List<char> letters = disk.Letters.ToList();
            StartWatchdog(25, "Tarama çok uzun sürdü. Yine de “Diski çıkar”ı deneyebilirsin.");
            RunBg(() => HandleScanner.Scan(letters), (res, err) =>
            {
                holders = res ?? new List<Holder>();
                FillList();
                SetWorking(false, null);
                if (err != null)
                {
                    lblStatus.Text = "Tarama yapılamadı (" + err.Message + "). Yine de “Diski çıkar”ı deneyebilirsin.";
                    return;
                }
                // Windows itself makes Explorer and system components let go during an eject,
                // so only ordinary programs (which may have unsaved work) stop the automatic eject.
                bool onlyAutoReleasing = holders.All(h => h.IsSystem || h.IsExplorer);
                if (onlyAutoReleasing)
                {
                    if (autoEject) { StartEject(false); return; }
                    lblStatus.Text = holders.Count == 0
                        ? "Diski kullanan program bulunamadı. “Diski çıkar”a basabilirsin."
                        : "Diski sadece Windows bileşenleri kullanıyor; bunlar çıkarma sırasında genelde kendiliğinden bırakır. “Diski çıkar”a basabilirsin.";
                }
                else
                {
                    lblStatus.Text = "Aşağıdaki programlar diski kullanıyor. Kaydetmen gereken bir şey varsa önce kaydet; sonra seçili olanları “Seçilenleri kapat” ile kapat.";
                }
            });
        }

        void FillList()
        {
            list.BeginUpdate();
            list.Items.Clear();
            foreach (Holder h in holders)
            {
                var it = new ListViewItem(h.Name + (h.Name.StartsWith("PID ") ? "" : ".exe"));
                it.SubItems.Add(h.Pid.ToString());
                it.SubItems.Add(h.Detail);
                it.Tag = h;
                it.Checked = h.CanAct;
                if (!h.CanAct) it.ForeColor = Color.Gray;
                it.ToolTipText = string.Join("\n", h.Files.Take(15).ToArray());
                list.Items.Add(it);
            }
            list.ShowItemToolTips = true;
            list.EndUpdate();
        }

        void List_ItemCheck(object sender, ItemCheckEventArgs e)
        {
            var h = list.Items[e.Index].Tag as Holder;
            if (h != null && !h.CanAct && e.NewValue == CheckState.Checked) e.NewValue = CheckState.Unchecked;
        }

        void CloseSelected()
        {
            var selected = list.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (Holder)i.Tag).Where(h => h.CanAct).ToList();
            if (selected.Count == 0) { lblStatus.Text = "Kapatılacak program seçilmedi."; return; }

            List<char> letters = disk.Letters.ToList();
            if (selected.Any(h => h.IsExplorer))
            {
                int closed = ShellHelper.CloseExplorerWindows(letters);
                if (closed == 0)
                {
                    int open = ShellHelper.ExplorerFolderWindows().Count;
                    if (open > 0 && MessageBox.Show(this,
                            "Hangi Dosya Gezgini penceresinin bu diskte olduğu buradan anlaşılamıyor.\n\n" +
                            "Açık olan " + open + " Dosya Gezgini penceresinin hepsi kapatılsın mı? (Masaüstü ve görev çubuğu etkilenmez.)",
                            "Disk Çıkar", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        ShellHelper.CloseAllExplorerFolderWindows();
                }
            }
            var others = selected.Where(h => !h.IsExplorer).ToList();

            opId++;
            SetWorking(true, "Programlar kapatılıyor…");
            StartWatchdog(40, "Kapatma işlemi uzun sürdü. “Yeniden tara” ile durumu kontrol et.");
            RunBg(() =>
            {
                var stuck = new List<Holder>();
                foreach (Holder h in others)
                {
                    if (h.ServiceToStop != null)
                    {
                        try
                        {
                            using (var sc = new ServiceController(h.ServiceToStop))
                            {
                                if (sc.Status != ServiceControllerStatus.Stopped)
                                {
                                    sc.Stop();
                                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                                }
                            }
                        }
                        catch (Exception ex) { Log.Write(ex); stuck.Add(h); }
                        continue;
                    }
                    try
                    {
                        using (Process p = Process.GetProcessById(h.Pid))
                        {
                            bool sent = p.CloseMainWindow();
                            if (!sent || !p.WaitForExit(6000)) stuck.Add(h);
                        }
                    }
                    catch (ArgumentException) { } // already exited
                    catch (Exception ex) { Log.Write(ex); stuck.Add(h); }
                }
                return stuck;
            }, (stuck, err) =>
            {
                SetWorking(false, null);
                var killable = (stuck ?? new List<Holder>()).Where(h => h.ServiceToStop == null).ToList();
                if (killable.Count > 0)
                {
                    string names = string.Join(", ", killable.Select(h => h.Name + ".exe").Distinct().ToArray());
                    DialogResult r = MessageBox.Show(this,
                        names + " kendiliğinden kapanmadı. Kaydedilmemiş değişiklikleri soruyor olabilir.\n\n" +
                        "Zorla kapatılsın mı? Kaydedilmemiş veriler kaybolur.\n\n" +
                        "“Hayır” dersen programa geçip kendin kaydedip kapatabilirsin.",
                        "Disk Çıkar", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (r == DialogResult.Yes)
                    {
                        foreach (Holder h in killable)
                        {
                            try { using (Process p = Process.GetProcessById(h.Pid)) { p.Kill(); p.WaitForExit(3000); } }
                            catch (Exception ex) { Log.Write(ex); }
                        }
                    }
                    else
                    {
                        StartScan(false);
                        return;
                    }
                }
                StartScan(true);
            });
        }

        void ConfirmForce()
        {
            string msg = holders.Any(h => !h.IsSelf && !h.IsExplorer)
                ? "Diski kullanan programlar hâlâ açık. Zorla çıkarırsan bu programların diskte açık tuttuğu dosyalar aniden kapanır; kaydedilmemiş değişiklikler kaybolabilir.\n\nÖnbellekteki veriler önce diske yazılır.\n\nYine de zorla çıkarılsın mı?"
                : "Windows diski kimin tuttuğunu söylemiyor. Zorla çıkarma önbellekteki verileri diske yazar, diskteki birimleri kapatır ve diski çevrimdışı yapıp çıkarır. Diski bir sonraki takışında Disk Çıkar onu otomatik olarak yeniden çevrimiçi yapar.\n\nZorla çıkarılsın mı?";
            if (MessageBox.Show(this, msg, "Zorla çıkar", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                StartEject(true);
        }

        void StartEject(bool force)
        {
            opId++;
            SetWorking(true, force
                ? "Zorla çıkarılıyor… Önbellek diske yazılıyor, birimler kapatılıyor, lütfen bekle."
                : "Disk çıkarılıyor… Önbellekteki veriler diske yazılıyor, lütfen bekle.");
            bar.SetBusy(disk.InstanceId, true);
            DateTime start = DateTime.Now;
            List<char> letters = disk.Letters.ToList();
            StartWatchdog(force ? 90 : 60, "Çıkarma işlemi yanıt vermedi. Biraz bekleyip tekrar dene.");
            string busyKey = disk.InstanceId;
            FloatBar owner = bar;
            ShellHelper.ReleaseComLeftovers();
            RunBg(() =>
            {
                EjectResult r;
                try { r = force ? Ejector.ForceEject(disk, null) : Ejector.Eject(disk); }
                finally
                {
                    // Clear the bar's "ejecting" state even if this dialog was closed meanwhile.
                    try { owner.BeginInvoke(new Action(() => owner.SetBusy(busyKey, false))); } catch { }
                }
                if (r.Success) return r;

                Thread.Sleep(600);
                var map = new Dictionary<int, Holder>();
                List<string> inaccessible;
                foreach (Holder h in HandleScanner.Scan(letters, out inaccessible)) map[h.Pid] = h;
                r.Inaccessible = inaccessible;
                foreach (int pid in Ejector.VetoPidsSince(start))
                    if (!map.ContainsKey(pid))
                    {
                        var h = new Holder();
                        h.Pid = pid;
                        h.Files.Add("Windows, diski çıkarmayı bu programın engellediğini bildirdi");
                        HandleScanner.Enrich(h);
                        if (!h.Gone) map[pid] = h;
                    }
                if (r.VetoType == 4 && !string.IsNullOrEmpty(r.VetoName))
                    foreach (HandleScanner.SvcInfo s in HandleScanner.ServiceByName(r.VetoName))
                        if (s.Pid > 0 && !map.ContainsKey(s.Pid))
                        {
                            var h = new Holder();
                            h.Pid = s.Pid;
                            h.Files.Add("Windows bu hizmetin çıkarmayı engellediğini bildirdi");
                            HandleScanner.Enrich(h);
                            if (!h.Gone) map[s.Pid] = h;
                        }
                r.Holders = map.Values.OrderBy(h => h.IsSystem).ThenBy(h => h.Name).ToList();
                return r;
            }, (r, err) =>
            {
                if (err == null && r != null && r.Success) { ShowSuccess(); return; }

                holders = r == null ? new List<Holder>() : r.Holders;
                FillList();
                btnForce.Visible = true;
                SetWorking(false, null);
                string why = r == null ? (err != null ? err.Message : "bilinmeyen hata") : Ejector.VetoText(r.VetoType);
                if (r != null && (r.VetoType == 3 || r.VetoType == 4) && !string.IsNullOrEmpty(r.VetoName)) why += " (" + r.VetoName + ")";
                string hidden = "";
                if (r != null && r.Inaccessible != null && r.Inaccessible.Count > 0)
                    hidden = " İçine bakılamayan korumalı süreçler: " + string.Join(", ", r.Inaccessible.Take(6).ToArray()) + (r.Inaccessible.Count > 6 ? "…" : "") + ".";
                lblStatus.Text = holders.Any(h => !h.IsSelf)
                    ? "Windows diski çıkaramadı: " + why + ". Aşağıdaki programları kapatıp tekrar dene." + hidden
                    : "Windows diski çıkaramadı: " + why + ". Diski kullanan bir program bulunamadı; bir Windows bileşeni tutuyor olabilir. “Zorla çıkar”ı deneyebilirsin." + hidden;
                bar.RequestRefresh();
            });
        }

        void ShowSuccess()
        {
            if (watchdog != null) watchdog.Stop();
            UseWaitCursor = false;
            Text = "Disk Çıkar · tamamlandı";
            success.Visible = true;
            success.BringToFront();
            try { SystemSounds.Asterisk.Play(); } catch { }
            bar.RequestRefresh();
            autoClose = new System.Windows.Forms.Timer();
            autoClose.Interval = 15000;
            autoClose.Tick += delegate { autoClose.Stop(); Close(); };
            autoClose.Start();
        }
    }
}
