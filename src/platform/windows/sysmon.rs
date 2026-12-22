//! PC monitor readings: GPU load, video memory and temperature, network speed, disk space,
//! CPU temperature (from HWiNFO's shared memory, when HWiNFO is open).
//! GPU load and video memory come from the Windows performance counters (what Task Manager shows),
//! the temperature from the display driver (D3DKMT), so they work with any GPU and without admin rights.

use crate::platform::GpuStats;
use parking_lot::Mutex;
use std::collections::HashMap;
use std::ffi::c_void;
use std::sync::OnceLock;
use std::time::Instant;
use windows::Win32::Foundation::LUID;
use windows::Win32::Graphics::Dxgi::{CreateDXGIFactory1, DXGI_ADAPTER_FLAG_SOFTWARE, IDXGIFactory1};
use windows::Win32::NetworkManagement::IpHelper::{FreeMibTable, GetIfTable2, MIB_IF_TABLE2};
use windows::Win32::NetworkManagement::Ndis::IfOperStatusUp;
use windows::Win32::Foundation::CloseHandle;
use windows::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};
use windows::Win32::System::Memory::{FILE_MAP_READ, MapViewOfFile, OpenFileMappingW, UnmapViewOfFile, VirtualQuery, MEMORY_BASIC_INFORMATION};
use windows::Win32::System::Performance::{
    PDH_FMT_COUNTERVALUE_ITEM_W, PDH_FMT_DOUBLE, PDH_HCOUNTER, PDH_HQUERY, PDH_MORE_DATA, PdhAddEnglishCounterW, PdhCollectQueryData,
    PdhGetFormattedCounterArrayW, PdhOpenQueryW,
};
use windows::Win32::Storage::FileSystem::GetDiskFreeSpaceExW;
use windows::core::{PCWSTR, s, w};

const GB: f64 = 1073741824.0;

// ---- GPU ----------------------------------------------------------------------------------------

struct Adapter {
    name: String,
    /// "luid_0x00000000_0x0000e6d3": how the performance counters name this adapter (compared lowercase).
    luid_tag: String,
    luid: LUID,
    vram_total: f64,
}

/// The main GPU: the hardware adapter with the most dedicated memory.
fn adapter() -> Option<&'static Adapter> {
    static A: OnceLock<Option<Adapter>> = OnceLock::new();
    A.get_or_init(|| unsafe {
        let factory: IDXGIFactory1 = CreateDXGIFactory1().ok()?;
        let mut best: Option<Adapter> = None;
        let mut i = 0;
        while let Ok(a) = factory.EnumAdapters1(i) {
            i += 1;
            let Ok(d) = a.GetDesc1() else { continue };
            if d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE.0 as u32 != 0 || d.DedicatedVideoMemory == 0 {
                continue;
            }
            let total = d.DedicatedVideoMemory as f64 / GB;
            if best.as_ref().is_some_and(|b| b.vram_total >= total) {
                continue;
            }
            let len = d.Description.iter().position(|&c| c == 0).unwrap_or(d.Description.len());
            best = Some(Adapter {
                name: String::from_utf16_lossy(&d.Description[..len]).trim().to_string(),
                luid_tag: format!("luid_0x{:08x}_0x{:08x}", d.AdapterLuid.HighPart as u32, d.AdapterLuid.LowPart),
                luid: d.AdapterLuid,
                vram_total: total,
            });
        }
        best
    })
    .as_ref()
}

struct Pdh {
    query: PDH_HQUERY,
    engine: PDH_HCOUNTER,
    memory: PDH_HCOUNTER,
}
// The handles are only used under the mutex.
unsafe impl Send for Pdh {}

static PDH: Mutex<Option<Pdh>> = Mutex::new(None);

fn pdh_open() -> Option<Pdh> {
    unsafe {
        let mut query = PDH_HQUERY::default();
        if PdhOpenQueryW(PCWSTR::null(), 0, &mut query) != 0 {
            return None;
        }
        let mut engine = PDH_HCOUNTER::default();
        let mut memory = PDH_HCOUNTER::default();
        if PdhAddEnglishCounterW(query, w!("\\GPU Engine(*)\\Utilization Percentage"), 0, &mut engine) != 0
            || PdhAddEnglishCounterW(query, w!("\\GPU Adapter Memory(*)\\Dedicated Usage"), 0, &mut memory) != 0
        {
            return None;
        }
        Some(Pdh { query, engine, memory })
    }
}

