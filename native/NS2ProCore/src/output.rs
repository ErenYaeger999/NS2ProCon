//! Payload conversion only. Device creation and VIIPER stream framing live in the host.
use crate::input::Pad;
use crate::motion::{Vector, ACCEL_SCALE, GYRO_SCALE};

fn write_vector(dst: &mut [u8], values: [f64; 3]) {
    for (out, value) in dst.chunks_exact_mut(2).zip(values) {
        out.copy_from_slice(&(value.round_ties_even() as i16).to_le_bytes());
    }
}

pub fn nintendo(buttons: u32, pad: &Pad, gyro: Vector, accel: Vector) -> [u8; 24] {
    let mut out = [0; 24];
    out[..4].copy_from_slice(&(buttons & 0x1fffff).to_le_bytes());
    for (dest, axis) in out[4..12]
        .chunks_exact_mut(2)
        .zip([pad.lx, pad.ly, pad.rx, pad.ry])
    {
        let range = if axis < 0 { 2048.0 } else { 2047.0 };
        let v = 2048.0 + (f64::from(axis) * range / 32767.0).round_ties_even();
        dest.copy_from_slice(&(v.clamp(0.0, 4095.0) as u16).to_le_bytes());
    }
    let sensor = |v: Vector, scale: f64| {
        let axes = [v.x, -v.z, v.y];
        if axes.iter().all(|v| v.is_finite()) {
            axes.map(|a| a / scale)
        } else {
            [0.0; 3]
        }
    };
    write_vector(&mut out[12..18], sensor(accel, ACCEL_SCALE));
    write_vector(&mut out[18..], sensor(gyro, GYRO_SCALE));
    out
}

pub fn dualsense(pad: &Pad, gyro: Vector, accel: Vector) -> [u8; 33] {
    let mut out = [0; 33];
    for (dest, (axis, sign)) in
        out.iter_mut()
            .zip([(pad.lx, 1.0), (pad.ly, -1.0), (pad.rx, 1.0), (pad.ry, -1.0)])
    {
        *dest = (f64::from(axis) * sign / 32767.0 * 127.0)
            .round_ties_even()
            .clamp(-127.0, 127.0) as i8 as u8;
    }
    let mut buttons = 0u32;
    for (mask, value) in [
        (0x1000, 0x20),
        (0x2000, 0x40),
        (0x4000, 0x10),
        (0x8000, 0x80),
        (0x100, 0x100),
        (0x200, 0x200),
        (0x20, 0x1000),
        (0x10, 0x2000),
        (0x40, 0x4000),
        (0x80, 0x8000),
    ] {
        if pad.buttons & mask != 0 {
            buttons |= value;
        }
    }
    if pad.lt != 0 {
        buttons |= 0x400;
    }
    if pad.rt != 0 {
        buttons |= 0x800;
    }
    out[4..8].copy_from_slice(&buttons.to_le_bytes());
    out[8] = (pad.buttons & 15) as u8;
    out[9] = pad.lt;
    out[10] = pad.rt;
    let sensor = |v: Vector, scale: f64| {
        [v.x, v.y, v.z].map(|a| if a.is_finite() { a * scale } else { 0.0 })
    };
    write_vector(&mut out[21..27], sensor(gyro, 16.0));
    write_vector(&mut out[27..], sensor(accel, 8192.0));
    out
}
