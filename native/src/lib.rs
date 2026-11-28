mod kwic;
mod research_batch;
mod position_index;
mod import_text;
mod postings;
mod frequency_writer;
mod statistics;
mod lexical;
mod tokenizer;
mod lookup;
mod sequences;
mod search;
mod profile;
mod collocation;
use std::collections::hash_map::Entry;
use std::collections::HashMap;
use std::ffi::c_void;
use std::mem::size_of;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::{ptr, slice};

const CANCELLED: i32 = 1;
const INVALID: i32 = 2;
const FAILED: i32 = 3;

#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct NgramRow {
    ids: [u32; 5],
    sentence_range: i32,
    frequency: i64,
}

#[repr(C)]
pub struct NgramResult {
    rows: *mut NgramRow,
    row_count: usize,
    population: i64,
}

impl NgramResult {
    fn empty() -> Self {
        Self { rows: ptr::null_mut(), row_count: 0, population: 0 }
    }
}

struct CounterLocation {
    row: usize,
    last_sentence: i32,
}

// Preserve first-occurrence order. The host applies its ordinal display ordering
// after merging documents in source order.
fn count_ngrams<const N: usize>(
    ids: &[u32],
    sentences: &[i32],
    allowed: &[u8],
    respect_sentences: bool,
    cancelled: impl Fn() -> bool,
) -> Result<(Vec<NgramRow>, i64), i32> {
    let mut counters: HashMap<[u32; N], CounterLocation> = HashMap::new();
    let mut rows: Vec<NgramRow> = Vec::new();
    let mut population = 0;
    if cancelled() {
        return Err(CANCELLED);
    }
    for (start, window) in ids.windows(N).enumerate() {
        if start % 4096 == 4095 && cancelled() {
            return Err(CANCELLED);
        }
        let sentence = sentences[start];
        if respect_sentences && sentence != sentences[start + N - 1] {
            continue;
        }
        population += 1;
        if allowed[start..start + N].contains(&0) {
            continue;
        }
        let key: [u32; N] = window.try_into().expect("windows have the chosen width");
        if counters.len() == counters.capacity() {
            counters.try_reserve(1).map_err(|_| FAILED)?;
        }
        match counters.entry(key) {
            Entry::Occupied(mut entry) => {
                let location = entry.get_mut();
                let row = &mut rows[location.row];
                row.frequency += 1;
                if location.last_sentence != sentence {
                    row.sentence_range += 1;
                    location.last_sentence = sentence;
                }
            }
            Entry::Vacant(entry) => {
                rows.try_reserve(1).map_err(|_| FAILED)?;
                entry.insert(CounterLocation { row: rows.len(), last_sentence: sentence });
                let mut row_ids = [0; 5];
                row_ids[..N].copy_from_slice(&key);
                rows.push(NgramRow {
                    ids: row_ids,
                    sentence_range: 1,
                    frequency: 1,
                });
            }
        }
    }
    Ok((rows, population))
}

#[no_mangle]
pub extern "C" fn fca_engine_abi_version() -> u32 {
    5
}

