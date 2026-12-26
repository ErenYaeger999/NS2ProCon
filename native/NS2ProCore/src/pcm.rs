//! DualSense VPCM (3 kHz signed stereo) to ordered 5 ms HD rumble slots.
//! Each stream owns its history. No heap, wall clock or device access.
use crate::haptics::{Frame, Sample};
use std::f64::consts::TAU;
use std::sync::LazyLock;

const RATE: f64 = 3000.0;
const HISTORY: usize = 64;
const BINS: usize = 47; // 40..500 Hz in 10 Hz steps, not wire values
const SPLIT: f64 = 210.0;
static COEFFICIENTS: LazyLock<[f64; BINS]> =
    LazyLock::new(|| std::array::from_fn(|i| 2.0 * (TAU * hz(i) / RATE).cos()));

#[repr(C)]
#[derive(Clone, Debug, PartialEq)]
pub struct Stream {
    history: [[i8; 2]; HISTORY],
    pending: u32,
    stride: u32,
    band: [u32; 2],
}

impl Default for Stream {
    fn default() -> Self {
        Self {
            history: [[0; 2]; HISTORY],
            pending: 0,
            stride: 0,
            band: [0; 2],
        }
    }
}

impl Stream {
    pub fn push(&mut self, block: &[u8], legacy: bool) -> Option<Frame> {
        if block.len() != 64 {
            return None;
        }
        // Live: 32 / 15 = 2 slots and a fractional carry, 32 slots every
        // 15 blocks. Atomic-only peers present 32 pairs on a 10 ms clock.
        let stride = if legacy { 16 } else { 15 };
        if self.stride != stride || self.pending >= stride {
            *self = Self {
                stride,
                ..Self::default()
            };
        }
        let mut frame = Frame::default();
        let mut count = 0;
        let mut pairs = block.chunks_exact(2);
        while pairs.len() > 0 {
            let n = pairs.len().min((stride - self.pending) as usize);
            self.history.copy_within(n.., 0);
            for (dst, pair) in self.history[HISTORY - n..].iter_mut().zip(pairs.by_ref()) {
                *dst = [pair[0] as i8, pair[1] as i8];
            }
            self.pending += n as u32;
            if self.pending == stride {
                self.pending = 0;
                frame.left.samples[count] = self.analyze(0);
                frame.right.samples[count] = self.analyze(1);
                count += 1;
            }
        }
        frame.left.extra = count as u32 - 1;
        frame.right.extra = count as u32 - 1;
        Some(frame)
    }

    fn analyze(&mut self, ch: usize) -> Sample {
        // Keep a steady note close to the crossover on the same oscillator.
        let split = match self.band[ch] {
            1 => SPLIT + 4.0,
            2 => SPLIT - 4.0,
            _ => SPLIT,
        };
        let result = self.estimate(ch, split);
        self.band[ch] = if result.low > result.high {
            1
        } else if result.high > 0.0 {
            2
        } else {
            0
        };
        result
    }

    fn estimate(&self, ch: usize, split: f64) -> Sample {
        // The last slot controls attack/release. Longer history estimates
        // pitch only. A release cuts off spectral memory independently per side.
        let width = self.stride as usize;
        let slots = self
            .history
            .rchunks_exact(width)
            .take_while(|slot| slot.iter().any(|p| p[ch] != slot[0][ch]))
            .count();
        if slots == 0 {
            return Sample::default();
        }
        let n = width * slots;
        let mut buf = [0.0; HISTORY];
        let signal = &mut buf[..n];
        for (v, pair) in signal.iter_mut().zip(&self.history[HISTORY - n..]) {
            *v = f64::from(pair[ch]) / 128.0;
        }
        let mean = signal.iter().sum::<f64>() / n as f64;
        let recent = &signal[n - width..];
        let peak = recent.iter().map(|v| (v - mean).abs()).fold(0.0, f64::max);
        let rms = (recent.iter().map(|v| (v - mean).powi(2)).sum::<f64>() / width as f64).sqrt();
        let (min, max) = recent
            .iter()
            .fold((1.0_f64, -1.0_f64), |(l, h), &x| (l.min(x), h.max(x)));
        if max - min <= 1.0 / 128.0 {
            return Sample::default();
        }

        // Short impacts have no stable pitch. Don't let a preceding sustained
        // tone mask them, or smear an isolated impulse across the next slots.
        if peak > 2.6 * rms {
            return sample((105.0, 0.35), (300.0, 0.65), peak * 0.8);
        }
        // A pure low note may span less than a full cycle per slot. Estimate
        // the oscillator directly to avoid a phase-dependent pitch wobble.
        if let Some((f, a)) = single_tone(signal) {
            let a = a.min(1.4 * peak);
            return if f < split {
                sample((f, a), (300.0, 0.0), a)
            } else {
                sample((110.0, 0.0), (f, a), a)
            };
        }
        let (low, high) = spectrum(signal, mean, split);
        // Avoid amplitude modulation from a moving 5 ms slice of one tone.
        // Use its windowed estimate while it agrees with the current peak,
        // otherwise follow the new envelope immediately.
        let level = (low.1 + high.1).clamp(0.85 * peak, 1.12 * peak);
        sample(low, high, level)
    }
}

