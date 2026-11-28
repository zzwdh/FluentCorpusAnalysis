// Whole-word ASCII literal alternatives share a failure-linked trie. Each pattern
// consumes its own raw non-overlapping matches before token-boundary projection.
use std::collections::{HashMap, HashSet, VecDeque};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::{ptr, slice};

#[repr(C)]
pub struct Clause { offset: i32, len: i32, left: i32, right: i32, exclude: i32, cap: i32 }
#[repr(C)]
pub struct Token { start: i32, end: i32, sentence: i32 }
#[repr(C)]
#[derive(Copy,Clone,Hash,Eq,PartialEq,Ord,PartialOrd)]
pub struct Hit { first: i32, last: i32 }
#[derive(Default)]
struct State { edges: HashMap<u8,usize>, failure: usize, outputs: Vec<usize> }
fn space(v: u8) -> bool { v == 32 || (9..=13).contains(&v) }

fn scan(source: &[u16], tokens: &[Token], patterns: &[u16], specs: &[Clause], node_count: usize,
        sensitive: bool, all: bool, respect: bool, stop: impl Fn() -> bool) -> Result<Vec<Hit>,i32> {
    let mut trie = vec![State::default()];
    let mut lengths = Vec::new();
    for (index,spec) in specs.iter().enumerate() {
        let part = patterns.get(spec.offset as usize..(i64::from(spec.offset)+i64::from(spec.len)) as usize).ok_or(2)?;
        let mut state = 0;
        let mut length = 0;
        let mut prev_space = false;
        for &unit in part {
            let mut ch = unit as u8;
            if space(ch) { if prev_space { continue } ch = 32; prev_space = true; } else { prev_space = false; }
            if !sensitive { ch = ch.to_ascii_lowercase(); }
            let next = if let Some(&s) = trie[state].edges.get(&ch) { s } else {
                let s = trie.len(); trie.push(State::default()); trie[state].edges.insert(ch,s); s
            };
            length += 1; state = next;
        }
        if length == 0 {return Err(2)}
        trie[state].outputs.push(index);
        lengths.push(length);
    }
    let mut queue: VecDeque<usize> = trie[0].edges.values().copied().collect();
    while let Some(state) = queue.pop_front() {
        for (ch,next) in trie[state].edges.clone() {
            let mut f = trie[state].failure;
            while f != 0 && !trie[f].edges.contains_key(&ch) { f = trie[f].failure; }
            let target = trie[f].edges.get(&ch).copied().unwrap_or(0);
            trie[next].failure = target;
            let outputs = trie[target].outputs.clone();
            trie[next].outputs.extend(outputs);
            queue.push_back(next);
        }
    }
    let mut node_hits = HashSet::new();
    let mut contexts = vec![Vec::new(); specs.len()-node_count];
    let mut context_counts = vec![0usize; contexts.len()];
    let mut resumes = vec![0; specs.len()];
    let mut starts = vec![0; *lengths.iter().max().unwrap()];
    let (mut cursor, mut logical, mut state) = (0usize,0usize,0usize);
    while cursor < source.len() {
        if logical & 1023 == 0 && stop() {return Err(1)}
        let start = cursor;
        let mut ch = source[cursor] as u8;
        cursor += 1;
        if space(ch) {
            ch = 32;
            while cursor < source.len() && space(source[cursor] as u8) {
                if cursor & 4095 == 0 && stop() {return Err(1)}
                cursor += 1;
            }
        }
        if !sensitive { ch = ch.to_ascii_lowercase(); }
        let ring = starts.len();
        starts[logical % ring] = start;
        logical += 1;
        while state != 0 && !trie[state].edges.contains_key(&ch) {state = trie[state].failure;}
        state = trie[state].edges.get(&ch).copied().unwrap_or(0);
        for &index in &trie[state].outputs {
            let begin = starts[(logical-lengths[index]) % ring];
            if begin < resumes[index] {continue}
            resumes[index] = cursor;
            let Ok(first) = tokens.binary_search_by_key(&(begin as i32), |t| t.start) else {continue};
            let Ok(last) = tokens.binary_search_by_key(&(cursor as i32), |t| t.end) else {continue};
            if index < node_count {
                node_hits.insert(Hit{first:first as i32,last:last as i32});
                if node_hits.len() > specs[0].cap as usize {return Err(4)}
            } else {
                let context = index-node_count;
                context_counts[context]+=1;
                if first==last && context_counts[context] <= specs[index].cap as usize {contexts[context].push(first);}
            }
        }
    }
    if node_hits.is_empty(){return Ok(Vec::new())}
    if context_counts.iter().zip(&specs[node_count..]).any(|(&n,s)| n>s.cap as usize){return Err(5)}
    let mut nodes:Vec<Hit> = node_hits.into_iter().collect();
    nodes.sort_unstable();
    let mut result = Vec::new();
    for (i,node) in nodes.into_iter().enumerate() {
        if i & 1023 == 0 && stop(){return Err(1)}
        let (a,b)=(node.first as usize,node.last as usize);
        let check = |(items,c):(&Vec<usize>, &Clause)| {
            let left = items.partition_point(|&x| x<a);
            let right = items.partition_point(|&x| x<=b);
            let in_range = (!respect || tokens[a].sentence == tokens[b].sentence)
                && ((left>0 && a-items[left-1] <= c.left as usize && (!respect || tokens[items[left-1]].sentence==tokens[a].sentence))
                 || (right<items.len() && items[right]-b <= c.right as usize && (!respect || tokens[items[right]].sentence==tokens[a].sentence)));
            in_range != (c.exclude!=0)
        };
        let mut conditions = contexts.iter().zip(&specs[node_count..]);
        if contexts.is_empty() || if all {conditions.all(check)}else{conditions.any(check)} { result.push(node); }
    }
    Ok(result)
}

#[no_mangle]
pub unsafe extern "C" fn fca_advanced_literals(source:*const u16,len:usize,tokens:*const Token,n:usize,
    chars:*const u16,m:usize, specs:*const Clause,k:usize, nodes:usize, flags:i32,
    cancelled:Option<extern "C" fn(usize)->i32>, ctx:usize, output:*mut *mut Hit, count:*mut usize) -> i32 {
    if output.is_null() || count.is_null() || k==0 || nodes==0 || nodes>k || k>321 || specs.is_null() || chars.is_null()
        || source.is_null() || tokens.is_null() {return 2}
    output.write(ptr::null_mut()); count.write(0);
    let run=catch_unwind(AssertUnwindSafe(||scan(slice::from_raw_parts(source,len),slice::from_raw_parts(tokens,n),
        slice::from_raw_parts(chars,m),slice::from_raw_parts(specs,k),nodes,flags&1!=0,flags&2!=0,flags&4!=0,
        ||cancelled.is_some_and(|f|f(ctx)!=0))));
    match run {
        Ok(Ok(hits)) => {if !hits.is_empty(){count.write(hits.len());output.write(Box::into_raw(hits.into_boxed_slice()) as *mut Hit);} 0}
        Ok(Err(rc))=>rc,Err(_)=>3
    }
}
#[no_mangle]
pub unsafe extern "C" fn fca_free_advanced_hits(hits:*mut Hit,n:usize){
    if !hits.is_null(){drop(Box::from_raw(ptr::slice_from_raw_parts_mut(hits,n)));}
}
