#![allow(non_snake_case, non_camel_case_types, dead_code)]

use std::collections::{HashMap, HashSet};
use std::ffi::CString;
use std::fmt::Write as _;
use std::os::raw::{c_char, c_int, c_void};
use std::sync::{Mutex, OnceLock};
use std::time::Instant;

type HANDLE = *mut c_void;
type HWND = *mut c_void;
type BOOL = i32;
type DWORD = u32;
type UINT = u32;
type WPARAM = usize;
type LPARAM = isize;

const INVALID_HANDLE_VALUE: HANDLE = -1isize as HANDLE;
const TH32CS_SNAPPROCESS: DWORD = 0x0000_0002;
const PROCESS_QUERY_LIMITED_INFORMATION: DWORD = 0x1000;
const PROCESS_TERMINATE: DWORD = 0x0001;
const SYNCHRONIZE: DWORD = 0x0010_0000;
const WAIT_OBJECT_0: DWORD = 0x0000_0000;
const WM_CLOSE: UINT = 0x0010;

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct FILETIME {
    dwLowDateTime: DWORD,
    dwHighDateTime: DWORD,
}

impl FILETIME {
    #[inline]
    fn to_u64(self) -> u64 {
        ((self.dwHighDateTime as u64) << 32) | (self.dwLowDateTime as u64)
    }
}

#[repr(C)]
struct PROCESSENTRY32W {
    dwSize: DWORD,
    cntUsage: DWORD,
    th32ProcessID: DWORD,
    th32DefaultHeapID: usize,
    th32ModuleID: DWORD,
    cntThreads: DWORD,
    th32ParentProcessID: DWORD,
    pcPriClassBase: i32,
    dwFlags: DWORD,
    szExeFile: [u16; 260],
}

#[repr(C)]
#[derive(Default)]
struct PROCESS_MEMORY_COUNTERS {
    cb: DWORD,
    PageFaultCount: DWORD,
    PeakWorkingSetSize: usize,
    WorkingSetSize: usize,
    QuotaPeakPagedPoolUsage: usize,
    QuotaPagedPoolUsage: usize,
    QuotaPeakNonPagedPoolUsage: usize,
    QuotaNonPagedPoolUsage: usize,
    PagefileUsage: usize,
    PeakPagefileUsage: usize,
}

#[repr(C)]
#[derive(Default)]
struct IO_COUNTERS {
    ReadOperationCount: u64,
    WriteOperationCount: u64,
    OtherOperationCount: u64,
    ReadTransferCount: u64,
    WriteTransferCount: u64,
    OtherTransferCount: u64,
}

#[repr(C)]
#[derive(Default)]
struct MEMORYSTATUSEX {
    dwLength: DWORD,
    dwMemoryLoad: DWORD,
    ullTotalPhys: u64,
    ullAvailPhys: u64,
    ullTotalPageFile: u64,
    ullAvailPageFile: u64,
    ullTotalVirtual: u64,
    ullAvailVirtual: u64,
    ullAvailExtendedVirtual: u64,
}

#[repr(C)]
#[derive(Default)]
struct SYSTEM_INFO {
    wProcessorArchitecture: u16,
    wReserved: u16,
    dwPageSize: DWORD,
    lpMinimumApplicationAddress: *mut c_void,
    lpMaximumApplicationAddress: *mut c_void,
    dwActiveProcessorMask: usize,
    dwNumberOfProcessors: DWORD,
    dwProcessorType: DWORD,
    dwAllocationGranularity: DWORD,
    wProcessorLevel: u16,
    wProcessorRevision: u16,
}

