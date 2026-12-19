//! Native reports and common FD2 reports share one physical button order.
#[repr(C)]
#[derive(Clone, Copy, Default, Debug, PartialEq)]
pub struct Stick {
    pub x: f64,
    pub y: f64,
}

impl Stick {
    pub fn unpack(data: &[u8]) -> Option<Self> {
        let &[a, b, c, ..] = data else { return None };
        Some(Self {
            x: f64::from(u16::from_le_bytes([a, b]) & 4095),
            y: f64::from(u16::from_le_bytes([b, c]) >> 4),
        })
    }
    fn zone(self, deadzone: f64) -> Self {
        let d = if deadzone.is_finite() {
            deadzone.clamp(0.0, 0.3)
        } else {
            0.06
        };
        let r = (self.x * self.x + self.y * self.y).sqrt();
        if r <= d {
            return Self::default();
        }
        let gain = ((r - d) / (1.0 - d)).min(1.0) / r;
        Self {
            x: self.x * gain,
            y: self.y * gain,
        }
    }
}

#[repr(C)]
#[derive(Clone, Copy, Default, Debug)]
pub struct Calibration {
    pub center: Stick,
    pub maximum: Stick,
    pub minimum: Stick,
}
impl Calibration {
    pub fn parse(data: &[u8]) -> Option<Self> {
        let center = Stick::unpack(data)?;
        let maximum = Stick::unpack(&data[3..])?;
        let minimum = Stick::unpack(&data[6..])?;
        ([center.x, center.y]
            .iter()
            .all(|v| (256.0..=3840.0).contains(v))
            && [maximum.x, maximum.y, minimum.x, minimum.y]
                .iter()
                .all(|&v| v >= 128.0))
        .then_some(Self {
            center,
            maximum,
            minimum,
        })
    }
    pub(crate) fn scale(&self, raw: Stick) -> Stick {
        fn axis(delta: f64, pos: f64, neg: f64) -> f64 {
            let range = if delta >= 0.0 { pos } else { neg };
            if range <= 0.0 || !range.is_finite() || !delta.is_finite() {
                return 0.0;
            }
            (delta / range).clamp(-1.0, 1.0)
        }
        Stick {
            x: axis(raw.x - self.center.x, self.maximum.x, self.minimum.x),
            y: axis(raw.y - self.center.y, self.maximum.y, self.minimum.y),
        }
    }
    pub fn normalize(&self, raw: Stick, deadzone: f64) -> Stick {
        self.scale(raw).zone(deadzone)
    }
}

#[repr(C)]
#[derive(Clone, Copy, Default, Debug)]
pub struct Config {
    pub left: Calibration,
    pub right: Calibration,
    pub deadzone: f64,
    /// 0 matches printed labels, 1 matches physical positions. GL/GR are persisted target IDs.
    pub layout: u32,
    pub gl: u32,
    pub gr: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default, Debug, PartialEq, Eq)]
pub struct Pad {
    pub buttons: u16,
    pub lt: u8,
    pub rt: u8,
    pub lx: i16,
    pub ly: i16,
    pub rx: i16,
    pub ry: i16,
}

#[repr(C)]
#[derive(Clone, Copy, Default, Debug, PartialEq)]
pub struct Input {
    pub left: Stick,
    pub right: Stick,
    pub unfiltered_left: Stick,
    pub unfiltered_right: Stick,
    pub pad: Pad,
    pub nintendo: u32,
    pub right_buttons: u8,
    pub left_buttons: u8,
    pub extra: u8,
    pub battery: u8,
    pub charging: u8,
    pub plugged: u8,
}

// Index = bit in a native report. Value = stored binding A,B,X,Y,L,R,ZL,ZR,+,-,LS,RS,U,D,L,R.
const TARGETS: [u32; 16] = [2, 1, 4, 3, 6, 8, 9, 12, 14, 16, 15, 13, 5, 7, 10, 11];
pub(crate) const FD_BITS: [u32; 21] = [
    2, 3, 0, 1, 6, 7, 9, 10, 16, 18, 19, 17, 22, 23, 8, 11, 12, 13, 24, 25, 14,
];

