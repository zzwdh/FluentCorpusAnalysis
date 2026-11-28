use std::{ffi::c_void, slice};

const SQLITE_OK: i32 = 0;
const SQLITE_DONE: i32 = 101;
const SQLITE_MISUSE: i32 = 21;

#[repr(C)]
pub struct SqliteApi {
    blob: unsafe extern "C" fn(*mut c_void, i32, *const u8, i32, isize) -> i32,
    integer: unsafe extern "C" fn(*mut c_void, i32, i64) -> i32,
    step: unsafe extern "C" fn(*mut c_void) -> i32,
    reset: unsafe extern "C" fn(*mut c_void) -> i32,
}

#[repr(C)]
pub struct FrequencyRow {
    offset: i32,
    bytes: i32,
    frequency: i64,
    sentences: i64,
    include: i32,
}

/// # Safety
/// All pointers must be live until return. The verified SQLite module owns the
/// statement. Its transaction belongs to the caller and rolls back errors.
#[no_mangle]
pub unsafe extern "C" fn fca_merge_frequency_batch(
    api: *const SqliteApi,
    stmt: *mut c_void,
    rows: *const FrequencyRow,
    count: i32,
    keys: *const u8,
    size: i32,
) -> i32 {
    if api.is_null() || !api.is_aligned() || stmt.is_null() || rows.is_null() ||
        !rows.is_aligned() || keys.is_null() || !(1..=256).contains(&count) || size < 0 {
        return SQLITE_MISUSE;
    }
    let api = &*api;
    for row in slice::from_raw_parts(rows, count as usize) {
        if row.offset < 0 || row.bytes < 0 || row.bytes > size || row.offset > size - row.bytes {
            return SQLITE_MISUSE;
        }
        // SQLITE_TRANSIENT copies the ordinal UTF-16 key before the host unpins its buffer.
        let rc = (api.blob)(stmt, 1, keys.add(row.offset as usize), row.bytes, -1);
        if rc != SQLITE_OK { return rc; }
        for (column, value) in [(2, row.frequency), (3, row.sentences), (4, i64::from(row.include))] {
            let rc = (api.integer)(stmt, column, value);
            if rc != SQLITE_OK { return rc; }
        }
        let rc = (api.step)(stmt);
        if rc != SQLITE_DONE { return rc; }
        let rc = (api.reset)(stmt);
        if rc != SQLITE_OK { return rc; }
    }
    SQLITE_OK
}
