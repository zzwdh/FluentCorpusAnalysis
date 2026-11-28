use crate::{CANCELLED, INVALID};
use std::slice;

type Cancel = Option<extern "C" fn(usize) -> i32>;
#[repr(C)]
#[derive(Copy, Clone)]
pub struct Bounds {
    start: i32,
    end: i32,
}

// The caller pins complete input/output slices; zero-length inputs are handled by the host.
#[no_mangle]
pub unsafe extern "C" fn fca_node_starts(
    tokens: *const Bounds,
    len: i32,
    width: i32,
    nodes: *const Bounds,
    count: i32,
    edge: u8,
    out: *mut u8,
    cancel: Cancel,
    ctx: usize,
) -> i32 {
    if width < 1
        || len < width
        || count < 1
        || edge > 3
        || tokens.is_null()
        || nodes.is_null()
        || out.is_null()
    {
        return INVALID;
    }
    let spans = unsafe { slice::from_raw_parts(tokens, len as usize) };
    let nodes = unsafe { slice::from_raw_parts(nodes, count as usize) };
    let dst = unsafe { slice::from_raw_parts_mut(out, (len - width + 1) as usize) };
    let mut cursor = 0;
    for (i, value) in dst.iter_mut().enumerate() {
        if i % 1024 == 0 && cancel.is_some_and(|f| f(ctx) != 0) {
            return CANCELLED;
        }
        let left = spans[i].start;
        let right = spans[i + width as usize - 1].end;
        while cursor < nodes.len() && nodes[cursor].start < left {
            cursor += 1;
        }
        *value = nodes[cursor..]
            .iter()
            .take_while(|n| n.start < right)
            .any(|n| {
                n.end <= right
                    && match edge {
                        0 => true,
                        1 => n.start == left,
                        2 => n.end == right,
                        _ => n.start == left || n.end == right,
                    }
            }) as u8;
    }
    0
}

#[no_mangle]
pub unsafe extern "C" fn fca_sequence_lookup(
    ids: *const u32,
    sentences: *const i32,
    allowed: *const u8,
    len: i32,
    pattern: *const i64,
    width: i32,
    respect: u8,
    out: *mut u8,
    cancel: Cancel,
    ctx: usize,
) -> i32 {
    if width < 1
        || len < width
        || ids.is_null()
        || sentences.is_null()
        || allowed.is_null()
        || pattern.is_null()
        || out.is_null()
    {
        return INVALID;
    }
    let words = unsafe { slice::from_raw_parts(ids, len as usize) };
    let sentences = unsafe { slice::from_raw_parts(sentences, len as usize) };
    let allowed = unsafe { slice::from_raw_parts(allowed, len as usize) };
    let pattern = unsafe { slice::from_raw_parts(pattern, width as usize) };
    let dst = unsafe { slice::from_raw_parts_mut(out, (len - width + 1) as usize) };
    for (i, value) in dst.iter_mut().enumerate() {
        if i % 1024 == 0 && cancel.is_some_and(|f| f(ctx) != 0) {
            return CANCELLED;
        }
        if *value == 0 {
            continue;
        }
        let end = i + width as usize - 1;
        *value =
            ((respect == 0 || sentences[i] == sentences[end])
                && pattern.iter().enumerate().all(|(k, &p)| {
                    allowed[i + k] != 0 && (p == -1 || p == i64::from(words[i + k]))
                })) as u8;
    }
    0
}

// Exact context only needs the closest marked token on either side. A farther
// position cannot reenter the same sentence after the nearest one has left it.
#[no_mangle]
pub unsafe extern "C" fn fca_context_filter(
    sentences: *const i32,
    flags: *const u8,
    len: i32,
    nodes: *const Bounds,
    count: i32,
    left: i32,
    right: i32,
    respect: u8,
    out: *mut u8,
    cancel: Cancel,
    ctx: usize,
) -> i32 {
    if len < 1
        || count < 1
        || left < 0
        || right < 0
        || sentences.is_null()
        || flags.is_null()
        || nodes.is_null()
        || out.is_null()
    {
        return INVALID;
    }
    let s = unsafe { slice::from_raw_parts(sentences, len as usize) };
    let flags = unsafe { slice::from_raw_parts(flags, len as usize) };
    let nodes = unsafe { slice::from_raw_parts(nodes, count as usize) };
    let dst = unsafe { slice::from_raw_parts_mut(out, count as usize) };
    let mut marked = Vec::new();
    for (i, &v) in flags.iter().enumerate() {
        if i % 4096 == 0 && cancel.is_some_and(|f| f(ctx) != 0) {
            return CANCELLED;
        }
        if v != 0 {
            marked.push(i as i32);
        }
    }
    for (i, n) in nodes.iter().enumerate() {
        if i % 1024 == 0 && cancel.is_some_and(|f| f(ctx) != 0) {
            return CANCELLED;
        }
        dst[i] = 0;
        if n.start < 0 || n.end <= n.start || n.end > len {
            continue;
        }
        let sentence = s[n.start as usize];
        if respect != 0 && sentence != s[n.end as usize - 1] {
            continue;
        }
        let before = marked.partition_point(|&p| p < n.start);
        let after = marked.partition_point(|&p| p < n.end);
        let same = |p: i32| respect == 0 || s[p as usize] == sentence;
        dst[i] = (before
            .checked_sub(1)
            .is_some_and(|k| n.start - marked[k] <= left && same(marked[k]))
            || marked
                .get(after)
                .is_some_and(|&p| p - n.end < right && same(p))) as u8;
    }
    0
}
