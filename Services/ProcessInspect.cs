using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace DynamicIsland.Services;

public enum InspectVerdict { System, Normal, Unsigned, Suspicious, Unknown }

public sealed class InspectResult
{
    public InspectVerdict Verdict { get; init; }
    public string VerdictText { get; init; } = "";
    public string Description { get; init; } = "";
    public string SignerText { get; init; } = "";
    public string Path { get; init; } = "";
    public string Why { get; init; } = "";
    public string Sha256 { get; init; } = "";
}

/// <summary>
/// Local heuristic check of a process executable: digital signature (WinVerifyTrust), publisher,
/// location and a few red flags. Not an antivirus — the card says so.
/// </summary>
internal static class ProcessInspect
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

    private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>0 = signature valid and trusted.</summary>
    private static int VerifySignature(string path)
    {
        IntPtr pPath = IntPtr.Zero, pFile = IntPtr.Zero;
        var data = new WINTRUST_DATA();
        try
        {
            pPath = Marshal.StringToCoTaskMemUni(path);
            var file = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = pPath,
            };
            pFile = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            Marshal.StructureToPtr(file, pFile, false);
            data.cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>();
            data.dwUIChoice = 2;          // WTD_UI_NONE
            data.fdwRevocationChecks = 0; // WTD_REVOKE_NONE
            data.dwUnionChoice = 1;       // WTD_CHOICE_FILE
            data.pFile = pFile;
            data.dwStateAction = 1;       // WTD_STATEACTION_VERIFY
            data.dwProvFlags = 0x00000010 | 0x00001000; // WTD_CACHE_ONLY_URL_RETRIEVAL | WTD_DISABLE_MD2_MD4 (never touch the network)
            var action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
            int hr = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            data.dwStateAction = 2;       // WTD_STATEACTION_CLOSE
            WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            return hr;
        }
        catch { return -1; }
        finally
        {
            if (pFile != IntPtr.Zero) Marshal.FreeCoTaskMem(pFile);
            if (pPath != IntPtr.Zero) Marshal.FreeCoTaskMem(pPath);
        }
    }

    private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost", "csrss", "lsass", "winlogon", "explorer", "services", "dwm", "conhost", "taskhostw",
        "smss", "wininit", "lsaiso", "spoolsv", "sihost", "ctfmon", "runtimebroker",
    };

    private static readonly string[] MinerPatterns =
    {
        "xmrig", "minerd", "cgminer", "bfgminer", "ethminer", "t-rex", "nbminer", "lolminer",
        "gminer", "phoenixminer", "nanominer", "cpuminer", "claymore",
    };

    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nvcontainer"] = "NVIDIA Background Service: serves the graphics card driver, control panel, and video recording. The window is not displayed.",
        ["nvdisplay.container"] = "NVIDIA graphics card driver service.",
        ["nvsphelper64"] = "NVIDIA App / GeForce Experience Helper.",
        ["crossdeviceservice"] = "Windows \"Device Connection\" service: connects the computer to a phone and other Microsoft devices.",
        ["crossdeviceresume"] = "Windows component for continuity between devices.",
        ["widgetboard"] = "Windows Widgets (weather, news). Runs in the background, even when the widgets panel is closed.",
        ["widgets"] = "Windows Widgets (weather, news).",
        ["msedgewebview2"] = "Built-in Edge WebView2 browser engine. Many programs (widgets, Discord, installers) use it to display web content. It is not a standalone program by itself.",
        ["phoneexperiencehost"] = "\"Phone Link\" app: calls, messages, and notifications from your phone on your computer.",
        ["svchost"] = "Windows Services container process. Usually, many copies are running — this is normal.",
        ["dwm"] = "Desktop Window Manager: draws Windows, transparency, and animations.",
        ["explorer"] = "Windows Explorer: desktop, taskbar, and folder windows.",
        ["audiodg"] = "Windows Audio: processes sound for all programs.",
        ["ctfmon"] = "Windows language bar and text input.",
        ["runtimebroker"] = "Runtime Broker: monitors which permissions are used by apps from the Microsoft Store.",
        ["searchhost"] = "Windows Search.",
        ["startmenuexperiencehost"] = "Windows Start Menu.",
        ["shellexperiencehost"] = "Windows Shell: notification center and quick settings.",
        ["textinputhost"] = "Windows On-Screen Keyboard, emoji, and voice input.",
        ["applicationframehost"] = "Window frame for Microsoft Store apps.",
        ["sihost"] = "Shell Infrastructure Host: part of the Windows shell.",
        ["taskhostw"] = "Windows Task Scheduler: runs system background tasks.",
        ["csrss"] = "Windows Client/Server Runtime Subsystem. A critical system process.",
        ["winlogon"] = "Windows Logon Process. A critical system process.",
        ["lsass"] = "Local Security Authority Subsystem Service (passwords, logon). A critical system process.",
        ["services"] = "Windows Services Manager.",
        ["system"] = "Windows Kernel and system drivers.",
        ["registry"] = "Windows Registry in memory.",
        ["memory compression"] = "Windows Memory Compression: saves RAM.",
        ["smartscreen"] = "Microsoft Defender SmartScreen: checks downloaded files and programs.",
        ["securityhealthsystray"] = "Windows Security icon in the tray.",
        ["msmpeng"] = "Microsoft Defender Antivirus.",
        ["chrome"] = "Google Chrome browser. Each tab and extension is a separate process, hence there are many of them.",
        ["msedge"] = "Microsoft Edge browser.",
        ["firefox"] = "Firefox browser.",
        ["telegram"] = "Telegram messenger.",
        ["discord"] = "Discord: voice and text chat.",
        ["steam"] = "Steam: game store and library.",
        ["steamwebhelper"] = "Built-in Steam browser (store and library interface).",
        ["code"] = "Visual Studio Code code editor.",
        ["javaw"] = "Java program (often Minecraft).",
        ["robloxplayerbeta"] = "Roblox game.",
        ["aces"] = "War Thunder game.",
        ["gta5"] = "GTA V game.",
        ["bambu-studio"] = "Bambu Studio: slicer for Bambu Lab 3D printer.",
        ["capsule"] = "This is Capsule itself.",
        ["dynamicisland"] = "This is Capsule itself.",
        ["taskmgr"] = "Windows Task Manager.",
        ["notepad"] = "Windows Notepad.",
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Signer, bool Signed, bool Valid, string Sha)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static InspectResult Inspect(string rawName, string path, double cpu, bool isProtected)
    {
        string stem = RustTaskMon.Stem(rawName).ToLowerInvariant();
        string desc = Descriptions.TryGetValue(stem, out var d) ? global::DynamicIsland.Core.Loc.FromEnglish(d) : "";
        if (desc.Length == 0)
        {
            string friendly = RustTaskMon.FriendlyName(rawName, path);
            desc = global::DynamicIsland.Core.Loc.F("S_Program_af92da8d86", friendly);
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    var vi = FileVersionInfo.GetVersionInfo(path);
                    if (!string.IsNullOrWhiteSpace(vi.CompanyName)) desc += global::DynamicIsland.Core.Loc.F("S_Manufacturer_82f6d1e3c8", vi.CompanyName.Trim());
                }
            }
            catch { }
        }

        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            bool sys = isProtected || SystemNames.Contains(stem) || stem is "system" or "registry" or "memory compression" or "idle" or "system idle process";
            return new InspectResult
            {
                Verdict = sys ? InspectVerdict.System : InspectVerdict.Unknown,
                VerdictText = sys ? global::DynamicIsland.Core.Loc.T("S_WindowsSystem_89c9607a52") : global::DynamicIsland.Core.Loc.T("S_CouldNotVerify_5751bdc8eb"),
                Description = desc,
                SignerText = sys ? global::DynamicIsland.Core.Loc.T("S_SignatureMicrosoftWindowsSystem_011baed9da") : global::DynamicIsland.Core.Loc.T("S_SignatureUnknown_8026ac5825"),
                Path = string.IsNullOrEmpty(path) ? global::DynamicIsland.Core.Loc.T("S_PathUnavailableSystemOr_3b1bda34c7") : path,
                Why = sys
                    ? global::DynamicIsland.Core.Loc.T("S_AWindowsSystemProcess_11840e3bf3")
                    : global::DynamicIsland.Core.Loc.T("S_FailedToGetProcess_9818db3b56"),
            };
        }

        var info = Cache.GetOrAdd(path, p =>
        {
            string signer = "";
            bool signed = false, valid = false;
            try
            {
#pragma warning disable SYSLIB0057
                using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(p));
#pragma warning restore SYSLIB0057
                signed = true;
                signer = cert.GetNameInfo(X509NameType.SimpleName, false) ?? "";
            }
            catch { }
            if (signed) valid = VerifySignature(p) == 0;
            string sha = "";
            try
            {
                using var fs = File.Open(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                sha = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            }
            catch { }
            return (signer, signed, valid, sha);
        });

        string lower = path.ToLowerInvariant();
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\').ToLowerInvariant() + "\\";
        bool inWindows = lower.StartsWith(winDir, StringComparison.Ordinal);
        bool microsoft = info.Signed && info.Signer.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
        bool trustedSig = info.Signed && info.Valid;

        string temp = Path.GetTempPath().ToLowerInvariant();
        bool inTemp = lower.StartsWith(temp, StringComparison.Ordinal) || lower.Contains("\\appdata\\local\\temp\\");
        bool inRoaming = lower.Contains("\\appdata\\roaming\\");
        bool unusual = inTemp || inRoaming || lower.Contains("\\downloads\\") || lower.Contains("\\users\\public\\")
            || lower.StartsWith((Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData).TrimEnd('\\').ToLowerInvariant() + "\\"), StringComparison.Ordinal);
        bool programFiles = lower.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).ToLowerInvariant(), StringComparison.Ordinal)
            || lower.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86).ToLowerInvariant(), StringComparison.Ordinal);

        InspectVerdict verdict;
        string verdictText, why;

        string fileStem = Path.GetFileNameWithoutExtension(lower);
        string? miner = MinerPatterns.FirstOrDefault(m => fileStem.Contains(m) || stem.Contains(m));
        bool masquerade = (SystemNames.Contains(stem) || SystemNames.Contains(fileStem)) && !inWindows;

        if (miner is not null)
        {
            verdict = InspectVerdict.Suspicious;
            verdictText = global::DynamicIsland.Core.Loc.T("S_SuspiciousMinerVirusRisk_792eefb7ae");
            why = global::DynamicIsland.Core.Loc.F("S_TheFilenameResemblesA_a5ae2f7cdf", miner);
        }
        else if (masquerade)
        {
            verdict = InspectVerdict.Suspicious;
            verdictText = global::DynamicIsland.Core.Loc.T("S_SuspiciousMinerVirusRisk_792eefb7ae");
            why = global::DynamicIsland.Core.Loc.F("S_TheFileIsNamed_a87a8dc4c4", stem);
        }
        else if (!trustedSig && (inTemp || inRoaming) && cpu >= 35)
        {
            verdict = InspectVerdict.Suspicious;
            verdictText = global::DynamicIsland.Core.Loc.T("S_SuspiciousMinerVirusRisk_792eefb7ae");
            why = global::DynamicIsland.Core.Loc.F("S_AnUnsignedProgramIs_93b1042c23", (inTemp ? global::DynamicIsland.Core.Loc.T("S_Nested_36bf3bc4e4") : "AppData\\Roaming"), cpu);
        }
        else if (microsoft && info.Valid && (inWindows || programFiles))
        {
            verdict = InspectVerdict.System;
            verdictText = global::DynamicIsland.Core.Loc.T("S_WindowsSystem_89c9607a52");
            why = inWindows
                ? global::DynamicIsland.Core.Loc.T("S_SignedByMicrosoftAnd_1b6eb49e08")
                : global::DynamicIsland.Core.Loc.T("S_SignedByMicrosoftAnd_2679e2a7f7");
        }
        else if (!trustedSig || unusual)
        {
            verdict = InspectVerdict.Unsigned;
            verdictText = global::DynamicIsland.Core.Loc.T("S_UnsignedUnusualPath_66b9d05df1");
            var reasons = new List<string>();
            if (!info.Signed) reasons.Add(global::DynamicIsland.Core.Loc.T("S_TheFileHasNo_a4b345516a"));
            else if (!info.Valid) reasons.Add(global::DynamicIsland.Core.Loc.T("S_ADigitalSignatureExists_a5b0d6b2f4"));
            if (inTemp) reasons.Add(global::DynamicIsland.Core.Loc.T("S_RunningFromTheTemporary_d4e294445a"));
            else if (lower.Contains("\\downloads\\")) reasons.Add(global::DynamicIsland.Core.Loc.T("S_RunningFromTheDownloads_caf1ad284f"));
            else if (lower.Contains("\\users\\public\\")) reasons.Add(global::DynamicIsland.Core.Loc.T("S_RunningFromThePublic_7a3ee75be5"));
            else if (inRoaming) reasons.Add(global::DynamicIsland.Core.Loc.T("S_RunningFromAppDataRoaming_bb3778c3b1"));
            else if (unusual) reasons.Add(global::DynamicIsland.Core.Loc.T("S_RunningFromTheProgramData_e2955b0850"));
            why = global::DynamicIsland.Core.Loc.T("S_Reason_3cf4a40a8c") + string.Join("; ", reasons) + global::DynamicIsland.Core.Loc.T("S_ThisDoesNotMean_3175cf9941");
        }
        else
        {
            verdict = InspectVerdict.Normal;
            verdictText = global::DynamicIsland.Core.Loc.T("S_LegitimateProgram_90102c8927");
            why = trustedSig
                ? global::DynamicIsland.Core.Loc.F("S_ValidDigitalPublisherSignature_4d45f18052", (info.Signer.Length > 0 ? " " + info.Signer : ""))
                : global::DynamicIsland.Core.Loc.T("S_LocatedInProgramFiles_103b5d836a");
        }

        string signerText = info.Signed
            ? global::DynamicIsland.Core.Loc.F("S_Signature_0acb246ce3", (info.Signer.Length > 0 ? info.Signer : global::DynamicIsland.Core.Loc.T("S_Nested_50644481c7")), (info.Valid ? global::DynamicIsland.Core.Loc.T("S_Nested_b445fd5e20") : global::DynamicIsland.Core.Loc.T("S_Nested_d66e8d74e2")))
            : global::DynamicIsland.Core.Loc.T("S_NoDigitalSignature_b60920aa0a");

        return new InspectResult
        {
            Verdict = verdict,
            VerdictText = verdictText,
            Description = desc,
            SignerText = signerText,
            Path = path,
            Why = why + global::DynamicIsland.Core.Loc.T("S_TheCheckIsLocal_2e1796c9b6"),
            Sha256 = info.Sha,
        };
    }

    public static string? Sha256Of(string path)
    {
        try
        {
            if (Cache.TryGetValue(path, out var c) && c.Sha.Length > 0) return c.Sha;
            using var fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }
        catch { return null; }
    }
}
