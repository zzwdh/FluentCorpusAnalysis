use std::slice;

const PRIME: u64 = 1_099_511_628_211;

#[repr(C)]
pub struct Facts {
    hash: u64,
    bytes: u64,
    tail: u64,
    tail_count: u32,
    controls: u32,
    has_nonwhite: u32,
    has_null: u32,
    previous_high: u32,
}

impl Facts {
    fn push_tail(&mut self, unit: u16) {
        self.tail |= u64::from(unit) << (self.tail_count * 16);
        self.tail_count += 1;
        if self.tail_count == 4 {
            self.hash = (self.hash ^ self.tail).wrapping_mul(PRIME);
            self.tail_count = 0;
            self.tail = 0;
        }
    }

    fn inspect(&mut self, input: &[u16], count_utf8: bool) {
        if input.is_empty() { return; }
        if self.has_nonwhite == 0 && input.iter().any(|&c| !matches!(c, 9..=13 | 32 | 0x85 | 0xa0 | 0x1680 |
            0x2000..=0x200a | 0x2028 | 0x2029 | 0x202f | 0x205f | 0x3000)) { self.has_nonwhite = 1; }
        self.has_null |= input.contains(&0) as u32;
        self.controls += input.iter().filter(|&&c| matches!(c, 0..=8 | 11 | 14..=31 | 127..=159)).count() as u32;
        if count_utf8 {
            // A valid surrogate pair encodes to four bytes; unmatched units use the three-byte replacement scalar.
            let extra = input.iter().map(|&c| u64::from(c >= 128) + u64::from(c >= 2048)).sum::<u64>();
            let mut pairs = usize::from(self.previous_high != 0 && (0xdc00..=0xdfff).contains(&input[0]));
            pairs += input.windows(2).filter(|p| p[0] >> 10 == 0x36 && p[1] >> 10 == 0x37).count();
            self.bytes += input.len() as u64 + extra - 2 * pairs as u64;
            self.previous_high = (input[input.len() - 1] >> 10 == 0x36) as u32;
        }

        let mut remaining = input;
        while self.tail_count != 0 && !remaining.is_empty() {
            self.push_tail(remaining[0]);
            remaining = &remaining[1..];
        }
        let mut groups = remaining.chunks_exact(4);
        let mut hash = self.hash;
        for units in groups.by_ref() {
            let word = u64::from(units[0]) | (u64::from(units[1]) << 16) |
                (u64::from(units[2]) << 32) | (u64::from(units[3]) << 48);
            hash = (hash ^ word).wrapping_mul(PRIME);
        }
        self.hash = hash;
        for &unit in groups.remainder() { self.push_tail(unit); }
    }
}

/// # Safety
/// input is a live UTF-16 buffer, stats is aligned, mutable and survives subsequent chunks.
#[no_mangle]
pub unsafe extern "C" fn fca_import_inspect(input: *const u16, len: usize, stats: *mut Facts, source_bytes: i32) {
    if source_bytes >= 0 { (*stats).bytes += source_bytes as u64; }
    (*stats).inspect(slice::from_raw_parts(input, len), source_bytes < 0);
}

/// # Safety
/// input is a valid nonempty buffer. At most three trailing incomplete bytes remain for the next chunk.
#[no_mangle]
pub unsafe extern "C" fn fca_import_utf8_size(input: *const u8, size: usize, used: *mut i32) -> i32 {
    // Sizing counts UTF-8 leading bytes across arbitrary block splits. The decoder
    // subsequently validates the complete byte sequence before the text can escape.
    let bytes = slice::from_raw_parts(input, size);
    *used = size as i32;
    if bytes.is_ascii() { return *used; }
    bytes.iter().map(|&b| i32::from(b & 0xc0 != 0x80) + i32::from(b >= 0xf0)).sum()
}

/// # Safety
/// The host validated that all bytes are ASCII and reserved at least size output units.
/// UTF-8 multibyte blocks use the platform SIMD decoder before the same Rust inspection.
#[no_mangle]
pub unsafe extern "C" fn fca_import_ascii(input: *const u8, size: usize, output: *mut u16,
    capacity: usize, stats: *mut Facts, used: *mut i32) -> i32 {
    if size > capacity { return -1; }
    let src = slice::from_raw_parts(input, size);
    let dst = slice::from_raw_parts_mut(output, size);
    for (d, &b) in dst.iter_mut().zip(src) { *d = u16::from(b); }
    (*stats).bytes += size as u64;
    (*stats).inspect(dst, false);
    *used = size as i32;
    size as i32
}
