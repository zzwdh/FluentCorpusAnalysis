use crate::{CANCELLED, FAILED, INVALID};
use std::collections::HashSet;
use std::ffi::c_void;
use std::{
    panic::{catch_unwind, AssertUnwindSafe},
    slice,
};

const EPSILON: f64 = 2e-15;

// Direct upper gamma tail with a series at small x and a continued fraction at large x.
fn survival(statistic: f64) -> Result<f64, i32> {
    let x = statistic * 0.5;
    if x == 0.0 {
        return Ok(1.0);
    }
    if x == f64::INFINITY {
        return Ok(0.0);
    }
    let scale = (0.5 * x.ln() - x - 0.57236494292470008707).exp();
    if scale == 0.0 {
        return Ok(0.0);
    }
    if x < 1.5 {
        let mut term = 2.0;
        let mut sum = term;
        for i in 1..=10_000 {
            term *= x / (0.5 + i as f64);
            sum += term;
            if term.abs() <= sum.abs() * EPSILON {
                return Ok((1.0 - scale * sum).clamp(0.0, 1.0));
            }
        }
    } else {
        let mut b = x + 0.5;
        let mut c = 1.0 / 1e-300;
        let mut d = 1.0 / b;
        let mut fraction = d;
        for i in 1..=10_000 {
            let coefficient = -(i as f64) * (i as f64 - 0.5);
            b += 2.0;
            d = coefficient * d + b;
            if d.abs() < 1e-300 {
                d = 1e-300_f64.copysign(d);
            }
            c = b + coefficient / c;
            if c.abs() < 1e-300 {
                c = 1e-300_f64.copysign(c);
            }
            d = 1.0 / d;
            let change = d * c;
            fraction *= change;
            if (change - 1.0).abs() <= EPSILON {
                return Ok((scale * fraction).clamp(0.0, 1.0));
            }
        }
    }
    Err(FAILED)
}

fn deviance(observed: f64, expected: f64) -> f64 {
    if observed == 0.0 {
        return expected;
    }
    let diff = (observed - expected) / expected;
    if diff.abs() <= 0.5 {
        let mut power = diff * diff;
        let mut sum = power / 2.0;
        for degree in 3..=100 {
            power *= -diff;
            let term = power / (degree * (degree - 1)) as f64;
            sum += term;
            if term.abs() <= sum.abs() * EPSILON {
                break;
            }
        }
        return expected * sum;
    }
    let ratio = observed / expected;
    let log_ratio = if ratio > 0.0 && ratio.is_finite() {
        ratio.ln()
    } else {
        observed.ln() - expected.ln()
    };
    (observed * log_ratio - (observed - expected)).max(0.0)
}

#[repr(C)]
#[derive(Default)]
pub struct Table {
    expected: [f64; 4],
    chi: f64,
    chi_p: f64,
    likelihood: f64,
    likelihood_p: f64,
    degenerate: i32,
    small: i32,
}

fn table(cells: [f64; 4], yates: bool, compute_tails: bool) -> Result<Table, i32> {
    let [a, b, c, d] = cells;
    let row = [a + b, c + d];
    let col = [a + c, b + d];
    let total = row[0] + row[1];
    if !total.is_finite() || cells.iter().any(|x| *x < 0.0) {
        return Err(INVALID);
    }
    let expected = if total == 0.0 {
        [0.0; 4]
    } else {
        [
            row[0] / total * col[0],
            row[0] / total * col[1],
            row[1] / total * col[0],
            row[1] / total * col[1],
        ]
    };
    let mut result = Table {
        expected,
        small: i32::from(expected.iter().any(|x| *x < 5.0)),
        degenerate: i32::from(row.contains(&0.0) || col.contains(&0.0)),
        chi_p: 1.0,
        likelihood_p: 1.0,
        ..Table::default()
    };
    if result.degenerate != 0 {
        return Ok(result);
    }
    if expected.contains(&0.0) {
        return Err(INVALID);
    }
    for i in 0..4 {
        let mut delta = (cells[i] - expected[i]).abs();
        if yates {
            delta = (delta - 0.5).max(0.0);
        }
        result.chi += delta / expected[i] * delta;
        result.likelihood += deviance(cells[i], expected[i]);
    }
    result.likelihood = (2.0 * result.likelihood).max(0.0);
    if compute_tails {
        result.chi_p = survival(result.chi)?;
        result.likelihood_p = survival(result.likelihood)?;
    }
    Ok(result)
}