/// (instance name, value) of every instance of a wildcard counter.
fn pdh_values(counter: PDH_HCOUNTER) -> Vec<(String, f64)> {
    unsafe {
        let (mut size, mut count) = (0u32, 0u32);
        if PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, &mut size, &mut count, None) != PDH_MORE_DATA {
            return vec![];
        }
        // u64 elements: the items hold f64 and pointers, so the buffer must be 8-byte aligned.
        let mut buf = vec![0u64; (size as usize).div_ceil(8)];
        let items = buf.as_mut_ptr() as *mut PDH_FMT_COUNTERVALUE_ITEM_W;
        if PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, &mut size, &mut count, Some(items)) != 0 {
            return vec![];
        }
        (0..count as usize)
            .filter_map(|i| {
                let it = &*items.add(i);
                if it.FmtValue.CStatus != 0 {
                    return None;
                }
                Some((it.szName.to_string().ok()?, it.FmtValue.Anonymous.doubleValue))
            })
            .collect()
    }
}

/// GPU readings for this second. The first call only starts the counters (load reads 0).
pub fn gpu() -> Option<GpuStats> {
    let a = adapter()?;
    let mut g = PDH.lock();
    if g.is_none() {
        *g = pdh_open();
    }
    let p = g.as_ref()?;
    if unsafe { PdhCollectQueryData(p.query) } != 0 {
        return None;
    }
    // Like Task Manager: the busiest engine (3D, copy, video…), each summed over all processes.
    let mut engines: HashMap<String, f64> = HashMap::new();
    for (name, val) in pdh_values(p.engine) {
        let name = name.to_lowercase();
        if !name.contains(&a.luid_tag) {
            continue;
        }
        let eng = name.split("_eng_").nth(1).and_then(|s| s.split('_').next()).unwrap_or("");
        let phys = name.split("_phys_").nth(1).and_then(|s| s.split('_').next()).unwrap_or("");
        *engines.entry(format!("{phys}/{eng}")).or_default() += val;
    }
    let load = engines.values().cloned().fold(0.0, f64::max).clamp(0.0, 100.0);
    let vram_used = pdh_values(p.memory).into_iter().filter(|(n, _)| n.to_lowercase().contains(&a.luid_tag)).map(|(_, v)| v).sum::<f64>() / GB;
    Some(GpuStats { name: a.name.clone(), load, vram_used, vram_total: a.vram_total, temp: gpu_temp(a) })
}

#[repr(C)]
struct OpenAdapterFromLuid {
    luid: LUID,
    h_adapter: u32,
}

#[repr(C)]
struct QueryAdapterInfo {
    h_adapter: u32,
    kind: u32,
    data: *mut c_void,
    size: u32,
}

#[repr(C)]
#[derive(Default)]
struct AdapterPerfData {
    physical_adapter_index: u32,
    memory_frequency: u64,
    max_memory_frequency: u64,
    max_memory_frequency_oc: u64,
    memory_bandwidth: u64,
    pcie_bandwidth: u64,
    fan_rpm: u32,
    power: u32,
    /// Tenths of a degree Celsius.
    temperature: u32,
    power_state_override: u8,
}

const KMTQAITYPE_ADAPTERPERFDATA: u32 = 62;

type OpenFn = unsafe extern "system" fn(*mut OpenAdapterFromLuid) -> i32;
type QueryFn = unsafe extern "system" fn(*const QueryAdapterInfo) -> i32;

/// GPU temperature in °C, from the driver (the value Task Manager shows). None if the driver does not report it.
fn gpu_temp(a: &Adapter) -> Option<f64> {
    static K: OnceLock<Option<(QueryFn, u32)>> = OnceLock::new();
    let (query, h) = (*K.get_or_init(|| unsafe {
        let lib = LoadLibraryW(w!("gdi32.dll")).ok()?;
        let open: OpenFn = std::mem::transmute(GetProcAddress(lib, s!("D3DKMTOpenAdapterFromLuid"))?);
        let query: QueryFn = std::mem::transmute(GetProcAddress(lib, s!("D3DKMTQueryAdapterInfo"))?);
        let mut o = OpenAdapterFromLuid { luid: a.luid, h_adapter: 0 };
        if open(&mut o) != 0 {
            return None;
        }
        Some((query, o.h_adapter))
    }))?;
    let mut perf = AdapterPerfData::default();
    let q = QueryAdapterInfo {
        h_adapter: h,
        kind: KMTQAITYPE_ADAPTERPERFDATA,
        data: &mut perf as *mut _ as *mut c_void,
        size: size_of::<AdapterPerfData>() as u32,
    };
    if unsafe { query(&q) } != 0 || perf.temperature == 0 {
        return None;
    }
    Some(perf.temperature as f64 / 10.0)
}

// ---- Network ------------------------------------------------------------------------------------

static NET_LAST: Mutex<Option<(Instant, u64, u64)>> = Mutex::new(None);