/// # Safety
/// Inputs must point to aligned, initialized, read-only arrays of `count`
/// elements for the duration of the call. Empty inputs may be null.
/// `out` must be writable, aligned, disjoint from the inputs, and contain
/// no live native allocation. A callback must not unwind or mutate inputs.
#[no_mangle]
pub unsafe extern "C" fn fca_count_ngrams(
    ids: *const u32,
    sentences: *const i32,
    allowed: *const u8,
    count: usize,
    width: u8,
    respect_sentence_boundaries: u8,
    is_cancelled: Option<extern "C" fn(*mut c_void) -> i32>,
    context: *mut c_void,
    out: *mut NgramResult,
) -> i32 {
    if out.is_null() || !out.is_aligned() {
        return INVALID;
    }
    unsafe { out.write(NgramResult::empty()) };
    if count > i32::MAX as usize || count > isize::MAX as usize / size_of::<u32>()
        || respect_sentence_boundaries > 1
        || (count != 0 && (ids.is_null() || sentences.is_null() || allowed.is_null()
            || !ids.is_aligned() || !sentences.is_aligned()))
    {
        return INVALID;
    }
    let outcome = catch_unwind(AssertUnwindSafe(|| {
        let (ids, sentences, allowed) = if count == 0 {
            (&[][..], &[][..], &[][..])
        } else {
            unsafe {
                (slice::from_raw_parts(ids, count), slice::from_raw_parts(sentences, count),
                 slice::from_raw_parts(allowed, count))
            }
        };
        let cancelled = || is_cancelled.is_some_and(|callback| callback(context) != 0);
        let respect = respect_sentence_boundaries != 0;
        let (rows, population) = match width {
            2 => count_ngrams::<2>(ids, sentences, allowed, respect, cancelled),
            3 => count_ngrams::<3>(ids, sentences, allowed, respect, cancelled),
            4 => count_ngrams::<4>(ids, sentences, allowed, respect, cancelled),
            5 => count_ngrams::<5>(ids, sentences, allowed, respect, cancelled),
            _ => Err(INVALID),
        }?;
        if cancelled() {
            return Err(CANCELLED);
        }
        let row_count = rows.len();
        let rows = if row_count == 0 { ptr::null_mut() }
            else { Box::into_raw(rows.into_boxed_slice()) as *mut NgramRow };
        Ok(NgramResult { rows, row_count, population })
    }));
    match outcome {
        Ok(Ok(result)) => { unsafe { out.write(result) }; 0 }
        Ok(Err(status)) => status,
        Err(_) => FAILED,
    }
}