/// # Safety
/// output is a properly aligned writable Table, held exclusively until return.
#[no_mangle]
pub unsafe extern "C" fn fca_statistics_table(
    a: f64,
    b: f64,
    c: f64,
    d: f64,
    yates: u8,
    output: *mut Table,
) -> i32 {
    if output.is_null() || !output.is_aligned() {
        return INVALID;
    }
    match table([a, b, c, d], yates != 0, true) {
        Ok(value) => {
            unsafe { output.write(value) };
            0
        }
        Err(status) => status,
    }
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Sample {
    a: i64,
    target: i64,
    c: i64,
    reference: i64,
}
#[repr(C)]
pub struct Metric {
    score: f64,
    p: f64,
    effect: f64,
    small: i32,
    corrected: i32,
}

fn metric(sample: Sample, likelihood: u32, effect: u32) -> Result<Metric, i32> {
    let Sample {
        a,
        c,
        target,
        reference,
    } = sample;
    if a < 0 || c < 0 || a > target || c > reference {
        return Err(INVALID);
    }
    let first = a as f64;
    let second = c as f64;
    let t = table(
        [first, (target - a) as f64, second, (reference - c) as f64],
        false,
        false,
    )?;
    let mut r = Metric {
        score: f64::NAN,
        p: f64::NAN,
        effect: f64::NAN,
        small: t.small,
        corrected: 0,
    };
    if target == 0 || reference == 0 || (a == 0 && c == 0) {
        return Ok(r);
    }
    if t.degenerate == 0 {
        r.score = match likelihood {
            0 | 3 => t.likelihood,
            1 | 4 => {
                (2.0 * (deviance(first, t.expected[0]) + deviance(second, t.expected[2]))).max(0.0)
            }
            2 => t.chi,
            _ => return Err(INVALID),
        };
        r.p = survival(r.score)?;
    }
    let e = t.expected[0];
    let log_a = first.log2();
    let margin = target as f64 + first + second;
    r.effect = match effect {
        0 => {
            r.corrected = i32::from(a == 0 || c == 0);
            first.max(0.5).log2() - (target as f64).log2() - second.max(0.5).log2()
                + (reference as f64).log2()
        }
        1..=3 => effect as f64 * log_a - e.log2(),
        4 => 2.0 * first / margin,
        5 => 15.0 + log_a - margin.log2(),
        6 => {
            if a == 0 {
                f64::NAN
            } else {
                (first - e) / first.sqrt()
            }
        }
        7 => (first - e) / e.sqrt(),
        _ => return Err(INVALID),
    };
    Ok(r)
}

/// # Safety
/// Input/output are disjoint arrays of count elements. The managed caller bounds batches.
#[no_mangle]
pub unsafe extern "C" fn fca_statistics_batch(
    samples: *const Sample,
    out: *mut Metric,
    count: usize,
    likelihood: u32,
    effect: u32,
) -> i32 {
    if count == 0 {
        return 0;
    }
    if count > i32::MAX as usize
        || samples.is_null()
        || !samples.is_aligned()
        || out.is_null()
        || !out.is_aligned()
        || likelihood > 4
        || effect > 7
    {
        return INVALID;
    }
    for (i, &sample) in unsafe { slice::from_raw_parts(samples, count) }
        .iter()
        .enumerate()
    {
        match metric(sample, likelihood, effect) {
            Ok(value) => unsafe { out.add(i).write(value) },
            Err(status) => return status,
        }
    }
    0
}

#[repr(C)]
pub struct PlotSummary {
    frequency: i32,
    occupied: i32,
    sd: f64,
}

/// # Safety
/// The coordinates contain validated, sorted token starts or token ends. For an
/// empty token list coordinate_count is the source length. Hits contain validated
/// (start,length) pairs in source coordinates. Bins are exclusively owned, zeroed.
#[no_mangle]
pub unsafe extern "C" fn fca_plot_bins(
    coordinates: *const i32,
    tokens: usize,
    use_ends: u8,
    coordinate_count: i32,
    hits: *const [i32; 2],
    hit_count: usize,
    sorted: u8,
    bins: *mut i64,
    bin_count: usize,
    out: *mut PlotSummary,
    is_cancelled: Option<extern "C" fn(*mut c_void) -> i32>,
    context: *mut c_void,
) -> i32 {
    if out.is_null()
        || !out.is_aligned()
        || bins.is_null()
        || !bins.is_aligned()
        || coordinate_count < 0
        || bin_count == 0
        || bin_count > 1_000_000
        || tokens > i32::MAX as usize
        || hit_count > i32::MAX as usize
        || (hit_count != 0 && coordinate_count == 0)
        || (tokens != 0
            && (coordinates.is_null()
                || !coordinates.is_aligned()
                || tokens != coordinate_count as usize))
        || (hit_count != 0 && (hits.is_null() || !hits.is_aligned()))
    {
        return INVALID;
    }
    match catch_unwind(AssertUnwindSafe(|| {
        let coordinates = if tokens == 0 {
            &[]
        } else {
            unsafe { slice::from_raw_parts(coordinates, tokens) }
        };
        let hits = if hit_count == 0 {
            &[]
        } else {
            unsafe { slice::from_raw_parts(hits, hit_count) }
        };
        let bins = unsafe { slice::from_raw_parts_mut(bins, bin_count) };
        let mut seen = HashSet::new();
        let mut last = None;
        let mut frequency = 0;
        let mut cursor = 0usize;
        let cancelled = || is_cancelled.is_some_and(|callback| callback(context) != 0);
        for (i, &span) in hits.iter().enumerate() {
            if i & 4095 == 0 && cancelled() {
                return Err(CANCELLED);
            }
            let at = span[0];
            if sorted != 0 {
                if last == Some(span) {
                    continue;
                }
                last = Some(span);
            } else {
                if seen.len() == seen.capacity() {
                    seen.try_reserve(1).map_err(|_| FAILED)?;
                }
                if !seen.insert(span) {
                    continue;
                }
            }
            let coordinate = if tokens == 0 {
                at as usize
            } else {
                // Advancing a cursor benefits dense ordered hits. Sparse hits should
                // not force a scan of an entire large document for a single late hit.
                if sorted != 0 && hits.len().saturating_mul(16) >= tokens {
                    while cursor < tokens && coordinates[cursor] <= at {
                        cursor += 1;
                        if cursor & 4095 == 0 && cancelled() {
                            return Err(CANCELLED);
                        }
                    }
                } else {
                    cursor = coordinates.partition_point(|&v| v <= at);
                }
                if use_ends != 0 {
                    cursor.min(tokens - 1)
                } else {
                    cursor.saturating_sub(1)
                }
            };
            bins[(coordinate as u64 * bin_count as u64 / coordinate_count as u64)
                .min(bin_count as u64 - 1) as usize] += 1;
            frequency += 1;
        }
        let mean = frequency as f64 / bin_count as f64;
        let mut occupied = 0;
        let mut variance_sum = 0.0;
        for (i, &count) in bins.iter().enumerate() {
            if i & 4095 == 0 && cancelled() {
                return Err(CANCELLED);
            }
            if count > 0 {
                occupied += 1;
            }
            let diff = count as f64 - mean;
            variance_sum += diff * diff;
        }
        unsafe {
            out.write(PlotSummary {
                frequency,
                occupied,
                sd: (variance_sum / bin_count as f64).sqrt(),
            })
        };
        Ok(())
    })) {
        Ok(Ok(())) => 0,
        Ok(Err(code)) => code,
        Err(_) => FAILED,
    }
}