#[link(name = "kernel32")]
extern "system" {
    fn CreateToolhelp32Snapshot(dwFlags: DWORD, th32ProcessID: DWORD) -> HANDLE;
    fn Process32FirstW(hSnapshot: HANDLE, lppe: *mut PROCESSENTRY32W) -> BOOL;
    fn Process32NextW(hSnapshot: HANDLE, lppe: *mut PROCESSENTRY32W) -> BOOL;
    fn OpenProcess(dwDesiredAccess: DWORD, bInheritHandle: BOOL, dwProcessId: DWORD) -> HANDLE;
    fn CloseHandle(hObject: HANDLE) -> BOOL;
    fn TerminateProcess(hProcess: HANDLE, uExitCode: UINT) -> BOOL;
    fn WaitForSingleObject(hHandle: HANDLE, dwMilliseconds: DWORD) -> DWORD;
    fn GetProcessTimes(
        hProcess: HANDLE,
        lpCreationTime: *mut FILETIME,
        lpExitTime: *mut FILETIME,
        lpKernelTime: *mut FILETIME,
        lpUserTime: *mut FILETIME,
    ) -> BOOL;
    fn GetProcessIoCounters(hProcess: HANDLE, lpIoCounters: *mut IO_COUNTERS) -> BOOL;
    fn GetSystemTimes(
        lpIdleTime: *mut FILETIME,
        lpKernelTime: *mut FILETIME,
        lpUserTime: *mut FILETIME,
    ) -> BOOL;
    fn GetSystemTimeAsFileTime(lpSystemTimeAsFileTime: *mut FILETIME);
    fn GlobalMemoryStatusEx(lpBuffer: *mut MEMORYSTATUSEX) -> BOOL;
    fn GetSystemInfo(lpSystemInfo: *mut SYSTEM_INFO);
    fn GetTickCount64() -> u64;
    fn GetCurrentProcessId() -> DWORD;
    fn QueryFullProcessImageNameW(
        hProcess: HANDLE,
        dwFlags: DWORD,
        lpExeName: *mut u16,
        lpdwSize: *mut DWORD,
    ) -> BOOL;
    fn K32GetProcessMemoryInfo(
        hProcess: HANDLE,
        ppsmemCounters: *mut PROCESS_MEMORY_COUNTERS,
        cb: DWORD,
    ) -> BOOL;
}

#[link(name = "user32")]
extern "system" {
    fn EnumWindows(
        lpEnumFunc: extern "system" fn(HWND, LPARAM) -> BOOL,
        lParam: LPARAM,
    ) -> BOOL;
    fn IsWindowVisible(hWnd: HWND) -> BOOL;
    fn GetWindowTextLengthW(hWnd: HWND) -> c_int;
    fn GetWindowThreadProcessId(hWnd: HWND, lpdwProcessId: *mut DWORD) -> DWORD;
    fn PostMessageW(hWnd: HWND, Msg: UINT, wParam: WPARAM, lParam: LPARAM) -> BOOL;
    fn GetWindow(hWnd: HWND, uCmd: UINT) -> HWND;
    fn GetWindowLongW(hWnd: HWND, nIndex: c_int) -> i32;
    fn EnumChildWindows(
        hWndParent: HWND,
        lpEnumFunc: extern "system" fn(HWND, LPARAM) -> BOOL,
        lParam: LPARAM,
    ) -> BOOL;
}

#[link(name = "dwmapi")]
extern "system" {
    fn DwmGetWindowAttribute(
        hwnd: HWND,
        dwAttribute: DWORD,
        pvAttribute: *mut c_void,
        cbAttribute: DWORD,
    ) -> i32;
}

const GW_OWNER: UINT = 4;
const GWL_EXSTYLE: c_int = -20;
const WS_EX_TOOLWINDOW: i32 = 0x0000_0080;
const DWMWA_CLOAKED: DWORD = 14;

#[derive(Clone, Copy)]
struct PrevProc {
    creation_ft: u64,
    cpu_ticks: u64,
    io_bytes: u64,
}

#[derive(Default)]
struct MonitorState {
    last_time_ft: u64,
    last_sys_idle: u64,
    last_sys_kernel: u64,
    last_sys_user: u64,
    last_sys_cpu: f64,
    num_cpus: u32,
    procs: HashMap<u32, PrevProc>,
}

static STATE: OnceLock<Mutex<MonitorState>> = OnceLock::new();

fn state() -> &'static Mutex<MonitorState> {
    STATE.get_or_init(|| {
        let mut si = SYSTEM_INFO::default();
        unsafe { GetSystemInfo(&mut si) };
        let cpus = if si.dwNumberOfProcessors > 0 {
            si.dwNumberOfProcessors
        } else {
            1
        };
        Mutex::new(MonitorState {
            num_cpus: cpus,
            ..Default::default()
        })
    })
}