/// # Safety
/// Pass the original result from this library or an empty result. No other
/// copies may free the buffer or access it after this call.
#[no_mangle]
pub unsafe extern "C" fn fca_free_ngrams(result: *mut NgramResult) {
    if result.is_null() {
        return;
    }
    let owned = unsafe { result.replace(NgramResult::empty()) };
    if !owned.rows.is_null() {
        let slice = ptr::slice_from_raw_parts_mut(owned.rows, owned.row_count);
        drop(unsafe { Box::from_raw(slice) });
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn supports_every_width_with_correct_abi_and_trailing_slots() {
        assert_eq!(fca_engine_abi_version(), 5);
        assert_eq!(size_of::<NgramRow>(), 32);
        assert_eq!(std::mem::offset_of!(NgramRow, frequency), 24);
        let ids = [2u32, 4, 6, 8, 10, 2, 4, 6, 8, 10];
        let sentences = [0, 0, 0, 0, 0, 1, 1, 1, 1, 1];
        for n in 2..=5 {
            let mut out = NgramResult::empty();
            unsafe {
                assert_eq!(0, fca_count_ngrams(ids.as_ptr(), sentences.as_ptr(), [1; 10].as_ptr(),
                    ids.len(), n as u8, 1, None, ptr::null_mut(), &mut out));
                assert_eq!(out.row_count, 6 - n);
                assert_eq!(out.population, (2 * (6 - n)) as i64);
                let rows = slice::from_raw_parts(out.rows, out.row_count);
                for (index, row) in rows.iter().enumerate() {
                    assert_eq!(&row.ids[..n], &ids[index..index + n]);
                    assert!(row.ids[n..].iter().all(|&value| value == 0));
                    assert_eq!(row.sentence_range, 2);
                    assert_eq!(row.frequency, 2);
                }
                fca_free_ngrams(&mut out);
            }
        }
        for n in [0, 1, 6, 255] {
            let mut out = NgramResult::empty();
            assert_eq!(INVALID, unsafe { fca_count_ngrams(ptr::null(), ptr::null(), ptr::null(),
                0, n, 1, None, ptr::null_mut(), &mut out) });
            assert!(out.rows.is_null());
        }
    }

    #[test]
    fn preserves_first_occurrence_and_counts_sentence_ranges() {
        let ids = [3, 4, 3, 4, 3, 4, 3, 4, 3, 4];
        let sentences = [0, 0, 0, 0, 0, 1, 1, 1, 1, 1];
        let (rows, population) = count_ngrams::<3>(&ids, &sentences, &[1; 10], false, || false).unwrap();
        assert_eq!(population, 8);
        assert_eq!(rows, vec![
            NgramRow { ids: [3, 4, 3, 0, 0], frequency: 4, sentence_range: 2 },
            NgramRow { ids: [4, 3, 4, 0, 0], frequency: 4, sentence_range: 2 },
        ]);
    }

    #[test]
    fn counts_population_before_stopword_filter_and_after_sentence_check() {
        let ids = [7; 10];
        let sentences = [0, 0, 0, 0, 0, 1, 1, 1, 1, 1];
        let allowed = [1, 1, 0, 1, 1, 1, 1, 1, 1, 1];
        let (rows, population) = count_ngrams::<3>(&ids, &sentences, &allowed, true, || false).unwrap();
        assert_eq!(population, 6);
        assert_eq!(rows, vec![NgramRow { ids: [7, 7, 7, 0, 0], frequency: 3, sentence_range: 1 }]);
    }

    #[test]
    fn short_and_completely_filtered_documents() {
        for length in 0..3 {
            let (rows, population) = count_ngrams::<3>(&[0; 2][..length], &[0; 2][..length],
                &[1; 2][..length], false, || false).unwrap();
            assert!(rows.is_empty());
            assert_eq!(population, 0);
        }
        let (rows, population) = count_ngrams::<3>(&[0; 5], &[0; 5], &[0; 5], false, || false).unwrap();
        assert!(rows.is_empty());
        assert_eq!(population, 3);
    }

    #[test]
    fn ffi_ownership_and_empty_results() {
        let ids = [6, 8, 7];
        let mut out = NgramResult::empty();
        unsafe {
            assert_eq!(0, fca_count_ngrams(ids.as_ptr(), [0; 3].as_ptr(), [1; 3].as_ptr(), 3, 3,
                0, None, ptr::null_mut(), &mut out));
            assert_eq!(out.row_count, 1);
            assert_eq!(out.population, 1);
            assert_eq!((*out.rows).ids[0], 6);
            fca_free_ngrams(&mut out);
            assert!(out.rows.is_null());
            assert_eq!(out.row_count, 0);
            assert_eq!(out.population, 0);
            fca_free_ngrams(&mut out);
            assert_eq!(0, fca_count_ngrams(ptr::null(), ptr::null(), ptr::null(), 0, 3, 1, None,
                ptr::null_mut(), &mut out));
            assert!(out.rows.is_null());
            assert_eq!(INVALID, fca_count_ngrams(ptr::null(), ptr::null(), ptr::null(), 3, 3, 0,
                None, ptr::null_mut(), &mut out));
            assert!(out.rows.is_null());
        }
    }

    #[test]
    fn ffi_observes_mid_scan_cancellation_and_discards_partial_aggregates() {
        extern "C" fn cancel_on_second_check(context: *mut c_void) -> i32 {
            let calls = unsafe { &mut *context.cast::<usize>() };
            *calls += 1;
            i32::from(*calls > 1)
        }
        let ids = vec![1; 10_000];
        let sentences = vec![0; ids.len()];
        let allowed = vec![1; ids.len()];
        let mut calls = 0usize;
        let mut out = NgramResult::empty();
        assert_eq!(CANCELLED, unsafe { fca_count_ngrams(ids.as_ptr(), sentences.as_ptr(), allowed.as_ptr(),
            ids.len(), 3, 1, Some(cancel_on_second_check), (&mut calls as *mut usize).cast(), &mut out) });
        assert_eq!(calls, 2);
        assert!(out.rows.is_null());
        assert_eq!(out.population, 0);
    }
}
