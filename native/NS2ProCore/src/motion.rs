use crate::stream::{fresh, newer};

pub const GYRO_SCALE: f64 = 0.07;
pub const ACCEL_SCALE: f64 = 1.0 / 4096.0;

#[repr(C)]
#[derive(Default, Clone, Copy, Debug, PartialEq)]
pub struct Vector {
    pub x: f64,
    pub y: f64,
    pub z: f64,
}
impl Vector {
    fn length(self) -> f64 {
        (self.x * self.x + self.y * self.y + self.z * self.z).sqrt()
    }
    fn square(self) -> Self {
        Self {
            x: self.x * self.x,
            y: self.y * self.y,
            z: self.z * self.z,
        }
    }
    pub fn valid_bias(self) -> bool {
        self.length() <= 20.0
    }
}
impl std::ops::Sub for Vector {
    type Output = Self;
    fn sub(self, rhs: Self) -> Self {
        Self {
            x: self.x - rhs.x,
            y: self.y - rhs.y,
            z: self.z - rhs.z,
        }
    }
}
impl std::ops::AddAssign for Vector {
    fn add_assign(&mut self, rhs: Self) {
        self.x += rhs.x;
        self.y += rhs.y;
        self.z += rhs.z;
    }
}
impl std::ops::Div<f64> for Vector {
    type Output = Self;
    fn div(self, rhs: f64) -> Self {
        Self {
            x: self.x / rhs,
            y: self.y / rhs,
            z: self.z / rhs,
        }
    }
}

#[repr(C)]
#[derive(Default, Clone, Copy, Debug)]
pub struct Reading {
    pub sequence: u32,
    pub device_timestamp: u32,
    pub temperature: f64,
    pub gyro: Vector,
    pub accel: Vector,
}

/// FD2 only. Convert signed counts to SDL Y-up (X,Z,-Y), degrees/s and g.
pub fn decode(data: &[u8]) -> Option<Reading> {
    decode_for(data, crate::joy::Mode::Pro)
}

pub fn decode_for(data: &[u8], mode: crate::joy::Mode) -> Option<Reading> {
    use crate::joy::Mode;
    let gain = if mode == Mode::Pro {
        GYRO_SCALE
    } else {
        1.0 / 16.384
    };
    if data.len() < 60 {
        return None;
    }
    let read = |i: usize| f64::from(i16::from_le_bytes([data[i], data[i + 1]]));
    let vector = |i, scale| Vector {
        x: read(i) * scale,
        y: read(i + 4) * scale,
        z: -read(i + 2) * scale,
    };
    Some(Reading {
        sequence: u32::from_le_bytes(data[..4].try_into().ok()?),
        device_timestamp: u32::from_le_bytes(data[42..46].try_into().ok()?),
        temperature: 25.0 + read(46) / 126.9,
        gyro: vector(54, gain),
        accel: vector(48, ACCEL_SCALE),
    })
}

#[repr(u32)]
#[derive(Debug, PartialEq, Eq)]
pub enum Event {
    Rejected,
    Sample,
    Moving,
    Progress,
    Unstable,
    Completed,
    Timeout,
}

#[repr(C)]
#[derive(Default)]
pub struct Tracker {
    pub last: Reading,
    pub bias: Vector,
    pub gyro: Vector,
    sum: Vector,
    squares: Vector,
    acceleration: Vector,
    pub received: i64,
    started: i64,
    stable: i64,
    pub progress: f64,
    count: u32,
    active: u32,
}

impl Tracker {
    fn reset_window(&mut self) {
        self.stable = 0;
        self.count = 0;
        self.progress = 0.0;
        self.sum = Vector::default();
        self.squares = Vector::default();
        self.acceleration = Vector::default();
    }
    pub fn begin(&mut self, now: i64, hz: i64) -> bool {
        if !fresh(self.received, now, hz) {
            return false;
        }
        self.reset_window();
        self.started = now;
        self.active = 1;
        self.gyro = Vector::default();
        true
    }
    pub fn cancel(&mut self) {
        self.active = 0;
        self.reset_window();
    }
    pub fn submit(&mut self, data: &[u8], at: i64, hz: i64) -> Event {
        self.submit_for(data, at, hz, crate::joy::Mode::Pro)
    }
    pub fn submit_for(&mut self, data: &[u8], at: i64, hz: i64, mode: crate::joy::Mode) -> Event {
        let Some(reading) = decode_for(data, mode) else {
            return Event::Rejected;
        };
        if hz <= 0 || at <= 0 || at <= self.received || reading.accel.length() < 0.05 {
            return Event::Rejected;
        }
        let continuous = fresh(self.received, at, hz);
        if continuous && !newer(reading.sequence, self.last.sequence) {
            return Event::Rejected;
        }
        if !continuous {
            self.reset_window();
        }
        let event = if self.active != 0 {
            self.calibrate(&reading, at, hz, continuous)
        } else {
            Event::Sample
        };
        self.gyro = if self.active != 0 {
            Vector::default()
        } else {
            reading.gyro - self.bias
        };
        self.received = at;
        self.last = reading;
        event
    }

    fn calibrate(&mut self, r: &Reading, at: i64, hz: i64, continuous: bool) -> Event {
        let elapsed = |from| at.saturating_sub(from) as f64 / hz as f64;
        if elapsed(self.started) > 12.0 {
            self.cancel();
            return Event::Timeout;
        }
        let gravity = r.accel.length();
        if r.gyro.length() >= 15.0
            || gravity <= 0.8
            || gravity >= 1.2
            || (continuous
                && ((r.gyro - self.last.gyro).length() >= 1.5
                    || (r.accel - self.last.accel).length() >= 0.04))
        {
            self.reset_window();
            return Event::Moving;
        }
        if self.stable == 0 {
            self.stable = at;
        }
        self.count = self.count.saturating_add(1);
        self.sum += r.gyro;
        self.squares += r.gyro.square();
        self.acceleration += r.accel;
        self.progress = (elapsed(self.stable) / 2.0).clamp(0.0, 1.0);
        if self.progress < 1.0 || self.count < 20 {
            return Event::Progress;
        }
        let n = f64::from(self.count);
        let mean = self.sum / n;
        let square = self.squares / n;
        let variance =
            square.x + square.y + square.z - mean.x * mean.x - mean.y * mean.y - mean.z * mean.z;
        if variance > 0.12 || !mean.valid_bias() || (self.acceleration / n).length() < 0.8 {
            self.reset_window();
            return Event::Unstable;
        }
        self.bias = mean;
        self.active = 0;
        Event::Completed
    }
}