fn is_protected_name(name: &str, pid: u32, self_pid: u32) -> bool {
    if pid <= 4 || pid == self_pid {
        return true;
    }
    let lower = name.to_ascii_lowercase();
    let stem = lower.strip_suffix(".exe").unwrap_or(&lower);
    matches!(
        stem,
        "system"
            | "idle"
            | "system idle process"
            | "registry"
            | "memory compression"
            | "smss"
            | "csrss"
            | "wininit"
            | "services"
            | "lsass"
            | "lsaiso"
            | "svchost"
            | "winlogon"
            | "dwm"
            | "explorer"
            | "fontdrvhost"
            | "sihost"
            | "ctfmon"
            | "taskhostw"
            | "runtimebroker"
            | "audiodg"
            | "spoolsv"
            | "msmpeng"
            | "nissrv"
            | "securityhealthservice"
            | "securityhealthsystray"
            | "searchindexer"
            | "startmenuexperiencehost"
            | "shellexperiencehost"
            | "textinputhost"
            | "conhost"
            | "wudfhost"
            | "dllhost"
            | "dashost"
            | "dynamicisland"
            | "capsule"
            | "ntoskrnl"
    )
}

/// Same rule Windows Task Manager uses for its "Apps" list:
/// visible, has a non-empty title, not an owned popup, not a tool window, not cloaked by DWM.
fn is_taskmgr_app_window(hwnd: HWND) -> bool {
    unsafe {
        if IsWindowVisible(hwnd) == 0 {
            return false;
        }
        if GetWindowTextLengthW(hwnd) <= 0 {
            return false;
        }
        if !GetWindow(hwnd, GW_OWNER).is_null() {
            return false;
        }
        if (GetWindowLongW(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0 {
            return false;
        }
        let mut cloaked: DWORD = 0;
        let hr = DwmGetWindowAttribute(
            hwnd,
            DWMWA_CLOAKED,
            (&mut cloaked as *mut DWORD) as *mut c_void,
            std::mem::size_of::<DWORD>() as DWORD,
        );
        if hr >= 0 && cloaked != 0 {
            return false;
        }
        true
    }
}

struct FrameChild {
    frame_pid: DWORD,
    found: DWORD,
}

/// Store/UWP apps live inside an ApplicationFrameHost frame window; the real app owns a child window.
extern "system" fn frame_child_cb(hwnd: HWND, lparam: LPARAM) -> BOOL {
    unsafe {
        let fc = &mut *(lparam as *mut FrameChild);
        let mut pid: DWORD = 0;
        GetWindowThreadProcessId(hwnd, &mut pid);
        if pid != 0 && pid != fc.frame_pid && IsWindowVisible(hwnd) != 0 {
            fc.found = pid;
            return 0;
        }
    }
    1
}

extern "system" fn collect_window_pids_cb(hwnd: HWND, lparam: LPARAM) -> BOOL {
    if is_taskmgr_app_window(hwnd) {
        unsafe {
            let mut pid: DWORD = 0;
            GetWindowThreadProcessId(hwnd, &mut pid);
            if pid != 0 {
                let set = &mut *(lparam as *mut HashSet<u32>);
                set.insert(pid);
                let mut fc = FrameChild { frame_pid: pid, found: 0 };
                EnumChildWindows(hwnd, frame_child_cb, (&mut fc as *mut FrameChild) as LPARAM);
                if fc.found != 0 {
                    set.insert(fc.found);
                }
            }
        }
    }
    1
}

struct CloseTarget {
    pid: u32,
    sent: bool,
}

extern "system" fn close_pid_windows_cb(hwnd: HWND, lparam: LPARAM) -> BOOL {
    unsafe {
        let target = &mut *(lparam as *mut CloseTarget);
        let mut pid: DWORD = 0;
        GetWindowThreadProcessId(hwnd, &mut pid);
        if pid == target.pid && IsWindowVisible(hwnd) != 0 {
            if PostMessageW(hwnd, WM_CLOSE, 0, 0) != 0 {
                target.sent = true;
            }
        }
    }
    1
}

fn wide_cstr_to_string(buf: &[u16]) -> String {
    let len = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
    String::from_utf16_lossy(&buf[..len])
}

fn push_json_str(out: &mut String, s: &str) {
    out.push('"');
    for ch in s.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => {
                let _ = write!(out, "\\u{:04x}", c as u32);
            }
            c => out.push(c),
        }
    }
    out.push('"');
}

