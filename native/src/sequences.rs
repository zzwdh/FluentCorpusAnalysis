use super::{CANCELLED, FAILED, INVALID};
use std::collections::HashMap;
use std::ffi::c_void;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::{ptr, slice};

#[repr(C)]
#[derive(Default, Copy, Clone)]
pub struct Group {
    start: i32,
    pattern: i32,
    frequency: i32,
    sentences: i32,
}

#[repr(C)]
pub struct SequenceResult {
    patterns: *mut Group,
    pattern_count: usize,
    phrases: *mut Group,
    phrase_count: usize,
    population: i64,
}

fn take(rows: Vec<Group>) -> (*mut Group, usize) {
    if rows.is_empty() {
        return (ptr::null_mut(), 0);
    }
    let len = rows.len();
    (Box::into_raw(rows.into_boxed_slice()) as *mut Group, len)
}

// A phrase always belongs to exactly one masked pattern for this query. Store
// offsets into the pinned token snapshot, so an occurrence never copies a phrase.
fn scan(
    ids: &[u32],
    sentences: &[i32],
    allow: &[u8],
    starts: Option<&[u8]>,
    width: usize,
    mask: &[u8],
    respect: bool,
    cancelled: impl Fn() -> bool,
) -> Result<(Vec<Group>, Vec<Group>, i64), i32> {
    let slots = mask.contains(&1);
    let mut phrases: HashMap<&[u32], usize> = HashMap::new();
    let mut patterns: HashMap<Vec<u32>, usize> = HashMap::new();
    let mut pattern_rows: Vec<Group> = Vec::new();
    let mut phrase_rows: Vec<Group> = Vec::new();
    let mut last_sentence = Vec::new();
    let mut scratch = vec![0u32; width];
    let mut population = 0;
    let mut excluded = allow.iter().take(width - 1).filter(|&&a| a == 0).count();
    for (i, window) in ids.windows(width).enumerate() {
        if i % 4096 == 0 && cancelled() {
            return Err(CANCELLED);
        }
        let end = i + width - 1;
        excluded += usize::from(allow[end] == 0);
        let reject = excluded != 0;
        excluded -= usize::from(allow[i] == 0);
        if (respect && sentences[i] != sentences[end]) || starts.is_some_and(|s| s[i] == 0) {
            continue;
        }
        population += 1;
        if reject {
            continue;
        }
        let phrase = match phrases.get(window) {
            Some(&p) => p,
            None => {
                let p = phrases.len();
                let group = if slots {
                    for (pos, &id) in window.iter().enumerate() {
                        scratch[pos] = if mask[pos] != 0 { u32::MAX } else { id };
                    }
                    if let Some(&g) = patterns.get(scratch.as_slice()) {
                        g
                    } else {
                        let g = pattern_rows.len();
                        patterns.insert(scratch.clone(), g);
                        g
                    }
                } else {
                    p
                };
                if group == pattern_rows.len() {
                    pattern_rows.push(Group {
                        start: i as i32,
                        ..Group::default()
                    });
                    last_sentence.push(None);
                }
                if slots {
                    phrase_rows.push(Group {
                        start: i as i32,
                        pattern: group as i32,
                        ..Group::default()
                    });
                }
                phrases.insert(window, p);
                p
            }
        };
        let group = if slots {
            let row = &mut phrase_rows[phrase];
            row.frequency += 1;
            row.pattern as usize
        } else {
            phrase
        };
        pattern_rows[group].frequency += 1;
        if last_sentence[group] != Some(sentences[i]) {
            last_sentence[group] = Some(sentences[i]);
            pattern_rows[group].sentences += 1;
        }
    }
    Ok((pattern_rows, phrase_rows, population))
}

/// Inputs remain pinned for the call. The optional start mask encodes node positions.
#[no_mangle]
pub unsafe extern "C" fn fca_sequences(
    ids: *const u32,
    sentences: *const i32,
    allowed: *const u8,
    len: usize,
    width: usize,
    slots: *const u8,
    starts: *const u8,
    respect: u8,
    cancel: Option<extern "C" fn(*mut c_void) -> i32>,
    ctx: *mut c_void,
    out: *mut SequenceResult,
) -> i32 {
    if out.is_null() {
        return INVALID;
    }
    unsafe { ptr::write_bytes(out, 0, 1) };
    if !(1..=100).contains(&width) || len > i32::MAX as usize || slots.is_null() || respect > 1 {
        return INVALID;
    }
    if len < width {
        return 0;
    }
    if ids.is_null() || sentences.is_null() || allowed.is_null() {
        return INVALID;
    }
    let run = catch_unwind(AssertUnwindSafe(|| unsafe {
        scan(
            slice::from_raw_parts(ids, len),
            slice::from_raw_parts(sentences, len),
            slice::from_raw_parts(allowed, len),
            (!starts.is_null()).then(|| slice::from_raw_parts(starts, len - width + 1)),
            width,
            slice::from_raw_parts(slots, width),
            respect != 0,
            || cancel.is_some_and(|c| c(ctx) != 0),
        )
    }));
    match run {
        Ok(Ok((patterns, phrases, population))) => {
            let (patterns, pattern_count) = take(patterns);
            let (phrases, phrase_count) = take(phrases);
            unsafe {
                out.write(SequenceResult {
                    patterns,
                    pattern_count,
                    phrases,
                    phrase_count,
                    population,
                })
            };
            0
        }
        Ok(Err(status)) => status,
        Err(_) => FAILED,
    }
}

#[no_mangle]
pub unsafe extern "C" fn fca_free_sequences(out: *mut SequenceResult) {
    if out.is_null() {
        return;
    }
    unsafe {
        for (p, n) in [
            ((*out).patterns, (*out).pattern_count),
            ((*out).phrases, (*out).phrase_count),
        ] {
            if !p.is_null() {
                drop(Box::from_raw(ptr::slice_from_raw_parts_mut(p, n)));
            }
        }
        ptr::write_bytes(out, 0, 1);
    }
}