/// Total bytes received and sent by the physical network adapters that are up.
fn net_totals() -> Option<(u64, u64)> {
    unsafe {
        let mut t: *mut MIB_IF_TABLE2 = std::ptr::null_mut();
        if GetIfTable2(&mut t).is_err() || t.is_null() {
            return None;
        }
        let rows = std::slice::from_raw_parts((*t).Table.as_ptr(), (*t).NumEntries as usize);
        let (mut rx, mut tx) = (0u64, 0u64);
        for r in rows {
            // Bit 0: hardware interface; bit 1: filter driver (a copy of the same adapter's counters).
            let flags = r.InterfaceAndOperStatusFlags._bitfield;
            if flags & 1 == 0 || flags & 2 != 0 || r.OperStatus != IfOperStatusUp {
                continue;
            }
            rx += r.InOctets;
            tx += r.OutOctets;
        }
        FreeMibTable(t as *const c_void);
        Some((rx, tx))
    }
}

/// Download and upload speed in bytes per second since the previous call (None on the first call).
pub fn net_rates() -> Option<(f64, f64)> {
    let (rx, tx) = net_totals()?;
    let now = Instant::now();
    let prev = NET_LAST.lock().replace((now, rx, tx));
    let (t0, rx0, tx0) = prev?;
    let secs = now.duration_since(t0).as_secs_f64();
    if secs < 0.2 {
        return None;
    }
    Some((rx.saturating_sub(rx0) as f64 / secs, tx.saturating_sub(tx0) as f64 / secs))
}

// ---- Disks --------------------------------------------------------------------------------------

/// (used GB, total GB) of a drive: "C", "C:" or a folder path.
pub fn disk_usage(drive: &str) -> Option<(f64, f64)> {
    let d = drive.trim();
    let path = if d.len() <= 2 && d.chars().next().is_some_and(|c| c.is_ascii_alphabetic()) {
        format!("{}:\\", &d[..1])
    } else {
        d.to_string()
    };
    let wide: Vec<u16> = path.encode_utf16().chain([0]).collect();
    let (mut free, mut total) = (0u64, 0u64);
    unsafe { GetDiskFreeSpaceExW(PCWSTR(wide.as_ptr()), None, Some(&mut total), Some(&mut free)) }.ok()?;
    if total == 0 {
        return None;
    }
    Some(((total - free) as f64 / GB, total as f64 / GB))
}

// ---- CPU temperature (HWiNFO) -------------------------------------------------------------------

/// Labels of the CPU temperature in HWiNFO, best first: AMD Ryzen, Intel, then generic ones.
const CPU_TEMP_LABELS: [&str; 5] = ["CPU (Tctl/Tdie)", "CPU Package", "CPU (Tdie)", "Core Max", "CPU"];

fn ansi(b: &[u8]) -> String {
    let end = b.iter().position(|&c| c == 0).unwrap_or(b.len());
    b[..end].iter().map(|&c| c as char).collect()
}

/// CPU temperature in °C read from HWiNFO ("Shared Memory Support" on). None if HWiNFO is closed.
pub fn cpu_temp() -> Option<f64> {
    unsafe {
        let h = OpenFileMappingW(FILE_MAP_READ.0, false, w!("Global\\HWiNFO_SENS_SM2")).ok()?;
        let view = MapViewOfFile(h, FILE_MAP_READ, 0, 0, 0);
        let res = (|| {
            let base = view.Value as *const u8;
            if base.is_null() {
                return None;
            }
            // Size of the mapping, so no read goes past its end.
            let mut mbi = MEMORY_BASIC_INFORMATION::default();
            VirtualQuery(Some(base as *const c_void), &mut mbi, size_of::<MEMORY_BASIC_INFORMATION>());
            let mem = std::slice::from_raw_parts(base, mbi.RegionSize);
            let u32_at = |o: usize| mem.get(o..o + 4).map(|b| u32::from_le_bytes(b.try_into().unwrap()));
            // Header: signature "HWiS" (it reads "DEAD" when HWiNFO stopped sharing).
            if u32_at(0)? != 0x5369_5748 {
                return None;
            }
            let (off, size, count) = (u32_at(32)? as usize, u32_at(36)? as usize, u32_at(40)? as usize);
            // Reading: type (1 = temperature), sensor, id, label[128], user label[128], unit[16], value (f64).
            let mut best: Option<(usize, f64)> = None;
            for i in 0..count {
                let r = mem.get(off + i * size..off + (i + 1) * size)?;
                if r.len() < 292 || u32::from_le_bytes(r[0..4].try_into().unwrap()) != 1 {
                    continue;
                }
                let label = ansi(&r[12..140]);
                let Some(rank) = CPU_TEMP_LABELS.iter().position(|l| *l == label) else { continue };
                let mut val = f64::from_le_bytes(r[284..292].try_into().unwrap());
                if ansi(&r[268..284]).contains('F') {
                    val = (val - 32.0) * 5.0 / 9.0;
                }
                if val > 0.0 && best.is_none_or(|(b, _)| rank < b) {
                    best = Some((rank, val));
                }
            }
            best.map(|(_, v)| v)
        })();
        if !view.Value.is_null() {
            let _ = UnmapViewOfFile(view);
        }
        let _ = CloseHandle(h);
        res
    }
}