struct ProcRow {
    pid: u32,
    name: String,
    cpu: f64,
    ram_mb: f64,
    io_kbs: f64,
    uptime_sec: u64,
    has_window: bool,
    protected: bool,
    path: String,
}

fn build_snapshot_json() -> String {
    let started = Instant::now();
    let self_pid = unsafe { GetCurrentProcessId() };

    let mut now_ft = FILETIME::default();
    unsafe { GetSystemTimeAsFileTime(&mut now_ft) };
    let now_100ns = now_ft.to_u64();

    let mut sys_idle = FILETIME::default();
    let mut sys_kernel = FILETIME::default();
    let mut sys_user = FILETIME::default();
    let got_sys_times = unsafe { GetSystemTimes(&mut sys_idle, &mut sys_kernel, &mut sys_user) } != 0;

    let mut mem = MEMORYSTATUSEX {
        dwLength: std::mem::size_of::<MEMORYSTATUSEX>() as DWORD,
        ..Default::default()
    };
    unsafe { GlobalMemoryStatusEx(&mut mem) };
    let ram_total_mb = (mem.ullTotalPhys / (1024 * 1024)) as u64;
    let ram_used_mb = (mem.ullTotalPhys.saturating_sub(mem.ullAvailPhys) / (1024 * 1024)) as u64;
    let uptime_sec = unsafe { GetTickCount64() } / 1000;

    let mut win_pids: HashSet<u32> = HashSet::with_capacity(64);
    unsafe {
        EnumWindows(collect_window_pids_cb, (&mut win_pids as *mut HashSet<u32>) as LPARAM);
    }

    let mut guard = state().lock().unwrap_or_else(|e| e.into_inner());
    let num_cpus = guard.num_cpus.max(1) as f64;

    let sys_cpu = if got_sys_times {
        let idle = sys_idle.to_u64();
        let kernel = sys_kernel.to_u64();
        let user = sys_user.to_u64();
        let pct = if guard.last_sys_kernel > 0 || guard.last_sys_user > 0 {
            let d_idle = idle.saturating_sub(guard.last_sys_idle);
            let d_kernel = kernel.saturating_sub(guard.last_sys_kernel);
            let d_user = user.saturating_sub(guard.last_sys_user);
            let total = d_kernel.saturating_add(d_user);
            if total > 0 {
                let busy = total.saturating_sub(d_idle);
                ((busy as f64) * 100.0 / (total as f64)).clamp(0.0, 100.0)
            } else {
                guard.last_sys_cpu
            }
        } else {
            0.0
        };
        guard.last_sys_idle = idle;
        guard.last_sys_kernel = kernel;
        guard.last_sys_user = user;
        guard.last_sys_cpu = pct;
        pct
    } else {
        guard.last_sys_cpu
    };

    let elapsed_100ns = if guard.last_time_ft > 0 && now_100ns > guard.last_time_ft {
        now_100ns - guard.last_time_ft
    } else {
        0
    };
    let elapsed_sec = (elapsed_100ns as f64) / 10_000_000.0;

    let mut rows: Vec<ProcRow> = Vec::with_capacity(256);
    let mut next_prev: HashMap<u32, PrevProc> = HashMap::with_capacity(256);

    let snap = unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) };
    if snap != INVALID_HANDLE_VALUE && !snap.is_null() {
        let mut pe = PROCESSENTRY32W {
            dwSize: std::mem::size_of::<PROCESSENTRY32W>() as DWORD,
            cntUsage: 0,
            th32ProcessID: 0,
            th32DefaultHeapID: 0,
            th32ModuleID: 0,
            cntThreads: 0,
            th32ParentProcessID: 0,
            pcPriClassBase: 0,
            dwFlags: 0,
            szExeFile: [0u16; 260],
        };

        let mut ok = unsafe { Process32FirstW(snap, &mut pe) } != 0;
        while ok {
            let pid = pe.th32ProcessID;
            if pid != 0 {
                let raw_name = wide_cstr_to_string(&pe.szExeFile);
                let clean_name = raw_name
                    .strip_suffix(".exe")
                    .or_else(|| raw_name.strip_suffix(".EXE"))
                    .unwrap_or(&raw_name)
                    .to_string();

                let mut cpu = 0.0f64;
                let mut ram_mb = 0.0f64;
                let mut io_kbs = 0.0f64;
                let mut proc_uptime_sec = 0u64;

                let mut exe_path = String::new();
                let h = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid) };
                if !h.is_null() {
                    let mut buf = [0u16; 1024];
                    let mut len: DWORD = buf.len() as DWORD;
                    if unsafe { QueryFullProcessImageNameW(h, 0, buf.as_mut_ptr(), &mut len) } != 0 {
                        exe_path = String::from_utf16_lossy(&buf[..(len as usize).min(buf.len())]);
                    }
                    let mut c_ft = FILETIME::default();
                    let mut e_ft = FILETIME::default();
                    let mut k_ft = FILETIME::default();
                    let mut u_ft = FILETIME::default();
                    let got_times = unsafe {
                        GetProcessTimes(h, &mut c_ft, &mut e_ft, &mut k_ft, &mut u_ft)
                    } != 0;

                    let mut pmc = PROCESS_MEMORY_COUNTERS {
                        cb: std::mem::size_of::<PROCESS_MEMORY_COUNTERS>() as DWORD,
                        ..Default::default()
                    };
                    if unsafe { K32GetProcessMemoryInfo(h, &mut pmc, pmc.cb) } != 0 {
                        ram_mb = (pmc.WorkingSetSize as f64) / (1024.0 * 1024.0);
                    }

                    let mut io = IO_COUNTERS::default();
                    let got_io = unsafe { GetProcessIoCounters(h, &mut io) } != 0;
                    let io_total = if got_io {
                        io.ReadTransferCount.saturating_add(io.WriteTransferCount)
                    } else {
                        0
                    };

                    if got_times {
                        let creation = c_ft.to_u64();
                        let total_ticks = k_ft.to_u64().saturating_add(u_ft.to_u64());
                        if creation > 0 && now_100ns >= creation {
                            proc_uptime_sec = (now_100ns - creation) / 10_000_000;
                        }
                        if elapsed_100ns > 100_000 {
                            if let Some(prev) = guard.procs.get(&pid) {
                                if prev.creation_ft == creation {
                                    let d_ticks = total_ticks.saturating_sub(prev.cpu_ticks);
                                    cpu = ((d_ticks as f64) * 100.0
                                        / ((elapsed_100ns as f64) * num_cpus))
                                        .clamp(0.0, 100.0);
                                    if got_io && elapsed_sec > 0.05 {
                                        let d_io = io_total.saturating_sub(prev.io_bytes);
                                        io_kbs = (d_io as f64) / 1024.0 / elapsed_sec;
                                    }
                                }
                            }
                        }
                        next_prev.insert(
                            pid,
                            PrevProc {
                                creation_ft: creation,
                                cpu_ticks: total_ticks,
                                io_bytes: io_total,
                            },
                        );
                    }
                    unsafe { CloseHandle(h) };
                }

                let protected = is_protected_name(&raw_name, pid, self_pid);
                let has_window = win_pids.contains(&pid);

                rows.push(ProcRow {
                    pid,
                    name: clean_name,
                    cpu,
                    ram_mb,
                    io_kbs,
                    uptime_sec: proc_uptime_sec,
                    has_window,
                    protected,
                    path: exe_path,
                });
            }
            ok = unsafe { Process32NextW(snap, &mut pe) } != 0;
        }
        unsafe { CloseHandle(snap) };
    }

    guard.last_time_ft = now_100ns;
    guard.procs = next_prev;
    drop(guard);

    let snapshot_ms = started.elapsed().as_secs_f64() * 1000.0;

    let mut out = String::with_capacity(rows.len() * 96 + 160);
    let _ = write!(
        out,
        "{{\"v\":30401,\"cpu\":{:.1},\"ram_used_mb\":{},\"ram_total_mb\":{},\"uptime_sec\":{},\"snapshot_ms\":{:.2},\"count\":{},\"procs\":[",
        sys_cpu,
        ram_used_mb,
        ram_total_mb,
        uptime_sec,
        snapshot_ms,
        rows.len()
    );

    for (i, r) in rows.iter().enumerate() {
        if i > 0 {
            out.push(',');
        }
        let _ = write!(out, "{{\"pid\":{},\"name\":", r.pid);
        push_json_str(&mut out, &r.name);
        let _ = write!(
            out,
            ",\"cpu\":{:.1},\"ram_mb\":{:.1},\"io_kbs\":{:.1},\"uptime_sec\":{},\"has_window\":{},\"protected\":{},\"path\":",
            r.cpu,
            r.ram_mb,
            r.io_kbs,
            r.uptime_sec,
            if r.has_window { "true" } else { "false" },
            if r.protected { "true" } else { "false" }
        );
        push_json_str(&mut out, &r.path);
        out.push('}');
    }
    out.push_str("]}");
    out
}