fn mask(id: u32) -> u16 {
    TARGETS
        .iter()
        .position(|&v| v == id)
        .map_or(0, |bit| 1 << bit)
}
pub fn single_button(raw: u32) -> u32 {
    let buttons = raw & 0x1fffff;
    if buttons.count_ones() != 1 {
        return 0;
    }
    TARGETS
        .get(buttons.trailing_zeros() as usize)
        .copied()
        .unwrap_or(0)
}

fn map(buttons: u16, layout: u32) -> Pad {
    // Physical B,A,Y,X followed by shoulders, menus, D-pad, and stick clicks.
    const CODES: [u16; 16] = [
        0x1000, 0x2000, 0x4000, 0x8000, 0x200, 0, 0x10, 0x80, 2, 8, 4, 1, 0x100, 0, 0x20, 0x40,
    ];
    let mut pad = Pad::default();
    for bit in 0..16 {
        if buttons & (1 << bit) != 0 {
            pad.buttons |= CODES[if bit < 4 && layout == 0 { bit ^ 1 } else { bit }];
        }
    }
    if buttons & 0x2000 != 0 {
        pad.lt = 255;
    }
    if buttons & 0x20 != 0 {
        pad.rt = 255;
    }
    pad
}

pub fn preview(id: u32, layout: u32) -> Pad {
    map(mask(id), layout)
}

fn merge(raw: u16, extra: u8, cfg: &Config) -> u32 {
    let mut added = 0;
    let mut native = extra & 31;
    for (bit, id) in [(8, cfg.gl), (4, cfg.gr)] {
        if extra & bit != 0 {
            let target = mask(id);
            if target != 0 {
                added |= target;
                native &= !bit;
            }
        }
    }
    let mut merged = raw | added;
    // Only neutralize the axis on which a paddle introduced an opposite direction.
    for axis in [0x0900, 0x0600] {
        if added & axis != 0 && merged & axis == axis {
            merged &= !axis;
        }
    }
    u32::from(merged) | (u32::from(native) << 16)
}

pub enum Report {
    Pro,
    Common { last_power: u8 },
}

pub fn decode(data: &[u8], report: Report, cfg: &Config) -> Option<Input> {
    let (raw, power, offset) = match report {
        Report::Pro if data.len() >= 11 => ([data[2], data[3], data[4]], data[1], 5),
        Report::Common { last_power } if data.len() >= 16 => {
            let bits = u32::from_le_bytes(data[4..8].try_into().ok()?);
            let mut raw = 0u32;
            for (bit, source) in FD_BITS.iter().enumerate() {
                raw |= ((bits >> source) & 1) << bit;
            }
            let [r, l, e, _] = raw.to_le_bytes();
            ([r, l, e], last_power, 10)
        }
        _ => return None,
    };
    let l = cfg.left.scale(Stick::unpack(&data[offset..])?);
    let r = cfg.right.scale(Stick::unpack(&data[offset + 3..])?);
    Some(compose(raw, power, l, r, cfg))
}

pub(crate) fn compose(raw: [u8; 3], power: u8, l: Stick, r: Stick, cfg: &Config) -> Input {
    let [right_buttons, left_buttons, extra] = raw;
    let nintendo = merge(
        u16::from_le_bytes([right_buttons, left_buttons]),
        extra,
        cfg,
    );
    let left = l.zone(cfg.deadzone);
    let right = r.zone(cfg.deadzone);
    let axis = |v: f64| (v * 32767.0).round_ties_even() as i16;
    let pad = Pad {
        lx: axis(left.x),
        ly: axis(left.y),
        rx: axis(right.x),
        ry: axis(right.y),
        ..map(nintendo as u16, cfg.layout)
    };
    Input {
        left,
        right,
        unfiltered_left: l.zone(0.0),
        unfiltered_right: r.zone(0.0),
        pad,
        nintendo,
        right_buttons,
        left_buttons,
        extra,
        battery: (((power >> 2) & 15) * 10).min(100),
        charging: (power >> 1) & 1,
        plugged: power & 1,
    }
}
