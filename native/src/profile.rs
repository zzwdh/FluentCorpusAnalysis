use crate::{CANCELLED, FAILED, INVALID};
use std::ffi::c_void;
use std::collections::HashMap;
use crate::tokenizer::{fca_token_page, Span};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::slice;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct ProfileWord {
    frequency: i32,
    sentence_range: i32,
    last_sentence: i32,
    last_segment: u32,
}

#[repr(C)]
#[derive(Default)]
pub struct ProfileSummary {
    sentences: i32,
    segments: i32,
    segment_type_sum: i32,
}

#[derive(Default)]
struct ProfileState {
    summary: ProfileSummary,
    last_sentence: Option<i32>,
    segment_tokens: u32,
    segment_types: i32,
}

impl ProfileState {
    fn observe(&mut self, word: &mut ProfileWord, sentence: i32, segment_size: u32) {
        word.frequency += 1;
        if segment_size == 0 {
            return;
        }
        if self.last_sentence != Some(sentence) {
            self.last_sentence = Some(sentence);
            self.summary.sentences += 1;
        }
        if word.frequency == 1 || sentence != word.last_sentence {
            word.last_sentence = sentence;
            word.sentence_range += 1;
        }
        let segment = self.summary.segments as u32 + 1;
        if word.last_segment != segment {
            word.last_segment = segment;
            self.segment_types += 1;
        }
        self.segment_tokens += 1;
        if self.segment_tokens == segment_size {
            self.summary.segment_type_sum += self.segment_types;
            self.summary.segments += 1;
            self.segment_tokens = 0;
            self.segment_types = 0;
        }
    }
}

fn count_profile(
    ids: &[u32],
    sentences: &[i32],
    words: &mut [ProfileWord],
    segment_size: u32,
    cancelled: impl Fn() -> bool,
) -> Result<ProfileSummary, i32> {
    let mut state = ProfileState::default();
    for (i, &id) in ids.iter().enumerate() {
        if i & 4095 == 0 && cancelled() {
            return Err(CANCELLED);
        }
        let word = words.get_mut(id as usize).ok_or(INVALID)?;
        state.observe(word, if segment_size == 0 { 0 } else { sentences[i] }, segment_size);
    }
    Ok(state.summary)
}

#[repr(C)]
pub struct SourceWord {
    start: i32,
    length: i32,
    counts: ProfileWord,
}

#[repr(C)]
#[derive(Default)]
pub struct SourceProfile {
    rows: *mut SourceWord,
    types: usize,
    tokens: i32,
    summary: ProfileSummary,
}

extern "C" fn unused_unicode_category(_: u32) -> u8 { 0 }

// The caller has already folded ASCII case when needed. Keys borrow the source;
// only one span and accumulator survive per distinct word.
fn count_ascii_source(
    text: &[u16], punctuation: u8, segment_size: u32, sorted: bool,
    cancel: Option<extern "C" fn(usize) -> i32>, ctx: usize,
) -> Result<SourceProfile, i32> {
    let mut words: Vec<SourceWord> = Vec::new();
    let mut ids: HashMap<&[u16], usize> = HashMap::new();
    let mut state = ProfileState::default();
    let (mut offset, mut sentence, mut tokens) = (0, 0, 0);
    let mut page = [Span::default(); 512];
    while offset < text.len() as i32 {
        let n = unsafe { fca_token_page(text.as_ptr(), text.len() as i32, &mut offset, &mut sentence,
            punctuation, unused_unicode_category, cancel, ctx, page.as_mut_ptr(), page.len() as i32) };
        if n < 0 { return Err(-n); }
        tokens += n;
        for span in &page[..n as usize] {
            let key = &text[span.start as usize..(span.start + span.length) as usize];
            let id = ids.entry(key).or_insert_with(|| {
                let id = words.len();
                words.push(SourceWord { start: span.start, length: span.length, counts: ProfileWord::default() });
                id
            });
            state.observe(&mut words[*id].counts, span.sentence, segment_size);
        }
    }
    drop(ids);
    if sorted {
        words.sort_unstable_by(|a,b| b.counts.frequency.cmp(&a.counts.frequency).then_with(|| {
            let range = |w: &SourceWord| w.start as usize..(w.start + w.length) as usize;
            text[range(a)].cmp(&text[range(b)])
        }));
    }
    if cancel.is_some_and(|f| f(ctx) != 0) { return Err(CANCELLED); }
    let types = words.len();
    let rows = if types == 0 { std::ptr::null_mut() } else { Box::into_raw(words.into_boxed_slice()) as *mut SourceWord };
    Ok(SourceProfile { rows, types, tokens, summary: state.summary })
}

