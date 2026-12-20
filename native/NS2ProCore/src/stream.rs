//! All timestamps passed to a session use one monotonic clock with a caller-supplied frequency.
pub const FRESH_MS: i64 = 120;

pub fn fresh(at: i64, now: i64, hz: i64) -> bool {
    hz > 0
        && at > 0
        && now >= at
        && i128::from(now - at) * 1000 <= i128::from(hz) * i128::from(FRESH_MS)
}

pub(crate) fn newer(next: u32, previous: u32) -> bool {
    // Pro FD2 rolls from ~1_431_650 to zero (BLE 1_431_640 -> 1, USB
    // 1_431_652 -> 2). Allow a second of device ticks on either side
    // without assuming an exact modulus. Reverse crossings are late frames.
    const ROLLOVER: u32 = 1_431_650;
    const WINDOW: u32 = 1_000;
    if previous.abs_diff(ROLLOVER) <= WINDOW && next <= WINDOW {
        return true;
    }
    if next.abs_diff(ROLLOVER) <= WINDOW && previous <= WINDOW {
        return false;
    }
    matches!(next.wrapping_sub(previous), 1..=0x7fffffff)
}

#[repr(C)]
#[derive(Default)]
pub struct Sequence {
    observed_at: i64,
    counter: u32,
}

impl Sequence {
    /// Reject duplicates before splitting buttons from IMU. Duplicates count as
    /// notifications so a repeating frame cannot manufacture its own reset gap.
    pub fn accept(&mut self, data: &[u8], at: i64, now: i64, hz: i64) -> bool {
        if data.len() < 16 || at < self.observed_at || !fresh(at, now, hz) {
            return false;
        }
        let contiguous = fresh(self.observed_at, at, hz);
        self.observed_at = at;
        let next = u32::from_le_bytes([data[0], data[1], data[2], data[3]]);
        if contiguous && !newer(next, self.counter) {
            return false;
        }
        self.counter = next;
        true
    }
}

#[repr(u32)]
#[derive(Debug, PartialEq, Eq)]
pub enum Action {
    Waiting,
    Receiving,
    Recover,
    Stop,
}

pub fn next_action(started: bool, receiving: bool, retried: bool, age_seconds: f64) -> Action {
    if !started {
        return if age_seconds >= 10.0 {
            Action::Stop
        } else {
            Action::Waiting
        };
    }
    if receiving {
        Action::Receiving
    } else if !retried && age_seconds >= 3.0 {
        Action::Recover
    } else if retried && age_seconds >= 6.0 {
        Action::Stop
    } else {
        Action::Waiting
    }
}
