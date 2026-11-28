// Read-only snapshots written by tools/LexicalModelCompiler. Integer and IEEE-754 fields
// are little endian and may be unaligned. No vocabulary or trie is allocated on startup.
use std::sync::OnceLock;

type Bytes = &'static [u8];

fn read_u32(bytes: &[u8], index: usize) -> usize {
    u32::from_le_bytes(bytes[index * 4..][..4].try_into().unwrap()) as usize
}

fn read_f64(bytes: &[u8], index: usize) -> f64 {
    f64::from_le_bytes(bytes[index * 8..][..8].try_into().unwrap())
}

struct Reader(Bytes);

impl Reader {
    fn take(&mut self, len: usize) -> Bytes {
        let (field, rest) = self.0.split_at(len);
        self.0 = rest;
        field
    }

    fn count(&mut self) -> usize {
        read_u32(self.take(4), 0)
    }

    fn strings(&mut self) -> StringTable {
        let count = self.count();
        let size = self.count();
        let offsets = self.take((count + 1) * 4);
        assert_eq!(read_u32(offsets, count), size);
        StringTable { count, offsets, data: self.take(size) }
    }
}

struct StringTable {
    count: usize,
    offsets: Bytes,
    data: Bytes,
}

impl StringTable {
    fn bytes(&self, i: usize) -> Bytes {
        &self.data[read_u32(self.offsets, i)..read_u32(self.offsets, i + 1)]
    }

    fn find(&self, word: &str) -> Option<usize> {
        let mut left = 0;
        let mut right = self.count;
        while left < right {
            let mid = left + (right - left) / 2;
            match self.bytes(mid).cmp(word.as_bytes()) {
                std::cmp::Ordering::Less => left = mid + 1,
                std::cmp::Ordering::Greater => right = mid,
                std::cmp::Ordering::Equal => return Some(mid),
            }
        }
        None
    }

    fn text(&self, i: usize) -> &'static str {
        std::str::from_utf8(self.bytes(i)).expect("invalid compiled WordNet text")
    }
}

pub(super) struct Lexicon {
    words: StringTable,
    exceptions: StringTable,
    exception_bases: Bytes,
}

pub(super) fn wordnet() -> &'static [Lexicon; 4] {
    static LEXICONS: OnceLock<[Lexicon; 4]> = OnceLock::new();
    LEXICONS.get_or_init(|| {
        let mut reader = Reader(include_bytes!(concat!(env!("OUT_DIR"), "/wordnet-v1.bin")));
        assert_eq!(reader.take(4), b"WNT1");
        let data = std::array::from_fn(|_| {
            let words = reader.strings();
            let exceptions = reader.strings();
            let exception_bases = reader.take(exceptions.count * 4);
            Lexicon { words, exceptions, exception_bases }
        });
        assert!(reader.0.is_empty());
        data
    })
}

impl Lexicon {
    pub(super) fn exception(&self, word: &str) -> Option<&'static str> {
        let form = self.exceptions.find(word)?;
        Some(self.words.text(read_u32(self.exception_bases, form)))
    }

    pub(super) fn base(&self, word: &str) -> Option<&'static str> {
        self.words.find(word).map(|index| self.words.text(index))
    }
}

pub(super) struct Jieba {
    root: Bytes,
    starts: Bytes,
    labels: Bytes,
    scores: Bytes,
    pub(super) fallback: f64,
    probabilities: Bytes,
}

pub(super) fn jieba() -> &'static Jieba {
    static MODEL: OnceLock<Jieba> = OnceLock::new();
    MODEL.get_or_init(|| {
        let mut reader = Reader(include_bytes!(concat!(env!("OUT_DIR"), "/jieba-v1.bin")));
        assert_eq!(reader.take(4), b"JBA1");
        let nodes = reader.count();
        let root = reader.take(4 * (0x9fd5 - 0x4e00 + 1));
        let starts = reader.take(4 * (nodes + 1));
        let labels = reader.take(2 * (nodes - 1));
        let scores = reader.take(8 * nodes);
        let fallback = read_f64(reader.take(8), 0);
        let probabilities = reader.take(8 * (4 * 65536 + 16));
        assert!(reader.0.is_empty());
        Jieba { root, starts, labels, scores, fallback, probabilities }
    })
}

impl Jieba {
    pub(super) fn child(&self, node: usize, unit: u16) -> Option<usize> {
        if node == 0 {
            if !(0x4e00..=0x9fd5).contains(&unit) {
                return None;
            }
            let id = read_u32(self.root, usize::from(unit - 0x4e00));
            return (id != 0).then_some(id);
        }
        let mut left = read_u32(self.starts, node);
        let mut right = read_u32(self.starts, node + 1);
        while left < right {
            let mid = left + (right - left) / 2;
            let label = u16::from_le_bytes(self.labels[2 * mid..][..2].try_into().unwrap());
            match label.cmp(&unit) {
                std::cmp::Ordering::Less => left = mid + 1,
                std::cmp::Ordering::Greater => right = mid,
                std::cmp::Ordering::Equal => return Some(mid + 1),
            }
        }
        None
    }

    pub(super) fn score(&self, node: usize) -> Option<f64> {
        let score = read_f64(self.scores, node);
        (!score.is_nan()).then_some(score)
    }

    pub(super) fn emission(&self, state: usize, unit: u16) -> f64 {
        read_f64(self.probabilities, state * 65536 + usize::from(unit))
    }

    pub(super) fn transition(&self, from: usize, to: usize) -> f64 {
        read_f64(self.probabilities, 4 * 65536 + from * 4 + to)
    }
}