fn find_process_name(target_pid: u32) -> Option<String> {
    let snap = unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) };
    if snap == INVALID_HANDLE_VALUE || snap.is_null() {
        return None;
    }
    let mut pe = PROCESSENTRY32W {
        dwSize: std::mem::size_of::<PROCESSENTRY32W>() as DWORD,
        cntUsage: 0,
        th32ProcessID: 0,
        th32DefaultHeapID: 0,
        th32ModuleID: 0,
        cntThreads: 0,
        th32ParentProcessID: 0,
        pcPriClassBase: 0,
        dwFlags: 0,
        szExeFile: [0u16; 260],
    };
    let mut found = None;
    let mut ok = unsafe { Process32FirstW(snap, &mut pe) } != 0;
    while ok {
        if pe.th32ProcessID == target_pid {
            found = Some(wide_cstr_to_string(&pe.szExeFile));
            break;
        }
        ok = unsafe { Process32NextW(snap, &mut pe) } != 0;
    }
    unsafe { CloseHandle(snap) };
    found
}

#[no_mangle]
pub extern "C" fn di_taskmon_version() -> u32 {
    30401
}

#[no_mangle]
pub extern "C" fn di_taskmon_snapshot_json() -> *mut c_char {
    let json = build_snapshot_json();
    match CString::new(json) {
        Ok(c) => c.into_raw(),
        Err(_) => std::ptr::null_mut(),
    }
}

