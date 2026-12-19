//! Join two independently timed Joy-Con 2 streams into one gamepad.
//! The right half is the primary in pair mode. Only the primary switches to FD2.
use crate::input::{self, Config, Input, Stick, FD_BITS};

#[repr(u32)]
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Mode {
    Pro = 0,
    Pair = 1,
}

impl Mode {
    pub fn from_id(id: u32) -> Option<Self> {
        match id {
            0 => Some(Self::Pro),
            1 => Some(Self::Pair),
            _ => None,
        }
    }
    pub fn report(self) -> u8 {
        match self {
            Self::Pro => 9,
            Self::Pair => 8,
        }
    }
}

#[repr(C)]
#[derive(Default, Clone, Copy)]
pub struct Half {
    stick: Stick,
    at: i64,
    buttons: u8,
    shared: u8,
    pub power: u8,
    pub has_power: u8,
}

impl Half {
    fn fresh(self, now: i64, hz: i64) -> bool {
        self.at > 0 && now >= self.at && hz > 0 && i128::from(now - self.at) * 4 <= i128::from(hz)
    }

    fn update(&mut self, data: &[u8], common: bool, at: i64) -> Option<()> {
        if at <= 0 || at < self.at {
            return None;
        }
        if common {
            if data.len() < 16 {
                return None;
            }
            let bits = u32::from_le_bytes(data[4..8].try_into().ok()?);
            let bit = |i: u32| ((bits >> i) & 1) as u8;
            self.buttons = 0;
            for (i, &source) in FD_BITS.iter().take(8).enumerate() {
                self.buttons |= bit(source) << i;
            }
            self.shared = bit(12) | (bit(14) << 4) | (bit(4) << 6) | (bit(5) << 7);
            self.stick = Stick::unpack(&data[13..])?;
        } else {
            if data.len() < 8 {
                return None;
            }
            self.buttons = data[2];
            self.shared = data[3];
            self.stick = Stick::unpack(&data[5..])?;
            self.power = data[1];
            self.has_power = 1;
        }
        self.at = at;
        Some(())
    }
}

#[repr(C)]
#[derive(Default)]
pub struct Set {
    pub left: Half,
    pub right: Half,
}

impl Set {
    pub fn reset(&mut self) {
        // Keep the last native power reading across a switch to common reports.
        self.left.at = 0;
        self.right.at = 0;
    }
    pub fn ready(&self, at: i64, hz: i64) -> bool {
        self.left.fresh(at, hz) && self.right.fresh(at, hz)
    }
    /// Source is 7 for left and 8 or 5 for right. Neither half can impersonate the other.
    pub fn submit(
        &mut self,
        source: u8,
        data: &[u8],
        at: i64,
        hz: i64,
        cfg: &Config,
    ) -> Option<Input> {
        if hz <= 0 {
            return None;
        }
        match source {
            7 => self.left.update(data, false, at)?,
            8 | 5 => self.right.update(data, source == 5, at)?,
            _ => return None,
        }
        if !self.ready(at, hz) {
            return None;
        }
        let (l, r) = (self.left, self.right);
        let (mut right, mut left) = (r.buttons, l.buttons);
        let rail = l.shared | r.shared;
        if rail & 0x80 != 0 {
            left |= 0x10;
        }
        if rail & 0x40 != 0 {
            right |= 0x10;
        }
        let extra = (r.shared & 0x11) | ((l.shared & 1) << 1);
        let power = if l.power & 60 < r.power & 60 {
            l.power
        } else {
            r.power
        };
        Some(input::compose(
            [right, left, extra],
            power,
            cfg.left.scale(l.stick),
            cfg.right.scale(r.stick),
            cfg,
        ))
    }
}

/// Each actuator receives its own block, including all 5 ms samples and sequence.
pub fn rumble(packet: &[u8], left: bool) -> Option<[u8; 17]> {
    if packet.len() != 33 {
        return None;
    }
    let mut out = [0; 17];
    let start = if left { 1 } else { 17 };
    out[1..].copy_from_slice(&packet[start..start + 16]);
    Some(out)
}
