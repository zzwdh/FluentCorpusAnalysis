use std::{collections::HashMap, panic::{catch_unwind,AssertUnwindSafe}, slice};

#[repr(C)]
#[derive(Clone,Copy)]
pub struct Group { start:i32, pattern:i32, frequency:i32, sentences:i32 }
#[derive(Default)]
struct Variant { words: Vec<u32>, count:i64, docs:i32 }
#[derive(Default)]
struct Slot { ids:HashMap<u32,usize>, counts:Vec<(u32,i64)> }
struct Pattern {
    key: Vec<u32>, count:i64, docs:i32, sentences:i64,
    variants: Vec<Variant>, variant_ids: HashMap<Vec<u32>,usize>, slots:Vec<Slot>
}
pub struct Corpus { width:usize, positions:Vec<usize>, ids:HashMap<Vec<u32>,usize>, patterns:Vec<Pattern>, exported:usize, page:Vec<i64> }

#[no_mangle]
pub unsafe extern "C" fn fca_sequence_corpus_new(width:i32, slots:*const i32,n:i32)->*mut Corpus {
    if !(1..=100).contains(&width) || n<0 || n>width || (n>0 && slots.is_null()) {return std::ptr::null_mut()}
    let positions:Vec<usize>=if n==0{vec![]}else{slice::from_raw_parts(slots,n as usize).iter().map(|&v|v as usize).collect()};
    if positions.iter().any(|&i|i>=width as usize){return std::ptr::null_mut()}
    Box::into_raw(Box::new(Corpus{width:width as usize,positions,ids:HashMap::new(),patterns:vec![],exported:0,page:vec![]}))
}
#[no_mangle]
pub unsafe extern "C" fn fca_sequence_corpus_free(state:*mut Corpus){if !state.is_null(){drop(Box::from_raw(state))}}

#[no_mangle]
pub unsafe extern "C" fn fca_sequence_corpus_add(state:*mut Corpus, tokens:*const u32,n:i32,map:*const u32,m:i32,
    patterns:*const Group,k:i32, variants:*const Group,v:i32, cancel:Option<extern "C" fn(usize)->i32>,ctx:usize)->i32 {
    if state.is_null() || n<=0 || m<=0 || k<=0 || v<0 || tokens.is_null() || map.is_null() || patterns.is_null() || (v>0 && variants.is_null()){return 2}
    catch_unwind(AssertUnwindSafe(|| {
        let c=&mut *state;
        let ids=slice::from_raw_parts(tokens,n as usize);
        let map=slice::from_raw_parts(map,m as usize);
        let mut local=Vec::with_capacity(k as usize);
        let mut key=vec![0u32;c.width];
        let fill=|start:i32,key:&mut [u32]|->bool{
            let s=start as usize;
            let Some(window)=s.checked_add(key.len()).and_then(|end|ids.get(s..end)) else{return false};
            for (to,id) in key.iter_mut().zip(window){let Some(&global)=map.get(*id as usize) else{return false}; *to=global;}
            true
        };
        for (i,row) in slice::from_raw_parts(patterns,k as usize).iter().enumerate(){
            if i&1023==0 && cancel.is_some_and(|f|f(ctx)!=0){return 1}
            if !fill(row.start,&mut key){return 2}
            for &p in &c.positions {key[p]=u32::MAX;}
            let j=if let Some(&j)=c.ids.get(&key){j}else{
                let j=c.patterns.len(); c.ids.insert(key.clone(),j);
                c.patterns.push(Pattern{key:key.clone(),count:0,docs:0,sentences:0,variants:vec![],variant_ids:HashMap::new(),
                    slots:(0..c.positions.len()).map(|_|Slot::default()).collect()});j};
            let p=&mut c.patterns[j];p.count+=i64::from(row.frequency);p.docs+=1;p.sentences+=i64::from(row.sentences);
            local.push(j);
        }
        if v>0 {for (i,row) in slice::from_raw_parts(variants,v as usize).iter().enumerate(){
            if i&1023==0 && cancel.is_some_and(|f|f(ctx)!=0){return 1}
            if !fill(row.start,&mut key){return 2}
            let Some(&group)=local.get(row.pattern as usize) else{return 2};let p=&mut c.patterns[group];
            let j=if let Some(&j)=p.variant_ids.get(&key){j}else{
                let j=p.variants.len(); p.variant_ids.insert(key.clone(),j); p.variants.push(Variant{words:key.clone(),..Variant::default()});j};
            p.variants[j].count+=i64::from(row.frequency);p.variants[j].docs+=1;
            for (&pos,slot) in c.positions.iter().zip(&mut p.slots){
                let word=key[pos];
                let index=*slot.ids.entry(word).or_insert_with(||{slot.counts.push((word,0));slot.counts.len()-1});
                slot.counts[index].1+=i64::from(row.frequency);
            }
        }}
        0
    })).unwrap_or(3)
}

// Each page holds complete records: key[width], count, documents, sentences,
// variants, (key[width],count,documents)*, then per-slot cardinality and (term,count)*.
#[no_mangle]
pub unsafe extern "C" fn fca_sequence_corpus_page(state:*mut Corpus,out:*mut *const i64,len:*mut usize,
    cancel:Option<extern "C" fn(usize)->i32>,ctx:usize)->i32{
    if state.is_null() || out.is_null() || len.is_null(){return 2}
    catch_unwind(AssertUnwindSafe(||{
        let c=&mut *state;
        c.page.clear();
        while c.exported<c.patterns.len() && c.page.len()<32768{
            if cancel.is_some_and(|f|f(ctx)!=0){return 1}
            let p=&c.patterns[c.exported];
            c.page.extend(p.key.iter().map(|&v|i64::from(v)));
            c.page.extend([p.count,i64::from(p.docs),p.sentences,p.variants.len() as i64]);
            for (i,v) in p.variants.iter().enumerate(){if i&1023==0 && cancel.is_some_and(|f|f(ctx)!=0){return 1}
                c.page.extend(v.words.iter().map(|&v|i64::from(v)));c.page.extend([v.count,i64::from(v.docs)]);}
            for slot in &p.slots{c.page.push(slot.counts.len() as i64);
                for &(w,n) in &slot.counts{c.page.extend([i64::from(w),n]);}}
            c.exported+=1;
        }
        out.write(c.page.as_ptr());len.write(c.page.len());0
    })).unwrap_or(3)
}
