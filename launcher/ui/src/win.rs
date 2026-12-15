//! The small Win32 surface the launcher needs: one window instance, process checks,
//! "open with the default app", and the standard open/save file dialogs.
use std::ffi::{c_void, OsStr};
use std::os::windows::ffi::OsStrExt;
use std::path::{Path, PathBuf};

fn wide(s: &str) -> Vec<u16> {
    OsStr::new(s).encode_wide().chain(std::iter::once(0)).collect()
}

#[link(name = "kernel32")]
extern "system" {
    fn OpenProcess(access: u32, inherit: i32, pid: u32) -> *mut c_void;
    fn GetExitCodeProcess(h: *mut c_void, code: *mut u32) -> i32;
    fn CloseHandle(h: *mut c_void) -> i32;
    fn CreateMutexW(attrs: *mut c_void, initial: i32, name: *const u16) -> *mut c_void;
    fn GetLastError() -> u32;
}

#[link(name = "user32")]
extern "system" {
    fn FindWindowW(class: *const u16, title: *const u16) -> *mut c_void;
    fn ShowWindow(h: *mut c_void, cmd: i32) -> i32;
    fn SetForegroundWindow(h: *mut c_void) -> i32;
    fn GetActiveWindow() -> *mut c_void;
}

#[link(name = "shell32")]
extern "system" {
    fn ShellExecuteW(
        hwnd: *mut c_void,
        op: *const u16,
        file: *const u16,
        params: *const u16,
        dir: *const u16,
        show: i32,
    ) -> *mut c_void;
}

#[link(name = "comdlg32")]
extern "system" {
    fn GetOpenFileNameW(ofn: *mut OpenFileNameW) -> i32;
    fn GetSaveFileNameW(ofn: *mut OpenFileNameW) -> i32;
}

/// Named mutex handle that lives as long as the launcher process.
pub struct SingleInstance {
    handle: *mut c_void,
}

impl Drop for SingleInstance {
    fn drop(&mut self) {
        unsafe {
            if !self.handle.is_null() {
                CloseHandle(self.handle);
            }
        }
    }
}

/// Returns None when another process already holds `name`. Uses the same name as the C# UI.
pub fn acquire_single_instance(name: &str) -> Option<SingleInstance> {
    let w = wide(name);
    unsafe {
        let h = CreateMutexW(std::ptr::null_mut(), 0, w.as_ptr());
        if h.is_null() {
            return Some(SingleInstance { handle: h }); // couldn't create it; don't block startup
        }
        if GetLastError() == 183 {
            CloseHandle(h);
            return None;
        }
        Some(SingleInstance { handle: h })
    }
}

pub fn focus_window(title: &str) {
    let w = wide(title);
    unsafe {
        let h = FindWindowW(std::ptr::null(), w.as_ptr());
        if !h.is_null() {
            ShowWindow(h, 9); // SW_RESTORE
            SetForegroundWindow(h);
        }
    }
}

/// True while the process with this pid exists (a game launched by another helper).
pub fn process_alive(pid: u32) -> bool {
    if pid == 0 {
        return false;
    }
    unsafe {
        let h = OpenProcess(0x1000, 0, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if h.is_null() {
            return false;
        }
        let mut code = 0u32;
        let ok = GetExitCodeProcess(h, &mut code);
        CloseHandle(h);
        ok != 0 && code == 259 // STILL_ACTIVE
    }
}

/// Opens a file or folder with its default handler.
pub fn open_path(path: &Path) -> bool {
    let mut file: Vec<u16> = path.as_os_str().encode_wide().chain(std::iter::once(0)).collect();
    let op = wide("open");
    unsafe {
        let r = ShellExecuteW(
            std::ptr::null_mut(),
            op.as_ptr(),
            file.as_mut_ptr(),
            std::ptr::null(),
            std::ptr::null(),
            1,
        );
        (r as isize) > 32
    }
}

#[repr(C)]
struct OpenFileNameW {
    l_struct_size: u32,
    hwnd_owner: *mut c_void,
    h_instance: *mut c_void,
    lpstr_filter: *const u16,
    lpstr_custom_filter: *mut u16,
    n_max_cust_filter: u32,
    n_filter_index: u32,
    lpstr_file: *mut u16,
    n_max_file: u32,
    lpstr_file_title: *mut u16,
    n_max_file_title: u32,
    lpstr_initial_dir: *const u16,
    lpstr_title: *const u16,
    flags: u32,
    n_file_offset: u16,
    n_file_extension: u16,
    lpstr_def_ext: *const u16,
    l_cust_data: usize,
    lpfn_hook: *const c_void,
    lp_template_name: *const u16,
    pv_reserved: *mut c_void,
    dw_reserved: u32,
    flags_ex: u32,
}

const OFN_OVERWRITEPROMPT: u32 = 0x0000_0002;
const OFN_NOCHANGEDIR: u32 = 0x0000_0008;
const OFN_PATHMUSTEXIST: u32 = 0x0000_0800;
const OFN_FILEMUSTEXIST: u32 = 0x0000_1000;
const OFN_EXPLORER: u32 = 0x0008_0000;

/// "Label|pattern;pattern|Label|pattern" -> the double-NUL-separated filter string.
fn filter_wide(filter: &str) -> Vec<u16> {
    let mut out = Vec::new();
    for part in filter.split('|') {
        out.extend(part.encode_utf16());
        out.push(0);
    }
    out.push(0);
    out
}

fn pick(
    title: &str,
    filter: &str,
    default_name: Option<&str>,
    default_ext: Option<&str>,
    save: bool,
) -> Option<PathBuf> {
    let filter_w = filter_wide(filter);
    let title_w = wide(title);
    let ext_w: Option<Vec<u16>> = default_ext.map(wide);
    let mut file = vec![0u16; 32768];
    if let Some(name) = default_name {
        for (i, ch) in name.encode_utf16().enumerate().take(file.len() - 1) {
            file[i] = ch;
        }
    }
    let mut ofn: OpenFileNameW = unsafe { std::mem::zeroed() };
    ofn.l_struct_size = std::mem::size_of::<OpenFileNameW>() as u32;
    ofn.hwnd_owner = unsafe { GetActiveWindow() };
    ofn.lpstr_filter = filter_w.as_ptr();
    ofn.n_filter_index = 1;
    ofn.lpstr_file = file.as_mut_ptr();
    ofn.n_max_file = file.len() as u32;
    ofn.lpstr_title = title_w.as_ptr();
    ofn.lpstr_def_ext = ext_w.as_ref().map_or(std::ptr::null(), |e| e.as_ptr());
    ofn.flags = OFN_EXPLORER | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR
        | if save { OFN_OVERWRITEPROMPT } else { OFN_FILEMUSTEXIST };
    let ok = unsafe {
        if save {
            GetSaveFileNameW(&mut ofn)
        } else {
            GetOpenFileNameW(&mut ofn)
        }
    };
    if ok == 0 {
        return None;
    }
    let len = file.iter().position(|&c| c == 0).unwrap_or(0);
    if len == 0 {
        return None;
    }
    Some(PathBuf::from(String::from_utf16_lossy(&file[..len])))
}

pub fn open_file_dialog(title: &str, filter: &str) -> Option<PathBuf> {
    pick(title, filter, None, None, false)
}

pub fn save_file_dialog(title: &str, default_name: &str, filter: &str, ext: &str) -> Option<PathBuf> {
    pick(title, filter, Some(default_name), Some(ext), true)
}
