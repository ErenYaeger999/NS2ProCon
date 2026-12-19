//! BLE has one sequence number per motor and up to three 5 ms samples per packet.
pub const CEILING: f64 = 500.0;
pub const LOW: u16 = 0x112;
pub const HIGH: u16 = 0x187;

#[repr(C)]
#[derive(Default, Copy, Clone, Debug, PartialEq)]
pub struct Sample {
    pub low: f64,
    pub high: f64,
    pub low_code: u16,
    pub high_code: u16,
}

#[repr(C)]
#[derive(Default, Copy, Clone, Debug, PartialEq)]
pub struct Motor {
    pub samples: [Sample; 3],
    pub extra: u32,
}

#[repr(C)]
#[derive(Default, Copy, Clone, Debug, PartialEq)]
pub struct Frame {
    pub left: Motor,
    pub right: Motor,
}

fn unit(x: f64) -> f64 {
    if x.is_finite() {
        x.clamp(0.0, 1.0)
    } else {
        0.0
    }
}

impl Motor {
    pub fn bands(low: f64, high: f64) -> Self {
        let mut motor = Self::default();
        motor.samples[0] = Sample {
            low,
            high,
            low_code: LOW,
            high_code: HIGH,
        };
        motor
    }
    fn write(&self, out: &mut [u8], seq: u8, strength: f64) {
        let count = self.extra.min(2) + 1;
        out[0] = 0x40 | (count as u8) << 4 | (seq & 15);
        let amp = |a| (unit(a) * unit(strength) * CEILING).round_ties_even() as u64;
        for (dst, s) in out[1..]
            .chunks_exact_mut(5)
            .zip(&self.samples)
            .take(count as usize)
        {
            let packed = u64::from(s.low_code.min(511))
                | amp(s.low) << 10
                | u64::from(s.high_code.min(511)) << 20
                | amp(s.high) << 30;
            dst.copy_from_slice(&packed.to_le_bytes()[..5]);
        }
    }
    fn feedback(block: &[u8]) -> Self {
        let header = block[0] >> 4;
        if !(5..=7).contains(&header) {
            return Self::default();
        }
        let mut motor = Self {
            extra: u32::from(header - 5),
            ..Self::default()
        };
        for (s, chunk) in motor
            .samples
            .iter_mut()
            .zip(block[1..].chunks_exact(5))
            .take(usize::from(header - 4))
        {
            let mut bytes = [0; 8];
            bytes[..5].copy_from_slice(chunk);
            let word = u64::from_le_bytes(bytes);
            let field = |i: u32| ((word >> i) & 1023) as u16;
            let amplitude = |i| unit(f64::from(field(i)) / CEILING);
            *s = Sample {
                low: amplitude(10),
                high: amplitude(30),
                low_code: field(0),
                high_code: field(20),
            };
        }
        motor
    }
}

impl Frame {
    pub fn encode(&self, seq: u8, strength: f64) -> [u8; 33] {
        let mut packet = [0; 33];
        self.left.write(&mut packet[1..17], seq, strength);
        self.right.write(&mut packet[17..], seq, strength);
        packet
    }
    pub fn xbox(low: u8, high: u8) -> Self {
        let curve = |x: u8| (f64::from(x) / 255.0).powf(0.9);
        let motor = Motor::bands(curve(low), curve(high));
        Self {
            left: motor,
            right: motor,
        }
    }
}

#[derive(Debug, PartialEq)]
pub enum Feedback {
    Invalid,
    LedOnly,
    Rumble(Frame),
}
pub fn feedback(data: &[u8]) -> Feedback {
    if data.len() != 34 || data[32] & !3 != 0 {
        Feedback::Invalid
    } else if data[32] & 1 == 0 {
        Feedback::LedOnly
    } else {
        Feedback::Rumble(Frame {
            left: Motor::feedback(&data[..16]),
            right: Motor::feedback(&data[16..32]),
        })
    }
}

// Pattern IDs 0..5 = low, high, left, right, click, pulses. Time in 100 ns ticks.
const MS: i64 = 10_000;
pub fn duration(pattern: u32) -> i64 {
    MS * match pattern {
        4 => 120,
        5 => 1000,
        _ => 750,
    }
}
pub fn step(pattern: u32, elapsed: i64) -> (Frame, i64) {
    let end = duration(pattern);
    let elapsed = elapsed.max(0);
    if elapsed >= end {
        return (Frame::default(), 0);
    }
    let cycle = elapsed / (300 * MS);
    let off = MS
        * match pattern {
            4 => 60,
            5 => cycle * 300 + 70,
            _ => 650,
        };
    if elapsed >= off || (pattern == 5 && cycle >= 3) {
        let next = if pattern == 5 && cycle < 2 {
            (cycle + 1) * 300 * MS
        } else {
            end
        };
        return (Frame::default(), next - elapsed);
    }
    let active = match pattern {
        0 => Motor::bands(0.55, 0.0),
        1 => Motor::bands(0.0, 0.55),
        _ => Motor::bands(0.35, 0.35),
    };
    let left = if pattern == 3 {
        Motor::default()
    } else {
        active
    };
    let right = if pattern == 2 {
        Motor::default()
    } else {
        active
    };
    (Frame { left, right }, off - elapsed)
}

/// Experimental DualSense conversion. Two interleaved signed 3 kHz PCM blocks
/// form a 64-sample window. Analysis frequencies are not Nintendo carrier codes.
pub fn analyze_pcm(previous: &[u8], current: &[u8]) -> Option<Frame> {
    if previous.len() != 64 || current.len() != 64 {
        return None;
    }
    let analyze = |channel| {
        let mut values = [0.0; 64];
        for (dst, pair) in values
            .iter_mut()
            .zip(previous.chunks_exact(2).chain(current.chunks_exact(2)))
        {
            *dst = f64::from(pair[channel] as i8) / 128.0;
        }
        let mean = values.iter().sum::<f64>() / 64.0;
        let mut weight = 0.0;
        for (i, v) in values.iter_mut().enumerate() {
            let window = 0.5 - 0.5 * (std::f64::consts::TAU * i as f64 / 63.0).cos();
            *v = (*v - mean) * window;
            weight += window;
        }
        let band = |frequencies: &[f64]| {
            let mut best = 0.0_f64;
            for f in frequencies {
                let (mut real, mut imaginary) = (0.0, 0.0);
                for (i, v) in values.iter().enumerate() {
                    let angle = std::f64::consts::TAU * f * i as f64 / 3000.0;
                    let (sin, cos) = angle.sin_cos();
                    real += v * cos;
                    imaginary += v * sin;
                }
                best = best.max(2.0 * (real * real + imaginary * imaginary).sqrt() / weight);
            }
            if best < 0.002 {
                0.0
            } else {
                best.min(1.0)
            }
        };
        let low = band(&[70.0, 100.0, 130.0, 160.0, 200.0]);
        let high = band(&[250.0, 315.0, 400.0, 480.0]);
        let total = (low + high).max(1.0);
        Motor::bands(low / total, high / total)
    };
    Some(Frame {
        left: analyze(0),
        right: analyze(1),
    })
}