/// # Safety
/// text is an aligned buffer of length UTF-16 ASCII code units, and out is an
/// exclusive, aligned result with no live allocation. The callback must not unwind.
#[no_mangle]
pub unsafe extern "C" fn fca_profile_ascii_source(
    text: *const u16, len: i32, punctuation: u8, segment_size: u32, sorted: u8,
    cancel: Option<extern "C" fn(usize) -> i32>, ctx: usize, out: *mut SourceProfile,
) -> i32 {
    if out.is_null() || !out.is_aligned() { return INVALID; }
    unsafe { out.write(SourceProfile::default()) };
    if len < 0 || (len != 0 && (text.is_null() || !text.is_aligned()))
        || punctuation > 1 || sorted > 1 || segment_size > 1_000_000 { return INVALID; }
    let text = if len == 0 { &[] } else { unsafe { slice::from_raw_parts(text, len as usize) } };
    match catch_unwind(AssertUnwindSafe(|| count_ascii_source(text, punctuation, segment_size, sorted != 0, cancel, ctx))) {
        Ok(Ok(result)) => { unsafe { out.write(result) }; 0 }
        Ok(Err(status)) => status,
        Err(_) => FAILED,
    }
}

/// # Safety
/// Pass the original result from fca_profile_ascii_source, or an empty result.
#[no_mangle]
pub unsafe extern "C" fn fca_free_source_profile(out: *mut SourceProfile) {
    if out.is_null() { return; }
    let result = unsafe { out.replace(SourceProfile::default()) };
    if !result.rows.is_null() {
        drop(unsafe { Box::from_raw(std::ptr::slice_from_raw_parts_mut(result.rows, result.types)) });
    }
}

/// # Safety
/// Nonempty inputs are aligned and readable for count elements; words is an
/// exclusive, aligned, zero-initialized array with word_count elements. The
/// summary is writable and disjoint. Output is valid only on success.
#[no_mangle]
pub unsafe extern "C" fn fca_profile_document(
    ids: *const u32,
    sentences: *const i32,
    count: usize,
    words: *mut ProfileWord,
    word_count: usize,
    segment_size: u32,
    summary: *mut ProfileSummary,
    is_cancelled: Option<extern "C" fn(*mut c_void) -> i32>,
    context: *mut c_void,
) -> i32 {
    if count > i32::MAX as usize
        || word_count > count
        || segment_size > 1_000_000
        || summary.is_null()
        || !summary.is_aligned()
        || (count != 0 && (ids.is_null() || !ids.is_aligned()))
        || (count != 0 && segment_size != 0 && (sentences.is_null() || !sentences.is_aligned()))
        || (word_count != 0 && (words.is_null() || !words.is_aligned()))
    {
        return INVALID;
    }
    match catch_unwind(AssertUnwindSafe(|| {
        let ids = if count == 0 {
            &[]
        } else {
            unsafe { slice::from_raw_parts(ids, count) }
        };
        let sentences = if count == 0 || segment_size == 0 {
            &[]
        } else {
            unsafe { slice::from_raw_parts(sentences, count) }
        };
        let words = if word_count == 0 {
            &mut []
        } else {
            unsafe { slice::from_raw_parts_mut(words, word_count) }
        };
        let cancelled = || is_cancelled.is_some_and(|callback| callback(context) != 0);
        let result = count_profile(ids, sentences, words, segment_size, cancelled)?;
        if cancelled() {
            return Err(CANCELLED);
        }
        unsafe { summary.write(result) };
        Ok(())
    })) {
        Ok(Ok(())) => 0,
        Ok(Err(status)) => status,
        Err(_) => FAILED,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn source_profile_cancels_and_releases_owned_rows() {
        extern "C" fn cancelled(_: usize) -> i32 { 1 }
        let text: Vec<_> = "b a b!".encode_utf16().collect();
        let mut output = SourceProfile::default();
        unsafe {
            assert_eq!(fca_profile_ascii_source(text.as_ptr(), 6, 1, 2, 1, Some(cancelled), 0, &mut output), CANCELLED);
            assert!(output.rows.is_null());
            assert_eq!(fca_profile_ascii_source(text.as_ptr(), 6, 1, 2, 1, None, 0, &mut output), 0);
            assert_eq!((output.tokens, output.types, output.summary.segments), (4, 3, 2));
            let rows = slice::from_raw_parts(output.rows, output.types);
            let identities: Vec<_> = rows.iter().map(|w| String::from_utf16(&text[w.start as usize..(w.start + w.length) as usize]).unwrap()).collect();
            assert_eq!(identities, ["b", "!", "a"]);
            fca_free_source_profile(&mut output);
            assert!(output.rows.is_null());
            fca_free_source_profile(&mut output);
        }
    }

    #[test]
    fn counts_frequency_sentence_ranges_and_complete_segments() {
        let mut words = [ProfileWord::default(); 3];
        let summary =
            count_profile(&[0, 0, 2, 1, 0], &[0, 0, 0, 3, 3], &mut words, 2, || false).unwrap();
        assert_eq!(
            (
                summary.sentences,
                summary.segments,
                summary.segment_type_sum
            ),
            (2, 2, 3)
        );
        assert_eq!((words[0].frequency, words[0].sentence_range), (3, 2));
    }

    #[test]
    fn rejects_unknown_ids_and_checks_cancellation() {
        let mut words = [ProfileWord::default()];
        assert!(matches!(
            count_profile(&[9], &[0], &mut words, 0, || false),
            Err(INVALID)
        ));
        assert!(matches!(
            count_profile(&[0], &[0], &mut words, 2, || true),
            Err(CANCELLED)
        ));
    }
}
