//! The C contract is in include/ns2pro_core.h. No Rust allocation crosses it.
use crate::joy::{self, Mode};
use crate::{
    haptics::{self, Feedback, Frame},
    input::{self, Calibration, Config, Input, Pad, Report, Stick},
    motion::{self, Reading, Tracker, Vector},
    output, pcm,
    protocol::{self, Command},
    stream::{self, Sequence},
};
use std::mem::size_of;

type Out<'a, T> = Option<&'a mut T>;

#[repr(C)]
pub struct Bytes {
    ptr: *const u8,
    len: usize,
}
impl Bytes {
    fn read(&self) -> &[u8] {
        if self.ptr.is_null() || self.len > isize::MAX as usize {
            return &[];
        }
        // SAFETY: caller pins the readable range for this synchronous call.
        unsafe { std::slice::from_raw_parts(self.ptr, self.len) }
    }
}

#[repr(C)]
pub struct Buffer {
    ptr: *mut u8,
    len: usize,
}
impl Buffer {
    fn write(self, bytes: &[u8]) -> u32 {
        if self.ptr.is_null() || self.len < bytes.len() {
            return 0;
        }
        // SAFETY: caller supplies writable capacity, separate from all inputs.
        unsafe {
            self.ptr
                .copy_from_nonoverlapping(bytes.as_ptr(), bytes.len())
        };
        bytes.len() as u32
    }
}

fn put<T>(out: Out<T>, value: Option<T>) -> u32 {
    if let (Some(out), Some(value)) = (out, value) {
        *out = value;
        1
    } else {
        0
    }
}

#[no_mangle]
pub extern "C" fn ns2p_abi_version() -> u32 {
    3
}

#[no_mangle]
pub extern "C" fn ns2p_check_layout(sizes: Option<&[u32; 14]>) -> u32 {
    let actual = [
        size_of::<Bytes>(),
        size_of::<Stick>(),
        size_of::<Calibration>(),
        size_of::<Config>(),
        size_of::<Pad>(),
        size_of::<Input>(),
        size_of::<Vector>(),
        size_of::<Reading>(),
        size_of::<Tracker>(),
        size_of::<Sequence>(),
        size_of::<haptics::Motor>(),
        size_of::<Frame>(),
        size_of::<joy::Set>(),
        size_of::<pcm::Stream>(),
    ]
    .map(|v| v as u32);
    u32::from(sizes == Some(&actual))
}

#[no_mangle]
pub extern "C" fn ns2p_advertisement(data: Bytes, target: Out<u64>) -> i32 {
    let (Some(target), Some((kind, address))) = (target, protocol::advertisement(data.read()))
    else {
        return -1;
    };
    *target = address;
    kind as i32
}

#[no_mangle]
pub extern "C" fn ns2p_command(kind: u32, argument: u32, out: Buffer) -> u32 {
    let command = match kind {
        0 => Command::Read(argument),
        1 if argument <= 255 => Command::Feature(argument as u8),
        2 if argument <= 255 => Command::Select(argument as u8),
        3 if argument == 0 => Command::Start,
        4 if argument <= 255 => Command::RestoreJoy(argument as u8),
        _ => return 0,
    };
    let mut bytes = [0; 16];
    command
        .encode(&mut bytes)
        .map_or(0, |n| out.write(&bytes[..n]))
}

#[no_mangle]
pub extern "C" fn ns2p_slot(index: u32) -> u32 {
    protocol::CALIBRATION_SLOTS
        .get(index as usize)
        .copied()
        .unwrap_or(0)
}

#[no_mangle]
pub extern "C" fn ns2p_response(data: Bytes, address: u32, out: Buffer) -> u32 {
    protocol::calibration_response(data.read(), address).map_or(0, |bytes| out.write(bytes))
}

#[no_mangle]
pub extern "C" fn ns2p_stick(data: Bytes, out: Out<Stick>) -> u32 {
    put(out, Stick::unpack(data.read()))
}
#[no_mangle]
pub extern "C" fn ns2p_calibration(data: Bytes, out: Out<Calibration>) -> u32 {
    put(out, Calibration::parse(data.read()))
}
#[no_mangle]
pub extern "C" fn ns2p_normalize(
    raw: Option<&Stick>,
    cal: Option<&Calibration>,
    deadzone: f64,
    out: Out<Stick>,
) -> u32 {
    put(out, raw.zip(cal).map(|(r, c)| c.normalize(*r, deadzone)))
}
#[no_mangle]
pub extern "C" fn ns2p_single_button(raw: u32) -> u32 {
    input::single_button(raw)
}
#[no_mangle]
pub extern "C" fn ns2p_preview(id: u32, layout: u32, out: Out<Pad>) -> u32 {
    put(out, Some(input::preview(id, layout)))
}

#[no_mangle]
pub extern "C" fn ns2p_decode(
    data: Bytes,
    source: u32,
    last_power: u8,
    config: Option<&Config>,
    out: Out<Input>,
) -> u32 {
    let report = match source {
        0 => Report::Pro,
        1 => Report::Common { last_power },
        _ => return 0,
    };
    put(
        out,
        config.and_then(|cfg| input::decode(data.read(), report, cfg)),
    )
}

