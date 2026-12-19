//! Manufacturer payloads omit the Bluetooth company identifier (0x0553).
pub const CALIBRATION_SLOTS: [u32; 4] = [0x1fc042, 0x130a8, 0x1fc062, 0x130e8];

#[repr(u32)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Advertisement {
    Discovery,
    Reconnect,
    WakeConsole,
    Unknown,
}

pub const PRO: u16 = 0x2069;
pub const JOY_LEFT: u16 = 0x2067;
pub const JOY_RIGHT: u16 = 0x2066;

pub fn advertisement(data: &[u8]) -> Option<(Advertisement, u64)> {
    let (model, kind, target) = identify(data)?;
    (model == PRO).then_some((kind, target))
}

pub fn identify(data: &[u8]) -> Option<(u16, Advertisement, u64)> {
    if data.len() < 17 || data[..5] != [1, 0, 3, 0x7e, 5] {
        return None;
    }
    let model = u16::from_le_bytes([data[5], data[6]]);
    if !matches!(model, PRO | JOY_LEFT | JOY_RIGHT) {
        return None;
    }
    let mut target = [0; 8];
    target[..6].copy_from_slice(&data[10..16]);
    let target = u64::from_le_bytes(target);
    let kind = match data[9] {
        0x81 => Advertisement::WakeConsole,
        0 if target == 0 => Advertisement::Discovery,
        0 => Advertisement::Reconnect,
        _ => Advertisement::Unknown,
    };
    Some((model, kind, target))
}

pub fn calibration_response(data: &[u8], address: u32) -> Option<&[u8]> {
    if data.len() < 27
        || data[..2] != [2, 1]
        || data[3] != 4
        || data[8] != 11
        || data[12..16] != address.to_le_bytes()
    {
        return None;
    }
    Some(&data[16..27])
}

/// Only calibration reads, feature masks and volatile report selection/start.
/// There is deliberately no general-purpose command, pairing or flash write API.
pub enum Command {
    Read(u32),
    Feature(u8),
    Select(u8),
    Start,
    RestoreJoy(u8),
}

impl Command {
    pub fn encode(&self, out: &mut [u8]) -> Option<usize> {
        let (op, sub, payload): (u8, u8, [u8; 8]) = match *self {
            Self::Read(address) => {
                let [a, b, c, d] = address.to_le_bytes();
                (2, 4, [11, 0x7e, 0, 0, a, b, c, d])
            }
            Self::Feature(sub @ (2 | 4 | 5)) => (
                12,
                sub,
                [if sub == 5 { 4 } else { 0x27 }, 0, 0, 0, 0, 0, 0, 0],
            ),
            Self::Select(report @ (5 | 9)) => (3, 10, [report, 0, 0, 0, 0, 0, 0, 0]),
            Self::RestoreJoy(report @ (7 | 8)) => (3, 10, [report, 0, 0, 0, 0, 0, 0, 0]),
            Self::Start => (3, 13, [1, 0, 255, 255, 255, 255, 255, 255]),
            _ => return None,
        };
        let n = if matches!(self, Self::Read(_) | Self::Start) {
            8
        } else {
            4
        };
        let dest = out.get_mut(..8 + n)?;
        dest[..8].copy_from_slice(&[op, 0x91, 1, sub, 0, n as u8, 0, 0]);
        dest[8..].copy_from_slice(&payload[..n]);
        Some(dest.len())
    }
}
