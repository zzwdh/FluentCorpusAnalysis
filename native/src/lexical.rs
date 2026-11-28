#[path = "lexical_models.rs"]
mod models;
use models::{Jieba, Lexicon};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::{slice, str};

#[repr(C)]
pub struct ByteBlock {
    data: *const u8,
    length: usize,
}

fn lemma(lexicons: &[Lexicon; 4], word: &str) -> Option<&'static str> {
    const VERBS: &[(&str, &str)] = &[
        ("s", ""),
        ("ies", "y"),
        ("es", "e"),
        ("es", ""),
        ("ed", "e"),
        ("ed", ""),
        ("ing", "e"),
        ("ing", ""),
    ];
    const NOUNS: &[(&str, &str)] = &[
        ("s", ""),
        ("ses", "s"),
        ("xes", "x"),
        ("zes", "z"),
        ("ches", "ch"),
        ("shes", "sh"),
        ("men", "man"),
        ("ies", "y"),
    ];
    const ADJECTIVES: &[(&str, &str)] = &[("er", ""), ("est", ""), ("er", "e"), ("est", "e")];
    for lexicon in lexicons {
        if let Some(base) = lexicon.exception(word) {
            return Some(base);
        }
    }
    for (lexicon, rules) in lexicons.iter().zip([VERBS, NOUNS, ADJECTIVES, &[]]) {
        if lexicon.base(word).is_some() {
            return None;
        }
        for &(suffix, replacement) in rules {
            if let Some(root) = word.strip_suffix(suffix).filter(|root| !root.is_empty()) {
                if replacement.is_empty() {
                    if let Some(base) = lexicon.base(root) {
                        return Some(base);
                    }
                } else {
                    let mut candidate = String::with_capacity(root.len() + replacement.len());
                    candidate.push_str(root);
                    candidate.push_str(replacement);
                    if let Some(base) = lexicon.base(&candidate) {
                        return Some(base);
                    }
                }
            }
        }
    }
    None
}

/// # Safety
/// word points to length lowercase ASCII UTF-16 units. The returned UTF-8 slice, when
/// nonempty, borrows the immutable process-lifetime WordNet dictionary.
#[no_mangle]
pub unsafe extern "C" fn fca_wordnet_lemma(
    word: *const u16,
    length: i32,
    result: *mut ByteBlock,
) -> i32 {
    if word.is_null() || length <= 0 || result.is_null() {
        return 2;
    }
    catch_unwind(AssertUnwindSafe(|| unsafe {
        *result = ByteBlock {
            data: std::ptr::null(),
            length: 0,
        };
        let lexicons = models::wordnet();
        let input = slice::from_raw_parts(word, length as usize);
        let mut small = [0u8; 64];
        let mut large = Vec::new();
        let bytes: &mut [u8] = if input.len() <= small.len() {
            &mut small[..input.len()]
        } else {
            if large.try_reserve_exact(input.len()).is_err() {
                return 3;
            }
            large.resize(input.len(), 0);
            &mut large
        };
        for (dst, &unit) in bytes.iter_mut().zip(input) {
            if !(97..=122).contains(&unit) {
                return 2;
            }
            *dst = unit as u8;
        }
        if let Some(base) = lemma(lexicons, str::from_utf8_unchecked(bytes)) {
            *result = ByteBlock {
                data: base.as_ptr(),
                length: base.len(),
            };
        }
        0
    }))
    .unwrap_or(3)
}

// Accurate-mode Han segmentation using the dictionary and model embedded by Faithlife.JiebaNet.Segmenter 0.1.1.
// The predecessor order and tie rules follow the upstream implementation (MIT, andersc and Faithlife).
const FLOOR: f64 = -3.14e100;
const START: [f64; 4] = [-0.26268660809250016, FLOOR, FLOOR, -1.4652633398537678];
const PREV: [[usize; 2]; 4] = [[2, 3], [1, 0], [0, 1], [3, 2]]; // B, M, E, S

