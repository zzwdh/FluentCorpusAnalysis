use std::{cmp::Ordering, panic::{catch_unwind,AssertUnwindSafe}, slice};

#[repr(C)]
pub struct Candidate { start:i32, len:i32, likelihood:f64, effect:f64, p:f64, direction:i32 }
#[repr(C)]
pub struct Selection { p:f64, effect:f64, absolute:f64, direction:i32, correction:i32, effect_top:i32, top:i32 }

#[no_mangle]
pub unsafe extern "C" fn fca_keyword_selection(rows:*const Candidate,count:i32,words:*const u16,units:i32,
    options:*const Selection, order:*mut i32,tested:*mut i32,cancel:Option<extern "C" fn(usize)->i32>,ctx:usize)->i32 {
    if count<=0 || units<0 || rows.is_null() || words.is_null() || options.is_null() || order.is_null() || tested.is_null(){return -2;}
    let run=catch_unwind(AssertUnwindSafe(||{
        let rows=slice::from_raw_parts(rows,count as usize);
        let o=&*options;
        let keys=slice::from_raw_parts(words,units as usize);
        let mut family=0i32;
        for (i,r) in rows.iter().enumerate(){
            if i&4095==0 && cancel.is_some_and(|f|f(ctx)!=0){return -1}
            if r.start<0 || r.len<0 || r.start as i64 +r.len as i64 > units as i64 {return -2}
            if !r.p.is_nan() {family+=1;}
        }
        tested.write(family);
        let key=|i:i32|{let r=&rows[i as usize];&keys[r.start as usize..(r.start+r.len) as usize]};
        let mut ids:Vec<i32>=Vec::new();
        for (i,r) in rows.iter().enumerate(){
            if i&4095==0 && cancel.is_some_and(|f|f(ctx)!=0){return -1}
            if o.direction!=0 && r.direction!=o.direction {continue}
            let p=if o.correction!=0 && !r.p.is_nan(){(r.p*f64::from(family)).min(1.0)}else{r.p};
            if !o.p.is_nan() && !(p<=o.p) || !o.effect.is_nan() && !(r.effect>=o.effect)
                || !o.absolute.is_nan() && !(r.effect.abs()>=o.absolute) || o.effect_top>=0 && r.effect.is_nan(){continue}
            ids.push(i as i32);
        }
        let score=|i:i32,effect:bool| {let r=&rows[i as usize]; let v=if effect{r.effect}else{r.likelihood};
            if v.is_nan(){f64::NEG_INFINITY}else{v}};
        let compare=|a:&i32,b:&i32,effect:bool| score(*b,effect).partial_cmp(&score(*a,effect)).unwrap_or(Ordering::Equal)
            .then_with(||key(*a).cmp(key(*b)))
            // Different token identities may share a display name. Final stable ordering
            // retains the order of the preceding effect-ranked stage for these ties.
            .then_with(|| if !effect && o.effect_top >= 0 {
                score(*b,true).partial_cmp(&score(*a,true)).unwrap_or(Ordering::Equal)
            } else { Ordering::Equal })
            .then_with(||a.cmp(b));
        // Select the desired prefix in linear expected time before sorting only the survivors.
        if o.effect_top>=0 && (o.effect_top as usize)<ids.len(){
            let limit=o.effect_top as usize; ids.select_nth_unstable_by(limit,|a,b|compare(a,b,true));ids.truncate(limit);
        }
        if cancel.is_some_and(|f|f(ctx)!=0){return -1}
        if o.top>=0 && (o.top as usize)<ids.len(){
            let limit=o.top as usize; ids.select_nth_unstable_by(limit,|a,b|compare(a,b,false));ids.truncate(limit);
        }
        ids.sort_unstable_by(|a,b|compare(a,b,false));
        if cancel.is_some_and(|f|f(ctx)!=0){return -1}
        std::ptr::copy_nonoverlapping(ids.as_ptr(),order,ids.len());
        ids.len() as i32
    }));
    run.unwrap_or(-3)
}