#[no_mangle]
pub extern "C" fn di_taskmon_kill_pid(pid: u32) -> i32 {
    let self_pid = unsafe { GetCurrentProcessId() };
    if pid <= 4 || pid == self_pid {
        return -1;
    }
    let Some(name) = find_process_name(pid) else {
        return 0;
    };
    if is_protected_name(&name, pid, self_pid) {
        return -1;
    }

    let h = unsafe { OpenProcess(PROCESS_TERMINATE | SYNCHRONIZE, 0, pid) };
    if h.is_null() {
        return -2;
    }

    let mut target = CloseTarget { pid, sent: false };
    unsafe {
        EnumWindows(close_pid_windows_cb, (&mut target as *mut CloseTarget) as LPARAM);
    }
    if target.sent {
        if unsafe { WaitForSingleObject(h, 150) } == WAIT_OBJECT_0 {
            unsafe { CloseHandle(h) };
            return 0;
        }
    }

    let res = unsafe { TerminateProcess(h, 1) };
    if res != 0 {
        unsafe { WaitForSingleObject(h, 150) };
    }
    unsafe { CloseHandle(h) };
    if res != 0 { 0 } else { -3 }
}

#[no_mangle]
pub extern "C" fn di_taskmon_free_str(ptr: *mut c_char) {
    if !ptr.is_null() {
        unsafe {
            let _ = CString::from_raw(ptr);
        }
    }
}
