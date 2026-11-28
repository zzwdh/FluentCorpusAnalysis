use std::{cmp::Ordering, slice};

#[repr(C)]
pub struct Rank { row: i32, first: i32, second: i32, third: i32, document: i32, start: i32 }

/// Sort numeric collation ranks, preserving source order for ties. The caller
/// obtains ranks from the user's .NET culture and owns the array.
#[no_mangle]
pub unsafe extern "C" fn fca_kwic_sort(ranks: *mut Rank, count: i32, descending: u8) -> i32 {
    if count == 0 { return 0; }
    if ranks.is_null() || !ranks.is_aligned() || count < 0 { return 2; }
    let ranks = slice::from_raw_parts_mut(ranks, count as usize);
    ranks.sort_unstable_by(|a, b| {
        let primary = (a.first, a.second, a.third).cmp(&(b.first, b.second, b.third));
        if primary == Ordering::Equal {
            (a.document, a.start, a.row).cmp(&(b.document, b.start, b.row))
        } else if descending != 0 { primary.reverse() } else { primary }
    });
    0
}

#[repr(C)]
pub struct Bounds { start: i32, end: i32 }

#[repr(C)]
pub struct Hit {
    start: i32, length: i32, left_word_end: i32, right_word_start: i32,
    context_start: i32, context_end: i32, neighbours: i32,
}

/// All offsets refer to the supplied immutable UTF-16 source, including substring
/// matches inside a token. The two word indices exclude partially covered tokens.
#[no_mangle]
pub unsafe extern "C" fn fca_kwic_contexts(text: *const u16, length: i32, tokens: *const Bounds,
    n: i32, hits: *mut Hit, count: i32, context: i32, chars: u8) -> i32 {
    if count == 0 { return 0; }
    if length <= 0 || n < 0 || count < 0 || context < 0 || text.is_null() || hits.is_null()
        || (n > 0 && tokens.is_null()) { return 2; }
    let text = slice::from_raw_parts(text, length as usize);
    let tokens = if n == 0 { &[] } else { slice::from_raw_parts(tokens, n as usize) };
    for hit in slice::from_raw_parts_mut(hits, count as usize) {
        if hit.start < 0 || hit.length <= 0 || hit.start > length - hit.length { return 2; }
        let end = hit.start + hit.length;
        let left = tokens.partition_point(|t| t.end <= hit.start);
        let right = tokens.partition_point(|t| t.start < end);
        hit.left_word_end = left as i32;
        hit.right_word_start = right as i32;
        hit.neighbours = ((left.min(32) as i32) << 8) | ((tokens.len() - right).min(32) as i32);
        if chars != 0 {
            let mut a = (hit.start - context).max(0);
            let mut b = end.saturating_add(context).min(length);
            if a > 0 && (0xdc00..=0xdfff).contains(&text[a as usize]) { a -= 1; }
            if b < length && (0xdc00..=0xdfff).contains(&text[b as usize]) { b += 1; }
            hit.context_start = a;
            hit.context_end = b;
        } else {
            hit.context_start = if left > 0 && context > 0 { tokens[left.saturating_sub(context as usize)].start } else { hit.start };
            hit.context_end = if right < tokens.len() && context > 0 { tokens[(right + context as usize).min(tokens.len()) - 1].end } else { end };
        }
    }
    0
}