impl Jieba {
    fn contains(&self, word: &[u16]) -> bool {
        let mut node = 0;
        for unit in word {
            let Some(next) = self.child(node, *unit) else {
                return false;
            };
            node = next;
        }
        self.score(node).is_some()
    }

    fn split_buffer(
        &self,
        text: &[u16],
        base: usize,
        ends: &mut Vec<i32>,
        cancel: &impl Fn() -> bool,
    ) -> Result<(), i32> {
        if text.is_empty() {
            return Ok(());
        }
        if text.len() == 1 || self.contains(text) {
            for i in 0..text.len() {
                ends.push((base + i + 1) as i32);
            }
            return Ok(());
        }
        let mut scores = START;
        for state in 0..4 {
            scores[state] += self.emission(state, text[0]);
        }
        let mut back = vec![[0u8; 4]; text.len()];
        for i in 1..text.len() {
            if i % 4096 == 0 && cancel() {
                return Err(1);
            }
            let old = scores;
            for state in 0..4 {
                let emission = self.emission(state, text[i]);
                let [p, q] = PREV[state];
                let a = old[p] + self.transition(p, state) + emission;
                let b = old[q] + self.transition(q, state) + emission;
                let (parent, score) = if a > b { (p, a) } else { (q, b) };
                back[i][state] = parent as u8;
                scores[state] = score;
            }
        }
        let mut states = vec![0u8; text.len()];
        let mut state = if scores[2] < scores[3] { 3 } else { 2 };
        for i in (0..text.len()).rev() {
            states[i] = state as u8;
            state = back[i][state] as usize;
        }
        // The upstream output ends each word at E or S.
        for (i, state) in states.into_iter().enumerate() {
            if state == 2 || state == 3 {
                ends.push((base + i + 1) as i32);
            }
        }
        Ok(())
    }

    fn cut_block(
        &self,
        text: &[u16],
        base: usize,
        ends: &mut Vec<i32>,
        cancel: &impl Fn() -> bool,
    ) -> Result<(), i32> {
        let mut route = vec![(0.0, 0usize); text.len() + 1];
        for i in (0..text.len()).rev() {
            if i % 4096 == 0 && cancel() {
                return Err(1);
            }
            let mut node = 0;
            let mut best = (f64::NEG_INFINITY, i + 1);
            for j in i..text.len() {
                let Some(next) = self.child(node, text[j]) else {
                    break;
                };
                node = next;
                if let Some(weight) = self.score(node) {
                    let candidate = weight + route[j + 1].0;
                    if candidate > best.0 {
                        best = (candidate, j + 1);
                    }
                }
            }
            if best.0 == f64::NEG_INFINITY {
                best.0 = self.fallback + route[i + 1].0;
            }
            route[i] = best;
        }
        let mut at = 0;
        let mut singleton_start = 0;
        while at < text.len() {
            let end = route[at].1;
            if end > at + 1 {
                self.split_buffer(
                    &text[singleton_start..at],
                    base + singleton_start,
                    ends,
                    cancel,
                )?;
                ends.push((base + end) as i32);
                singleton_start = end;
            }
            at = end;
        }
        self.split_buffer(
            &text[singleton_start..],
            base + singleton_start,
            ends,
            cancel,
        )
    }
}

