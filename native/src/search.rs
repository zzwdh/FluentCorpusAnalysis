use std::ffi::c_void;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::slice;

#[repr(C)]
pub struct Bounds {
    start: i32,
    end: i32,
}

#[repr(C)]
pub struct SearchSpan {
    source_start: i32,
    source_length: i32,
    search_start: i32,
    search_length: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Hit {
    start: i32,
    end: i32,
    token_index: i32,
    token_count: i32,
}

#[repr(C)]
pub struct ProjectionState {
    cursor: i32,
    previous_start: i32,
    previous_end: i32,
}

fn map(spans: &[SearchSpan], offset: i32, end: bool) -> i32 {
    if spans.is_empty() {
        return offset;
    }
    if end && offset == 0 {
        return spans[0].source_start;
    }
    let position = offset - i32::from(end);
    let upper = spans.partition_point(|span| span.search_start <= position);
    if upper == 0 {
        return offset;
    }
    let span = &spans[upper - 1];
    let within = position - span.search_start;
    if within >= span.search_length {
        return span.source_start + span.source_length;
    }
    if span.source_length == span.search_length {
        span.source_start + within + i32::from(end)
    } else if end {
        span.source_start + span.source_length
    } else {
        span.source_start
    }
}

// The input and output share a buffer. Rejected hits never advance the write index.
fn project(
    bounds: &[Bounds],
    spans: &[SearchSpan],
    whole_word: bool,
    state: &mut ProjectionState,
    hits: &mut [Hit],
) -> usize {
    let mut written = 0;
    for read in 0..hits.len() {
        let start = map(spans, hits[read].start, false);
        let end = map(spans, hits[read].end, true);
        if start == state.previous_start && end == state.previous_end {
            continue;
        }
        let cursor = state.cursor as usize;
        let first = cursor + bounds[cursor..].partition_point(|token| token.end <= start);
        state.cursor = first as i32;
        let mut last = first;
        if last < bounds.len() && bounds[last].start < end {
            last += 1;
            if last < bounds.len() && bounds[last].start < end {
                last += bounds[last..].partition_point(|token| token.start < end);
            }
        }
        if whole_word
            && (first == last || bounds[first].start != start || bounds[last - 1].end != end)
        {
            continue;
        }
        hits[written] = Hit {
            start,
            end,
            token_index: if first < last { first as i32 } else { -1 },
            token_count: (last - first) as i32,
        };
        written += 1;
        state.previous_start = start;
        state.previous_end = end;
    }
    written
}

/// # Safety
/// The caller supplies sorted, nonoverlapping UTF-16 token bounds and normalized-view spans.
/// All buffers must be valid, aligned and disjoint for the call; zero-length inputs may be null.
/// The state belongs to one document and one monotonically ordered stream of nonempty matches.
#[no_mangle]
pub unsafe extern "C" fn fca_project_search(
    bounds: *const Bounds,
    tokens: i32,
    spans: *const SearchSpan,
    span_count: i32,
    whole_word: u8,
    state: *mut ProjectionState,
    hits: *mut Hit,
    count: i32,
    written: *mut i32,
) -> i32 {
    if tokens < 0
        || span_count < 0
        || count < 0
        || whole_word > 1
        || state.is_null()
        || written.is_null()
        || (tokens > 0 && bounds.is_null())
        || (span_count > 0 && spans.is_null())
        || (count > 0 && hits.is_null())
    {
        return 2;
    }
    unsafe {
        *written = 0;
    }
    let result = catch_unwind(AssertUnwindSafe(|| unsafe {
        let state = &mut *state;
        if state.cursor < 0 || state.cursor > tokens {
            return 2;
        }
        let bounds = if tokens == 0 {
            &[]
        } else {
            slice::from_raw_parts(bounds, tokens as usize)
        };
        let spans = if span_count == 0 {
            &[]
        } else {
            slice::from_raw_parts(spans, span_count as usize)
        };
        let hits = if count == 0 {
            &mut []
        } else {
            slice::from_raw_parts_mut(hits, count as usize)
        };
        *written = project(bounds, spans, whole_word == 1, state, hits) as i32;
        0
    }));
    result.unwrap_or(3)
}

#[inline]
fn fold<const IGNORE_ASCII_CASE: bool>(unit: u16) -> u16 {
    if IGNORE_ASCII_CASE && unit >= b'A' as u16 && unit <= b'Z' as u16 {
        unit + 32
    } else {
        unit
    }
}

fn scan<const IGNORE_ASCII_CASE: bool>(
    source: &[u16],
    needle: &[u16],
    resume: &mut i32,
    buffer: &mut [Hit],
    cancelled: impl Fn() -> bool,
) -> Result<usize, i32> {
    // A prefix table keeps worst-case time linear even for long repeated prefixes.
    let mut prefix = Vec::new();
    prefix.try_reserve_exact(needle.len()).map_err(|_| 3)?;
    prefix.resize(needle.len(), 0usize);
    let mut matched = 0;
    for i in 1..needle.len() {
        if i % 4096 == 0 && cancelled() {
            return Err(1);
        }
        let c = fold::<IGNORE_ASCII_CASE>(needle[i]);
        while matched != 0 && c != fold::<IGNORE_ASCII_CASE>(needle[matched]) {
            matched = prefix[matched - 1];
        }
        if c == fold::<IGNORE_ASCII_CASE>(needle[matched]) {
            matched += 1;
        }
        prefix[i] = matched;
    }
    matched = 0;
    let mut written = 0;
    for index in *resume as usize..source.len() {
        if index % 4096 == 0 && cancelled() {
            return Err(1);
        }
        let c = fold::<IGNORE_ASCII_CASE>(source[index]);
        while matched != 0 && c != fold::<IGNORE_ASCII_CASE>(needle[matched]) {
            matched = prefix[matched - 1];
        }
        if c == fold::<IGNORE_ASCII_CASE>(needle[matched]) {
            matched += 1;
        }
        if matched == needle.len() {
            let end = index + 1;
            buffer[written] = Hit {
                start: (end - needle.len()) as i32,
                end: end as i32,
                ..Hit::default()
            };
            written += 1;
            if written == buffer.len() {
                *resume = end as i32;
                return Ok(written);
            }
            matched = 0; // .NET NextMatch advances past the previous match, even if whole-word filtering rejects it.
        }
    }
    *resume = source.len() as i32;
    Ok(written)
}

/// # Safety
/// Provide immutable UTF-16 buffers, a separate writable hit buffer and output/state pointers.
/// The callback runs synchronously on this thread. It must not unwind across the ABI.
#[no_mangle]
pub unsafe extern "C" fn fca_literal_candidates(
    source: *const u16,
    length: i32,
    needle: *const u16,
    width: i32,
    ignore_ascii_case: u8,
    resume: *mut i32,
    buffer: *mut Hit,
    capacity: i32,
    written: *mut i32,
    cancelled: Option<extern "C" fn(*mut c_void) -> i32>,
    context: *mut c_void,
) -> i32 {
    if length < 0
        || width <= 0
        || capacity <= 0
        || ignore_ascii_case > 1
        || (length > 0 && source.is_null())
        || needle.is_null()
        || resume.is_null()
        || buffer.is_null()
        || written.is_null()
    {
        return 2;
    }
    unsafe {
        *written = 0;
    }
    catch_unwind(AssertUnwindSafe(|| unsafe {
        if *resume < 0 || *resume > length {
            return 2;
        }
        let text = if length == 0 {
            &[]
        } else {
            slice::from_raw_parts(source, length as usize)
        };
        let pattern = slice::from_raw_parts(needle, width as usize);
        let hits = slice::from_raw_parts_mut(buffer, capacity as usize);
        let check = || cancelled.is_some_and(|f| f(context) != 0);
        let result = if ignore_ascii_case != 0 {
            scan::<true>(text, pattern, &mut *resume, hits, check)
        } else {
            scan::<false>(text, pattern, &mut *resume, hits, check)
        };
        match result {
            Ok(n) => {
                *written = n as i32;
                0
            }
            Err(code) => code,
        }
    }))
    .unwrap_or(3)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn literal_batches_advance_and_preserve_nonoverlap() {
        let source = "aaaAAA".encode_utf16().collect::<Vec<_>>();
        let needle = [97u16; 2];
        let mut resume = 0;
        let mut buffer = [Hit::default()];
        for expected in [0, 2, 4] {
            assert_eq!(
                scan::<true>(&source, &needle, &mut resume, &mut buffer, || false),
                Ok(1)
            );
            assert_eq!(buffer[0].start, expected);
        }
        assert_eq!(resume, 6);
    }

    #[test]
    fn projection_maps_a_lemma_and_suppresses_duplicate_source_spans() {
        let bounds = [Bounds { start: 0, end: 3 }];
        let spans = [SearchSpan {
            source_start: 0,
            source_length: 3,
            search_start: 0,
            search_length: 6,
        }];
        let mut state = ProjectionState {
            cursor: 0,
            previous_start: -1,
            previous_end: -1,
        };
        let mut hits = [
            Hit {
                start: 0,
                end: 1,
                ..Hit::default()
            },
            Hit {
                start: 2,
                end: 3,
                ..Hit::default()
            },
        ];
        assert_eq!(project(&bounds, &spans, true, &mut state, &mut hits), 1);
        assert_eq!((hits[0].start, hits[0].end, hits[0].token_index), (0, 3, 0));
    }
}
