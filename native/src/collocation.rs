//! Per-document collocations. The host supplies dense word IDs, sentence numbers
//! and node token spans. A hit may have no tokens (a punctuation-only regex).
use std::ffi::c_void;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::slice;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Hit {
    start: i32,
    length: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct WordCounts {
    corpus: i64,
    unique: i64,
    windows: i64,
    sentences: i64,
    left: i64,
    right: i64,
    documents: i64,
}

fn initialized<T: Clone>(length: usize, initial: T) -> Result<Vec<T>, i32> {
    let mut values = Vec::new();
    values.try_reserve_exact(length).map_err(|_| 3)?;
    values.resize(length, initial);
    Ok(values)
}

fn collect(
    ids: &[u32],
    sentences: &[i32],
    hits: &[Hit],
    rows: &mut [WordCounts],
    left: usize,
    right: usize,
    respect_sentences: bool,
    research: bool,
    cancelled: impl Fn() -> bool,
) -> Result<i64, i32> {
    rows.fill(WordCounts::default());
    for (i, &id) in ids.iter().enumerate() {
        if i % 4096 == 0 && cancelled() {
            return Err(1);
        }
        rows.get_mut(id as usize).ok_or(2)?.corpus += 1;
    }
    if hits.is_empty() {
        return Ok(0);
    }
    // A stamp replaces one temporary hash set per hit. Reuse it below to
    // count sentences in source order after overlapping windows are combined.
    let mut stamps = initialized(rows.len(), -1i32)?;
    let mut exposed = initialized(ids.len(), 0u8)?;
    let mut node_tokens = 0;
    for (hit_id, hit) in hits.iter().enumerate() {
        if hit_id % 256 == 0 && cancelled() {
            return Err(1);
        }
        if hit.start < 0 || hit.length == 0 {
            continue;
        }
        if hit.length < 0 {
            return Err(2);
        }
        let start = hit.start as usize;
        let end = start + hit.length as usize;
        if end > ids.len() {
            return Err(2);
        }
        let sentence = sentences[start];
        if research && respect_sentences && sentences[end - 1] != sentence {
            continue;
        }
        node_tokens += i64::from(hit.length);
        for (is_left, range) in [
            (true, start.saturating_sub(left)..start),
            (false, end..(end + right).min(ids.len())),
        ] {
            for i in range {
                if i % 4096 == 4095 && cancelled() {
                    return Err(1);
                }
                if respect_sentences && sentences[i] != sentence {
                    continue;
                }
                let id = ids[i] as usize;
                let row = &mut rows[id];
                if is_left {
                    row.left += 1;
                } else {
                    row.right += 1;
                }
                if stamps[id] != hit_id as i32 {
                    stamps[id] = hit_id as i32;
                    row.windows += 1;
                }
                if exposed[i] == 0 {
                    exposed[i] = 1;
                    row.unique += 1;
                    row.documents = 1;
                }
            }
        }
    }
    if research {
        stamps.fill(-1);
        for (i, &id) in ids.iter().enumerate() {
            if i % 4096 == 0 && cancelled() {
                return Err(1);
            }
            if exposed[i] == 0 {
                continue;
            }
            let id = id as usize;
            if rows[id].sentences == 0 || stamps[id] != sentences[i] {
                stamps[id] = sentences[i];
                rows[id].sentences += 1;
            }
        }
    }
    Ok(node_tokens)
}

/// # Safety
/// Input arrays must be aligned and valid for their stated lengths. Output rows
/// and node count must be writable and disjoint from inputs and from each other.
/// The callback runs synchronously on the invoking thread and must not unwind.
#[no_mangle]
pub unsafe extern "C" fn fca_count_collocation(
    ids: *const u32,
    sentences: *const i32,
    token_count: u32,
    hits: *const Hit,
    hit_count: u32,
    rows: *mut WordCounts,
    word_count: u32,
    left: u32,
    right: u32,
    respect_sentences: u8,
    research: u8,
    node_tokens: *mut i64,
    is_cancelled: Option<extern "C" fn(*mut c_void) -> i32>,
    context: *mut c_void,
) -> i32 {
    if node_tokens.is_null()
        || !node_tokens.is_aligned()
        || left > 10000
        || right > 10000
        || respect_sentences > 1
        || research > 1
        || token_count > i32::MAX as u32
        || hit_count > i32::MAX as u32
        || word_count > token_count
        || (token_count != 0
            && (ids.is_null()
                || !ids.is_aligned()
                || sentences.is_null()
                || !sentences.is_aligned()))
        || (hit_count != 0 && (hits.is_null() || !hits.is_aligned()))
        || (word_count != 0 && (rows.is_null() || !rows.is_aligned()))
    {
        return 2;
    }
    let outcome = catch_unwind(AssertUnwindSafe(|| {
        let ids = if token_count == 0 {
            &[]
        } else {
            unsafe { slice::from_raw_parts(ids, token_count as usize) }
        };
        let sentences = if token_count == 0 {
            &[]
        } else {
            unsafe { slice::from_raw_parts(sentences, token_count as usize) }
        };
        let hits = if hit_count == 0 {
            &[]
        } else {
            unsafe { slice::from_raw_parts(hits, hit_count as usize) }
        };
        let rows = if word_count == 0 {
            &mut []
        } else {
            unsafe { slice::from_raw_parts_mut(rows, word_count as usize) }
        };
        let cancelled = || is_cancelled.is_some_and(|callback| callback(context) != 0);
        if cancelled() {
            return Err(1);
        }
        collect(
            ids,
            sentences,
            hits,
            rows,
            left as usize,
            right as usize,
            respect_sentences != 0,
            research != 0,
            cancelled,
        )
    }));
    match outcome {
        Ok(Ok(count)) => {
            unsafe {
                *node_tokens = count;
            }
            0
        }
        Ok(Err(status)) => status,
        Err(_) => 3,
    }
}

/// # Safety
/// `local` and `global_ids` must each contain `count` entries. `totals`
/// must identify a distinct writable buffer of `word_count` initialized rows.
/// Callers discard the in-flight corpus aggregate after cancellation or failure.
#[no_mangle]
pub unsafe extern "C" fn fca_merge_collocation(
    local: *const WordCounts,
    global_ids: *const u32,
    count: u32,
    totals: *mut WordCounts,
    word_count: u32,
    is_cancelled: Option<extern "C" fn(*mut c_void) -> i32>,
    context: *mut c_void,
) -> i32 {
    if count == 0 {
        return 0;
    }
    if count > word_count
        || local.is_null()
        || !local.is_aligned()
        || global_ids.is_null()
        || !global_ids.is_aligned()
        || totals.is_null()
        || !totals.is_aligned()
    {
        return 2;
    }
    let local = unsafe { slice::from_raw_parts(local, count as usize) };
    let mapping = unsafe { slice::from_raw_parts(global_ids, count as usize) };
    let totals = unsafe { slice::from_raw_parts_mut(totals, word_count as usize) };
    for (i, (row, &id)) in local.iter().zip(mapping).enumerate() {
        if i % 4096 == 0 && is_cancelled.is_some_and(|cb| cb(context) != 0) {
            return 1;
        }
        let Some(total) = totals.get_mut(id as usize) else {
            return 2;
        };
        total.corpus += row.corpus;
        total.unique += row.unique;
        total.windows += row.windows;
        total.sentences += row.sentences;
        total.left += row.left;
        total.right += row.right;
        total.documents += row.documents;
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn crossing_hits_and_overlap_keep_distinct_denominators() {
        let ids = [0, 1, 0, 1, 0, 1, 0];
        let sentences = [0, 0, 1, 1, 2, 2, 3];
        let hits = [
            Hit {
                start: 1,
                length: 1,
            },
            Hit {
                start: 3,
                length: 1,
            },
            Hit {
                start: 5,
                length: 1,
            },
        ];
        let mut rows = [WordCounts::default(); 2];
        assert_eq!(
            collect(
                &ids,
                &sentences,
                &hits,
                &mut rows,
                3,
                3,
                false,
                true,
                || false
            ),
            Ok(3)
        );
        let word = rows[0];
        assert_eq!(
            (
                word.left,
                word.right,
                word.windows,
                word.unique,
                word.sentences,
                word.corpus
            ),
            (5, 5, 3, 4, 4, 4)
        );
        let crossing = [Hit {
            start: 1,
            length: 2,
        }];
        assert_eq!(
            collect(
                &ids,
                &sentences,
                &crossing,
                &mut rows,
                2,
                2,
                true,
                true,
                || false
            ),
            Ok(0)
        );
        assert_eq!(
            collect(
                &ids,
                &sentences,
                &crossing,
                &mut rows,
                2,
                2,
                true,
                false,
                || false
            ),
            Ok(2)
        );
        assert_eq!(rows[0].left, 1);
    }
}