/// # Safety
/// Input is one Han run. ends has room for length i32 entries, written is a separate valid output.
/// The cancellation callback executes synchronously on the caller's thread.
#[no_mangle]
pub unsafe extern "C" fn fca_jieba_cut(
    text: *const u16,
    length: i32,
    ends: *mut i32,
    written: *mut i32,
    cancelled: Option<extern "C" fn(*mut std::ffi::c_void) -> i32>,
    context: *mut std::ffi::c_void,
) -> i32 {
    if length < 0 || written.is_null() || (length > 0 && (text.is_null() || ends.is_null())) {
        return 2;
    }
    catch_unwind(AssertUnwindSafe(|| unsafe {
        *written = 0;
        if length == 0 {
            return 0;
        }
        let jieba = models::jieba();
        let body = slice::from_raw_parts(text, length as usize);
        let stop = || cancelled.is_some_and(|f| f(context) != 0);
        let mut output = Vec::new();
        let mut start = 0;
        while start < body.len() {
            if stop() {
                return 1;
            }
            if (0x4e00..=0x9fd5).contains(&body[start]) {
                let mut end = start + 1;
                while end < body.len() && (0x4e00..=0x9fd5).contains(&body[end]) {
                    end += 1;
                }
                if let Err(code) = jieba.cut_block(&body[start..end], start, &mut output, &stop) {
                    return code;
                }
                start = end;
            } else {
                // RegexChineseDefault rejects this unit. Faithlife CutIt emits each remaining UTF-16 char.
                start += 1;
                output.push(start as i32);
            }
        }
        if output.len() > body.len() {
            return 3;
        }
        std::ptr::copy_nonoverlapping(output.as_ptr(), ends, output.len());
        *written = output.len() as i32;
        0
    }))
    .unwrap_or(3)
}

#[repr(C)]
pub struct TrieNode {
    first: u32,
    count: u32,
    terminal: u32,
}
#[repr(C)]
pub struct TrieEdge {
    unit: u32,
    child: u32,
}
#[repr(C)]
pub struct CustomMatch {
    start: i32,
    length: i32,
}

/// # Safety
/// Nodes and edges are the validated, immutable breadth-first projection of the host trie.
/// Each node's edge interval is sorted by UTF-16 unit. Output has room for length matches.
#[no_mangle]
pub unsafe extern "C" fn fca_custom_chinese(
    text: *const u16,
    length: i32,
    nodes: *const TrieNode,
    node_count: i32,
    edges: *const TrieEdge,
    edge_count: i32,
    matches: *mut CustomMatch,
    written: *mut i32,
    cancelled: Option<extern "C" fn(*mut std::ffi::c_void) -> i32>,
    context: *mut std::ffi::c_void,
) -> i32 {
    if length < 0
        || node_count <= 0
        || edge_count < 0
        || nodes.is_null()
        || written.is_null()
        || (length > 0 && (text.is_null() || matches.is_null()))
        || (edge_count > 0 && edges.is_null())
    {
        return 2;
    }
    catch_unwind(AssertUnwindSafe(|| unsafe {
        *written = 0;
        if length == 0 {
            return 0;
        }
        let text = slice::from_raw_parts(text, length as usize);
        let nodes = slice::from_raw_parts(nodes, node_count as usize);
        let edges = if edge_count == 0 {
            &[]
        } else {
            slice::from_raw_parts(edges, edge_count as usize)
        };
        let stop = || cancelled.is_some_and(|f| f(context) != 0);
        let mut at = 0;
        let mut probes = 0usize;
        while at < text.len() {
            let mut best = 0;
            let mut node = 0;
            for (k, &unit) in text[at..].iter().enumerate() {
                if probes % 4096 == 0 && stop() {
                    return 1;
                }
                probes = probes.wrapping_add(1);
                let n = &nodes[node];
                let children = &edges[n.first as usize..n.first as usize + n.count as usize];
                let Ok(edge) = children.binary_search_by_key(&(unit as u32), |edge| edge.unit)
                else {
                    break;
                };
                node = children[edge].child as usize;
                if nodes[node].terminal != 0 {
                    best = k + 1;
                }
            }
            if best > 0 {
                *matches.add(*written as usize) = CustomMatch {
                    start: at as i32,
                    length: best as i32,
                };
                *written += 1;
                at += best;
            } else {
                let pair = (0xd800..=0xdbff).contains(&text[at])
                    && text
                        .get(at + 1)
                        .is_some_and(|v| (0xdc00..=0xdfff).contains(v));
                at += if pair { 2 } else { 1 };
            }
        }
        0
    }))
    .unwrap_or(3)
}
