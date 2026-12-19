use ns2pro_core::{
    haptics::{Frame, Motor},
    input::{Calibration, Config, Stick},
    joy::{self, Mode, Set},
    motion,
    protocol::*,
};

fn setup() -> Config {
    let c = Stick {
        x: 2048.0,
        y: 2048.0,
    };
    let r = Stick {
        x: 1024.0,
        y: 1024.0,
    };
    let cal = Calibration {
        center: c,
        minimum: r,
        maximum: r,
    };
    Config {
        left: cal,
        right: cal,
        ..Config::default()
    }
}
const L: [u8; 8] = [1, 0x10, 0x48, 1, 7, 0, 12, 128];
const R: [u8; 8] = [2, 0x20, 0x42, 0x11, 7, 0, 8, 192];

#[test]
fn joy_sync_is_not_pro_and_cannot_capture_console_reconnect() {
    let mut data = [1, 0, 3, 126, 5, 103, 32, 0, 1, 0, 0, 0, 0, 0, 0, 0, 15];
    for id in [JOY_LEFT, JOY_RIGHT] {
        data[5] = id as u8;
        data[10] = 0;
        assert_eq!(identify(&data), Some((id, Advertisement::Discovery, 0)));
        assert_eq!(advertisement(&data), None);
        data[10] = 12;
        assert_eq!(identify(&data), Some((id, Advertisement::Reconnect, 12)));
    }
    let mut out = [0; 12];
    assert_eq!(Command::RestoreJoy(7).encode(&mut out), Some(12));
    assert_eq!(out[8], 7);
    assert_eq!(Command::RestoreJoy(9).encode(&mut out), None);
}

#[test]
fn pair_requires_both_halves_and_stops_replaying_stale_input() {
    let mut set = Set::default();
    let cfg = setup();
    assert!(set.submit(8, &R, 1, 1000, &cfg).is_none());
    let result = set.submit(7, &L, 10, 1000, &cfg).unwrap();
    assert_eq!(result.nintendo, 0x134842);
    assert_eq!(result.battery, 40);
    assert_eq!((result.pad.lx, result.pad.ry), (32767, 32767));
    assert!(!set.ready(252, 1000));
    assert!(set.submit(7, &L, 252, 1000, &cfg).is_none());
    assert!(set.submit(8, &R, 253, 1000, &cfg).is_some());
    assert!(set.submit(7, &L, 20, 1000, &cfg).is_none());
    set.reset();
    assert!(!set.ready(254, 1000));
    assert!(set.submit(8, &R, 254, 1000, &cfg).is_none());
}

#[test]
fn common_preserves_right_snapshot_without_replacing_left_buttons() {
    let mut set = Set::default();
    for n in 0..8 {
        assert!(set.submit(7, &L[..n], 1, 1000, &setup()).is_none());
    }
    assert!(set.submit(7, &L, 1, 1000, &setup()).is_none());
    let old = set.submit(8, &R, 2, 1000, &setup()).unwrap();
    set.reset();
    let mut fd = [0; 60];
    let bits = (1u32 << 3) | (1 << 9) | (1 << 12) | (1 << 14) | (1 << 16);
    fd[4..8].copy_from_slice(&bits.to_le_bytes());
    fd[13..16].copy_from_slice(&R[5..8]);
    assert!(set.submit(5, &fd, 3, 1000, &setup()).is_none());
    assert_eq!(old, set.submit(7, &L, 4, 1000, &setup()).unwrap());
    assert_eq!(set.right.power, R[1]);
    fd[54..56].copy_from_slice(&16384i16.to_le_bytes());
    assert_eq!(motion::decode_for(&fd, Mode::Pair).unwrap().gyro.x, 1000.0);
}

#[test]
fn each_ble_motor_gets_its_own_channel() {
    let p = Frame {
        left: Motor::bands(1.0, 0.0),
        right: Motor::bands(0.0, 0.9),
    }
    .encode(17, 1.0);
    let l = joy::rumble(&p, true).unwrap();
    let r = joy::rumble(&p, false).unwrap();
    assert_eq!(&l[1..], &p[1..17]);
    assert_eq!(&r[1..], &p[17..]);
    assert_eq!(joy::rumble(&p[..32], false), None);
}

#[test]
fn split_rails_map_to_logical_shoulders() {
    let mut set = Set::default();
    let mut l = L;
    l[3] = 0x80;
    let mut r = R;
    r[3] = 0x40;
    assert!(set.submit(8, &r, 1, 1000, &setup()).is_none());
    assert_eq!(
        set.submit(7, &l, 2, 1000, &setup()).unwrap().pad.buttons & 0x300,
        0x300
    );
}