fn hz(i: usize) -> f64 {
    40.0 + i as f64 * 10.0
}

fn single_tone(x: &[f64]) -> Option<Tone> {
    // x[t-3] + x[t+3] = 2 cos(3w) x[t] + DC term. Fit both terms;
    // reject mixtures and aliases using the independent one-step residual.
    let n = (x.len() - 6) as f64;
    let center = x[3..x.len() - 3].iter().sum::<f64>() / n;
    let mut top = 0.0;
    let mut bottom = 0.0;
    let mut sides = 0.0;
    for v in x.windows(7) {
        let s = v[0] + v[6];
        sides += s;
        top += (v[3] - center) * s;
        bottom += (v[3] - center).powi(2);
    }
    if bottom < 0.0004 * n {
        return None;
    }
    let c = (top / (2.0 * bottom)).clamp(-1.0, 1.0);
    if c > 0.98 {
        return None;
    }
    let dc = (0.5 * sides / n - c * center) / (1.0 - c);
    let w = c.acos() / 3.0;
    let k = 2.0 * w.cos();
    let scale = 0.5 / (2.0 * w).sin();
    let mut energy = 0.0;
    let mut error = 0.0;
    for v in x.windows(5) {
        let y = v[2] - dc;
        error += (v[1] + v[3] - 2.0 * dc - k * y).powi(2);
        energy += y * y + ((v[4] - v[0]) * scale).powi(2);
    }
    let length = (x.len() - 4) as f64;
    let amplitude = (energy / length).sqrt();
    if error > length * (1.1_f64 / 128.0).powi(2) || amplitude > 1.05 {
        return None;
    }
    Some((w * RATE / TAU, amplitude))
}

type Tone = (f64, f64);
fn spectrum(signal: &mut [f64], mean: f64, split: f64) -> (Tone, Tone) {
    let mut weight = 0.0;
    let step = TAU / (signal.len() - 1) as f64;
    for (i, v) in signal.iter_mut().enumerate() {
        let w = 0.5 - 0.5 * (step * i as f64).cos();
        *v = (*v - mean) * w;
        weight += w;
    }
    // Goertzel with one immutable coefficient table shared by all sessions.
    let mut bins = [0.0; BINS];
    let mut strongest = 0;
    for (i, &c) in COEFFICIENTS.iter().enumerate() {
        let (mut a, mut b) = (0.0, 0.0);
        for &v in signal.iter() {
            (a, b) = (v + c * a - b, a);
        }
        bins[i] = (a * a + b * b - c * a * b).max(0.0).sqrt() * 2.0 / weight;
        if bins[i] > bins[strongest] {
            strongest = i;
        }
    }
    let tone = |i: usize| {
        let mut f = hz(i);
        if i > 0 && i + 1 < BINS {
            let d = 2.0 * bins[i] - bins[i - 1] - bins[i + 1];
            if d > 0.0 {
                f += 5.0 * (bins[i + 1] - bins[i - 1]) / d;
            }
        }
        (f, bins[i])
    };
    let main = tone(strongest);
    let mut other: Tone = if main.0 < split {
        (300.0, 0.0)
    } else {
        (110.0, 0.0)
    };
    // Only a distinct peak can drive the other oscillator. Reject Hann
    // sidelobes and avoid duplicating a single tone at the crossover.
    let separation = 1.5 * RATE / signal.len() as f64;
    for i in 1..BINS - 1 {
        if bins[i] < bins[i - 1] || bins[i] < bins[i + 1] || bins[i] <= other.1.max(main.1 * 0.06) {
            continue;
        }
        let t = tone(i);
        if (t.0 < split) != (main.0 < split) && (t.0 - main.0).abs() > separation {
            other = t;
        }
    }
    if main.0 < split {
        (main, other)
    } else {
        (other, main)
    }
}

// Empirical Switch 2 pitch law (101Leafy, Frizti/Fritchii#6). Use only
// the software-supported 9-bit range, never wrap an out-of-range frequency.
fn code(f: f64) -> u16 {
    (96.0 * (f.clamp(40.0, 400.0) / 10.0).log2())
        .round()
        .min(511.0) as u16
}

fn sample(low: Tone, high: Tone, level: f64) -> Sample {
    let total = low.1 + high.1;
    if total <= 0.0 {
        return Sample::default();
    }
    let gain = level.min(1.0) / total;
    Sample {
        low: low.1 * gain,
        high: high.1 * gain,
        low_code: code(low.0),
        high_code: code(high.0),
    }
}
