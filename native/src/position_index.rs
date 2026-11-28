use std::{ffi::c_void, slice};

/// # Safety
/// ids contains count inputs, offsets has types+1 writable zeros, and positions has count slots.
/// Input and outputs are disjoint. A partially filled canceled/invalid result is discarded.
#[no_mangle]
pub unsafe extern "C" fn fca_position_index(ids: *const u32, count: i32, types: i32, offsets: *mut i32,
    positions: *mut i32, cancel: Option<extern "C" fn(*mut c_void) -> i32>, context: *mut c_void) -> i32 {
    if count < 1 || types < 1 || types > count || ids.is_null() || offsets.is_null() || positions.is_null() { return 2; }
    let ids = slice::from_raw_parts(ids, count as usize);
    let offsets = slice::from_raw_parts_mut(offsets, types as usize + 1);
    let positions = slice::from_raw_parts_mut(positions, count as usize);
    let stopped = |i: usize| i & 4095 == 0 && cancel.is_some_and(|f| f(context) != 0);
    for (i, &id) in ids.iter().enumerate() {
        if stopped(i) { return 1; }
        if id >= types as u32 { return 2; }
        offsets[id as usize + 1] += 1;
    }
    for i in 1..offsets.len() {
        if stopped(i) { return 1; }
        offsets[i] += offsets[i - 1];
    }
    for (i, &id) in ids.iter().enumerate() {
        if stopped(i) { return 1; }
        let next = &mut offsets[id as usize];
        positions[*next as usize] = i as i32;
        *next += 1;
    }
    offsets.copy_within(0..types as usize, 1);
    offsets[0] = 0;
    0
}
