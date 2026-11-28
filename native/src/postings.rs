use std::{ffi::c_void, slice};

// SQLite is owned by the host. Its verified function table and prepared statement
// come from the same loaded module and stay live until this batch returns.
#[repr(C)]
pub struct Sqlite {
    integer: unsafe extern "C" fn(*mut c_void, i32, i32) -> i32,
    text: unsafe extern "C" fn(*mut c_void, i32, *const u8, i32, isize) -> i32,
    null: unsafe extern "C" fn(*mut c_void, i32) -> i32,
    step: unsafe extern "C" fn(*mut c_void) -> i32,
    reset: unsafe extern "C" fn(*mut c_void) -> i32,
}

#[repr(C)]
#[derive(Clone, Copy)]
struct TextRange { start: i32, len: i32 }

#[repr(C)]
pub struct Posting {
    term: TextRange, head: TextRange, pos: TextRange,
    index: i32, start: i32, len: i32, sentence: i32, annotation: i32, has_annotation: i32,
}

unsafe fn bind_text(api: &Sqlite, stmt: *mut c_void, col: i32, bytes: &[u8], range: TextRange) -> i32 {
    if range.len == -1 { return (api.null)(stmt, col); }
    let (Ok(start), Ok(len)) = (usize::try_from(range.start), usize::try_from(range.len)) else { return 21 };
    if start > bytes.len() || len > bytes.len() - start { return 21; }
    // SQLITE_TRANSIENT makes SQLite own this value after binding, including empty strings.
    (api.text)(stmt, col, bytes.as_ptr().add(start), range.len, -1)
}

/// # Safety
/// All buffers must be live for the call. The host prepares one reusable INSERT,
/// binds parameter 1 to the document id and owns the transaction and rollback.
#[no_mangle]
pub unsafe extern "C" fn fca_insert_postings(api: *const Sqlite, stmt: *mut c_void,
    rows: *const Posting, count: i32, bytes: *const u8, size: i32) -> i32 {
    if api.is_null() || !api.is_aligned() || stmt.is_null() || rows.is_null() || !rows.is_aligned()
        || bytes.is_null() || !(1..=128).contains(&count) || size < 0 {
        return 21; // SQLITE_MISUSE
    }
    let api = &*api;
    let bytes = slice::from_raw_parts(bytes, size as usize);
    for row in slice::from_raw_parts(rows, count as usize) {
        let col = 2;
        let mut rc = bind_text(api, stmt, col, bytes, row.term);
        if rc != 0 { return rc; }
        for (offset, value) in [row.index, row.start, row.len, row.sentence].iter().enumerate() {
            rc = (api.integer)(stmt, col + 1 + offset as i32, *value);
            if rc != 0 { return rc; }
        }
        rc = bind_text(api, stmt, col + 5, bytes, row.head);
        if rc != 0 { return rc; }
        rc = bind_text(api, stmt, col + 6, bytes, row.pos);
        if rc != 0 { return rc; }
        rc = if row.has_annotation == 0 { (api.null)(stmt, col + 7) } else { (api.integer)(stmt, col + 7, row.annotation) };
        if rc != 0 { return rc; }
        rc = (api.step)(stmt);
        if rc != 101 { return rc; } // SQLITE_DONE
        rc = (api.reset)(stmt);
        if rc != 0 { return rc; }
    }
    0
}
