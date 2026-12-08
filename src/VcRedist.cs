// Khadem - installs the Microsoft Visual C++ runtime that PHP and MySQL need (downloaded from Microsoft,
// checked to be signed by Microsoft, installed with one Windows approval prompt).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace Khadem
{
    public static class Authenticode
    {
        [StructLayout(LayoutKind.Sequential)]
        struct FileInfo
        {
            public uint StructSize;
            public IntPtr FilePath;
            public IntPtr File;
            public IntPtr KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TrustData
        {
            public uint StructSize;
            public IntPtr PolicyCallbackData;
            public IntPtr SIPClientData;
            public uint UIChoice;          // 2 = WTD_UI_NONE
            public uint RevocationChecks;  // 0 = WTD_REVOKE_NONE
            public uint UnionChoice;       // 1 = WTD_CHOICE_FILE
            public IntPtr FileInfo;
            public uint StateAction;       // 0 = ignore
            public IntPtr StateData;
            public IntPtr URLReference;
            public uint ProvFlags;
            public uint UIContext;
            public IntPtr SignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
        static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref TrustData data);

        static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        /// null when the file has a valid Authenticode signature from Microsoft Corporation; otherwise the reason
        public static string CheckMicrosoft(string file)
        {
            IntPtr path = Marshal.StringToCoTaskMemUni(file);
            IntPtr fi = Marshal.AllocCoTaskMem(Marshal.SizeOf(typeof(FileInfo)));
            try
            {
                var f = new FileInfo { StructSize = (uint)Marshal.SizeOf(typeof(FileInfo)), FilePath = path };
                Marshal.StructureToPtr(f, fi, false);
                var d = new TrustData
                {
                    StructSize = (uint)Marshal.SizeOf(typeof(TrustData)),
                    UIChoice = 2, RevocationChecks = 0, UnionChoice = 1, FileInfo = fi,
                    StateAction = 0, ProvFlags = 0x10 // WTD_REVOCATION_CHECK_NONE
                };
                var g = GenericVerifyV2;
                int r = WinVerifyTrust(IntPtr.Zero, ref g, ref d);
                if (r != 0) return "التوقيع مش صالح (0x" + r.ToString("X8") + ")";
            }
            finally
            {
                Marshal.FreeCoTaskMem(fi);
                Marshal.FreeCoTaskMem(path);
            }
            try
            {
                var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
                if (cert.Subject.IndexOf("O=Microsoft Corporation", StringComparison.OrdinalIgnoreCase) < 0)
                    return "الموقّع مش Microsoft: " + cert.Subject;
            }
            catch (Exception ex) { return "مفيش توقيع: " + ex.Message; }
            return null;
        }
    }

    public static class VcRedist
    {
        /// the user said no once in this session: don't keep asking
        public static bool Declined;

        /// no Visual C++ 2015+ runtime (x64) at all
        public static bool Missing
        {
            get
            {
                string sys = Environment.SystemDirectory;
                return VcRuntime.Installed.Major == 0 || !File.Exists(Path.Combine(sys, "vcruntime140_1.dll")) || !File.Exists(Path.Combine(sys, "msvcp140.dll"));
            }
        }

        /// these packages won't run until the official runtime installer runs
        public static bool NeededFor(IEnumerable<PackageInfo> pkgs)
        {
            foreach (var p in pkgs)
            {
                if (p == null) continue;
                if (VcRuntime.Fixable(p)) return true;
                if ((p.Component == Comp.MySql || p.Component == Comp.Php) && Missing) return true;
            }
            return false;
        }

        /// Downloads the runtime from Microsoft, checks its signature and installs it (Windows asks for approval).
        /// Returns null when installed, otherwise an Arabic explanation.
        public static async Task<string> Install(OpProgress prog, CancellationToken ct)
        {
            string dir = Path.Combine(Paths.Downloads, "vcredist");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "vc_redist.x64.exe");
            prog.Status("تحميل Microsoft Visual C++ من موقع Microsoft...");
            Log.Info("تحميل Microsoft Visual C++ Redistributable (x64) من " + VcRuntime.DownloadUrl);
            var dp = new Progress<DownloadProgress>(d => { if (d.Total > 0) prog.Percent(d.Received * 100.0 / d.Total); });
            try { await Net.Download(VcRuntime.DownloadUrl, file, dp, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return "تعذر تحميل Visual C++: " + ex.Message; }
            prog.Percent(-1);
            string bad = Authenticode.CheckMicrosoft(file);
            if (bad != null)
            {
                try { File.Delete(file); } catch { }
                return "ملف Visual C++ اللي اتحمل مش موقّع من Microsoft، فاتلغى تثبيته (" + bad + ").";
            }
            Log.Info("✔ ملف Visual C++ موقّع من Microsoft — هيظهر طلب موافقة من الويندوز");
            prog.Status("تثبيت Microsoft Visual C++ — وافق على رسالة الويندوز...");
            int code = await Task.Run(() => RunInstaller(file));
            try { File.Delete(file); } catch { }
            VcRuntime.Reset();
            switch (code)
            {
                case 0:
                case 1638:   // a newer version is already there
                    Log.Info("✔ Microsoft Visual C++ متثبت (" + VcRuntime.Installed + ")");
                    return null;
                case 3010:
                    Log.Info("✔ Microsoft Visual C++ اتثبت (" + VcRuntime.Installed + ") — ويندوز ممكن يطلب إعادة تشغيل الجهاز بعدين");
                    return null;
                case 1223:
                case 1602:
                    Declined = true;
                    return "اتلغت موافقة الويندوز، فـ Visual C++ ما اتثبتش — PHP و MySQL مش هيشتغلوا من غيره.";
                case 1618:
                    return "في برنامج تاني بيتثبت على الجهاز دلوقتي — استنى لما يخلص وجرّب تاني.";
                default:
                    return "تثبيت Visual C++ ما نجحش (كود " + code + "). تقدر تثبته بنفسك من: " + VcRuntime.DownloadUrl;
            }
        }

        static int RunInstaller(string file)
        {
            var psi = new ProcessStartInfo(file, "/install /passive /norestart")
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(file)
            };
            try { using (var p = Process.Start(psi)) { p.WaitForExit(); return p.ExitCode; } }
            catch (Win32Exception ex) { return ex.NativeErrorCode == 1223 ? 1223 : -1; }
        }
    }
}
