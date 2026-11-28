use crate::INVALID;
use std::slice;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Span {
    pub(crate) start: i32,
    pub(crate) length: i32,
    pub(crate) sentence: i32,
    han: i32,
}

const LETTER: u8 = 1;
const DIGIT: u8 = 2;
const MARK: u8 = 4;
const SPACE: u8 = 8;
type Category = extern "C" fn(u32) -> u8;

#[inline]
fn scalar(text: &[u16], i: usize) -> (u32, usize) {
    let a = text[i] as u32;
    if (0xd800..=0xdbff).contains(&a) {
        if let Some(&b @ 0xdc00..=0xdfff) = text.get(i + 1) {
            return (0x10000 + ((a - 0xd800) << 10) + (u32::from(b) - 0xdc00), 2);
        }
    }
    (a, 1)
}

#[inline]
fn han(c: u32) -> bool {
    matches!(c, 0x3400..=0x4dbf | 0x4e00..=0x9fff | 0xf900..=0xfaff | 0x20000..=0x323af)
}

#[inline]
fn class(c: u32, unicode: Category) -> u8 {
    match c {
        65..=90 | 97..=122 => LETTER,
        48..=57 => DIGIT,
        9..=13 | 32 => SPACE,
        0..=127 | 0xd800..=0xdfff => 0,
        _ => unicode(c),
    }
}

fn title_continues(text: &[u16], period: usize, category: Category) -> bool {
    let mut start = period;
    while start > 0 && text[start - 1] <= 127 && (text[start - 1] as u8).is_ascii_alphanumeric() {
        if period - start == 4 {
            return false;
        }
        start -= 1;
    }
    let mut title = [0u8; 4];
    let n = period - start;
    for (i, &c) in text[start..period].iter().enumerate() {
        title[i] = (c as u8).to_ascii_lowercase();
    }
    if !matches!(
        &title[..n],
        b"mr" | b"mrs" | b"ms" | b"mx" | b"dr" | b"prof" | b"rev"
    ) {
        return false;
    }
    let mut next = period + 1;
    while next < text.len() {
        let (c, step) = scalar(text, next);
        if c == 10 || c == 13 {
            return false;
        }
        let kind = class(c, category);
        if kind != SPACE {
            return kind == LETTER;
        }
        next += step;
    }
    false
}

// Fill a caller-owned page. Offset and sentence resume at a complete token.
// Unicode categories are supplied by the running .NET Unicode data version.
#[no_mangle]
pub unsafe extern "C" fn fca_token_page(
    text: *const u16,
    len: i32,
    cursor: *mut i32,
    sentence: *mut i32,
    punctuation: u8,
    category: Category,
    cancel: Option<extern "C" fn(usize) -> i32>,
    ctx: usize,
    output: *mut Span,
    capacity: i32,
) -> i32 {
    if text.is_null()
        || cursor.is_null()
        || sentence.is_null()
        || output.is_null()
        || capacity < 1
        || len < 0
    {
        return -INVALID;
    }
    let text = unsafe { slice::from_raw_parts(text, len as usize) };
    let mut i = unsafe { *cursor } as usize;
    let mut s = unsafe { *sentence };
    if i > text.len() || s < 0 || s as usize > i {
        return -INVALID;
    }
    let mut count = 0;
    let mut poll_at = i;
    while i < text.len() && count < capacity {
        if i >= poll_at {
            if cancel.is_some_and(|f| f(ctx) != 0) {
                return -1;
            }
            poll_at = i + 4096;
        }
        let start = i;
        let (c, step) = scalar(text, i);
        i += step;
        let is_han = han(c);
        let kind = if is_han { LETTER } else { class(c, category) };
        let emit = if is_han {
            while i < text.len() {
                let (next, n) = scalar(text, i);
                if !han(next) {
                    break;
                }
                i += n;
                if i >= poll_at {
                    if cancel.is_some_and(|f| f(ctx) != 0) {
                        return -1;
                    }
                    poll_at = i + 4096;
                }
            }
            true
        } else if kind & (LETTER | DIGIT) != 0 {
            while i < text.len() {
                if i >= poll_at {
                    if cancel.is_some_and(|f| f(ctx) != 0) {
                        return -1;
                    }
                    poll_at = i + 4096;
                }
                let (next, n) = scalar(text, i);
                if han(next) {
                    break;
                }
                if class(next, category) & (LETTER | DIGIT | MARK) == 0 {
                    if !matches!(next, 39 | 0x2019) || i + n >= text.len() {
                        break;
                    }
                    let after = scalar(text, i + n).0;
                    if han(after) || class(after, category) & (LETTER | DIGIT) == 0 {
                        break;
                    }
                }
                i += n;
            }
            true
        } else {
            punctuation != 0 && kind != SPACE && !(0xd800..=0xdfff).contains(&c)
        };
        if emit {
            unsafe {
                output.add(count as usize).write(Span {
                    start: start as i32,
                    length: (i - start) as i32,
                    sentence: s,
                    han: is_han as i32,
                });
            }
            count += 1;
        }
        if matches!(
            c,
            10 | 13 | 33 | 59 | 63 | 0x3002 | 0xff01 | 0xff1f | 0xff1b
        ) || (c == 46 && !title_continues(text, start, category))
        {
            s += 1;
        }
    }
    unsafe {
        *cursor = i as i32;
        *sentence = s;
    }
    count
}