#[no_mangle]
pub extern "C" fn ns2p_accept(seq: Out<Sequence>, data: Bytes, at: i64, now: i64, hz: i64) -> u32 {
    u32::from(seq.is_some_and(|s| s.accept(data.read(), at, now, hz)))
}
#[no_mangle]
pub extern "C" fn ns2p_action(started: u32, receiving: u32, retried: u32, age: f64) -> u32 {
    stream::next_action(started != 0, receiving != 0, retried != 0, age) as u32
}
#[no_mangle]
pub extern "C" fn ns2p_fresh(at: i64, now: i64, hz: i64) -> u32 {
    u32::from(stream::fresh(at, now, hz))
}
#[no_mangle]
pub extern "C" fn ns2p_valid_bias(bias: Option<&Vector>) -> u32 {
    u32::from(bias.is_some_and(|v| v.valid_bias()))
}
#[no_mangle]
pub extern "C" fn ns2p_motion(data: Bytes, mode: u32, out: Out<Reading>) -> u32 {
    put(
        out,
        Mode::from_id(mode).and_then(|m| motion::decode_for(data.read(), m)),
    )
}
#[no_mangle]
pub extern "C" fn ns2p_begin(state: Out<Tracker>, at: i64, hz: i64) -> u32 {
    u32::from(state.is_some_and(|s| s.begin(at, hz)))
}
#[no_mangle]
pub extern "C" fn ns2p_cancel(state: Out<Tracker>) {
    if let Some(s) = state {
        s.cancel();
    }
}
#[no_mangle]
pub extern "C" fn ns2p_submit(
    state: Out<Tracker>,
    data: Bytes,
    at: i64,
    hz: i64,
    mode: u32,
) -> u32 {
    state
        .zip(Mode::from_id(mode))
        .map_or(0, |(s, m)| s.submit_for(data.read(), at, hz, m) as u32)
}

#[no_mangle]
pub extern "C" fn ns2p_output(
    kind: u32,
    buttons: u32,
    pad: Option<&Pad>,
    gyro: Option<&Vector>,
    accel: Option<&Vector>,
    out: Buffer,
) -> u32 {
    let Some(pad) = pad else { return 0 };
    let gyro = gyro.copied().unwrap_or_default();
    let accel = accel.copied().unwrap_or(Vector {
        x: 0.0,
        y: 1.0,
        z: 0.0,
    });
    match kind {
        0 => out.write(&output::nintendo(buttons, pad, gyro, accel)),
        1 => out.write(&output::dualsense(pad, gyro, accel)),
        _ => 0,
    }
}

#[no_mangle]
pub extern "C" fn ns2p_xbox(low: u8, high: u8, out: Out<Frame>) -> u32 {
    put(out, Some(Frame::xbox(low, high)))
}
#[no_mangle]
pub extern "C" fn ns2p_rumble(
    frame: Option<&Frame>,
    sequence: u8,
    strength: f64,
    out: Buffer,
) -> u32 {
    frame.map_or(0, |f| out.write(&f.encode(sequence, strength)))
}
#[no_mangle]
pub extern "C" fn ns2p_feedback(data: Bytes, out: Out<Frame>) -> i32 {
    match haptics::feedback(data.read()) {
        Feedback::Invalid => -1,
        Feedback::LedOnly => 0,
        Feedback::Rumble(f) if put(out, Some(f)) == 1 => 1,
        _ => -1,
    }
}
#[no_mangle]
pub extern "C" fn ns2p_pcm_stream(
    state: Out<pcm::Stream>,
    block: Bytes,
    legacy: u32,
    out: Out<Frame>,
) -> u32 {
    let (Some(stream), Some(frame), 0..=1) = (state, out, legacy) else {
        return 0;
    };
    put(Some(frame), stream.push(block.read(), legacy == 1))
}
#[no_mangle]
pub extern "C" fn ns2p_duration(pattern: u32) -> i64 {
    haptics::duration(pattern)
}
#[no_mangle]
pub extern "C" fn ns2p_step(pattern: u32, elapsed: i64, out: Out<Frame>) -> i64 {
    let (frame, until) = haptics::step(pattern, elapsed);
    if put(out, Some(frame)) == 1 {
        until
    } else {
        0
    }
}

#[no_mangle]
pub extern "C" fn ns2p_discovery(data: Bytes) -> u32 {
    match protocol::identify(data.read()) {
        Some((id, protocol::Advertisement::Discovery, _)) => u32::from(id),
        _ => 0,
    }
}
#[no_mangle]
pub extern "C" fn ns2p_report(mode: u32) -> u8 {
    Mode::from_id(mode).map_or(0, Mode::report)
}
#[no_mangle]
pub extern "C" fn ns2p_joy_reset(state: Out<joy::Set>) {
    if let Some(s) = state {
        s.reset();
    }
}
#[no_mangle]
pub extern "C" fn ns2p_joy_ready(state: Option<&joy::Set>, at: i64, hz: i64) -> u32 {
    u32::from(state.is_some_and(|s| s.ready(at, hz)))
}
#[no_mangle]
pub extern "C" fn ns2p_joy_submit(
    state: Out<joy::Set>,
    source: u8,
    data: Bytes,
    at: i64,
    hz: i64,
    config: Option<&Config>,
    out: Out<Input>,
) -> u32 {
    let (Some(s), Some(cfg)) = (state, config) else {
        return 0;
    };
    put(out, s.submit(source, data.read(), at, hz, cfg))
}
#[no_mangle]
pub extern "C" fn ns2p_joy_rumble(packet: Bytes, left: u32, out: Buffer) -> u32 {
    joy::rumble(packet.read(), left != 0).map_or(0, |p| out.write(&p))
}
